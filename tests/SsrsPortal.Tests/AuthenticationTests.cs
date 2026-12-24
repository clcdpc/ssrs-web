using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using SsrsPortal.Security;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class AuthenticationTests
{
    internal const string Tenant = "00000000-0000-0000-0000-000000000001";
    internal const string SecondTenant = "00000000-0000-0000-0000-000000000004";
    internal const string Client = "00000000-0000-0000-0000-000000000003";
    internal const string Subject = "00000000-0000-0000-0000-000000000011";

    internal static Dictionary<string, string?> RealAuthSettings() => new()
    {
        ["Portal:UseMock"] = "false", ["Portal:TestAuth"] = "false",
        ["Portal:ReportServer"] = "https://synthetic.invalid/ReportServer",
        ["Portal:AllowedRoots:0"] = "/Training", ["Portal:ReportAccessPolicy"] = "GlobalBlocklist",
        ["Entra:AllowedTenantIds:0"] = Tenant, ["Entra:AllowedTenantIds:1"] = SecondTenant,
        ["Entra:ClientId"] = Client, ["Entra:ClientSecret"] = "synthetic-test-credential"
    };

    internal static ClaimsPrincipal Principal(string tenant = Tenant, params Claim[] additional) => new(new ClaimsIdentity(
        new Claim[] { new("tid", tenant), new("oid", Subject), new("iss", StaffAuthorization.Issuer(tenant)), new("aud", Client), new("roles", "ReportViewer") }
            .Concat(additional), CookieAuthenticationDefaults.AuthenticationScheme, "name", "roles"));

    [TestMethod]
    [DataRow("valid", true)]
    [DataRow("second-tenant", true)]
    [DataRow("unknown-tenant", false)]
    [DataRow("no-role", false)]
    [DataRow("group-only", false)]
    [DataRow("wrong-role-case", false)]
    [DataRow("overage-no-role", false)]
    [DataRow("overage-role", true)]
    [DataRow("missing-tid", false)]
    [DataRow("malformed-tid", false)]
    [DataRow("empty-tid", false)]
    [DataRow("missing-oid", false)]
    [DataRow("malformed-oid", false)]
    [DataRow("empty-oid", false)]
    [DataRow("missing-sub", false)]
    [DataRow("issuer-tenant-mismatch", false)]
    [DataRow("untrusted-issuer", false)]
    [DataRow("consumer", false)]
    [DataRow("wrong-audience", false)]
    [DataRow("wrong-signature", false)]
    [DataRow("wrong-key-issuer", false)]
    [DataRow("wrong-algorithm", false)]
    [DataRow("unsigned", false)]
    [DataRow("expired", false)]
    [DataRow("wrong-nonce", false)]
    public async Task RealOidcCodeCallbackEnforcesTokenTenantRoleAndSigningAuthority(string scenario, bool accepted)
    {
        using var identityProvider = new SyntheticOidc(scenario);
        await using var f = new PortalFactory(RealAuthSettings(), configureServices: identityProvider.Configure);
        using var browser = f.Browser();
        var options = f.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        Assert.AreEqual(StaffAuthorization.Authority, options.Authority);
        Assert.IsTrue(options.RequireHttpsMetadata); Assert.IsTrue(options.UsePkce);
        Assert.AreEqual("code", options.ResponseType); Assert.IsFalse(options.SaveTokens); Assert.IsFalse(options.MapInboundClaims);
        Assert.IsTrue(options.ProtocolValidator.RequireNonce);
        Assert.IsTrue(options.TokenValidationParameters.ValidateIssuer);
        Assert.IsTrue(options.TokenValidationParameters.ValidateIssuerSigningKey);
        Assert.IsTrue(options.TokenValidationParameters.ValidateAudience);

        var challenge = await browser.GetAsync("/signin");
        Assert.AreEqual(HttpStatusCode.Found, challenge.StatusCode);
        var location = challenge.Headers.Location!;
        Assert.AreEqual("login.microsoftonline.com", location.Host);
        Assert.StartsWith("/organizations/", location.AbsolutePath);
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.AreEqual("S256", query["code_challenge_method"].ToString());
        identityProvider.Nonce = query["nonce"].ToString();
        var callback = await browser.PostAsync("/signin-oidc", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = "synthetic-authorization-code", ["state"] = query["state"].ToString()
        }));
        Assert.AreEqual(HttpStatusCode.Found, callback.StatusCode);
        Assert.AreEqual(accepted ? "/" : "/Denied", callback.Headers.Location!.OriginalString);
        Assert.AreEqual(1, identityProvider.TokenRequests);
        Assert.IsTrue(identityProvider.SawPkceVerifier);
        Assert.AreEqual(accepted ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/csrf")).StatusCode);
        Assert.AreEqual(accepted, callback.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith("__Host-Portal=", StringComparison.Ordinal)));
        Assert.AreEqual(HttpStatusCode.NotFound, (await browser.GetAsync("/TestLogin")).StatusCode);
    }

    [TestMethod]
    [DataRow("missing-state")]
    [DataRow("tampered-state")]
    [DataRow("missing-correlation")]
    public async Task OidcStateAndCorrelationCannotBeSkipped(string scenario)
    {
        using var provider = new SyntheticOidc("valid");
        await using var f = new PortalFactory(RealAuthSettings(), configureServices: provider.Configure);
        using var original = f.Browser();
        var challenge = await original.GetAsync("/signin");
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        provider.Nonce = query["nonce"].ToString();
        using var browser = scenario == "missing-correlation" ? f.Browser() : original;
        var callback = await browser.PostAsync("/signin-oidc", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = "synthetic-authorization-code",
            ["state"] = scenario switch { "missing-state" => "", "tampered-state" => "invalid", _ => query["state"].ToString() }
        }));
        Assert.AreEqual("/Denied", callback.Headers.Location!.OriginalString);
        Assert.AreEqual(0, provider.TokenRequests);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/csrf")).StatusCode);
    }

    [TestMethod]
    [DataRow("no-role")]
    [DataRow("group-only")]
    [DataRow("unknown-tenant")]
    [DataRow("duplicate-tid")]
    [DataRow("duplicate-oid")]
    [DataRow("malformed-oid")]
    [DataRow("issuer-mismatch")]
    [DataRow("audience-mismatch")]
    public async Task ProtectedCookiesAreReauthorizedOnEveryRequest(string scenario)
    {
        await using var f = new PortalFactory(); using var browser = f.Browser();
        var principal = Principal();
        var identity = (ClaimsIdentity)principal.Identity!;
        if (scenario is "no-role" or "group-only")
        {
            identity.RemoveClaim(identity.FindFirst("roles")!);
            identity.AddClaim(new Claim("groups", "old-group"));
        }
        else if (scenario is "duplicate-tid" or "duplicate-oid")
        {
            identity.AddClaim(new Claim(scenario == "duplicate-tid" ? "tid" : "oid", Subject));
        }
        else
        {
            var type = scenario switch { "unknown-tenant" => "tid", "malformed-oid" => "oid", "issuer-mismatch" => "iss", _ => "aud" };
            identity.RemoveClaim(identity.FindFirst(type)!);
            identity.AddClaim(new Claim(type, scenario == "malformed-oid" ? "malformed" : "00000000-0000-0000-0000-000000000099"));
        }
        var cookie = f.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(CookieAuthenticationDefaults.AuthenticationScheme);
        var protectedTicket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(principal, new AuthenticationProperties(), CookieAuthenticationDefaults.AuthenticationScheme));
        browser.DefaultRequestHeaders.Add("Cookie", "__Host-Portal=" + protectedTicket);
        var denied = await browser.GetAsync("/api/catalog");
        Assert.AreEqual(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains(c => c.StartsWith("__Host-Portal=;", StringComparison.Ordinal), denied.Headers.GetValues("Set-Cookie"));
        Assert.IsEmpty(f.Mock.Observations);
    }

    [TestMethod]
    [DataRow("abcdef01-2345-6789-abcd-ef0123456789", true)]
    [DataRow("00000000-0000-0000-0000-000000000000", false)]
    [DataRow("9188040d-6c67-4c5b-b112-36a304b66dad", false)]
    public void StaffAndStoredOwnersRequireTheSameOrganizationalGuid(string tenant, bool approved)
    {
        var options = new EntraOptions { ClientId = Client, AllowedTenantIds = [tenant.ToUpperInvariant()] };
        Assert.AreEqual(approved, StaffAuthorization.Approved(Principal(tenant), options));
        Assert.AreEqual(approved, options.AllowsTenant(Guid.Parse(tenant)));
    }

    [TestMethod]
    public async Task RemovingAnAllowedTenantRejectsExistingCookieAndCancelsItsExecutions()
    {
        await using var f = new PortalFactory(); using var user = await f.Login();
        await user.Run();
        Assert.AreEqual(1, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
        f.Services.GetRequiredService<EntraOptions>().AllowedTenantIds = [SecondTenant];
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await user.Http.GetAsync("/api/catalog")).StatusCode);
        Assert.AreEqual(0, f.Services.GetRequiredService<SessionStore>().Snapshot().Count);
        // The synthetic fixture does not impersonate whichever tenant is currently allowed.
        using var rejected = await f.Login();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await rejected.Http.GetAsync("/api/catalog")).StatusCode);
    }

    [TestMethod]
    [DataRow("staff-other-tenant")]
    [DataRow("role-overage")]
    public async Task RoleAuthorizedProfilesShareTheSameCatalog(string profile)
    {
        await using var f = new PortalFactory(); using var first = await f.Login(); using var second = await f.Login(profile);
        var a = await first.Http.GetFromJsonAsync<SsrsPortal.Core.CatalogEntry[]>("/api/catalog");
        var b = await second.Http.GetFromJsonAsync<SsrsPortal.Core.CatalogEntry[]>("/api/catalog");
        Assert.AreSequenceEqual(a, b);
        if (profile == "staff-other-tenant")
        {
            Assert.AreNotEqual(StaffAuthorization.Owner(Principal()), StaffAuthorization.Owner(Principal(SecondTenant)));
            var execution = await first.Run();
            foreach (var route in new[] { "info", "viewer", "streams/x", "exports/pdf" })
            {
                Assert.AreEqual(HttpStatusCode.NotFound, (await second.Http.GetAsync("/api/executions/" + execution.Token + "/" + route)).StatusCode);
            }
            Assert.AreEqual(HttpStatusCode.NotFound, (await second.Post("/api/executions/" + execution.Token + "/page/2", new { })).StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await second.Post("/api/executions/" + execution.Token + "/cancel", new { })).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await first.Http.GetAsync("/api/executions/" + execution.Token + "/viewer")).StatusCode);
        }
    }

    [TestMethod]
    [DataRow("Portal:ApprovedReports", "[]")]
    [DataRow("Portal:ApprovedReports", "[\"/Training/A\"]")]
    [DataRow("Entra:TenantId", "\"00000000-0000-0000-0000-000000000001\"")]
    [DataRow("Entra:GroupId", "\"00000000-0000-0000-0000-000000000002\"")]
    public void LegacyKeysIncludingEmptyArraysCannotSilentlyActivateTheNewModel(string key, string value)
    {
        var parts = key.Split(':');
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"" + parts[0] + "\":{\"" + parts[1] + "\":" + value + "}}"));
        var configuration = new ConfigurationBuilder().AddJsonStream(stream).Build();
        Assert.Contains(key, Assert.ThrowsExactly<InvalidOperationException>(() => SsrsPortal.Core.ConfigurationContract.RejectLegacy(configuration)).Message);
    }

    [TestMethod]
    [DataRow("Portal:ApprovedReports:0", "/Training/A")]
    [DataRow("Portal:ReportAccessPolicy", "")]
    [DataRow("Entra:AllowedTenantIds:0", "malformed")]
    [DataRow("Entra:AllowedTenantIds:0", "00000000-0000-0000-0000-000000000000")]
    [DataRow("Entra:AllowedTenantIds:0", "9188040d-6c67-4c5b-b112-36a304b66dad")]
    public async Task InvalidOrLegacyStartupConfigurationIsRejected(string key, string value)
    {
        await using var f = new PortalFactory(new() { [key] = value });
        Assert.ThrowsExactly<InvalidOperationException>(() => f.Browser());
    }

    private sealed class SyntheticOidc(string scenario) : HttpMessageHandler
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly RSA _other = RSA.Create(2048);
        public string Nonce { get; set; } = "";
        public int TokenRequests { get; private set; }
        public bool SawPkceVerifier { get; private set; }

        public void Configure(IServiceCollection services)
        {
            services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o => o.TimeProvider = TimeProvider.System);
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            {
                // Correlation/nonce cookies must be current to HttpClient's real-time cookie jar;
                // the catalog fixture clock intentionally stays fixed for cache/monitor tests.
                o.TimeProvider = TimeProvider.System;
                var key = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_rsa.ExportParameters(false)) { KeyId = "synthetic-key" });
                key.AdditionalData["issuer"] = scenario == "wrong-key-issuer" ? StaffAuthorization.Issuer(StaffAuthorization.ConsumerTenant.ToString()) : "https://login.microsoftonline.com/{tenantid}/v2.0";
                var configuration = new OpenIdConnectConfiguration
                {
                    Issuer = "https://login.microsoftonline.com/{tenantid}/v2.0",
                    AuthorizationEndpoint = "https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize",
                    TokenEndpoint = "https://synthetic.invalid/token", JsonWebKeySet = new JsonWebKeySet()
                };
                configuration.JsonWebKeySet.Keys.Add(key); configuration.SigningKeys.Add(key);
                // Use the actual BaseConfigurationManager path so signing-key issuer validation
                // receives discovery JWK metadata exactly as it does in the deployed OIDC handler.
                o.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    StaffAuthorization.Authority + "/.well-known/openid-configuration", new FixtureConfiguration(configuration), new NoNetworkDocuments());
                o.Backchannel = new HttpClient(this, false);
            });
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.AreEqual("https://synthetic.invalid/token", request.RequestUri!.AbsoluteUri);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            Assert.AreEqual("authorization_code", form["grant_type"].ToString());
            Assert.AreEqual("synthetic-authorization-code", form["code"].ToString());
            SawPkceVerifier = form["code_verifier"].ToString().Length >= 43;
            TokenRequests++;
            var tenant = scenario switch
            {
                "second-tenant" => SecondTenant, "unknown-tenant" => "00000000-0000-0000-0000-000000000099",
                "consumer" => StaffAuthorization.ConsumerTenant.ToString(), "malformed-tid" => "malformed",
                "empty-tid" => Guid.Empty.ToString(), _ => Tenant
            };
            var claims = new Dictionary<string, object>
            {
                ["tid"] = tenant, ["oid"] = Subject, ["sub"] = "synthetic-subject", ["name"] = "Synthetic staff",
                ["nonce"] = scenario == "wrong-nonce" ? "invalid" : Nonce, ["roles"] = new[] { "ReportViewer" }, ["ver"] = "2.0"
            };
            if (scenario is "no-role" or "group-only" or "overage-no-role") { claims.Remove("roles"); }
            if (scenario == "wrong-role-case") { claims["roles"] = new[] { "reportviewer" }; }
            if (scenario == "group-only") { claims["groups"] = new[] { "old-group" }; }
            if (scenario is "overage-role" or "overage-no-role")
            {
                claims["_claim_names"] = new Dictionary<string, string> { ["groups"] = "src1" }; claims["hasgroups"] = true;
            }
            if (scenario == "missing-tid") { claims.Remove("tid"); }
            if (scenario == "missing-oid") { claims.Remove("oid"); }
            if (scenario == "malformed-oid") { claims["oid"] = "malformed"; }
            if (scenario == "empty-oid") { claims["oid"] = Guid.Empty.ToString(); }
            if (scenario == "missing-sub") { claims.Remove("sub"); }
            var issuer = scenario switch
            {
                "issuer-tenant-mismatch" => StaffAuthorization.Issuer(SecondTenant),
                "untrusted-issuer" => "https://untrusted.invalid/" + tenant + "/v2.0", _ => StaffAuthorization.Issuer(tenant)
            };
            var now = DateTime.UtcNow;
            var signed = new SecurityTokenDescriptor
            {
                Claims = claims, Issuer = issuer, Audience = scenario == "wrong-audience" ? SecondTenant : Client,
                NotBefore = now.AddMinutes(-20), IssuedAt = now.AddMinutes(-20), Expires = scenario == "expired" ? now.AddMinutes(-10) : now.AddMinutes(30),
                SigningCredentials = scenario == "unsigned" ? null : new SigningCredentials(
                    new RsaSecurityKey(scenario == "wrong-signature" ? _other : _rsa) { KeyId = "synthetic-key" },
                    scenario == "wrong-algorithm" ? SecurityAlgorithms.RsaSha512 : SecurityAlgorithms.RsaSha256)
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { id_token = new JsonWebTokenHandler().CreateToken(signed), access_token = "synthetic-access-token", token_type = "Bearer", expires_in = 1800 })
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _rsa.Dispose(); _other.Dispose(); }
            base.Dispose(disposing);
        }
    }

    private sealed class FixtureConfiguration(OpenIdConnectConfiguration configuration) : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel) => Task.FromResult(configuration);
    }
    private sealed class NoNetworkDocuments : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string address, CancellationToken cancel) => throw new InvalidOperationException("Authentication tests must not use network discovery.");
    }
}
