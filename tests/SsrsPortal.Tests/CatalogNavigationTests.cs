using System.Net;
using System.Net.Http.Json;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SsrsPortal.Core;
using SsrsPortal.Pages;
using SsrsPortal.Mock;
using PageResult = Microsoft.AspNetCore.Mvc.RazorPages.PageResult;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class CatalogNavigationTests
{
    private static readonly CatalogEntry[] Tree =
    [
        new("root", null, "Training", "Folder"), new("reports", "root", "Reports", "Folder"),
        new("shortcuts", "root", "Shortcuts", "Folder"), new("nested", "reports", "Nested", "Folder"),
        new("a", "reports", "Alpha", "Report"), new("z", "reports", "Zulu", "Report"),
        new("link", "shortcuts", "Outside match", "LinkedReport"), new("deep", "nested", "Deep match", "Report")
    ];

    private static IndexModel Model(Harness h, string? folder = null, string? query = null, bool root = false, bool emptyFolder = false)
    {
        var context = new DefaultHttpContext();
        if (emptyFolder) { context.Request.QueryString = new QueryString("?folder="); }
        return new(h.Catalog) { Folder = folder, Q = query, Root = root, PageContext = new PageContext { HttpContext = context } };
    }

    [TestMethod]
    public void SingleFolderOpensExactlyOneLevelWithoutRedirectOrSoapCalls()
    {
        using var h = new Harness(); var page = Model(h);
        Assert.IsExactInstanceOfType<PageResult>(page.Populate(Tree));
        Assert.AreEqual("root", page.Folder);
        Assert.AreSequenceEqual(new[] { "Reports", "Shortcuts" }, page.Entries.Select(e => e.Name));
        Assert.AreEqual("Training", Assert.ContainsSingle(page.Breadcrumbs.Items).Name);
        Assert.IsTrue(page.Breadcrumbs.Items[0].IsCurrent);
        Assert.IsEmpty(h.Mock.Calls);
    }

    [TestMethod]
    [DataRow("Folder")]
    [DataRow("Report")]
    [DataRow("LinkedReport")]
    public void AdditionalRootEntryKeepsRootAccessible(string type)
    {
        using var h = new Harness(); var page = Model(h);
        page.Populate([.. Tree, new("extra", null, "Other", type)]);
        Assert.IsNull(page.Folder); Assert.AreEqual(2, page.Entries.Length);
        Assert.AreEqual(new BreadcrumbItem("All folders", null, true), Assert.ContainsSingle(page.Breadcrumbs.Items));
        Assert.Contains(e => e.Id == "extra", page.Entries);
    }

    [TestMethod]
    public void EmptyCatalogHasNoAutomaticFolderAndIdentifiesTheRoot()
    {
        using var h = new Harness(); var page = Model(h);
        Assert.IsExactInstanceOfType<PageResult>(page.Populate([]));
        Assert.IsEmpty(page.Entries); Assert.IsNull(page.Folder);
        Assert.AreEqual(new BreadcrumbItem("All folders", null, true), Assert.ContainsSingle(page.Breadcrumbs.Items));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExplicitRootNeverReentersTheAutomaticFolder(bool emptyFolder)
    {
        using var h = new Harness(); var page = Model(h, root: !emptyFolder, emptyFolder: emptyFolder);
        page.Populate(Tree);
        Assert.IsNull(page.Folder); Assert.AreEqual("root", Assert.ContainsSingle(page.Entries).Id);
        Assert.AreEqual(new BreadcrumbItem("All folders", null, true), Assert.ContainsSingle(page.Breadcrumbs.Items));
    }

    [TestMethod]
    [DataRow("reports", "root,reports")]
    [DataRow("nested", "root,reports,nested")]
    public void ExplicitFolderHasAnOrderedNonRepeatingParentChain(string folder, string chain)
    {
        using var h = new Harness(); var page = Model(h, folder);
        page.Populate(Tree);
        Assert.AreEqual(folder, page.Folder);
        Assert.AreSequenceEqual(chain.Split(','), page.Breadcrumbs.Items.Select(e => e.FolderId));
        Assert.AreEqual(page.Breadcrumbs.Items.Length, page.Breadcrumbs.Items.Select(e => e.FolderId).Distinct().Count());
        Assert.IsTrue(page.Breadcrumbs.Items.Last().IsCurrent);
        foreach (var e in page.Entries)
        {
            Assert.AreEqual(folder, e.ParentId);
        }
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("reports")]
    public void SearchAlwaysIncludesReportsAcrossFolders(string? folder)
    {
        using var h = new Harness(); var page = Model(h, folder, "match");
        page.Populate(Tree);
        Assert.AreSequenceEqual(new[] { "Deep match", "Outside match" }, page.Entries.Select(e => e.Name));
        var cleared = Model(h, query: ""); cleared.Populate(Tree);
        Assert.AreEqual("root", cleared.Folder);
    }

    [TestMethod]
    public void FoldersSortBeforeAlphabetizedReportsAndUnknownIdsAreRejected()
    {
        using var h = new Harness(); var page = Model(h, "reports");
        page.Populate(Tree.Reverse().ToArray());
        Assert.AreSequenceEqual(new[] { "Nested", "Alpha", "Zulu" }, page.Entries.Select(e => e.Name));
        Assert.IsExactInstanceOfType<NotFoundResult>(Model(h, "unknown").Populate(Tree));
        Assert.IsExactInstanceOfType<NotFoundResult>(Model(h, "a").Populate(Tree));
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("nested", false)]
    [DataRow("root", false)]
    [DataRow(null, true)]
    public void TildeFolderPriorityIsConsistentInAutomaticNestedAndExplicitRootViews(string? folder, bool root)
    {
        using var h = new Harness(); var page = Model(h, folder, root: root);
        var parent = root ? null : folder ?? "root";
        CatalogEntry[] choices =
        [
            new("t2", parent, "~Tech Services", "Folder"), new("ordinary2", parent, "circulation", "Folder"),
            new("r2", parent, "Zulu report", "Report"), new("ordinary1", parent, "Administration", "Folder"),
            new("t1", parent, "~Archives", "Folder"), new("r1", parent, "Alpha report", "Report"),
            new("linked", parent, "Beta linked", "LinkedReport"), new("tildeReport", parent, "~Report", "Report"),
            new("space", parent, " ~Not tilde priority", "Folder")
        ];
        page.Populate([.. Tree, .. choices]);
        Assert.AreSequenceEqual(new[] { "~Archives", "~Tech Services", " ~Not tilde priority", "Administration", "circulation" },
            page.Entries.Where(e => choices.Any(c => c.Id == e.Id) && e.Type == "Folder").Select(e => e.Name));
        Assert.AreSequenceEqual(new[] { "~Report", "Alpha report", "Beta linked", "Zulu report" }.Order(StringComparer.OrdinalIgnoreCase),
            page.Entries.Where(e => choices.Any(c => c.Id == e.Id) && e.Type != "Folder").Select(e => e.Name));
        foreach (var e in page.Entries.SkipWhile(e => e.Type == "Folder"))
        {
            Assert.AreNotEqual("Folder", e.Type);
        }
        Assert.IsEmpty(h.Mock.Calls);
    }

    [TestMethod]
    public void GlobalSearchRemainsAlphabeticalAcrossEveryFolderIncludingTildeReports()
    {
        using var h = new Harness(); var page = Model(h, "reports", "match");
        page.Populate([.. Tree, new("tilde", "shortcuts", "~Match", "Report"), new("aMatch", "nested", "a match", "LinkedReport"),
            new("notReport", "root", "~Matching folder", "Folder")]);
        Assert.AreSequenceEqual(new[] { "Deep match", "Outside match", "~Match", "a match" }.Order(StringComparer.OrdinalIgnoreCase), page.Entries.Select(e => e.Name));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RenderedSortingAndFolderReturnUseTheSameAuthorizedCachedSnapshot(bool multipleRoots)
    {
        var settings = multipleRoots ? new Dictionary<string, string?> { ["Portal:AllowedRoots:1"] = "/Other" } : null;
        await using var factory = new PortalFactory(settings);
        if (multipleRoots)
        {
            factory.Mock.CatalogItems = [new("/Training/Reports", "Folder"), new("/Training/Reports/Nested", "Folder"),
                new("/Training/Reports/Nested/Deep report"), new("/Other", "Folder"), new("/Other/Other report")];
        }
        using var user = await factory.Login();
        var catalog = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        var name = multipleRoots ? "Deep report" : "Check Ins by Day of Week by Hour";
        var entry = catalog.Single(e => e.Name == name);
        var before = factory.Mock.Calls.Values.Sum();
        var parser = new HtmlParser();
        foreach (var origin in new[] { "/?q=" + Uri.EscapeDataString(name), "/?folder=" + entry.ParentId })
        {
            await user.Http.GetStringAsync(origin);
            // Also works without a Referer or any history in the request.
            var report = parser.ParseDocument(await user.Http.GetStringAsync(entry.ReportUrl + "?path=/inaccessible/forged"));
            Assert.IsNull(report.QuerySelector(".back"));
            Assert.AreEqual("/?folder=" + entry.ParentId, report.QuerySelectorAll(".breadcrumbs .breadcrumb-folder a").Last().GetAttribute("href"));
            Assert.AreEqual("/", report.QuerySelector(".brand")!.GetAttribute("href"));
            Assert.Contains("report-main", report.QuerySelector("main")!.ClassList);
            Assert.IsNotNull(report.QuerySelector(".workspace-feedback #status"));
            Assert.IsNull(report.QuerySelector("#status.notice"));
        }
        if (!multipleRoots)
        {
            var sorting = parser.ParseDocument(await user.Http.GetStringAsync("/?folder=" + catalog.Single(e => e.Name == "Sorting fixture").Id));
            Assert.AreSequenceEqual(new[] { "~Archives", "~Tech Services", "Administration", "Circulation", "Alpha sample", "Linked sample", "~Report sample" }.Take(4),
                sorting.QuerySelectorAll(".catalog-name").Take(4).Select(e => e.TextContent));
            Assert.DoesNotContain(e => e.Name.Contains("Hidden", StringComparison.Ordinal) || e.Name is "Internal" or "Custom_Restored", catalog);
        }
        Assert.AreEqual(before, factory.Mock.Calls.Values.Sum());
    }

    [TestMethod]
    public void MissingContainingFolderUsesExplicitRootWithoutInventingAnId()
    {
        var root = ReportModel.ContainingFolderRoute(null);
        Assert.AreEqual("true", root["root"]);
        Assert.IsFalse(root.ContainsKey("folder"));
        var folder = ReportModel.ContainingFolderRoute("opaque-parent");
        Assert.AreEqual("opaque-parent", folder["folder"]);
        Assert.IsFalse(folder.ContainsKey("root"));
    }

    [TestMethod]
    public async Task HiddenExcludedAndUnknownAncestorsNeverProduceReportReturnLinks()
    {
        using var h = new Harness();
        h.Mock.CatalogItems = [new("/Training/Reports", "Folder"), new("/Training/Reports/Visible"),
            new("/Training/Reports/~Hidden", "Folder", Hidden: true), new("/Training/Reports/~Hidden/Secret"),
            new("/Training/Internal", "Folder"), new("/Training/Internal/Blocked"), new("/Training/Missing/Unknown")];
        var entries = await h.Catalog.BrowseAsync(default);
        Assert.DoesNotContain(e => e.Name is "Secret" or "Blocked" or "Unknown" or "~Hidden" or "Internal", entries);
        var report = await h.Report("Visible");
        Assert.AreEqual(entries.Single(e => e.Name == "Reports").Id, report.ParentId);
    }

    [TestMethod]
    public async Task RenderedNavigationUsesFilteredCatalogAndExplicitRootLinks()
    {
        await using var factory = new PortalFactory(); using var user = await factory.Login();
        var catalog = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        var before = factory.Mock.Calls.Values.Sum();
        var parser = new HtmlParser();
        var page = parser.ParseDocument(await user.Http.GetStringAsync("/"));
        Assert.AreEqual("Training", page.QuerySelector("[aria-current=page]")!.TextContent);
        Assert.AreEqual(2, page.QuerySelectorAll(".catalog-row").Length);
        Assert.IsNull(page.QuerySelector(".intro"));
        Assert.IsNull(page.QuerySelector(".breadcrumbs a"));
        Assert.IsNotNull(page.QuerySelector("header.workspace-header .breadcrumbs"));
        Assert.IsNull(page.QuerySelector("main nav"));
        var root = parser.ParseDocument(await user.Http.GetStringAsync("/?root=true"));
        Assert.AreEqual("All folders", root.QuerySelector("[aria-current=page]")!.TextContent);
        Assert.AreEqual("Training", Assert.ContainsSingle(root.QuerySelectorAll(".catalog-name")).TextContent);
        var id = catalog.Single(e => e.Name == "Reports").Id;
        var folder = parser.ParseDocument(await user.Http.GetStringAsync("/?folder=" + id));
        Assert.AreEqual("Reports", folder.QuerySelector("[aria-current=page]")!.TextContent);
        foreach (var query in new[] { "Hidden", "System", "Old" })
        {
            var search = parser.ParseDocument(await user.Http.GetStringAsync("/?q=" + query));
            Assert.DoesNotContain(e => e.TextContent == query, search.QuerySelectorAll(".catalog-name"));
        }
        var global = parser.ParseDocument(await user.Http.GetStringAsync("/?folder=" + id + "&q=Holds%20Link"));
        Assert.Contains("Holds Link", global.QuerySelector(".catalog-list")!.TextContent);
        Assert.AreEqual(before, factory.Mock.Calls.Values.Sum());
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/?folder=unknown")).StatusCode);
    }
}
