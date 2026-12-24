using System.Net;
using System.Net.Http.Json;
using SsrsPortal.Core;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class ReportLinkParameterTests
{
    [TestMethod]
    public async Task InvalidLinkedChildCannotAcquireANewDefaultWhenItsParentChanges()
    {
        using var factory = new PortalFactory();
        using var user = await factory.Login();
        var catalog = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        var id = catalog.Single(item => item.Name == "Holds Ratio Report").Id;
        var url = $"/api/reports/{id}/parameters";
        foreach (var prior in new[] { Array.Empty<string>(), new[] { "1-on-1" } })
        {
            var values = new { library = new[] { "2" }, applyCollectionFilter = new[] { "true" }, collections = prior };
            using var response = await user.Post(url, new { values, changed = new[] { "library" }, unresolved = new[] { "collections" } });
            var form = (await response.Content.ReadFromJsonAsync<ParameterForm>())!;
            Assert.IsFalse(form.CanRun);
            Assert.IsEmpty(form.Values["collections"]);
            Assert.DoesNotContain("collections", form.Defaulted);
            Assert.IsNotNull(form.Fields.Single(f => f.Name == "collections").Error);
            using var ordinary = await user.Post(url, new { values, changed = new[] { "library" } });
            var normal = (await ordinary.Content.ReadFromJsonAsync<ParameterForm>())!;
            Assert.AreEqual("2-on-1", Assert.ContainsSingle(normal.Values["collections"]));
            Assert.Contains("collections", normal.Defaulted);
        }
        using var unknown = await user.Post(url, new { values = new { library = new[] { "2" } }, unresolved = new[] { "Library" } });
        Assert.AreEqual(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [TestMethod]
    public async Task ExplicitValuesDefaultsNullBlankAndRepeatedSelectionsUseTheExecutionPipeline()
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var link = await h.Parameters.ResolveLinkAsync(report,
            "?branch=2&flag=1&note:isnull=true&blank=&lines=A%2BB&lines=%E6%97%A5%E6%9C%AC%E8%AA%9E", default);
        Assert.IsTrue(link.HasParameters); Assert.IsFalse(link.NoExecute); Assert.IsTrue(link.Form.CanRun);
        Assert.IsNull(link.Form.LinkErrors);
        Assert.AreSequenceEqual(new string?[] {"2"}, link.Form.Values["branch"]); Assert.AreSequenceEqual(new string?[] {"true"}, link.Form.Values["flag"]);
        Assert.AreSequenceEqual(new string?[] {"2-true"}, link.Form.Values["child"]); Assert.AreSequenceEqual(new string?[] {"Branch 2"}, link.Form.Values["branchNote"]);
        Assert.AreSequenceEqual(new string?[] {null}, link.Form.Values["note"]); Assert.AreSequenceEqual(new string?[] {""}, link.Form.Values["blank"]);
        Assert.AreSequenceEqual(new string?[] {"A+B", "日本語"}, link.Form.Values["lines"]);
        Assert.Contains("start", link.Form.Defaulted); Assert.DoesNotContain("branch", link.Form.Defaulted);
        var executed = await h.Parameters.ResolveAsync(report, new(link.Form.Values, Defaulted: link.Form.Defaulted), true, default);
        Assert.IsTrue(executed.Form.CanRun);
        Assert.Contains(v => v.Name == "internal", executed.ExecutionValues);
        Assert.IsFalse(link.Form.Values.ContainsKey("internal"));
    }

    [TestMethod]
    [DataRow("1", "true")]
    [DataRow("0", "false")]
    [DataRow("true", "true")]
    [DataRow("false", "false")]
    public async Task BooleanRepresentationsAreNormalized(string value, string normalized)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var form = (await h.Parameters.ResolveLinkAsync(report, "?flag=" + value, default)).Form;
        Assert.IsTrue(form.CanRun); Assert.AreSequenceEqual(new string?[] {normalized}, form.Values["flag"]);
    }

    [TestMethod]
    [DataRow("2026-10-01", "2026-10-01T00:00:00")]
    [DataRow("2026-10-31T23:59:59", "2026-10-31T23:59:59")]
    [DataRow("2026-10-31T23:59:59.1234567", "2026-10-31T23:59:59.1234567")]
    [DataRow("2026-10-31T23:59:59.1234567Z", "2026-10-31T23:59:59.1234567Z")]
    [DataRow("2026-10-31T23:59:59.1234567+05:45", "2026-10-31T23:59:59.1234567+05:45")]
    public async Task DatesKeepWallClockTimePrecisionAndOffset(string value, string expected)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var form = (await h.Parameters.ResolveLinkAsync(report, "?start=" + Uri.EscapeDataString(value), default)).Form;
        Assert.IsTrue(form.CanRun); Assert.AreSequenceEqual(new string?[] {expected}, form.Values["start"]);
    }

    [TestMethod]
    [DataRow("branch=2&child=2-false", true)]
    [DataRow("branch=2&child=1-false", false)]
    [DataRow("branch=invalid", false)]
    [DataRow("branch=2&branch=2", false)]
    [DataRow("flag=maybe", false)]
    [DataRow("note=", false)]
    public async Task InvalidExplicitValuesNeverFallBackToUnrelatedDefaults(string query, bool valid)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var link = await h.Parameters.ResolveLinkAsync(report, "?" + query, default);
        Assert.AreEqual(valid, link.Form.CanRun);
        if (query.Contains("child=1-false"))
        {
            Assert.IsEmpty(link.Form.Values["child"]);
            Assert.IsNotNull(link.Form.Fields.Single(f => f.Name == "child").Error);
            Assert.DoesNotContain("child", link.Form.Defaulted);
            Assert.AreSequenceEqual(new string?[] {"2"}, link.Form.Values["branch"]);
        }
        if (query.StartsWith("branch=invalid")) { Assert.IsEmpty(link.Form.Values["branch"]); }
    }

    [TestMethod]
    [DataRow("unknown=1")]
    [DataRow("Branch=2")]
    [DataRow("internalMode=override")]
    [DataRow("internal=override")]
    [DataRow("rs:Command=Render")]
    [DataRow("rc:Toolbar=false")]
    [DataRow("noExecute=true")]
    [DataRow("portal:noExecute=true&portal%3AnoExecute=false")]
    [DataRow("portal:noExecute=maybe")]
    [DataRow("portal:NoExecute=true")]
    [DataRow("note:isnull=true&note=value")]
    [DataRow("note=value&note:isnull=true")]
    [DataRow("note:isnull=true&note:isnull=true")]
    [DataRow("note:isnull=false")]
    [DataRow("blank=%")]
    [DataRow("blank=%FF")]
    [DataRow("blank")]
    [DataRow("?branch=2")]
    public async Task UnsupportedOrMalformedQueryProducesSafeErrorsAndLeavesAForm(string query)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var form = (await h.Parameters.ResolveLinkAsync(report, "?" + query, default)).Form;
        Assert.IsNotEmpty(form.LinkErrors!); Assert.IsNotEmpty(form.Fields);
        Assert.IsFalse(form.Values.ContainsKey("internalMode"));
        Assert.DoesNotContain(o => o.Operation == "LoadReport", h.Mock.Observations);
    }

    [TestMethod]
    [DataRow("true", true)]
    [DataRow("1", true)]
    [DataRow("false", false)]
    [DataRow("0", false)]
    public async Task ReservedControlIsSeparateFromActualParameters(string value, bool suppressed)
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        var only = await h.Parameters.ResolveLinkAsync(report, "?portal%3AnoExecute=" + value, default);
        Assert.AreEqual(suppressed, only.NoExecute); Assert.IsFalse(only.HasParameters);
        Assert.IsNull(only.Form.LinkErrors); Assert.IsTrue(only.Form.CanRun);
        var explicitValue = await h.Parameters.ResolveLinkAsync(report, "?branch=2&portal%3AnoExecute=" + value, default);
        Assert.IsTrue(explicitValue.HasParameters); Assert.AreEqual(suppressed, explicitValue.NoExecute);
        Assert.DoesNotContain(e => e.Value == "portal:noExecute", h.Mock.Observations.SelectMany(o => o.Request.Descendants()));
    }

    [TestMethod]
    public async Task CountsLengthsAndMissingRequiredInputsStayBounded()
    {
        using var h = new Harness(); var report = await h.Report("Default Showcase");
        foreach (var query in new[] { "?blank=" + new string('a', 2049),
            "?" + string.Join('&', Enumerable.Range(0, 101).Select(i => "input" + i + "=1")),
            "?" + string.Join('&', Enumerable.Repeat("lines=entry", 5001)),
            "?blank=" + new string('a', 224 * 1024) })
        {
            var link = await h.Parameters.ResolveLinkAsync(report, query, default);
            Assert.IsNotEmpty(link.Form.LinkErrors!);
        }
        var missing = await h.Parameters.ResolveLinkAsync(await h.Report("Single Choice Showcase"), "?branch=2", default);
        Assert.IsFalse(missing.Form.CanRun); Assert.IsEmpty(missing.Form.Values["required"]);
        var malformed = await h.Parameters.ResolveLinkAsync(report, "?blank=%FF&branch=2", default);
        Assert.IsNotEmpty(malformed.Form.LinkErrors!);
        Assert.AreEqual("2", Assert.ContainsSingle(malformed.Form.Values["branch"]));
    }

    [TestMethod]
    public async Task LinkInitializationRequiresStaffCsrfAndAuthorizedOpaqueIdentity()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var url = "/api/reports/" + await user.Id() + "/link-parameters";
        using var anonymous = f.Browser();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url, new ReportLinkInput("?library=1"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Http.PostAsJsonAsync(url, new ReportLinkInput("?library=1"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Post("/api/reports/unknown/link-parameters", new ReportLinkInput("?library=1"))).StatusCode);
        var form = (await (await user.Post(url, new ReportLinkInput("?library=2&applyCollectionFilter=1"))).Content.ReadFromJsonAsync<ReportLinkForm>())!;
        Assert.AreSequenceEqual(new string?[] {"2-on-1"}, form.Form.Values["collections"]);
        Assert.DoesNotContain(o => o.Operation == "LoadReport", f.Mock.Observations);
    }
}
