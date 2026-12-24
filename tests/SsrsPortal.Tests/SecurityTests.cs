using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using SsrsPortal.Core;
using SsrsPortal.Security;
using SsrsPortal.Services;
namespace SsrsPortal.Tests;

[TestClass]
public sealed class SecurityTests
{
    [TestMethod]
    [DataRow(false, false, false, true)]
    [DataRow(false, true, false, false)]
    [DataRow(false, false, true, false)]
    [DataRow(false, true, true, false)]
    [DataRow(true, false, true, false)]
    [DataRow(true, false, false, true)]
    [DataRow(true, true, false, true)]
    [DataRow(true, true, true, true)]
    public void AuthAndMockFlagsFailClosedOutsideIsolatedDevelopment(bool development, bool mock, bool auth, bool valid)
    {
        using var h = new Harness();
        h.Options.UseMock = mock; h.Options.TestAuth = auth;
        if (valid)
        {
            Assert.IsNotNull(h.Options.Validate(development));
        }
        else
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => h.Options.Validate(development));
        }
    }

    [TestMethod]
    [DataRow("http://host/ReportServer")]
    [DataRow("https://user:pass@host/ReportServer")]
    [DataRow("https://host/ReportServer?next=other")]
    [DataRow("https://host/ReportServer#other")]
    [DataRow("https://host/another")]
    public void UnsafeSsrsEndpointConfigurationIsRejected(string endpoint)
    {
        using var h = new Harness(); h.Options.ReportServer = endpoint;
        Assert.ThrowsExactly<InvalidOperationException>(() => h.Options.Validate(true));
    }

    [TestMethod]
    public async Task AnonymousAllPrivilegedRoutesAndMissingCsrfAreRejected()
    {
        await using var factory = new PortalFactory(); using var anonymous = factory.Browser();
        foreach (var path in new[] { "/api/catalog", "/api/csrf", "/api/executions/x/info", "/api/executions/x/viewer", "/api/executions/x/streams/y", "/api/executions/x/exports/pdf" })
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        }
        foreach (var path in new[] { "/api/reports/x/parameters", "/api/reports/x/run", "/api/reports/x/options/p", "/api/executions/x/page/2", "/api/executions/x/cancel" })
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(path, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        }
        using var user = await factory.Login();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Http.PostAsync("/api/reports/" + await user.Id() + "/run", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"))).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await user.Http.PostAsync("/signout", new StringContent(""))).StatusCode);
    }

    [TestMethod]
    [DataRow("outsider")]
    [DataRow("overage")]
    [DataRow("old-group")]
    [DataRow("unknown-tenant")]
    public async Task SyntheticSignInDeniesUnauthorizedAndOverageProfiles(string profile)
    {
        await using var f = new PortalFactory(); using var user = await f.Login(profile);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await user.Http.GetAsync("/api/catalog")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await user.Http.GetAsync("/Denied")).StatusCode);
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("Staging")]
    public async Task ProductionStartupRefusesMissingConfigurationAndMockFlags(string environment)
    {
        await using var f = new PortalFactory(environment: environment);
        Assert.ThrowsExactly<InvalidOperationException>(() => f.Browser());
        Assert.ThrowsExactly<InvalidOperationException>(() => new EntraOptions().Validate(false));
    }

    [TestMethod]
    public async Task RealAuthRegistrationCannotServeTestLoginAndUsesProcessCredentialTransport()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Portal:UseMock"] = "false", ["Portal:TestAuth"] = "false", ["Portal:ReportServer"] = "https://synthetic.invalid/ReportServer",
            ["Portal:AllowedRoots:0"] = "/Training", ["Portal:ReportAccessPolicy"] = "GlobalBlocklist",
            ["Entra:AllowedTenantIds:0"] = "00000000-0000-0000-0000-000000000001",
            ["Entra:ClientId"] = "00000000-0000-0000-0000-000000000003", ["Entra:ClientSecret"] = "synthetic-test-credential"
        };
        await using var f = new PortalFactory(settings); using var browser = f.Browser();
        // The same real-auth settings also satisfy Production's options contract. Production
        // host startup separately rejects all test-file overrides before any file access.
        f.Services.GetRequiredService<PortalOptions>().Validate(false);
        f.Services.GetRequiredService<EntraOptions>().Validate(false);
        Assert.AreEqual(HttpStatusCode.NotFound, (await browser.GetAsync("/TestLogin")).StatusCode);
        var transport = Assert.IsExactInstanceOfType<HttpClientHandler>(f.Services.GetRequiredService<HttpMessageHandler>());
        Assert.IsTrue(transport.UseDefaultCredentials); Assert.IsFalse(transport.AllowAutoRedirect); Assert.IsFalse(transport.UseCookies);
        Assert.IsNull(f.Services.GetService<SsrsPortal.Mock.SyntheticSsrsHandler>());
        // No sign-in challenge or SSRS operation is sent: registrations alone are inspected.
    }

    [TestMethod]
    public async Task GlobalCatalogPolicyPreservesHierarchyOpaqueIdsAndDirectRestrictions()
    {
        using var h = new Harness(); var items = await h.Catalog.BrowseAsync(default);
        Assert.AreSequenceEqual(new[] { "Additional Report", "Blocked Subreport", "Broken", "Circulation By Workstation", "Compact Inputs", "One Input", "Default Showcase", "Details", "Expandable Groups", "Holds Link", "Holds Ratio", "Holds Ratio Report", "Prompted", "Reports", "Shortcuts", "Single Choice Showcase", "Training", "Unsafe Link", "User Identity",
            "Check Ins by Day of Week by Hour", "Sorting fixture", "~Tech Services", "Tech sample", "~Archives", "Archive sample", "Administration", "Admin sample", "Circulation", "Circ sample", "Alpha sample", "Linked sample", "~Report sample",
            "Custom", "Regional activity", "Circulation", "Hourly transactions", "Check Ins by Day of Week by Hour with a very long report name for regional circulation review and historical comparisons" }.Order().ToArray(), items.Select(i => i.Name).Order().ToArray());
        foreach (var i in items)
        {
            Assert.MatchesRegex("^[0-9a-f]{64}$", i.Id);
        }
        foreach (var i in items.Where(i => i.Name is "Holds Ratio" or "Details"))
        {
            Assert.AreEqual(items.Single(p => p.Name == "Reports").Id, i.ParentId);
        }
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolveAsync("/Training/Reports/Holds Ratio", default));
        await Assert.ThrowsExactlyAsync<PortalException>(() => h.Catalog.ResolveAsync(new string('a', 64), default));
        h.Options.ExcludedPrefixes = [.. h.Options.ExcludedPrefixes, SsrsPortal.Mock.SyntheticSsrsHandler.Holds];
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        var refreshed = await h.Catalog.BrowseAsync(default);
        Assert.DoesNotContain(i => i.Name == "Holds Ratio", refreshed);
        Assert.Contains(i => i.Name == "Holds Link", refreshed);
    }

    [TestMethod]
    [DataRow("/Training/../Outside")]
    [DataRow("/TrainingX/Report")]
    [DataRow("/Training/Internal/Report")]
    [DataRow("/Training/Custom_Restored/Report")]
    [DataRow("/Training/Reports/%2e%2e/Report")]
    [DataRow("/Training/Reports\\Other")]
    public void TraversalAndExcludedPathsFailPolicy(string path)
    {
        using var h = new Harness();
        // URL escapes are validated at the public-route boundary. Catalog names
        // themselves may now legitimately contain literal percent characters.
        string decoded;
        try { decoded = ReportUrl.ParsePath("/report" + path); }
        catch (PortalException error) { Assert.AreEqual("notfound", error.Code); return; }
        Assert.IsFalse(PathPolicy.Permitted(decoded, h.Options));
    }

    [TestMethod]
    public async Task SignoutRevokesPortalSessionsOnly()
    {
        await using var f = new PortalFactory(); using var user = await f.Login(); var run = await user.Run();
        var response = await user.Post("/signout", new { });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        Assert.AreEqual("/SignedOut", response.Headers.Location!.OriginalString);
        Assert.AreEqual(0, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await user.Http.GetAsync("/api/executions/" + run.Token + "/viewer")).StatusCode);
    }
}
