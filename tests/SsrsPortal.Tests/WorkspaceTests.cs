using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class WorkspaceTests
{
    [TestMethod]
    public async Task InitialWorkspaceUsesAuthorizedHeaderAndDoesNotExecute()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var id = await user.Id("Check Ins by Day of Week by Hour");
        var doc = new HtmlParser().ParseDocument(await user.Http.GetStringAsync((await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!.Single(e => e.Id == id).ReportUrl));
        Assert.AreEqual("Check Ins by Day of Week by Hour · Staff reports", doc.Title);
        Assert.AreEqual("Check Ins by Day of Week by Hour", doc.QuerySelector("h1.visually-hidden")!.TextContent);
        Assert.AreSequenceEqual(new[] { "Training", "Reports", "Check Ins by Day of Week by Hour" }, doc.QuerySelectorAll(".breadcrumbs>ol>li>a,.breadcrumbs>ol>li>[aria-current]").Select(n => n.TextContent));
        Assert.AreEqual("Check Ins by Day of Week by Hour", doc.QuerySelector(".breadcrumbs [aria-current=page]")!.TextContent);
        Assert.IsNull(doc.QuerySelector(".back,#report-name,#status.notice,.interaction-note"));
        Assert.IsNotNull(doc.QuerySelector("#parameters #fields"));
        Assert.IsNotNull(doc.QuerySelector("form#parameters.parameter-grid"));
        Assert.IsNotNull(doc.QuerySelector("section.parameter-section[aria-label='Report parameters']"));
        Assert.IsNull(doc.QuerySelector(".parameter-command-row,.parameter-heading,#parameter-toggle-label,.parameter-section h2"));
        Assert.IsNotNull(doc.QuerySelector(".parameter-section+.parameter-divider+#viewer"));
        Assert.IsNotNull(doc.QuerySelector(".parameter-divider #toggle-parameters[type=button][aria-label='Hide parameters']"));
        Assert.IsNull(doc.QuerySelector("#parameters #toggle-parameters,#viewer #toggle-parameters"));
        Assert.AreEqual("parameters", doc.QuerySelector("#toggle-parameters")!.GetAttribute("aria-controls"));
        Assert.IsNotNull(doc.QuerySelector("#parameters>#parameter-controls+.report-actions #run[type=submit]"));
        Assert.IsNotNull(doc.QuerySelector(".report-actions #cancel-run[aria-hidden=true][disabled][type=button]"));
        Assert.IsNotNull(doc.QuerySelector("#run>.run-label"));
        Assert.IsNotNull(doc.QuerySelector("#run>.run-pending[aria-hidden=true]>.run-spinner[aria-hidden=true]"));
        Assert.IsNotNull(doc.QuerySelector("#status.visually-hidden[role=status][aria-live=polite][aria-atomic=true]"));
        Assert.IsNull(doc.QuerySelector("#parameter-controls button,.workspace-feedback button:not(#resynchronize),#parameter-controls .report-actions"));
        Assert.IsNotNull(doc.QuerySelector(".workspace-feedback #resynchronize[type=button][hidden]"));
        Assert.IsNotNull(doc.QuerySelector("#parameters>#dirty[hidden]"));
        Assert.ContainsSingle(doc.QuerySelectorAll("form#parameters"));
        Assert.IsEmpty(doc.QuerySelectorAll("#report [style],#report style"));
        Assert.IsNotNull(doc.QuerySelector("#viewer[hidden] iframe[sandbox='allow-same-origin']"));
        Assert.IsNull(doc.QuerySelector("iframe[src]"));
        Assert.AreEqual("true", doc.QuerySelector("#toggle-parameters")!.GetAttribute("aria-expanded"));
        Assert.DoesNotContain(o => o.Operation is "LoadReport" or "Render", f.Mock.Observations);
    }

    [TestMethod]
    public async Task DeepBreadcrumbContainsEveryAuthorizedFolderAndEncodesNames()
    {
        await using var f = new PortalFactory();
        f.Mock.CatalogItems = [new("/Training/Custom", "Folder"), new("/Training/Custom/Regional", "Folder"),
            new("/Training/Custom/Regional/Circulation", "Folder"), new("/Training/Custom/Regional/Circulation/Hourly", "Folder"),
            new("/Training/Custom/Regional/Circulation/Hourly/Long <script> & report")];
        using var user = await f.Login();
        var all = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        var id = all.Single(e => e.Type == "Report").Id;
        var doc = new HtmlParser().ParseDocument(await user.Http.GetStringAsync((await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!.Single(e => e.Id == id).ReportUrl));
        Assert.IsNotNull(doc.QuerySelector(".breadcrumbs details summary[aria-label='More parent folders']"));
        Assert.IsNotNull(doc.QuerySelector(".breadcrumb-more[hidden]"));
        Assert.IsEmpty(doc.QuerySelectorAll(".breadcrumb-more a"));
        Assert.AreEqual(all.Count(e => e.Type == "Folder"), doc.QuerySelectorAll(".breadcrumb-list>.breadcrumb-folder:not([hidden])").Length);
        Assert.AreSequenceEqual(all.Where(e => e.Type == "Folder").Select(e => "/?folder=" + e.Id).Order(),
            doc.QuerySelectorAll(".breadcrumbs a").Select(e => e.GetAttribute("href")).Order());
        Assert.AreEqual("Long <script> & report", doc.QuerySelector("[aria-current=page]")!.GetAttribute("title"));
        Assert.IsNull(doc.QuerySelector(".breadcrumbs script"));
        foreach (var e in doc.QuerySelectorAll(".breadcrumbs a"))
        {
            var href = e.GetAttribute("href");
            Assert.IsNotNull(href);
            Assert.DoesNotContain("/Training", href);
        }
    }

    [TestMethod]
    [DataRow("/Training", "Training,Reports")]
    [DataRow("/Training/Reports", "Reports")]
    public async Task OnlyAccessibleAncestryIsLinked(string root, string expected)
    {
        using var h = new Harness(o => o.AllowedRoots = [root]);
        var report = await h.Report();
        var nav = await h.Catalog.WorkspaceAsync(report.Id, default);
        Assert.AreSequenceEqual(expected.Split(','), nav.Breadcrumbs.Items.Where(f => !f.IsCurrent).Select(f => f.Name));
        Assert.AreEqual(nav.Breadcrumbs.Items[^2].FolderId, nav.Report.ParentId);
    }

    [TestMethod]
    public void RootLevelOrMissingAncestorsHaveNoInventedFolders()
    {
        CatalogEntry[] entries = [new("visible", "unavailable", "Visible", "Folder")];
        Assert.IsEmpty(BreadcrumbNavigation.Ancestors(entries, null));
        Assert.AreEqual("Visible", Assert.ContainsSingle(BreadcrumbNavigation.Ancestors(entries, "visible")).Name);
        Assert.IsEmpty(BreadcrumbNavigation.Ancestors(entries, "unavailable"));
    }

    [TestMethod]
    public async Task RefreshAndLegacyEntryRestoreOnlyTheOwnersExecutedValuesWithoutRerunning()
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); using var other = await f.Login("staff-two");
        var input = Harness.Inputs("2");
        input.Values!["start"] = ["2026-10-30T09:15:23.1234567"];
        var run = await user.Run(input: input);
        var before = f.Mock.Calls.Values.Sum();
        var legacy = await user.Http.GetAsync("/Viewer?token=" + run.Token);
        Assert.AreEqual(HttpStatusCode.Redirect, legacy.StatusCode);
        Assert.StartsWith("/Report?id=", legacy.Headers.Location!.OriginalString);
        Assert.Contains("&token=" + run.Token, legacy.Headers.Location.OriginalString);
        var html = await user.Http.GetStringAsync(legacy.Headers.Location);
        Assert.Contains("data-token=\"" + run.Token + "\"", html);
        var info = await user.Http.GetFromJsonAsync<JsonElement>("/api/executions/" + run.Token + "/info");
        var restored = info.GetProperty("input").Deserialize<ParameterInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.AreEqual("2", restored.Values!["library"].Single());
        Assert.AreEqual("2026-10-30T09:15:23.1234567", restored.Values["start"].Single());
        Assert.IsFalse(restored.Values.ContainsKey("internalMode"));
        Assert.IsNull(restored.ReplaceToken);
        Assert.AreEqual(before, f.Mock.Calls.Values.Sum());
        var denied = await other.Http.GetAsync("/Viewer?token=" + run.Token);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        Assert.IsNull(denied.Headers.Location);
        Assert.DoesNotContain("Holds Ratio", await denied.Content.ReadAsStringAsync());
        var wrongReport = await user.Id("Details");
        var wrong = await user.Http.GetStringAsync("/Report?id=" + wrongReport + "&token=" + run.Token);
        Assert.DoesNotContain("data-token=\"" + run.Token, wrong);
        Assert.Contains("expired or is unavailable", wrong);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("expired")]
    [DataRow("cancelled")]
    public async Task InvalidCompatibilityLinksFailPredictablyAndReportUrlsRecoverDefaults(string kind)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var id = await user.Id(); var run = await user.Run();
        if (kind == "expired") { f.Clock.Advance(TimeSpan.FromMinutes(16)); }
        if (kind == "cancelled") { await user.Post("/api/executions/" + run.Token + "/cancel", new { }); }
        var token = kind == "missing" ? "unknown" : run.Token;
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/Viewer?token=" + token)).StatusCode);
        var before = f.Mock.Observations.Count(o => o.Operation == "LoadReport");
        var html = await user.Http.GetStringAsync("/Report?id=" + id + "&token=" + token);
        Assert.Contains("data-token=\"\"", html);
        Assert.Contains("expired or is unavailable", html);
        Assert.AreEqual(before, f.Mock.Observations.Count(o => o.Operation == "LoadReport"));
    }

    [TestMethod]
    public async Task ReplacementsWorkAtBothSessionCountLimitsAndCommitIsIdempotent()
    {
        using var h = new Harness(o => { o.MaxSessionsPerUser = 1; o.MaxSessions = 1; });
        var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        for (var i = 0; i < 8; i++)
        {
            var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs("2") with { ReplaceToken = active.Token }, default);
            Assert.AreEqual(2, h.Sessions.Snapshot().Count);
            using (var previous = await h.Sessions.AcquireAsync(active.Token, "owner", default))
            {
                Assert.Contains("Page 1", previous.Session.Html);
                Assert.IsNotEmpty((await h.Execution.ExportAsync(previous, OutputFormat.All["pdf"])).Bytes);
            }
            h.Sessions.Commit(next.Token, "owner"); h.Sessions.Commit(next.Token, "owner");
            Assert.AreEqual(1, h.Sessions.Snapshot().Count);
            await Assert.ThrowsExactlyAsync<PortalException>(() => h.Sessions.AcquireAsync(active.Token, "owner", default));
            active = next;
        }
        h.Sessions.Cancel(active.Token, "owner"); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    [DataRow("LoadReport", MockFailure.Fault, "service")]
    [DataRow("SetExecutionParameters", MockFailure.Fault, "service")]
    [DataRow("Render", MockFailure.Fault, "service")]
    [DataRow("GetExecutionInfo", MockFailure.Fault, "service")]
    [DataRow("Render", MockFailure.MissingChartStream, "resource")]
    public async Task FailedReplacementReleasesReservationAndPreservesPreviousReportAndExports(string operation, MockFailure failure, string code)
    {
        using var h = new Harness(o => o.MaxSessionsPerUser = 1); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var before = h.Sessions.Snapshot();
        h.Mock.FailOperation = operation; h.Mock.Failure = failure;
        var error = await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("owner", report.Id, Harness.Inputs("2") with { ReplaceToken = active.Token }, default));
        Assert.AreEqual(code, error.Code);
        Assert.AreEqual(before, h.Sessions.Snapshot());
        h.Mock.Failure = MockFailure.None;
        using (var lease = await h.Sessions.AcquireAsync(active.Token, "owner", default))
        {
            Assert.AreEqual("1", lease.Session.Input.Values!["library"].Single());
            Assert.AreEqual(2, (await h.Execution.PageAsync(lease, 2)).Page);
            foreach (var format in OutputFormat.All.Values) { Assert.IsNotEmpty((await h.Execution.ExportAsync(lease, format)).Bytes); }
        }
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs("2") with { ReplaceToken = active.Token }, default);
        h.Sessions.Commit(next.Token, "owner"); Assert.AreEqual(1, h.Sessions.Snapshot().Count);
    }

    [TestMethod]
    public async Task ReplacementReservationIsExclusiveCannotChainAndKeepsByteBudget()
    {
        using var h = new Harness(); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var before = h.Sessions.Snapshot();
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, default);
        Assert.AreEqual("capacity", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", report, active.Token)).Code);
        Assert.AreEqual("session", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", report, next.Token)).Code);
        Assert.AreEqual("session", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("other", report, active.Token)).Code);
        h.Sessions.CancelReplacement(active.Token, "other"); Assert.AreEqual(2, h.Sessions.Snapshot().Count);
        h.Sessions.CancelReplacement(active.Token, "owner"); Assert.AreEqual(before, h.Sessions.Snapshot());
        h.Options.MaxAggregateSessionBytes = h.Sessions.Snapshot().Bytes;
        Assert.AreEqual("capacity", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", report, active.Token)).Code);
        h.Sessions.Cancel(active.Token, "owner"); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task ActiveReplacementSurvivesBothIdleDeadlinesAndConcurrentPromotion()
    {
        using var h = new Harness(o => o.SessionMinutes = 1);
        var report = await h.Report();
        var original = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        h.Clock.Advance(TimeSpan.FromSeconds(59));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rendering = StartGatedReplacement(h, report, original, gate);
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.AreEqual(2, h.Sessions.Snapshot().Count);
        gate.SetResult();
        var pending = await rendering;
        h.Clock.Advance(TimeSpan.FromSeconds(59));
        await Task.WhenAll(Task.Run(h.Sessions.Sweep), Task.Run(() => h.Sessions.Commit(pending.Token, "owner")));
        using (var lease = await h.Sessions.AcquireAsync(pending.Token, "owner", default))
        {
            Assert.AreEqual((1, lease.Session.Bytes + h.Options.WorkingSpaceBytes), h.Sessions.Snapshot());
            Assert.AreEqual("2", Assert.ContainsSingle(lease.Session.Input.Values!["library"]));
        }
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    [DataRow("render failure")]
    [DataRow("discard replacement")]
    [DataRow("cancel original")]
    [DataRow("cancel owner")]
    [DataRow("policy revocation")]
    [DataRow("shutdown")]
    public async Task ReplacementRollbackAndRevocationDuringRender(string outcome)
    {
        using var h = new Harness(o => o.SessionMinutes = 1);
        var report = await h.Report();
        var original = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var before = h.Sessions.Snapshot();
        h.Clock.Advance(TimeSpan.FromSeconds(59));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rendering = StartGatedReplacement(h, report, original, gate);
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        h.Sessions.Sweep();
        try
        {
            switch (outcome)
            {
                case "render failure":
                    h.Mock.FaultTargets["Render|(execution)"] = true;
                    gate.SetResult();
                    await Assert.ThrowsExactlyAsync<PortalException>(() => rendering);
                    break;
                case "discard replacement": h.Sessions.CancelReplacement(original.Token, "owner"); break;
                case "cancel original": Assert.IsTrue(h.Sessions.Cancel(original.Token, "owner")); break;
                case "cancel owner": h.Sessions.CancelOwner("owner"); break;
                case "policy revocation": h.Options.ExcludedPrefixes = [report.Path]; h.Sessions.Sweep(); break;
                case "shutdown": h.Sessions.Dispose(); break;
            }
            if (outcome != "render failure")
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => rendering.WaitAsync(TimeSpan.FromSeconds(5)));
            }
            if (outcome is "render failure" or "discard replacement")
            {
                Assert.AreEqual(before, h.Sessions.Snapshot());
                using var lease = await h.Sessions.AcquireAsync(original.Token, "owner", default);
                Assert.Contains("Page 1", lease.Session.Html);
            }
            h.Clock.Advance(TimeSpan.FromMinutes(1));
            Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
        }
        finally { gate.TrySetResult(); }
    }

    private static Task<RunResult> StartGatedReplacement(Harness h, CatalogReport report, RunResult original, TaskCompletionSource gate)
    {
        const string render = "Render|(execution)";
        h.Mock.TargetResponseGates[render] = gate.Task;
        var calls = h.Mock.Calls[render];
        var replacement = h.Execution.RunAsync("owner", report.Id, Harness.Inputs("2") with { ReplaceToken = original.Token }, default);
        Assert.IsTrue(SpinWait.SpinUntil(() => h.Mock.Calls[render] > calls, TimeSpan.FromSeconds(5)));
        return replacement;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AbandonedReservationExpiresEvenIfOriginalIsInUse(bool useOriginal)
    {
        using var h = new Harness(o => o.SessionMinutes = 1);
        var report = await h.Report();
        var original = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var before = h.Sessions.Snapshot();
        h.Clock.Advance(TimeSpan.FromSeconds(59));
        var abandoned = h.Sessions.Reserve("owner", report, original.Token);
        h.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.AreEqual(2, h.Sessions.Snapshot().Count);
        using (var lease = useOriginal ? await h.Sessions.AcquireAsync(original.Token, "owner", default) : null)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(1));
            h.Sessions.Sweep();
            Assert.IsTrue(abandoned.Removed);
        }
        Assert.AreEqual(useOriginal ? before : (0, 0L), h.Sessions.Snapshot());
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task AbortedReplacementCleansUpAndDoesNotInterruptThePreviousSession()
    {
        using var h = new Harness(o => o.MaxSessionsPerUser = 1); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var before = h.Sessions.Snapshot();
        h.Mock.FailOperation = "Render"; h.Mock.Failure = MockFailure.Slow; h.Mock.DelayMilliseconds = 10000;
        using var stop = new CancellationTokenSource();
        var pending = h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, stop.Token);
        for (var i = 0; h.Sessions.Snapshot().Count < 2 && i < 200; i++) { await Task.Delay(10); }
        Assert.AreEqual(2, h.Sessions.Snapshot().Count);
        stop.Cancel(); await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        Assert.AreEqual(before, h.Sessions.Snapshot());
        h.Mock.Failure = MockFailure.None;
        using var lease = await h.Sessions.AcquireAsync(active.Token, "owner", default);
        Assert.IsNotEmpty((await h.Execution.ExportAsync(lease, OutputFormat.All["csv"])).Bytes);
    }

    [TestMethod]
    public async Task PromotionSafelyReleasesAnOldLeaseAndWrongReportsCannotReplaceIt()
    {
        using var h = new Harness(); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var other = await h.Report("Details");
        Assert.AreEqual("session", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", other, active.Token)).Code);
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, default);
        using (var lease = await h.Sessions.AcquireAsync(active.Token, "owner", default))
        {
            h.Sessions.Commit(next.Token, "owner");
            Assert.IsTrue(lease.Cancellation.IsCancellationRequested);
            Assert.AreEqual(1, h.Sessions.Snapshot().Count);
        }
        h.Sessions.Cancel(next.Token, "owner"); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    public async Task PolicyRevocationRemovesBothMembersOfAReplacementPair()
    {
        using var h = new Harness(); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, default);
        h.Options.ExcludedPrefixes = [.. h.Options.ExcludedPrefixes, report.Path];
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
        Assert.AreEqual("session", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Commit(next.Token, "owner")).Code);
    }

    [TestMethod]
    public async Task FailedOldCancellationCallbackCannotInvalidatePromotionOrLeakCapacity()
    {
        using var h = new Harness(); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, default);
        using (var old = await h.Sessions.AcquireAsync(active.Token, "owner", default))
        {
            using var callback = old.Cancellation.Register(() => throw new InvalidOperationException("Synthetic callback detail must stay private"));
            h.Sessions.Commit(next.Token, "owner");
            Assert.IsTrue(old.Cancellation.IsCancellationRequested);
        }
        using (var lease = await h.Sessions.AcquireAsync(next.Token, "owner", default))
        {
            Assert.IsNotEmpty((await h.Execution.ExportAsync(lease, OutputFormat.All["csv"])).Bytes);
        }
        h.Sessions.Cancel(next.Token, "owner"); Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClosingOrExpiringSourceAlsoReleasesPendingSession(bool expire)
    {
        using var h = new Harness(); var report = await h.Report();
        var active = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs(), default);
        var next = await h.Execution.RunAsync("owner", report.Id, Harness.Inputs() with { ReplaceToken = active.Token }, default);
        if (expire) { h.Clock.Advance(TimeSpan.FromMinutes(16)); h.Sessions.Sweep(); }
        else { h.Sessions.Cancel(active.Token, "owner"); }
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
        Assert.AreEqual("session", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Commit(next.Token, "owner")).Code);
    }

    [TestMethod]
    [DataRow("commit")]
    [DataRow("replacement/cancel")]
    public async Task NewMutationsRequireStaffCsrfAndOwnership(string operation)
    {
        await using var f = new PortalFactory(); using var one = await f.Login(); using var two = await f.Login("staff-two");
        var active = await one.Run();
        var next = await one.Run(input: Harness.Inputs() with { ReplaceToken = active.Token });
        var token = operation == "commit" ? next.Token : active.Token;
        var url = "/api/executions/" + token + "/" + operation;
        using var anonymous = f.Browser();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url, new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await one.Http.PostAsJsonAsync(url, new { })).StatusCode);
        var denied = await two.Post(url, new { });
        Assert.AreEqual(operation == "commit" ? HttpStatusCode.NotFound : HttpStatusCode.NoContent, denied.StatusCode);
        Assert.AreEqual(2, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
        Assert.AreEqual(HttpStatusCode.NoContent, (await one.Post(url, new { })).StatusCode);
        Assert.AreEqual(1, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
    }

    [TestMethod]
    public async Task PendingExecutionCanRecoverThroughTheWorkspaceWithoutAnotherSoapExecution()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var active = await user.Run();
        var pending = await user.Run(input: Harness.Inputs("2") with { ReplaceToken = active.Token });
        var before = f.Mock.Calls.Values.Sum();
        var legacy = await user.Http.GetAsync("/Viewer?token=" + pending.Token);
        Assert.AreEqual(HttpStatusCode.Redirect, legacy.StatusCode);
        var html = await user.Http.GetStringAsync(legacy.Headers.Location);
        Assert.Contains("data-token=\"" + pending.Token + "\"", html);
        var info = await user.Http.GetFromJsonAsync<JsonElement>("/api/executions/" + pending.Token + "/info");
        Assert.IsTrue(info.GetProperty("pending").GetBoolean());
        Assert.AreEqual(active.Token, info.GetProperty("sourceToken").GetString());
        Assert.AreEqual(before, f.Mock.Calls.Values.Sum());
        Assert.AreEqual(HttpStatusCode.NoContent, (await user.Post("/api/executions/" + pending.Token + "/commit", new { })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/api/executions/" + active.Token + "/viewer")).StatusCode);
    }
}
