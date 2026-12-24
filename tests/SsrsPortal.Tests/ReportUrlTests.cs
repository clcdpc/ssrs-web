using System.Net;
using System.Net.Http.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Core;
using SsrsPortal.Pages;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class ReportUrlTests
{
    [TestMethod]
    [DataRow("/Training/Reports/Nested report")]
    [DataRow("/Polaris/Custom_Restored/~Tech Services/Holds Ratio Report")]
    [DataRow("/Root report")]
    [DataRow("/Training/日本語/Å report")]
    [DataRow("/Training/100% + %2F/What? # & 'report'")]
    public async Task CatalogNamesRoundTripThroughHttpAndRemainStableAcrossProcessKeys(string path)
    {
        string? url = null, oldId = null;
        for (var process = 0; process < 2; process++)
        {
            await using var factory = new PortalFactory(new() { ["Portal:AllowedRoots:0"] = "/" });
            var parts = path.Split('/');
            factory.Mock.CatalogItems = [.. Enumerable.Range(1, parts.Length - 2)
                .Select(n => new SsrsPortal.Mock.SyntheticCatalogItem(string.Join('/', parts.Take(n + 1)), "Folder")), new(path)];
            using var user = await factory.Login();
            if (process == 1)
            {
                // No browse request has initialized this host's catalog. A copied
                // location must be independently usable after a process/key change.
                Assert.AreEqual(HttpStatusCode.OK, (await user.Http.GetAsync(url)).StatusCode);
                Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/Report?id=" + oldId)).StatusCode);
            }
            var report = Assert.ContainsSingle(e => e.Type == "Report", (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!);
            if (process == 0) { url = report.ReportUrl; oldId = report.Id; }
            else { Assert.AreNotEqual(oldId, report.Id); Assert.AreEqual(url, report.ReportUrl); }
            Assert.AreEqual(path, ReportUrl.ParsePath(url!));
            using var response = await user.Http.GetAsync(url);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var doc = new HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
            Assert.AreEqual(url, doc.QuerySelector("#report")!.GetAttribute("data-canonical-url"));
            var search = new HtmlParser().ParseDocument(await user.Http.GetStringAsync("/?q=" + Uri.EscapeDataString(parts[^1])));
            Assert.AreEqual(url, Assert.ContainsSingle(search.QuerySelectorAll("a.catalog-row")).GetAttribute("href"));
            Assert.DoesNotContain(o => o.Operation is "GetItemParameters" or "LoadReport", factory.Mock.Observations);
        }
    }

    [TestMethod]
    public async Task ClipboardCanonicalUrlIncludesTheEncodedApplicationPathBase()
    {
        using var h = new Harness();
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/Staff Reports";
        const string target = "/Staff%20Reports/report/Training/Reports/Default%20Showcase";
        context.Features.Get<IHttpRequestFeature>()!.RawTarget = target;
        var page = new ReportModel(h.Catalog, h.Sessions) { PageContext = new PageContext { HttpContext = context } };
        Assert.IsExactInstanceOfType<Microsoft.AspNetCore.Mvc.RazorPages.PageResult>(await page.OnGetAsync(null, null, default));
        Assert.AreEqual(target, page.CanonicalUrl);
    }

    [TestMethod]
    public async Task LinkedReportsUseTheirOwnCatalogPathAndLongPathsAreBounded()
    {
        using var h = new Harness();
        var link = await h.Catalog.ResolvePathAsync("/Training/Shortcuts/Holds Link", default);
        Assert.AreEqual("/report/Training/Shortcuts/Holds%20Link", ReportUrl.For(link));
        var warmCalls = h.Mock.Calls.Values.Sum();
        for (var i = 0; i < 10; i++) { await h.Catalog.ResolvePathAsync(link.Path, default); }
        Assert.AreEqual(warmCalls, h.Mock.Calls.Values.Sum());
        var path = "/Training/" + new string('a', 490);
        CatalogCacheTests.Graph(h, path);
        h.Clock.Advance(TimeSpan.FromSeconds(h.Options.CatalogSeconds + 1));
        Assert.AreEqual(path, (await h.Catalog.ResolvePathAsync(ReportUrl.ParsePath("/report/Training/" + new string('a', 490)), default)).Path);
        Assert.ThrowsExactly<PortalException>(() => ReportUrl.ParsePath("/report/Training/" + new string('a', 513)));
    }

    [TestMethod]
    [DataRow("/report/Training//Report")]
    [DataRow("/report/Training/Report/")]
    [DataRow("/report/Training/../Report")]
    [DataRow("/report/Training/%2e%2e/Report")]
    [DataRow("/report/Training/%2FReport")]
    [DataRow("/report/Training/%5cReport")]
    [DataRow("/report/Training/%")]
    [DataRow("/report/Training/%2")]
    [DataRow("/report/Training/%GG")]
    [DataRow("/report/Training/%c0%af")]
    [DataRow("/report/Training/%FF")]
    [DataRow("/report/Training/%00")]
    [DataRow("/report/")]
    public void RejectsRawAmbiguousPathsBeforeResolution(string path) =>
        Assert.AreEqual("notfound", Assert.ThrowsExactly<PortalException>(() => ReportUrl.ParsePath(path)).Code);

    [TestMethod]
    [DataRow("/Training/Reports/Unknown")]
    [DataRow("/Training/Internal/System")]
    [DataRow("/Training/Custom_Restored/Hidden")]
    [DataRow("/Training/Reports")]
    [DataRow("/Training/Hidden report")]
    [DataRow("/Training/Hidden folder/Child")]
    public async Task ExcludedAndNonReportPathsNeverReachParameterOrExecutionSoap(string path)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        f.Mock.CatalogItems = [new("/Training/Reports", "Folder"), new("/Training/Reports/Visible"),
            new("/Training/Hidden report", Hidden: true), new("/Training/Hidden folder", "Folder", Hidden: true), new("/Training/Hidden folder/Child")];
        var url = "/report/" + string.Join('/', path[1..].Split('/').Select(Uri.EscapeDataString));
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync(url)).StatusCode);
        Assert.DoesNotContain(o => o.Operation is "GetItemParameters" or "LoadReport", f.Mock.Observations);
    }

    [TestMethod]
    public async Task RemovalPolicyChangeAndLegacyLinksRevalidateTheAuthorizedSnapshot()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var report = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!.Single(e => e.Name == "Holds Ratio");
        var legacy = await user.Http.GetAsync("/Report?id=" + report.Id);
        Assert.AreEqual(HttpStatusCode.Redirect, legacy.StatusCode);
        Assert.AreEqual(report.ReportUrl, legacy.Headers.Location!.OriginalString);
        var legacyQuery = await user.Http.GetAsync("/Report?id=" + report.Id + "&library=1&Library=2&portal%3AnoExecute=true");
        Assert.AreEqual(report.ReportUrl + "?library=1&Library=2&portal%3AnoExecute=true", legacyQuery.Headers.Location!.OriginalString);
        var differentCase = await user.Http.GetAsync(report.ReportUrl!.ToLowerInvariant());
        Assert.AreEqual(report.ReportUrl, differentCase.Headers.Location!.OriginalString);
        f.Mock.CatalogItems = [];
        var options = f.Services.GetRequiredService<PortalOptions>();
        f.Clock.Advance(TimeSpan.FromSeconds(options.CatalogSeconds + 1));
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync(report.ReportUrl)).StatusCode);
        f.Mock.CatalogItems = null;
        options.ExcludedPrefixes = ["/Training/Reports"];
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync(report.ReportUrl)).StatusCode);
        Assert.DoesNotContain(o => o.Operation == "LoadReport", f.Mock.Observations);
    }
}
