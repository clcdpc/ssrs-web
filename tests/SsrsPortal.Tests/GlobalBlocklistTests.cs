using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Core;
using SsrsPortal.Mock;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class GlobalBlocklistTests
{
    [TestMethod]
    public async Task UnlistedUnblockedReportIsDiscoveredParameterizedAndExecuted()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var id = await user.Id("Additional Report");
        foreach (var key in f.Mock.Calls.Keys)
        {
            Assert.IsTrue(key.StartsWith("GetProperties|", StringComparison.Ordinal) || key.StartsWith("ListChildren|", StringComparison.Ordinal));
        }
        var parameters = await user.Post("/api/reports/" + id + "/parameters", new ParameterInput(new()));
        Assert.AreEqual(HttpStatusCode.OK, parameters.StatusCode);
        var run = await user.Run("Additional Report", new ParameterInput(new()));
        Assert.AreEqual(HttpStatusCode.OK, (await user.Http.GetAsync("/api/executions/" + run.Token + "/exports/pdf")).StatusCode);
        Assert.AreEqual(1, f.Mock.Calls["LoadReport|/Training/Reports/Additional Report"]);
    }

    [TestMethod]
    [DataRow("/training/reports/archived")]
    [DataRow("/Training/Reports/Archived/Old")]
    public async Task FolderAndReportBlocksUseCaseInsensitiveSegmentBoundaries(string blocked)
    {
        const string old = "/Training/Reports/Archived/Old";
        const string neighbor = "/Training/Reports/ArchivedReports/Current";
        using var h = new Harness(); CatalogCacheTests.Graph(h, old, neighbor);
        var before = await h.Catalog.BrowseAsync(default);
        var id = before.Single(e => e.Name == "Old").Id;
        h.Options.ExcludedPrefixes = [blocked];
        var after = await h.Catalog.BrowseAsync(default);
        Assert.DoesNotContain(e => e.Name is "Old" or "Archived", after);
        Assert.Contains(e => e.Name == "Current", after);
        var parent = after.Single(e => e.Name == "ArchivedReports");
        Assert.AreEqual(parent.Id, after.Single(e => e.Name == "Current").ParentId);
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("owner", id, Harness.Inputs(), default))).Code);
        var current = await h.Execution.RunAsync("owner", after.Single(e => e.Name == "Current").Id, new ParameterInput(new()), default);
        Assert.IsNotEmpty(current.Token);
        Assert.AreEqual(0, h.Mock.Calls.GetValueOrDefault("LoadReport|" + old));
    }

    [TestMethod]
    [DataRow("restored")]
    [DataRow("archived")]
    [DataRow("internal")]
    [DataRow("system")]
    [DataRow("Custom_Restored")]
    [DataRow("ArchivedReports")]
    public async Task FormerlyImplicitNamesAreEligibleUnlessExplicitlyBlocked(string name)
    {
        var path = "/Training/Reports/" + name + "/Supported Report";
        using var h = new Harness(); CatalogCacheTests.Graph(h, path);
        var report = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == "Supported Report");
        Assert.IsTrue(PathPolicy.Permitted(path, h.Options));
        Assert.IsNotEmpty((await h.Execution.RunAsync("owner", report.Id, new ParameterInput(new()), default)).Token);
        h.Options.ExcludedPrefixes = ["/Training/Reports/" + name];
        Assert.IsEmpty(await h.Catalog.BrowseAsync(default));
    }

    [TestMethod]
    [DataRow("/Training/Reports/Holds Ratio")]
    [DataRow("/Training/Reports")]
    public async Task OldOpaqueIdsCannotBypassBlocksInParametersOptionsRunSearchOrPages(string blocked)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var reportId = await user.Id();
        var folderId = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!.Single(e => e.Name == "Reports").Id;
        f.Services.GetRequiredService<PortalOptions>().ExcludedPrefixes = [blocked];
        foreach (var route in new[] { "parameters", "options/library", "run" })
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await user.Post("/api/reports/" + reportId + "/" + route, new { values = new Dictionary<string, string?[]>() })).StatusCode);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/Report?id=" + reportId)).StatusCode);
        var search = await user.Http.GetStringAsync("/?q=Holds%20Ratio");
        Assert.DoesNotContain(reportId, search);
        var catalog = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        Assert.DoesNotContain(e => e.Name == "Holds Ratio", catalog);
        if (blocked == "/Training/Reports")
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/?folder=" + folderId)).StatusCode);
        }
        Assert.AreEqual(0, f.Mock.Calls.GetValueOrDefault("LoadReport|" + SyntheticSsrsHandler.Holds));
    }

    [TestMethod]
    [DataRow("/Training/Reports/Holds Ratio")]
    [DataRow("/Training/Reports/Details")]
    [DataRow("/Training/Reports")]
    public async Task AnyChangedGlobalPolicyRevokesAlreadyRunningSessions(string blocked)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var run = await user.Run();
        var before = f.Mock.Calls.Values.Sum();
        f.Services.GetRequiredService<PortalOptions>().ExcludedPrefixes = [blocked];
        foreach (var route in new[] { "info", "viewer", "streams/x", "exports/pdf" })
        {
            Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/api/executions/" + run.Token + "/" + route)).StatusCode);
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Post("/api/executions/" + run.Token + "/page/2", new { })).StatusCode);
        Assert.AreEqual(before, f.Mock.Calls.Values.Sum());
    }

    [TestMethod]
    public async Task EmptyBlocklistIncludesReportsThatSsrsMayRejectAtExecution()
    {
        using var h = new Harness(); h.Options.ExcludedPrefixes = [];
        Assert.IsNotNull(h.Options.Validate(true));
        var entries = await h.Catalog.BrowseAsync(default);
        Assert.Contains(e => e.Name == "Old", entries);
        Assert.Contains(e => e.Name == "System", entries);
        Assert.Contains(e => e.Name == "Unsafe Link", entries); // Its target is technically safe, now unblocked.
        Assert.Contains(e => e.Name == "User Identity", entries);
        Assert.Contains(e => e.Name == "Prompted", entries);
        Assert.Contains(e => e.Name == "Broken", entries);
        Assert.DoesNotContain(e => e.Name == "Hidden", entries);
        var run = await h.Execution.RunAsync("owner", entries.Single(e => e.Name == "Old").Id, new ParameterInput(new()), default);
        Assert.IsNotEmpty(run.Token);
    }

    [TestMethod]
    public async Task BlockedDependenciesDoNotHideParentsOrAliasesAndAliasMustBeBlockedDirectly()
    {
        using var h = new Harness();
        var before = await h.Catalog.BrowseAsync(default);
        var link = before.Single(e => e.Name == "Holds Link").Id;
        h.Options.ExcludedPrefixes = [SyntheticSsrsHandler.Details, SyntheticSsrsHandler.Holds];
        var current = await h.Catalog.BrowseAsync(default);
        Assert.Contains(e => e.Name == "Holds Link", current);
        Assert.DoesNotContain(e => e.Name is "Holds Ratio" or "Details", current);
        Assert.IsNotEmpty((await h.Execution.RunAsync("owner", link, Harness.Inputs(), default)).Token);
        h.Options.ExcludedPrefixes = [SyntheticSsrsHandler.Details];
        current = await h.Catalog.BrowseAsync(default);
        Assert.IsNotEmpty((await h.Execution.RunAsync("owner", current.Single(e => e.Name == "Holds Ratio").Id, Harness.Inputs(), default)).Token);
        h.Options.ExcludedPrefixes = [SyntheticSsrsHandler.Link];
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolveAsync(link, default));
        CatalogCacheTests.NoPreflight(h);
    }
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HiddenReportsAndHiddenAncestorsAreExcludedWithoutInspectingTheirParents(bool ancestor)
    {
        const string parent = "/Training/Reports/Parent";
        const string child = "/Training/Children/Child";
        using var h = new Harness(); CatalogCacheTests.Graph(h, parent, child);
        h.Mock.CatalogItems = h.Mock.CatalogItems!.Select(i => i.Path == "/Training/Children" ? i with { Hidden = ancestor } : i).ToArray();
        if (!ancestor)
        {
            h.Mock.CatalogItems = h.Mock.CatalogItems.Select(i => i.Path == child ? i with { Hidden = true } : i).ToArray();
        }
        var visible = await h.Catalog.BrowseAsync(default);
        Assert.Contains(e => e.Name == "Parent", visible);
        Assert.DoesNotContain(e => e.Name == "Child", visible);
    }

    [TestMethod]
    [DataRow("/Training/Reports")]
    [DataRow("/Training")]
    public async Task HiddenCatalogRootOrAncestorAboveItCannotAuthorizeOldIds(string hidden)
    {
        const string path = "/Training/Reports/Report";
        using var h = new Harness(); CatalogCacheTests.Graph(h, path);
        h.Options.AllowedRoots = ["/Training/Reports"];
        var id = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == "Report").Id;
        h.Mock.CatalogItems = h.Mock.CatalogItems!.Where(i => i.Path != hidden).Append(new(hidden, "Folder", true)).ToArray();
        h.Clock.Advance(TimeSpan.FromSeconds(h.Options.CatalogSeconds + 1));
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolveAsync(id, default));
        Assert.IsEmpty(await h.Catalog.BrowseAsync(default));
        Assert.AreEqual(0, h.Mock.Calls.GetValueOrDefault("LoadReport|" + path));
    }

    [TestMethod]
    public async Task UnavailableRootMetadataFailsClosedAndCanRetry()
    {
        using var h = new Harness();
        h.Mock.FaultTargets["GetProperties|/Training"] = true;
        Assert.AreEqual("service", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.BrowseAsync(default))).Code);
        Assert.AreEqual(0, h.Mock.Calls.GetValueOrDefault("GetItemDefinition|" + SyntheticSsrsHandler.Holds));
        h.Mock.FaultTargets.Clear();
        Assert.Contains(e => e.Name == "Holds Ratio", await h.Catalog.BrowseAsync(default));
    }

    [TestMethod]
    [DataRow("/Training/Reports/Holds Ratio")]
    [DataRow("/Training/Reports/Details")]
    public async Task PolicyChangeDuringParameterResolutionCannotStartAnExecution(string blocked)
    {
        using var h = new Harness();
        var id = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == "Holds Ratio").Id;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Mock.TargetResponseGates["GetItemParameters|" + SyntheticSsrsHandler.Holds] = gate.Task;
        try
        {
            var run = h.Execution.RunAsync("owner", id, Harness.Inputs(), default);
            await CatalogCacheTests.WaitUntil(() => h.Mock.Calls.GetValueOrDefault("GetItemParameters|" + SyntheticSsrsHandler.Holds) == 1);
            h.Options.ExcludedPrefixes = [blocked];
            gate.TrySetResult();
            Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => run)).Code);
            Assert.AreEqual(0, h.Mock.Calls.GetValueOrDefault("LoadReport|" + SyntheticSsrsHandler.Holds));
            Assert.AreEqual(0, h.Sessions.Snapshot().Count);
        }
        finally
        {
            h.Mock.TargetResponseGates.Clear(); gate.TrySetResult();
        }
    }

    [TestMethod]
    [DataRow("malformed")]
    [DataRow("")]
    public async Task UnknownCatalogHiddenStateCannotBeInterpretedAsVisible(string value)
    {
        using var h = new Harness(wrapHandler: inner => new CatalogListingHandler(inner,
            items => items.Elements().First().Element(SyntheticSsrsHandler.Management + "Hidden")!.SetValue(value)));
        Assert.AreEqual("service", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.BrowseAsync(default))).Code);
        Assert.AreEqual(0, h.Mock.Calls.GetValueOrDefault("GetItemDefinition|" + SyntheticSsrsHandler.Holds));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PolicyChangeWhileParameterOrOptionRequestAwaitsCannotReturnMetadata(bool search)
    {
        using var h = new Harness(); var report = await h.Report();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Mock.TargetResponseGates["GetItemParameters|" + report.Path] = gate.Task;
        Task request = search ? h.Parameters.ChoicesAsync(report, Harness.Inputs(), "library", default) :
            h.Parameters.ResolveAsync(report, Harness.Inputs(), false, default);
        await CatalogCacheTests.WaitUntil(() => CatalogCacheTests.Count(h, "GetItemParameters") == 1);
        h.Options.ExcludedPrefixes = [report.Path]; gate.TrySetResult();
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => request)).Code);
        Assert.AreEqual(1, CatalogCacheTests.Count(h, "GetItemParameters"));
    }

    [TestMethod]
    [DataRow("/Training/Reports/Holds Ratio")]
    [DataRow("/Training/Unrelated")]
    public async Task ReservationRejectsAnOldEffectivePolicyEvenWhenTheReportRemainsPermitted(string blocked)
    {
        using var h = new Harness(); var report = await h.Report();
        h.Options.ExcludedPrefixes = [blocked];
        Assert.AreEqual("notfound", Assert.ThrowsExactly<PortalException>(() => h.Sessions.Reserve("owner", report)).Code);
        Assert.AreEqual((0, 0L), h.Sessions.Snapshot());
    }

    private sealed class CatalogListingHandler(HttpMessageHandler inner, Action<XElement> edit) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            if (request.Headers.GetValues("SOAPAction").Single().EndsWith("/ListChildren\"", StringComparison.Ordinal))
            {
                var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                edit(xml.Descendants(SyntheticSsrsHandler.Management + "CatalogItems").Single());
                response.Content.Dispose(); response.Content = new StringContent(xml.ToString(), Encoding.UTF8, "text/xml");
            }
            return response;
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task OverlappingRootsShareConsistentFolderMetadataAndOneCatalog(bool innerFirst)
    {
        using var h = new Harness();
        h.Options.AllowedRoots = innerFirst ? ["/training/reports", "/training"] : ["/training", "/training/reports"];
        h.Mock.CatalogItems = [new("/Training/Reports", "Folder"), new("/TRAINING/rePORTs/Holds Ratio"),
            new("/Training/Hidden", "Folder", Hidden: true), new("/training/HIDDEN/Secret"),
            new("/Training/Internal", "Folder"), new("/TRAINING/internal/Blocked")];
        var entries = await h.Catalog.BrowseAsync(default);
        Assert.AreEqual(3, entries.Length);
        var root = Assert.ContainsSingle(e => e.Name == "training", entries);
        var folder = Assert.ContainsSingle(e => e.Name == "Reports", entries);
        var report = Assert.ContainsSingle(e => e.Name == "Holds Ratio", entries);
        Assert.IsNull(root.ParentId);
        Assert.AreEqual(root.Id, folder.ParentId);
        Assert.AreEqual(folder.Id, report.ParentId);
        var workspace = await h.Catalog.WorkspaceAsync(report.Id, default);
        Assert.AreEqual("/TRAINING/rePORTs/Holds Ratio", workspace.Report.Path);
        Assert.AreEqual(folder.Id, workspace.Report.ParentId);
        Assert.AreSequenceEqual(new[] { "training", "Reports", "Holds Ratio" }, workspace.Breadcrumbs.Items.Select(i => i.Name));
    }

    [TestMethod]
    [DataRow(false, "/Training/Archive/Books")]
    [DataRow(true, "/Training/Archive/Books")]
    [DataRow(false, "/training/ARCHIVE/Books/Volumes")]
    [DataRow(true, "/training/ARCHIVE/Books/Volumes")]
    public async Task HiddenAncestorOfOverlappingRootLeavesSiblingReportAccessible(bool innerFirst, string nestedRoot)
    {
        const string index = "/Training/Archive/Books/Volumes/Index";
        await using var factory = new PortalFactory(new()
        {
            ["Portal:AllowedRoots:0"] = innerFirst ? nestedRoot : "/Training",
            ["Portal:AllowedRoots:1"] = innerFirst ? "/Training" : nestedRoot
        });
        factory.Mock.CatalogItems = [new("/Training/Daily"), new("/Training/Archive", "Folder"),
            new("/Training/Archive/Books", "Folder"), new("/Training/Archive/Books/Volumes", "Folder"), new(index)];
        using var user = await factory.Login();
        var oldId = await user.Id("Index");
        factory.Mock.CatalogItems = factory.Mock.CatalogItems.Select(i => i.Path == "/Training/Archive" ? i with { Hidden = true } : i).ToArray();
        factory.Clock.Advance(TimeSpan.FromSeconds(factory.Services.GetRequiredService<PortalOptions>().CatalogSeconds + 1));

        var catalog = (await user.Http.GetFromJsonAsync<CatalogEntry[]>("/api/catalog"))!;
        Assert.AreEqual(2, catalog.Length);
        var root = Assert.ContainsSingle(e => e.Name == "Training", catalog);
        var daily = Assert.ContainsSingle(e => e.Name == "Daily", catalog);
        Assert.AreEqual(root.Id, daily.ParentId);
        Assert.AreEqual(HttpStatusCode.OK, (await user.Http.GetAsync(daily.ReportUrl)).StatusCode);
        Assert.IsNotEmpty((await user.Run("Daily", new ParameterInput(new()))).Token);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync("/report" + index)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await user.Post($"/api/reports/{oldId}/run", new ParameterInput(new()))).StatusCode);
        Assert.AreEqual(0, factory.Mock.Calls.GetValueOrDefault("LoadReport|" + index));
    }

    [TestMethod]
    public async Task HiddenHomeRootAlsoHidesOverlappingRoots()
    {
        using var h = new Harness();
        h.Options.AllowedRoots = ["/Training", "/"];
        h.Mock.CatalogItems = [new("/", "Folder", Hidden: true), new("/Training/Daily")];
        Assert.IsEmpty(await h.Catalog.BrowseAsync(default));
        Assert.AreEqual(0, CatalogCacheTests.Count(h, "ListChildren"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ContradictoryHiddenMetadataForTheSameAncestorFailsClosed(bool innerFirst)
    {
        // GetProperties says Archive is visible, but its ListChildren item says it is hidden.
        var ns = SyntheticSsrsHandler.Management;
        using var h = new Harness(wrapHandler: inner => new CatalogListingHandler(inner, items =>
            items.Elements().SingleOrDefault(i => (string?)i.Element(ns + "Path") == "/Training/Archive")?.Element(ns + "Hidden")!.SetValue("true")));
        const string nestedRoot = "/Training/Archive/Books";
        h.Options.AllowedRoots = innerFirst ? [nestedRoot, "/Training"] : ["/Training", nestedRoot];
        h.Mock.CatalogItems = [new("/Training/Archive", "Folder"), new(nestedRoot, "Folder"), new(nestedRoot + "/Index")];
        Assert.AreEqual("service", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.BrowseAsync(default))).Code);
    }

    [TestMethod]
    public async Task CatalogListingCannotReintroduceAnInaccessibleRootOutsideItsScope()
    {
        const string archive = "/Training/Archive", books = archive + "/Books", index = books + "/Index";
        var ns = SyntheticSsrsHandler.Management;
        var includeMisplacedRows = false;
        using var h = new Harness(wrapHandler: inner => new CatalogListingHandler(inner, items =>
        {
            if (includeMisplacedRows)
            {
                items.Add(
                    new XElement(ns + "CatalogItem", new XElement(ns + "Path", books),
                        new XElement(ns + "Name", "Books"), new XElement(ns + "TypeName", "Folder")),
                    new XElement(ns + "CatalogItem", new XElement(ns + "Path", index),
                        new XElement(ns + "Name", "Index"), new XElement(ns + "TypeName", "Report")));
            }
        }));
        h.Options.AllowedRoots = ["/training/reports", books];
        h.Mock.CatalogItems = [new("/Training/Reports", "Folder"), new("/Training/Reports/Daily"), new(archive, "Folder"), new(books, "Folder"), new(index)];
        var oldReport = await h.Catalog.ResolvePathAsync(index, default);
        h.Mock.CatalogItems = h.Mock.CatalogItems.Select(i => i.Path == archive ? i with { Hidden = true } : i).ToArray();
        includeMisplacedRows = true;
        await h.Catalog.RefreshFromSqlAsync(new(1, 0), default);

        var entries = await h.Catalog.BrowseAsync(default);
        Assert.AreSequenceEqual(new[] { "Daily" }, entries.Where(e => e.Type == "Report").Select(e => e.Name));
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolvePathAsync(index, default))).Code);
        Assert.AreEqual("notfound", (await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolveAsync(oldReport.Id, default))).Code);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("resource")]
    public async Task UnknownAncestorMetadataCannotMakeAReportEligible(string kind)
    {
        const string parent = "/Training/Reports/Parent";
        const string child = "/Training/Unknown/Child";
        using var h = new Harness(); CatalogCacheTests.Graph(h, parent, child);
        h.Mock.CatalogItems = h.Mock.CatalogItems!.Where(i => i.Path != "/Training/Unknown").ToArray();
        if (kind == "resource")
        {
            h.Mock.CatalogItems = [.. h.Mock.CatalogItems!, new("/Training/Unknown", "Resource")];
        }
        var entries = await h.Catalog.BrowseAsync(default);
        Assert.Contains(e => e.Name == "Parent", entries);
        Assert.DoesNotContain(e => e.Name == "Child", entries);
        CatalogCacheTests.MetadataOnly(h);
    }
}
