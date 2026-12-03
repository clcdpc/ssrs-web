using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Security;
using SsrsPortal.Services;
using SsrsPortal.Subscriptions;
using SsrsPortal.Tests;

[assembly: DoNotParallelize]
namespace SsrsPortal.SubscriptionTests;

[TestClass]
public sealed class SubscriptionTests
{
    internal static SubscriptionOwner Owner => new(Guid.Parse("00000000-0000-0000-0000-000000000001"), Guid.Parse("00000000-0000-0000-0000-000000000011"), "staff@example.invalid");
    internal static SubscriptionOptions Options => new() { Enabled = true, ConnectionString = "Server=localhost;Database=SsrsWeb;Integrated Security=true;Encrypt=true;TrustServerCertificate=false", PortalBaseUrl = "https://portal.example.invalid", From = "reports@example.invalid", PostmarkServerToken = "synthetic-only" };
    internal static SubscriptionDefinition Definition(string delivery = "both", string format = "pdf") => new("Morning circulation", SyntheticSsrsHandler.BranchDates,
        new(["staff@example.invalid"], ["copy@example.invalid"], ["blind@example.invalid"]), delivery, format,
        new("once", new DateTime(2026, 10, 9, 8, 0, 0)), []);
    internal static PortalFactory Factory(Action<IServiceCollection>? configureServices = null) => new(new()
    {
        ["Subscriptions:Enabled"] = "true", ["Subscriptions:ConnectionString"] = Options.ConnectionString,
        ["Subscriptions:PortalBaseUrl"] = Options.PortalBaseUrl, ["Subscriptions:From"] = Options.From, ["Subscriptions:PostmarkServerToken"] = "synthetic-only"
    }, configureServices: configureServices);
    internal static SubscriptionReportRunner Runner(Harness h, SubscriptionOptions? options = null) => new(h.Catalog, h.Parameters, h.Soap, options ?? Options, h.Options);
    internal static SubscriptionWorker Worker(Harness h, ISubscriptionStore store, ISubscriptionReportRunner runner,
        ISubscriptionDelivery delivery, SubscriptionOptions options, EntraOptions? entra = null) =>
        new(store, runner, delivery, options, entra ?? new() { AllowedTenantIds = [Owner.TenantId.ToString("D")] },
            h.Clock, h.Catalog, NullLogger<SubscriptionWorker>.Instance);
    internal static async Task<Guid> Queue(ISubscriptionStore store, SubscriptionOwner owner, SubscriptionView view, DateTimeOffset now)
    {
        var row = (await store.GetAsync(view.Id, owner, default))!;
        await store.ReconcileAsync(row, row.NextDueUtc!.Value, null, now, default);
        return (await store.HistoryAsync(row.Id, owner, default)).Single(e => e.OccurrenceUtc == row.NextDueUtc).Id;
    }
    [TestMethod]
    public void RecipientsNormalizeAcrossFieldsWithoutLeakingBcc()
    {
        var recipients = new Recipients([" staff@example.invalid "], ["STAFF@example.invalid", "copy@example.invalid"], ["copy@example.invalid", "blind@example.invalid"]).Normalize(3);
        CollectionAssert.AreEqual(new[] { "staff@example.invalid" }, recipients.To);
        CollectionAssert.AreEqual(new[] { "copy@example.invalid" }, recipients.Cc);
        CollectionAssert.AreEqual(new[] { "blind@example.invalid" }, recipients.Bcc);
    }
    [TestMethod]
    [DataRow("Staff <staff@example.invalid>")]
    [DataRow("staff@example.invalid\r\nBcc: injected@example.invalid")]
    [DataRow("not-an-address")]
    public void InvalidRecipientRejected(string address) => Assert.Throws<SubscriptionValidationException>(() => new Recipients([address], [], []).Normalize(20));
    [TestMethod]
    public void RecipientLimitAndRequiredToEnforced()
    {
        Assert.Throws<SubscriptionValidationException>(() => new Recipients(["one@example.invalid", "two@example.invalid"], [], []).Normalize(1));
        Assert.Throws<SubscriptionValidationException>(() => new Recipients([], ["one@example.invalid"], []).Normalize(20));
    }
    [TestMethod]
    public async Task CanonicalLinksRoundTripResolvedInputsWithoutInternalParameters()
    {
        using var h = new Harness();
        var runner = Runner(h);
        var definition = Definition() with { Parameters = new() { ["branch"] = new(false, ["1", "2"]), ["blankChoices"] = new(false, [""]) } };
        var result = await runner.PrepareAsync(definition, default);
        StringAssert.StartsWith(result.Link!, "https://portal.example.invalid/report/Training/Reports/Check%20Ins%20by%20Day%20of%20Week%20by%20Hour?");
        Assert.IsFalse(result.Link!.Contains("internalMode"));
        var report = await h.Report("Check Ins by Day of Week by Hour");
        var roundTrip = await h.Parameters.ResolveLinkAsync(report, new Uri(result.Link).Query, default);
        Assert.IsTrue(roundTrip.Form.CanRun);
        Assert.IsNull(roundTrip.Form.LinkErrors);
        CollectionAssert.AreEqual((await runner.ResolveAsync(definition, default)).Effective, ParameterService.Flatten(roundTrip.Form.Values));
        CollectionAssert.AreEqual(new[] { "1", "2" }, roundTrip.Form.Values["branch"]);
        CollectionAssert.AreEqual(new[] { "" }, roundTrip.Form.Values["blankChoices"]);
        Assert.IsNotNull(result.Attachment);
    }
    [TestMethod]
    public async Task NullLinksRetainNullRatherThanBlank()
    {
        using var h = new Harness();
        var result = await Runner(h).PrepareAsync(Definition("link") with { Parameters = new() { ["blankChoices"] = new(false, [null]) } }, default);
        StringAssert.Contains(result.Link!, "blankChoices%3Aisnull=true");
        Assert.IsNull(result.Attachment);
    }
    [TestMethod]
    public async Task GeneratedQueryPreservesNamesAndOrderedSelectionsAtTheParserLimits()
    {
        using var h = new Harness();
        var runner = Runner(h);
        var report = await h.Report("One Input");
        h.Options.MaxParameters = 3;
        h.Options.MaxOptions = 3;
        h.Options.MaxReportLinkQueryBytes = 4096;
        var values = new Dictionary<string, string?[]>(StringComparer.Ordinal)
        {
            ["Name"] = ["日本語 + %2F&=", "", "日本語 + %2F&="],
            ["name"] = [null],
            [new string('n', 128)] = [new string('a', 2046) + "😀"]
        };
        var query = new Uri(runner.Link(report, values)).Query;
        var parsed = ReportLinkQuery.Parse(query, h.Options);
        Assert.IsEmpty(parsed.Errors);
        Assert.AreEqual(values.Count, parsed.Values.Count);
        foreach (var (name, selected) in values) { CollectionAssert.AreEqual(selected, parsed.Values[name]); }

        values["extra"] = ["fourth input"];
        Assert.Throws<SubscriptionValidationException>(() => runner.Link(report, values));
        values.Remove("extra");
        values["Name"] = ["1", "2", "3", "4"];
        Assert.Throws<SubscriptionValidationException>(() => runner.Link(report, values));
    }
    [TestMethod]
    public async Task GeneratedQueryRejectsInvalidOrLossySelectionsWithinTheByteBudget()
    {
        using var h = new Harness();
        var runner = Runner(h);
        var report = await h.Report("One Input");
        h.Options.MaxReportLinkQueryBytes = 4096;
        (string Name, string?[] Values)[] invalid =
        [
            ("", ["x"]), (new string('n', 129), ["x"]), ("a\u0085b", ["x"]), ("rs:Command", ["Render"]),
            ("portal:noExecute", ["true"]), ("input:isnull", ["true"]), ("input", []),
            ("input", [null, ""]), ("input", ["x", null]), ("input", [null, null]),
            ("input", [new string('a', 2049)]), ("input", ["a\0b"]), ("input", ["\ud800"]), ("\udfff", ["x"])
        ];
        foreach (var (name, selections) in invalid)
        {
            var error = Assert.Throws<SubscriptionValidationException>(() => runner.Link(report, new() { [name] = selections }));
            Assert.AreEqual("report-link-inputs", error.Code);
        }
    }
    [TestMethod]
    public async Task DynamicHiddenDefaultsDisableLinksButAllowAttachments()
    {
        using var h = new Harness();
        var definition = Definition() with { ReportPath = SyntheticSsrsHandler.Defaults, Parameters = [] };
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => Runner(h).PrepareAsync(definition, default));
        var attachment = await Runner(h).PrepareAsync(definition with { Delivery = "attachment" }, default);
        Assert.IsNotNull(attachment.Attachment); Assert.IsNull(attachment.Link);
    }
    [TestMethod]
    public async Task MissingDefaultAndHiddenOrCaseMismatchedExplicitInputReject()
    {
        using var h = new Harness();
        var definition = Definition("attachment") with { ReportPath = SyntheticSsrsHandler.Holds, Parameters = [] };
        await Assert.ThrowsAsync<PortalException>(() => Runner(h).PrepareAsync(definition, default));
        foreach (var name in new[] { "internalMode", "Library" })
        {
            definition = Definition("attachment") with { ReportPath = SyntheticSsrsHandler.Holds, Parameters = new() { [name] = new(false, ["injected"]) } };
            await Assert.ThrowsAsync<PortalException>(() => Runner(h).PrepareAsync(definition, default));
        }
    }
    [TestMethod]
    public async Task EncodedSubscriptionQueryAcceptsExactBytesAndRejectsOneMore()
    {
        using var h = new Harness();
        var runner = Runner(h);
        var definition = Definition("link") with { ReportPath = SyntheticSsrsHandler.CompactInputs,
            Parameters = new() { ["expression"] = new(false, ["日本語 &+%"]) } };
        var link = (await runner.ResolveAsync(definition, default)).Link!;
        var query = new Uri(link).Query[1..];
        StringAssert.Contains(query, "expression=%E6%97%A5%E6%9C%AC%E8%AA%9E%20%26%2B%25");
        h.Options.MaxReportLinkQueryBytes = System.Text.Encoding.UTF8.GetByteCount(query);
        Assert.AreEqual(link, (await runner.PrepareAsync(definition, default)).Link);
        definition.Parameters["expression"] = new(false, ["日本語 &+%x"]);
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => runner.PrepareAsync(definition, default));
    }
    [TestMethod]
    public async Task LongEscapedReportPathAloneCanExceedTheUrlLimit()
    {
        using var h = new Harness();
        var path = "/Training/" + new string('日', 460);
        h.Mock.CatalogItems = [new(path)];
        var definition = Definition("link") with { ReportPath = path };
        var runner = Runner(h);
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => runner.ResolveAsync(definition, default));
        var target = "/report/Training/" + string.Concat(Enumerable.Repeat("%E6%97%A5", 460));
        h.Options.MaxReportLinkUrlBytes = System.Text.Encoding.UTF8.GetByteCount(target);
        Assert.AreEqual(Options.PortalBaseUrl + target, (await runner.ResolveAsync(definition, default)).Link);
        h.Options.MaxReportLinkUrlBytes--;
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => runner.ResolveAsync(definition, default));
    }
    [TestMethod]
    public async Task OversizedLinkAndAttachmentRejectBeforeDelivery()
    {
        using var h = new Harness();
        h.Options.MaxReportLinkQueryBytes = 30;
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => Runner(h).PrepareAsync(Definition("link"), default));
        var options = Options; options.MaxAttachmentBytes = 1;
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => Runner(h, options).PrepareAsync(Definition("attachment"), default));
    }
    [TestMethod]
    [DataRow("pdf")]
    [DataRow("xlsx")]
    [DataRow("docx")]
    [DataRow("csv")]
    public async Task AllAttachmentFormatsUseExistingSoapRenderer(string format)
    {
        using var h = new Harness();
        var result = await Runner(h).PrepareAsync(Definition("attachment", format), default);
        Assert.AreEqual(OutputFormat.All[format].Mime, result.Attachment!.MimeType);
        Assert.AreEqual(OutputFormat.All[format].Extension, result.Attachment.Extension);
        Assert.AreEqual(0, h.Sessions.Snapshot().Count);
    }
    [TestMethod]
    [DataRow("/Training/Reports/Hidden")]
    [DataRow("/Training/Internal/Blocked")]
    [DataRow("/Outside/Report")]
    public async Task CatalogPolicyPreventsSubscriptionAndUnattendedExecution(string path)
    {
        using var h = new Harness();
        await Assert.ThrowsAsync<PortalException>(() => Runner(h).PrepareAsync(Definition() with { ReportPath = path }, default));
        Assert.AreEqual(0, h.Mock.Observations.Count(o => o.Operation == "LoadReport"));
    }
    [TestMethod]
    [DataRow("Accepted", "Delivered", 1)]
    [DataRow("Unknown", "Unknown", 1)]
    [DataRow("Rejected", "Failed", 1)]
    [DataRow("TransientRejected", "Failed", 3)]
    public async Task DeliveryOutcomesAndRetryDeduplicate(string outcome, string expected, int sends)
    {
        using var h = new Harness();
        var options = Options;
        var store = new SyntheticSubscriptionStore(options);
        var runner = Runner(h);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var view = await service.CreateAsync(Owner, Definition(), default);
        var id = await Queue(store, Owner, view, h.Clock.GetUtcNow());
        var delivery = new SyntheticSubscriptionDelivery { Outcome = outcome };
        var worker = Worker(h, store, runner, delivery, options);
        for (var i = 0; i < 5; i++)
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => worker.ExecuteAsync(id, default)));
            h.Clock.Advance(TimeSpan.FromMinutes(20));
        }
        Assert.AreEqual(expected, (await store.HistoryAsync(view.Id, Owner, default)).Single().Status);
        Assert.AreEqual(sends, delivery.Sent.Count);
    }
    [TestMethod]
    public async Task LoweredRecipientLimitFailsBeforeReportOrSendAndOwnerCanCorrectNextOccurrence()
    {
        using var h = new Harness();
        var options = Options;
        var store = new SyntheticSubscriptionStore(options);
        var runner = Runner(h, options);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var definition = Definition();
        var view = await service.CreateAsync(Owner, definition with { Schedule = definition.Schedule with { Kind = "daily" } }, default);
        var row = await service.GetAsync(view.Id, Owner, default);
        var occurrence = view.NextDueUtc!.Value;
        h.Clock.Advance(occurrence - h.Clock.GetUtcNow());
        var next = row.Definition.Schedule.Next(occurrence)!.Value;
        await store.ReconcileAsync(row, occurrence, next, occurrence, default);
        var claim = (await store.ClaimWorkAsync(occurrence, occurrence.AddHours(1), default)).Single();
        var delivery = new SyntheticSubscriptionDelivery();
        options.MaxRecipients = 2;
        var worker = Worker(h, store, runner, delivery, options);
        var calls = h.Mock.Observations.Length;
        await worker.ExecuteAsync(claim.ExecutionId, claim.ClaimId, default);
        await worker.ExecuteAsync(claim.ExecutionId, claim.ClaimId, default);
        var failed = (await store.HistoryAsync(view.Id, Owner, default)).Single();
        Assert.AreEqual("Failed", failed.Status);
        Assert.AreEqual("recipient-limit-exceeded", failed.Diagnostic);
        Assert.AreEqual(1, failed.Attempts);
        Assert.IsNull(failed.SendStartedUtc);
        Assert.AreEqual(calls, h.Mock.Observations.Length);
        Assert.AreEqual(0, delivery.Sent.Count);
        var stored = await service.GetAsync(view.Id, Owner, default);
        Assert.IsTrue(stored.Enabled);
        Assert.AreEqual(row.DefinitionJson, stored.DefinitionJson);

        var corrected = view.Definition with { Recipients = view.Definition.Recipients with { Bcc = [] } };
        view = await service.UpdateAsync(view.Id, Owner, new(corrected, view.Revision), default);
        h.Clock.Advance(next - occurrence);
        await worker.ExecuteAsync(await Queue(store, Owner, view, next), default);
        Assert.AreEqual("Delivered", (await store.HistoryAsync(view.Id, Owner, default)).First().Status);
        Assert.AreEqual(1, delivery.Sent.Count);
    }
    [TestMethod]
    public async Task WorkerNormalizesStoredAddressesAcrossFieldsJustAsOnSave()
    {
        using var h = new Harness();
        var options = Options;
        options.MaxRecipients = 3;
        var store = new SyntheticSubscriptionStore(options);
        var runner = Runner(h, options);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var raw = Definition() with { Recipients = new([" staff@example.invalid "], ["STAFF@example.invalid", "copy@example.invalid"], ["COPY@example.invalid", "blind@example.invalid"]) };
        var saved = await service.CreateAsync(Owner, raw, default);
        // Exercise a stored definition that did not pass through today's save-time normalization.
        var row = await service.GetAsync(saved.Id, Owner, default);
        row.DefinitionJson = SubscriptionJson.Write(raw);
        await store.SaveAsync(row, saved.Revision, default);
        var delivery = new SyntheticSubscriptionDelivery();
        var worker = Worker(h, store, runner, delivery, options);
        await worker.ExecuteAsync(await Queue(store, Owner, saved, h.Clock.GetUtcNow()), default);
        var sent = delivery.Sent.Single().Definition.Recipients;
        CollectionAssert.AreEqual(saved.Definition.Recipients.To, sent.To);
        CollectionAssert.AreEqual(saved.Definition.Recipients.Cc, sent.Cc);
        CollectionAssert.AreEqual(saved.Definition.Recipients.Bcc, sent.Bcc);
    }
    [TestMethod]
    public async Task RevocationAndScheduleEditsCancelAlreadyPreparedExecution()
    {
        using var h = new Harness(); var options = Options; var store = new SyntheticSubscriptionStore(options); var runner = Runner(h);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var view = await service.CreateAsync(Owner, Definition(), default);
        var id = await Queue(store, Owner, view, h.Clock.GetUtcNow());
        await using (var lease = await store.AcquireAsync(id, h.Clock.GetUtcNow(), default))
        {
            await store.RevokeAsync(Owner, default);
            Assert.IsFalse(await lease!.BeginSendAsync(h.Clock.GetUtcNow(), default));
        }
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => service.CreateAsync(Owner, Definition(), default));
    }
    [TestMethod]
    public async Task RestartAfterSendBoundaryRemainsUnknownWithoutResend()
    {
        using var h = new Harness(); var options = Options; var store = new SyntheticSubscriptionStore(options); var runner = Runner(h);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var view = await service.CreateAsync(Owner, Definition(), default);
        var id = await Queue(store, Owner, view, h.Clock.GetUtcNow());
        await using (var lease = await store.AcquireAsync(id, h.Clock.GetUtcNow(), default)) { Assert.IsTrue(await lease!.BeginSendAsync(h.Clock.GetUtcNow(), default)); }
        Assert.IsNull(await store.AcquireAsync(id, h.Clock.GetUtcNow(), default));
        Assert.AreEqual("Unknown", (await store.HistoryAsync(view.Id, Owner, default)).Single().Status);
    }
    [TestMethod]
    public async Task OwnersCannotEnumerateReadEditPauseDeleteOrViewOtherHistory()
    {
        using var factory = Factory(); using var one = await factory.Login();
        using var created = await one.Post("/api/subscriptions", new SubscriptionWrite(Definition()));
        Assert.AreEqual(HttpStatusCode.OK, created.StatusCode, await created.Content.ReadAsStringAsync());
        var view = (await created.Content.ReadFromJsonAsync<SubscriptionView>())!;
        foreach (var profile in new[] { "staff-two", "staff-other-tenant" })
        {
            using var other = await factory.Login(profile);
            Assert.AreEqual(0, (await other.Http.GetFromJsonAsync<SubscriptionView[]>("/api/subscriptions"))!.Length);
            var endpoint = $"/api/subscriptions/{view.Id}";
            foreach (var path in new[] { endpoint, endpoint + "?reportPath=" + Uri.EscapeDataString(view.Definition.ReportPath), endpoint + "/history" })
            { using var response = await other.Http.GetAsync(path); Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode); }
            using var pause = await other.Post($"/api/subscriptions/{view.Id}/state", new SubscriptionState(false, view.Revision));
            Assert.AreEqual(HttpStatusCode.NotFound, pause.StatusCode);
            using var update = await Send(other, HttpMethod.Put, $"/api/subscriptions/{view.Id}", new SubscriptionWrite(Definition(), view.Revision));
            Assert.AreEqual(HttpStatusCode.NotFound, update.StatusCode);
            using var delete = await Send(other, HttpMethod.Delete, $"/api/subscriptions/{view.Id}?revision={view.Revision}");
            Assert.AreEqual(HttpStatusCode.NotFound, delete.StatusCode);
        }
    }
    internal static async Task<HttpResponseMessage> Send(LoginClient client, HttpMethod method, string path, object? body = null)
    {
        var csrf = await client.Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/csrf");
        using var request = new HttpRequestMessage(method, path);
        if (body != null) { request.Content = JsonContent.Create(body); }
        request.Headers.Add("RequestVerificationToken", csrf.GetProperty("token").GetString());
        return await client.Http.SendAsync(request);
    }

    [TestMethod]
    public async Task EditResolvesTheOwnedSavedPathAndOnlySavesChangesForThatReport()
    {
        using var factory = Factory();
        const string oldPath = "/training/Daily", currentPath = "/Training/Daily", otherPath = "/Training/Monthly";
        factory.Mock.CatalogItems = [new(oldPath), new(otherPath)];
        using var user = await factory.Login();
        using var create = await user.Post("/api/subscriptions", new SubscriptionWrite(Definition() with { ReportPath = oldPath }));
        var created = (await create.Content.ReadFromJsonAsync<SubscriptionView>())!;
        var endpoint = $"/api/subscriptions/{created.Id}";
        var oldId = await user.Id("Daily");
        factory.Mock.CatalogItems = [new(currentPath), new(otherPath)];
        factory.Clock.Advance(TimeSpan.FromSeconds(factory.Services.GetRequiredService<PortalOptions>().CatalogSeconds + 1));

        var edit = (await user.Http.GetFromJsonAsync<SubscriptionView>(endpoint + "?reportPath=" + Uri.EscapeDataString(oldPath)))!;
        Assert.AreEqual(oldPath, edit.Definition.ReportPath);
        Assert.AreNotEqual(oldId, await user.Id("Daily"));
        using var differentWorkspace = await user.Http.GetAsync(endpoint + "?reportPath=" + Uri.EscapeDataString(otherPath));
        Assert.AreEqual(HttpStatusCode.BadRequest, differentWorkspace.StatusCode);
        using var different = await Send(user, HttpMethod.Put, endpoint, new SubscriptionWrite(edit.Definition with { ReportPath = otherPath }, edit.Revision));
        Assert.AreEqual(HttpStatusCode.BadRequest, different.StatusCode);
        using var save = await Send(user, HttpMethod.Put, endpoint, new SubscriptionWrite(edit.Definition, edit.Revision));
        Assert.AreEqual(HttpStatusCode.OK, save.StatusCode);
        var stored = (await user.Http.GetFromJsonAsync<SubscriptionView[]>("/api/subscriptions"))!.Single();
        Assert.AreEqual(currentPath, stored.Definition.ReportPath);
        Assert.AreEqual(edit.Revision + 1, stored.Revision);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("hidden")]
    [DataRow("excluded")]
    public async Task InaccessibleSavedReportCannotBeOpenedOrSaved(string change)
    {
        using var factory = Factory();
        const string path = "/Training/Daily";
        factory.Mock.CatalogItems = [new(path)];
        using var user = await factory.Login();
        using var create = await user.Post("/api/subscriptions", new SubscriptionWrite(Definition() with { ReportPath = path }));
        var view = (await create.Content.ReadFromJsonAsync<SubscriptionView>())!;
        var options = factory.Services.GetRequiredService<PortalOptions>();
        if (change == "excluded") { options.ExcludedPrefixes = [path]; }
        else { factory.Mock.CatalogItems = change == "missing" ? [] : [new(path, Hidden: true)]; }
        factory.Clock.Advance(TimeSpan.FromSeconds(options.CatalogSeconds + 1));

        var endpoint = $"/api/subscriptions/{view.Id}";
        using var details = await user.Http.GetAsync(endpoint + "?reportPath=" + Uri.EscapeDataString(path));
        Assert.AreEqual(HttpStatusCode.NotFound, details.StatusCode);
        using var save = await Send(user, HttpMethod.Put, endpoint, new SubscriptionWrite(view.Definition, view.Revision));
        Assert.AreEqual(HttpStatusCode.NotFound, save.StatusCode);
        Assert.AreEqual(view.Revision, (await user.Http.GetFromJsonAsync<SubscriptionView[]>("/api/subscriptions"))!.Single().Revision);
    }

    [TestMethod]
    public async Task ExpiredCreateResumeAndPreviewRejectWhileEligibleMissedOnceRemainsValid()
    {
        using var h = new Harness(); var options = Options; var store = new SyntheticSubscriptionStore(options); var runner = Runner(h);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var expired = new SubscriptionSchedule("once", new DateTime(2026, 10, 8, 8, 0, 0), new DateTime(2026, 10, 9, 8, 0, 0));
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => service.CreateAsync(Owner, Definition() with { Schedule = expired }, default));
        Assert.Throws<SubscriptionValidationException>(() => service.PreviewSchedule(expired));
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => service.CreateAsync(Owner, Definition() with { Schedule = expired with { Kind = "daily" } }, default));
        var eligible = await service.CreateAsync(Owner, Definition(), default); Assert.IsTrue(eligible.NextDueUtc < h.Clock.GetUtcNow());
        var valid = expired with { EndLocal = new DateTime(2026, 10, 11, 8, 0, 0) };
        var view = await service.CreateAsync(Owner, Definition() with { Schedule = valid }, default);
        view = await service.StateAsync(view.Id, Owner, new(false, view.Revision), false, default);
        h.Clock.Advance(TimeSpan.FromDays(3));
        await Assert.ThrowsAsync<SubscriptionValidationException>(() => service.StateAsync(view.Id, Owner, new(true, view.Revision), false, default));
        Assert.IsFalse((await store.GetAsync(view.Id, Owner, default))!.Enabled);
    }
    [TestMethod]
    public async Task RenderingFailureNeverSendsAndTransientPreSendFailureCanRecover()
    {
        using var h = new Harness(); var options = Options; var store = new SyntheticSubscriptionStore(options); var runner = Runner(h);
        var service = new SubscriptionService(store, runner, options, h.Clock, h.Catalog, h.Parameters);
        var view = await service.CreateAsync(Owner, Definition(), default); var id = await Queue(store, Owner, view, h.Clock.GetUtcNow());
        var delivery = new SyntheticSubscriptionDelivery(); var worker = Worker(h, store, runner, delivery, options);
        h.Mock.Failure = MockFailure.Unavailable; h.Mock.FailOperation = "Render";
        await worker.ExecuteAsync(id, default); Assert.AreEqual(0, delivery.Sent.Count);
        var failed = (await store.HistoryAsync(view.Id, Owner, default)).Single(); Assert.AreEqual("Pending", failed.Status); Assert.IsNull(failed.SendStartedUtc);
        h.Mock.Failure = MockFailure.None; h.Clock.Advance(TimeSpan.FromMinutes(5));
        await worker.ExecuteAsync(id, default); Assert.AreEqual(1, delivery.Sent.Count);
        Assert.AreEqual("Delivered", (await store.HistoryAsync(view.Id, Owner, default)).Single().Status);
    }
    [TestMethod]
    public async Task ApiRejectsRevokedOwnerWithoutChangingOtherUsers()
    {
        using var factory = Factory(); using var one = await factory.Login();
        await factory.Services.GetRequiredService<SyntheticSubscriptionStore>().RevokeAsync(Owner, default);
        using var denied = await one.Post("/api/subscriptions", new SubscriptionWrite(Definition())); Assert.AreEqual(HttpStatusCode.BadRequest, denied.StatusCode);
        using var other = await factory.Login("staff-two"); using var allowed = await other.Post("/api/subscriptions", new SubscriptionWrite(Definition())); Assert.AreEqual(HttpStatusCode.OK, allowed.StatusCode);
    }
    [TestMethod]
    public async Task AuthAntiforgeryAndDisabledFeatureAreEnforced()
    {
        using var factory = Factory(); using var anon = factory.Browser();
        using var denied = await anon.GetAsync("/api/subscriptions"); Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var owner = await factory.Login();
        using var missing = await owner.Http.PostAsJsonAsync("/api/subscriptions", new SubscriptionWrite(Definition())); Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        using var disabled = new PortalFactory(); using var user = await disabled.Login();
        using var response = await user.Http.GetAsync("/api/subscriptions"); Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
    [TestMethod]
    public async Task CurrentOwnerCanEditPauseResumeDeleteAndSeeHistory()
    {
        using var factory = Factory(); using var one = await factory.Login();
        using var create = await one.Post("/api/subscriptions", new SubscriptionWrite(Definition()));
        var view = (await create.Content.ReadFromJsonAsync<SubscriptionView>())!;
        using var edit = await Send(one, HttpMethod.Put, $"/api/subscriptions/{view.Id}", new SubscriptionWrite(Definition() with { Name = "Edited" }, view.Revision));
        view = (await edit.Content.ReadFromJsonAsync<SubscriptionView>())!; Assert.AreEqual("Edited", view.Definition.Name);
        using var pause = await one.Post($"/api/subscriptions/{view.Id}/state", new SubscriptionState(false, view.Revision));
        view = (await pause.Content.ReadFromJsonAsync<SubscriptionView>())!; Assert.IsFalse(view.Enabled); Assert.IsNull(view.NextDueUtc);
        using var resume = await one.Post($"/api/subscriptions/{view.Id}/state", new SubscriptionState(true, view.Revision));
        view = (await resume.Content.ReadFromJsonAsync<SubscriptionView>())!; Assert.IsTrue(view.Enabled);
        var store = factory.Services.GetRequiredService<ISubscriptionStore>();
        var id = await Queue(store, Owner, view, factory.Clock.GetUtcNow());
        await factory.Services.GetRequiredService<SubscriptionWorker>().ExecuteAsync(id, default);
        var history = await one.Http.GetFromJsonAsync<SubscriptionExecution[]>($"/api/subscriptions/{view.Id}/history"); Assert.AreEqual("Delivered", history!.Single().Status);
        using var delete = await Send(one, HttpMethod.Delete, $"/api/subscriptions/{view.Id}?revision={view.Revision}"); Assert.AreEqual(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.AreEqual(0, (await one.Http.GetFromJsonAsync<SubscriptionView[]>("/api/subscriptions"))!.Length);
    }
}
