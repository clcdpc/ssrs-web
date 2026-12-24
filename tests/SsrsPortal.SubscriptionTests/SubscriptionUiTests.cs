using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Subscriptions;
using SsrsPortal.Tests;

namespace SsrsPortal.SubscriptionTests;

[TestClass]
public sealed class SubscriptionUiTests
{
    [TestMethod]
    [DataRow("both", "pdf")]
    [DataRow("attachment", "xlsx")]
    [DataRow("attachment", "docx")]
    [DataRow("attachment", "csv")]
    [DataRow("link", "pdf")]
    public async Task HttpCreationThroughUnattendedDeliveryUsesSelectedModeAndFormat(string mode, string format)
    {
        using var factory = SubscriptionTests.Factory(); using var user = await factory.Login();
        using var creation = await user.Post("/api/subscriptions", new SubscriptionWrite(SubscriptionTests.Definition(mode, format)));
        Assert.AreEqual(HttpStatusCode.OK, creation.StatusCode);
        var view = (await creation.Content.ReadFromJsonAsync<SubscriptionView>())!;
        using var dispatch = await user.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Accepted" }); Assert.AreEqual(HttpStatusCode.OK, dispatch.StatusCode);
        var sent = factory.Services.GetRequiredService<SyntheticSubscriptionDelivery>().Sent.Single();
        Assert.AreEqual(mode != "attachment", sent.Report.Link != null); Assert.AreEqual(mode != "link", sent.Report.Attachment != null);
        if (sent.Report.Attachment != null) { Assert.AreEqual(format, sent.Report.Attachment.Extension); }
        using var repeated = await user.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Accepted" }); Assert.AreEqual(HttpStatusCode.OK, repeated.StatusCode);
        Assert.AreEqual(1, factory.Services.GetRequiredService<SyntheticSubscriptionDelivery>().Sent.Count);
        Assert.AreEqual("Delivered", (await user.Http.GetFromJsonAsync<SubscriptionExecution[]>($"/api/subscriptions/{view.Id}/history"))!.Single().Status);
    }
    [TestMethod]
    public async Task UncertainHttpDeliveryRemainsUnknownAndOtherOwnerCannotDispatchOrInspectIt()
    {
        using var factory = SubscriptionTests.Factory(); using var one = await factory.Login();
        using var creation = await one.Post("/api/subscriptions", new SubscriptionWrite(SubscriptionTests.Definition()));
        var view = (await creation.Content.ReadFromJsonAsync<SubscriptionView>())!;
        using var dispatched = await one.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Unknown" }); Assert.AreEqual(HttpStatusCode.OK, dispatched.StatusCode);
        using var repeated = await one.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Accepted" }); Assert.AreEqual(HttpStatusCode.OK, repeated.StatusCode);
        Assert.AreEqual("Unknown", (await one.Http.GetFromJsonAsync<SubscriptionExecution[]>($"/api/subscriptions/{view.Id}/history"))!.Single().Status);
        using var two = await factory.Login("staff-two"); using var other = await two.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Accepted" });
        var result = await other.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(); Assert.AreEqual(0, result.GetProperty("messages").GetInt32());
        Assert.AreEqual(1, factory.Services.GetRequiredService<SyntheticSubscriptionDelivery>().Sent.Count);
    }
    [TestMethod]
    public async Task EditorRequiresOwnedSubscriptionAndEasternSchedule()
    {
        using var factory = SubscriptionTests.Factory();
        using var user = await factory.Login();
        var definition = SubscriptionTests.Definition();
        var invalid = definition with { Schedule = definition.Schedule with { TimeZone = "America/Chicago" } };
        using var preview = await user.Post("/api/subscriptions/schedule", invalid.Schedule);
        Assert.AreEqual(HttpStatusCode.BadRequest, preview.StatusCode);
        using var rejected = await user.Post("/api/subscriptions", new SubscriptionWrite(invalid));
        Assert.AreEqual(HttpStatusCode.BadRequest, rejected.StatusCode);
        using var creation = await user.Post("/api/subscriptions", new SubscriptionWrite(definition));
        var view = (await creation.Content.ReadFromJsonAsync<SubscriptionView>())!;
        var url = $"/subscriptions/edit/{view.Id}";
        var html = await user.Http.GetStringAsync(url);
        StringAssert.Contains(html, "Edit subscription");
        Assert.IsFalse(html.Contains("<footer>"));
        using var other = await factory.Login("staff-two");
        using var denied = await other.Http.GetAsync(url);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [TestMethod]
    public async Task DraftNavigationRechecksOwnerAndKeepsSelectionsOutOfMarkup()
    {
        using var factory = SubscriptionTests.Factory();
        using var user = await factory.Login();
        var report = (await user.Http.GetFromJsonAsync<Core.CatalogEntry[]>("/api/catalog"))!.Single(item => item.Name == "One Input");
        var draft = new SubscriptionDraft(report.Id, new() { ["OrganizationID"] = ["7351234"] }, [], false);
        using var response = await user.Post("/api/subscriptions/drafts", draft);
        var key = await response.Content.ReadFromJsonAsync<Guid>();
        var url = $"/subscriptions/new/{key}";
        var api = $"/api/subscriptions/drafts/{key}";
        var html = await user.Http.GetStringAsync(url);
        StringAssert.Contains(html, "Create subscription");
        Assert.IsFalse(html.Contains("<footer>"));
        StringAssert.Contains(await user.Http.GetStringAsync("/subscriptions"), "<footer>");
        Assert.IsFalse(html.Contains("7351234"));
        var loaded = await user.Http.GetFromJsonAsync<SubscriptionDraft>(api);
        Assert.AreEqual("7351234", loaded!.Values["OrganizationID"].Single());
        using var other = await factory.Login("staff-two");
        foreach (var endpoint in new[] { url, api })
        {
            using var denied = await other.Http.GetAsync(endpoint);
            Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        }
    }

    [TestMethod]
    public async Task ReportHistoryRejectsStaleOrForeignUpdatesAndKeepsCreationSnapshot()
    {
        using var factory = SubscriptionTests.Factory();
        using var user = await factory.Login();
        using var other = await factory.Login("staff-two");
        var catalog = (await user.Http.GetFromJsonAsync<Core.CatalogEntry[]>("/api/catalog"))!;
        var id = catalog.Single(item => item.Name == "One Input").Id;
        var original = new SubscriptionDraft(id, new() { ["OrganizationID"] = ["49"] }, [], false);
        using var creation = await user.Post("/api/subscriptions/drafts", original);
        var api = "/api/subscriptions/drafts/" + await creation.Content.ReadFromJsonAsync<Guid>();
        var latest = original with { Values = new() { ["OrganizationID"] = ["55"] } };
        using var update = await user.Post(api + "/report/2", latest);
        Assert.AreEqual(HttpStatusCode.NoContent, update.StatusCode);
        using var late = await user.Post(api + "/report/1", original);
        Assert.IsFalse(late.IsSuccessStatusCode);
        using var denied = await other.Post(api + "/report/3", original);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
        using var mismatch = await user.Post(api + "/report/3", original with { ReportId = catalog.Single(i => i.Name == "Default Showcase").Id });
        Assert.AreEqual(HttpStatusCode.NotFound, mismatch.StatusCode);
        using var missing = await user.Http.GetAsync(api + "/report/3");
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        using var foreign = await other.Http.GetAsync(api + "/report/2");
        Assert.AreEqual(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.AreEqual("55", (await user.Http.GetFromJsonAsync<SubscriptionDraft>(api + "/report/2"))!.Values["OrganizationID"].Single());
        Assert.AreEqual("49", (await user.Http.GetFromJsonAsync<SubscriptionDraft>(api))!.Values["OrganizationID"].Single());
    }

    [TestMethod]
    public async Task DisabledFeatureHidesUiAndRejectsSyntheticControl()
    {
        using var factory = new PortalFactory(); using var user = await factory.Login();
        using var response = await user.Http.GetAsync(await user.Url("One Input")); var html = await response.Content.ReadAsStringAsync();
        Assert.IsFalse(html.Contains("id=\"subscribe\"")); Assert.IsFalse(html.Contains("subscriptions.js"));
        using var editor = await user.Http.GetAsync($"/subscriptions/new/{Guid.NewGuid()}");
        Assert.AreEqual(HttpStatusCode.NotFound, editor.StatusCode);
        using var page = await user.Http.GetAsync("/subscriptions"); Assert.AreEqual(HttpStatusCode.NotFound, page.StatusCode);
        using var synthetic = await user.Post("/api/subscriptions/synthetic-dispatch", new { outcome = "Accepted" }); Assert.AreEqual(HttpStatusCode.NotFound, synthetic.StatusCode);
    }
}
