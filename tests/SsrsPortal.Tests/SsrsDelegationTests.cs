using System.Net;
using SsrsPortal.Core;
using SsrsPortal.Mock;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class SsrsDelegationTests
{
    [TestMethod]
    [DataRow("Custom code")]
    [DataRow("Code modules")]
    [DataRow("Shared datasets")]
    [DataRow("External images")]
    [DataRow("User!UserID")]
    [DataRow("Non-SQL data source")]
    [DataRow("Subreport cycle")]
    [DataRow("Deep subreports")]
    public async Task SsrsOwnedReportFeaturesDoNotParticipateInCatalogAdmissionOrExecution(string feature)
    {
        // Catalog metadata is identical regardless of the opaque server-owned definition.
        // The mock has no definition/source operations: an accidental preflight would fail.
        var path = "/Training/Reports/" + feature;
        using var h = new Harness(); CatalogCacheTests.Graph(h, path);
        var id = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == feature).Id;
        CatalogCacheTests.MetadataOnly(h);
        var run = await h.Execution.RunAsync("owner", id, new(new()), default);
        Assert.IsNotEmpty(run.Token); Assert.AreEqual(1, h.Mock.Calls["LoadReport|" + path]);
        Assert.AreEqual(1, CatalogCacheTests.Count(h, "ListChildren")); CatalogCacheTests.NoPreflight(h);
    }

    [TestMethod]
    [DataRow("Prompted", "credentials", HttpStatusCode.BadRequest)]
    [DataRow("Broken", "service", HttpStatusCode.BadGateway)]
    public async Task VisibleReportsRejectedBySsrsReturnControlledErrorsAndReleaseSessions(string report, string code, HttpStatusCode status)
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        var id = await user.Id(report);
        using var response = await user.Post("/api/reports/" + id + "/run", new ParameterInput(new()));
        Assert.AreEqual(status, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains(code, body); Assert.DoesNotContain("private", body);
        Assert.DoesNotContain("Synthetic invalid", body);
        Assert.AreEqual(1, f.Mock.Calls["LoadReport|/Training/Reports/" + report]);
        var sessions = f.Services.GetService(typeof(SsrsPortal.Services.SessionStore)) as SsrsPortal.Services.SessionStore;
        Assert.AreEqual(0, sessions!.Snapshot().Count);
        Assert.DoesNotContain(k => k.StartsWith("Render|", StringComparison.Ordinal), f.Mock.Calls.Keys);
    }

    [TestMethod]
    public async Task LinkedAliasOutsideItsTargetScopeUsesAliasForParametersAndExecution()
    {
        const string target = "/Outside/Target";
        using var h = new Harness(); CatalogCacheTests.Graph(h, SyntheticSsrsHandler.Link);
        h.Mock.CatalogItems = [.. h.Mock.CatalogItems!.Select(i => i.Path == SyntheticSsrsHandler.Link ? i with { Type = "LinkedReport" } : i), new(target)];
        h.Mock.LinkedTargets[SyntheticSsrsHandler.Link] = target;
        h.Options.ExcludedPrefixes = ["/Outside"];
        var alias = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == "Holds Link");
        var run = await h.Execution.RunAsync("owner", alias.Id, Harness.Inputs(), default);
        Assert.IsNotEmpty(run.Token);
        Assert.AreEqual(1, h.Mock.Calls["LoadReport|" + SyntheticSsrsHandler.Link]);
        Assert.IsTrue(h.Mock.Calls["GetItemParameters|" + SyntheticSsrsHandler.Link] > 0);
        Assert.DoesNotContain(k => k.EndsWith("|" + target, StringComparison.Ordinal), h.Mock.Calls.Keys);
        CatalogCacheTests.NoPreflight(h);
    }

    [TestMethod]
    public async Task BrokenLinkedTargetStaysVisibleUntilSsrsRejectsExecution()
    {
        using var h = new Harness();
        h.Mock.LinkedTargets[SyntheticSsrsHandler.Link] = "/Missing/Report";
        var alias = (await h.Catalog.BrowseAsync(default)).Single(e => e.Name == "Holds Link");
        var error = await Assert.ThrowsExactlyAsync<PortalException>(() => h.Execution.RunAsync("owner", alias.Id, Harness.Inputs(), default));
        Assert.AreEqual("service", error.Code); Assert.AreEqual(0, h.Sessions.Snapshot().Count);
        Assert.Contains(e => e.Id == alias.Id, await h.Catalog.BrowseAsync(default));
        CatalogCacheTests.NoPreflight(h);
    }
}
