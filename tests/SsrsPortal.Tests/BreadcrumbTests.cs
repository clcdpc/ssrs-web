using System.Net;
using System.Net.Http.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using SsrsPortal.Core;
using SsrsPortal.Mock;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class BreadcrumbTests
{
    private static CatalogEntry[] Tree(string arrangement) =>
    [
        .. arrangement == "reports-only" || arrangement == "empty" ? [] : new CatalogEntry[]
        {
            new("polaris", null, "Polaris", "Folder"), new("custom", "polaris", "Custom", "Folder"),
            new("tech", "custom", "~Tech Services", "Folder"), new("holds", "tech", "Holds Ratio Report", "Report")
        },
        .. arrangement is "two-folders" or "mixed" ? new CatalogEntry[] { new("other", null, "Other", "Folder") } : [],
        .. arrangement is "with-report" or "mixed" or "reports-only" ? new CatalogEntry[] { new("root-report", null, "Root report", "Report") } : [],
        .. arrangement is "with-link" or "mixed" or "reports-only" ? new CatalogEntry[] { new("root-link", null, "Root link", "LinkedReport") } : []
    ];

    [TestMethod]
    [DataRow("single", true)]
    [DataRow("two-folders", false)]
    [DataRow("with-report", false)]
    [DataRow("with-link", false)]
    [DataRow("mixed", false)]
    [DataRow("reports-only", false)]
    [DataRow("empty", false)]
    public void RootDecisionCountsEveryNavigableRootEntry(string arrangement, bool singleRoot)
    {
        var entries = Tree(arrangement);
        Assert.AreEqual(singleRoot, BreadcrumbNavigation.SingleRoot(entries) != null);
        var root = BreadcrumbNavigation.ForCatalog(entries, null, false);
        Assert.AreEqual(new BreadcrumbItem("All folders", null, true), Assert.ContainsSingle(root.Items));
        Assert.IsEmpty(BreadcrumbNavigation.Ancestors(entries, "unavailable"));
    }

    [TestMethod]
    [DataRow("single", "Polaris")]
    [DataRow("two-folders", "All folders,Polaris")]
    [DataRow("with-report", "All folders,Polaris")]
    [DataRow("with-link", "All folders,Polaris")]
    [DataRow("mixed", "All folders,Polaris")]
    public void CatalogAndReportShareRootAncestryRoutesAndCurrentSemantics(string arrangement, string prefix)
    {
        var entries = Tree(arrangement);
        var folder = BreadcrumbNavigation.ForCatalog(entries, "tech", false);
        var report = BreadcrumbNavigation.ForReport(entries, new("holds", "Holds Ratio Report", "/private/path", "policy", "tech"));
        Assert.AreSequenceEqual((prefix + ",Custom,~Tech Services").Split(','), folder.Items.Select(e => e.Name));
        Assert.AreSequenceEqual(folder.Items.Select(e => e.Name).Append("Holds Ratio Report"), report.Items.Select(e => e.Name));
        Assert.IsTrue(folder.Items[^1].IsCurrent); Assert.IsTrue(report.Items[^1].IsCurrent);
        foreach (var e in folder.Items[..^1])
        {
            Assert.IsFalse(e.IsCurrent);
        }
        foreach (var e in report.Items[..^1])
        {
            Assert.IsFalse(e.IsCurrent);
        }
        foreach (var (catalogItem, reportItem) in folder.Items.Zip(report.Items))
        {
            Assert.AreSequenceEqual(catalogItem.Route, reportItem.Route, SequenceOrder.InAnyOrder);
            Assert.DoesNotContain("path", string.Join(',', reportItem.Route.Values));
            Assert.ContainsSingle(reportItem.Route);
            if (reportItem.FolderId == null) { Assert.AreEqual("true", reportItem.Route["root"]); }
            else { Assert.AreEqual(reportItem.FolderId, reportItem.Route["folder"]); }
        }
        var top = BreadcrumbNavigation.ForCatalog(entries, "polaris", false);
        Assert.AreSequenceEqual(prefix.Split(','), top.Items.Select(e => e.Name));
        Assert.IsTrue(top.Items[^1].IsCurrent);
    }

    [TestMethod]
    [DataRow("single", "Polaris", "polaris")]
    [DataRow("two-folders", "All folders", null)]
    [DataRow("with-report", "All folders", null)]
    [DataRow("with-link", "All folders", null)]
    [DataRow("mixed", "All folders", null)]
    [DataRow("reports-only", "All folders", null)]
    [DataRow("empty", "All folders", null)]
    public void GlobalSearchUsesTheMeaningfulRootWithoutImplyingAFolderScope(string arrangement, string rootName, string? rootId)
    {
        var entries = Tree(arrangement);
        foreach (var folder in new[] { null, "polaris", "tech" })
        {
            var navigation = BreadcrumbNavigation.ForCatalog(entries, folder, true);
            Assert.AreSequenceEqual(new[] { new BreadcrumbItem(rootName, rootId), new BreadcrumbItem("Search results", null, true) }, navigation.Items);
            Assert.AreSequenceEqual(BreadcrumbNavigation.FolderRoute(rootId), navigation.Items[0].Route, SequenceOrder.InAnyOrder);
        }
    }

    [TestMethod]
    [DataRow("with-report", "root-report", "Root report")]
    [DataRow("with-link", "root-link", "Root link")]
    [DataRow("reports-only", "root-report", "Root report")]
    [DataRow("reports-only", "root-link", "Root link")]
    public void ReportsAtTheCatalogRootHaveNoInventedFolder(string arrangement, string id, string name)
    {
        var navigation = BreadcrumbNavigation.ForReport(Tree(arrangement), new(id, name, "/private", "policy"));
        Assert.AreSequenceEqual(new[] { new BreadcrumbItem("All folders", null), new BreadcrumbItem(name, null, true) }, navigation.Items);
        Assert.AreEqual("true", navigation.Items[0].Route["root"]);
    }

    [TestMethod]
    public void AncestorsAreOrderedAndBoundedEvenForUnusualGraphs()
    {
        CatalogEntry[] entries = [new("a", "b", "A", "Folder"), new("b", "a", "B", "Folder"), new("report", "a", "R", "Report")];
        Assert.AreSequenceEqual(new[] { "B", "A" }, BreadcrumbNavigation.Ancestors(entries, "a").Select(e => e.Name));
        Assert.IsEmpty(BreadcrumbNavigation.Ancestors(entries, "report"));
        var deep = Enumerable.Range(0, 40).Select(i => new CatalogEntry("f" + i, i == 0 ? null : "f" + (i - 1), "Level " + i, "Folder")).ToArray();
        var trail = BreadcrumbNavigation.ForReport(deep, new("r", "Report", "/private", "policy", "f39"));
        Assert.AreSequenceEqual(deep.Select(e => e.Name).Append("Report"), trail.Items.Select(e => e.Name));
        Assert.ContainsSingle(e => e.IsCurrent, trail.Items);
    }

    [TestMethod]
    [DataRow("with-report", "root-report", "Root report")]
    [DataRow("with-link", "root-link", "Root link")]
    [DataRow("reports-only", "root-report", "Root report")]
    public async Task RootReportRendersTheSamePartialWithACopyableSeparator(string arrangement, string id, string name)
    {
        await using var factory = new PortalFactory(); using var user = await factory.Login();
        var navigation = BreadcrumbNavigation.ForReport(Tree(arrangement), new(id, name, "/private", "policy"));
        var doc = new HtmlParser().ParseDocument(await BreadcrumbRendering.RenderAsync(factory.Services, navigation));
        Assert.AreEqual("/?root=true", Assert.ContainsSingle(doc.QuerySelectorAll("a")).GetAttribute("href"));
        Assert.AreEqual("All folders", doc.QuerySelector("a")!.TextContent);
        Assert.AreEqual(" > ", Assert.ContainsSingle(doc.QuerySelectorAll(".breadcrumb-separator")).TextContent);
        Assert.AreEqual(name, Assert.ContainsSingle(doc.QuerySelectorAll("[aria-current=page]")).TextContent);
        Assert.IsNull(doc.QuerySelector("[aria-current] a,.breadcrumb-more"));
    }

    [TestMethod]
    [DataRow("visible", false)]
    [DataRow("hidden", true)]
    [DataRow("blocked", true)]
    [DataRow("empty", true)]
    public async Task FilteredSnapshotDrivesBothPagesWithoutAdditionalSoap(string otherState, bool singleRoot)
    {
        var settings = new Dictionary<string, string?> { ["Portal:AllowedRoots:1"] = "/Other" };
        if (otherState == "blocked") { settings["Portal:ExcludedPrefixes:2"] = "/Other"; }
        await using var factory = new PortalFactory(settings);
        factory.Mock.CatalogItems = [new("/Training/Custom", "Folder"), new("/Training/Custom/~Tech Services", "Folder"),
            new("/Training/Custom/~Tech Services/Holds Ratio Report"), new("/Training/Direct report"),
            new("/Other", "Folder", Hidden: otherState == "hidden"),
            .. otherState == "empty" ? [] : new SyntheticCatalogItem[] { new("/Other/Other report", "LinkedReport") },
            new("/Training/Hidden", "Folder", Hidden: true), new("/Training/Hidden/Secret report"),
            new("/Training/Internal", "Folder"), new("/Training/Internal/Blocked report")];
        using var user = await factory.Login();
        var entries = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        Assert.AreEqual(singleRoot, BreadcrumbNavigation.SingleRoot(entries) != null);
        var calls = factory.Mock.Calls.Values.Sum();
        var parser = new HtmlParser();
        var tech = entries.Single(e => e.Name == "~Tech Services");
        var prefix = singleRoot ? "Training,Custom,~Tech Services" : "All folders,Training,Custom,~Tech Services";
        foreach (var (url, expected) in new[]
        {
            ("/?folder=" + tech.Id, prefix),
            (entries.Single(e => e.Name == "Holds Ratio Report").ReportUrl!, prefix + ",Holds Ratio Report"),
            (entries.Single(e => e.Name == "Direct report").ReportUrl!, (singleRoot ? "Training" : "All folders,Training") + ",Direct report"),
            ("/?folder=" + tech.Id + "&q=report", (singleRoot ? "Training" : "All folders") + ",Search results"),
            ("/?root=true", "All folders")
        })
        {
            var doc = parser.ParseDocument(await user.Http.GetStringAsync(url));
            var nav = Assert.ContainsSingle(doc.QuerySelectorAll("nav[aria-label='Report location']"));
            Assert.AreEqual("HEADER", nav.ParentElement!.TagName);
            Assert.IsNull(doc.QuerySelector("main nav,.catalog-breadcrumbs"));
            Assert.AreEqual("OL", nav.FirstElementChild!.TagName);
            var items = nav.QuerySelectorAll(".breadcrumb-list>li:not([hidden])");
            Assert.AreSequenceEqual(expected.Split(','), items.Select(e => e.QuerySelector("a,[aria-current]")!.TextContent));
            Assert.ContainsSingle(nav.QuerySelectorAll("[aria-current=page]"));
            Assert.IsNull(items.Last().QuerySelector("a"));
            Assert.IsNull(items.First().QuerySelector(".breadcrumb-separator"));
            Assert.AreEqual(items.Length - 1, items.SelectMany(e => e.QuerySelectorAll(":scope>.breadcrumb-separator")).Count());
            foreach (var item in items.Skip(1))
            {
                var separator = item.QuerySelector(":scope>.breadcrumb-separator")!;
                Assert.AreEqual(" > ", separator.TextContent);
                Assert.AreEqual("true", separator.GetAttribute("aria-hidden"));
                Assert.AreEqual(NodeType.Text, Assert.ContainsSingle(separator.ChildNodes).NodeType);
            }
            Assert.DoesNotContain("Secret report", nav.TextContent);
            Assert.DoesNotContain("Blocked report", nav.TextContent);
            foreach (var a in nav.QuerySelectorAll("a"))
            {
                Assert.MatchesRegex(@"^/\?(folder=[a-f0-9]{64}|root=true)$", a.GetAttribute("href")!);
            }
            if (url.Contains("q=", StringComparison.Ordinal))
            {
                Assert.AreEqual("/", doc.QuerySelector(".clear-search")!.GetAttribute("href"));
                Assert.IsNotNull(doc.QuerySelector("main .catalog-search"));
                Assert.DoesNotContain(e => e.TextContent is "Secret report" or "Blocked report", doc.QuerySelectorAll(".catalog-name"));
            }
        }
        Assert.AreEqual(calls, factory.Mock.Calls.Values.Sum());
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/Report?id=unknown")).StatusCode);
        Assert.AreEqual(calls, factory.Mock.Calls.Values.Sum());
    }
}
