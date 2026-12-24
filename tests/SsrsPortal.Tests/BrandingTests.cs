using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SsrsPortal.Core;
using SsrsPortal.Mock;
using SsrsPortal.Services;

namespace SsrsPortal.Tests;

[TestClass]
public sealed class BrandingTests
{
    [TestMethod]
    [DataRow("https://dev.example/ReportServer", "https://dev.example/Reports/api/v2.0/")]
    [DataRow("https://training.example:8443/ReportServer/", "https://training.example:8443/Reports/api/v2.0/")]
    [DataRow("https://prod.example/ReportServer", "https://prod.example/Reports/api/v2.0/")]
    [DataRow("https://[::1]:9443/ReportServer", "https://[::1]:9443/Reports/api/v2.0/")]
    public void OnlyConfiguredHttpsOriginAndPortAreUsed(string reportServer, string prefix)
    {
        foreach (var key in new[] { "logo", "colors" })
        {
            Assert.AreEqual(prefix + "SafeGetSystemResourceContent(type='UniversalBrand',key='" + key + "')",
                SsrsBrandingService.ResourceUri(reportServer, key).AbsoluteUri);
        }
    }

    [TestMethod]
    [DataRow("http://host/ReportServer")]
    [DataRow("https://host/Reports")]
    [DataRow("https://user:secret@host/ReportServer")]
    [DataRow("https://host/ReportServer?url=https://evil.invalid")]
    [DataRow("https://host/ReportServer#fragment")]
    [DataRow("https://host/ReportServer/../../Reports")]
    public void EndpointValidationRemainsStrict(string value) =>
        Assert.ThrowsExactly<InvalidOperationException>(() => SsrsBrandingService.ResourceUri(value, "logo"));

    [TestMethod]
    public void ArbitraryResourceKeysAreRejected() => Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
        SsrsBrandingService.ResourceUri("https://host/ReportServer", "https://evil.invalid"));

    [TestMethod]
    public async Task ProductionTransportRetainsServiceIdentityAndRejectsRedirectsAndCookies()
    {
        await using var factory = new PortalFactory(new()
        {
            ["Portal:UseMock"] = "false", ["Portal:TestAuth"] = "false", ["Entra:ClientSecret"] = "synthetic-only"
        });
        var handler = Assert.IsExactInstanceOfType<HttpClientHandler>(factory.Services.GetRequiredService<HttpMessageHandler>());
        Assert.IsTrue(handler.UseDefaultCredentials);
        Assert.IsFalse(handler.AllowAutoRedirect);
        Assert.IsFalse(handler.UseCookies);
        Assert.AreEqual(DecompressionMethods.None, handler.AutomaticDecompression);
    }

    [TestMethod]
    public async Task RawBinaryPngAndJsonColorsPopulateCoherentSnapshotAndCache()
    {
        using var h = new BrandingHarness(SyntheticBranding.Dark);
        var first = await h.Service.RefreshAsync();
        Assert.AreSequenceEqual(SyntheticBranding.WideLogo, first.Logo);
        Assert.AreEqual("#183A53", first.Background); Assert.AreEqual("#FFFFFF", first.Foreground);
        Assert.IsFalse(first.Degraded);
        Assert.AreEqual(h.Clock.GetUtcNow() + TimeSpan.FromMinutes(10), first.RefreshAfter);
        for (var i = 0; i < 30; i++) { Assert.AreSame(first, h.Service.GetSnapshot()); }
        await h.Service.RefreshAsync();
        Assert.AreEqual(1, h.Mock.BrandingCalls["logo"]); Assert.AreEqual(1, h.Mock.BrandingCalls["colors"]);
        Assert.DoesNotContain("synthetic.invalid", first.Css);
    }

    [TestMethod]
    public async Task ODataBinaryEnvelopeSupportsStandardAndUrlSafeBase64()
    {
        var fixture = SyntheticBranding.Dark;
        using var h = new BrandingHarness(new SyntheticBranding(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { value = Convert.ToBase64String(fixture.Logo!).Replace('+', '-').Replace('/', '_').TrimEnd('=') })),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>
            { ["@odata.context"] = "https://internal.invalid/$metadata#Edm.Binary", ["value"] = Convert.ToBase64String(fixture.Colors!) })))
            { LogoContentType = "application/json" });
        var snapshot = await h.Service.RefreshAsync();
        Assert.AreSequenceEqual(fixture.Logo, snapshot.Logo); Assert.AreEqual("#183A53", snapshot.Background);
        Assert.DoesNotContain("internal.invalid", snapshot.Css);
    }

    [TestMethod]
    [DataRow("image/png")]
    [DataRow("application/octet-stream")]
    public async Task MimeDoesNotOverrideValidatedPngBytes(string mime)
    {
        using var h = new BrandingHarness(SyntheticBranding.Light with { LogoContentType = mime });
        Assert.IsNotNull((await h.Service.RefreshAsync()).Logo);
    }

    [TestMethod]
    public async Task ColdWaitersShareInitializationAndExpiredSnapshotsRemainImmediate()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var h = new BrandingHarness(SyntheticBranding.Dark with { Gate = gate.Task });
        var fallback = h.Service.GetSnapshot();
        Assert.IsNull(fallback.Logo);
        await h.Service.StartAsync(default);
        var pending = Enumerable.Range(0, 60).Select(_ => h.Service.GetInitialSnapshotAsync()).ToArray();
        foreach (var task in pending)
        {
            Assert.IsFalse(task.IsCompleted);
        }
        Assert.AreSame(fallback, h.Service.GetSnapshot());
        gate.SetResult();
        var snapshots = await Task.WhenAll(pending);
        foreach (var snapshot in snapshots)
        {
            Assert.AreSame(snapshots[0], snapshot);
        }
        foreach (var count in h.Mock.BrandingCalls.Values)
        {
            Assert.AreEqual(1, count);
        }
        h.Clock.Advance(TimeSpan.FromMinutes(10));
        h.Mock.Branding = SyntheticBranding.Light;
        Assert.AreSame(snapshots[0], await h.Service.GetInitialSnapshotAsync());
        var next = await h.Service.RefreshAsync();
        Assert.AreEqual("#E9DDAF", next.Background); Assert.AreNotEqual(snapshots[0].Version, next.Version);
        Assert.AreSequenceEqual(SyntheticBranding.CompactLogo, next.Logo);
        Assert.AreSame(snapshots[0], h.Service.Find(snapshots[0].Version));
        foreach (var count in h.Mock.BrandingCalls.Values)
        {
            Assert.AreEqual(2, count);
        }
    }

    [TestMethod]
    public async Task CancelingOneWaiterDoesNotCancelEnvironmentRefresh()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var h = new BrandingHarness(SyntheticBranding.Dark with { Gate = gate.Task });
        using var cancelled = new CancellationTokenSource();
        var pending = h.Service.GetInitialSnapshotAsync(cancelled.Token);
        cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        gate.SetResult();
        Assert.IsNotNull((await h.Service.RefreshAsync()).Logo);
        foreach (var count in h.Mock.BrandingCalls.Values)
        {
            Assert.AreEqual(1, count);
        }
    }

    [TestMethod]
    [DataRow(401)] [DataRow(403)] [DataRow(404)] [DataRow(500)] [DataRow(302)] [DataRow(204)]
    public async Task HttpFailuresOrAbsenceAreNegativeCached(int status)
    {
        using var h = new BrandingHarness(SyntheticBranding.Dark with { Status = (HttpStatusCode)status });
        var snapshot = await h.Service.RefreshAsync();
        Assert.IsNull(snapshot.Logo); Assert.IsNull(snapshot.Background);
        Assert.AreEqual(h.Clock.GetUtcNow() + TimeSpan.FromMinutes(1), snapshot.RefreshAfter);
        await h.Service.RefreshAsync();
        foreach (var count in h.Mock.BrandingCalls.Values)
        {
            Assert.AreEqual(1, count);
        }
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        h.Mock.Branding = SyntheticBranding.Light;
        Assert.IsNotNull((await h.Service.RefreshAsync()).Logo);
    }

    [TestMethod]
    public async Task TemporaryFailuresRetainLastGoodResourcesButConfirmedRemovalRestoresDefault()
    {
        using var h = new BrandingHarness(SyntheticBranding.Dark);
        var first = await h.Service.RefreshAsync();
        foreach (var fixture in new[] { SyntheticBranding.Malformed,
            SyntheticBranding.Dark with { Status = HttpStatusCode.ServiceUnavailable },
            SyntheticBranding.Dark with { Status = HttpStatusCode.NotFound },
            SyntheticBranding.Dark with { Status = HttpStatusCode.Unauthorized } })
        {
            h.Clock.Advance(TimeSpan.FromMinutes(10)); h.Mock.Branding = fixture;
            var retained = await h.Service.RefreshAsync();
            Assert.IsTrue(retained.Degraded); Assert.AreEqual(first.Version, retained.Version);
            Assert.AreSequenceEqual(first.Logo, retained.Logo); Assert.AreEqual(first.Background, retained.Background);
        }
        h.Clock.Advance(TimeSpan.FromMinutes(1)); h.Mock.Branding = SyntheticBranding.Missing;
        var removed = await h.Service.RefreshAsync();
        Assert.IsNull(removed.Logo); Assert.IsNull(removed.Background); Assert.IsFalse(removed.Degraded);
    }

    [TestMethod]
    [DataRow(true)] [DataRow(false)]
    public async Task LogoAndPaletteAreIndependent(bool logo)
    {
        using var h = new BrandingHarness(new(logo ? SyntheticBranding.WideLogo : null, logo ? null : SyntheticBranding.Dark.Colors));
        var snapshot = await h.Service.RefreshAsync();
        Assert.AreEqual(logo, snapshot.Logo is not null); Assert.AreEqual(!logo, snapshot.Background is not null);
    }

    [TestMethod]
    [DataRow("<html>Error</html>", "image/png")]
    [DataRow("<svg xmlns='http://www.w3.org/2000/svg'/>", "application/octet-stream")]
    [DataRow("not a PNG", "image/png")]
    [DataRow("{\"value\":\"https://evil.invalid/logo.png\"}", "application/json")]
    [DataRow("{\"value\":\"aGVsbG8=\",\"url\":\"https://evil.invalid\"}", "application/json")]
    public async Task UntrustedLogoDataNeverReachesSnapshot(string value, string mime)
    {
        using var h = new BrandingHarness(new(Encoding.UTF8.GetBytes(value), null) { LogoContentType = mime });
        Assert.IsNull((await h.Service.RefreshAsync()).Logo);
    }

    [TestMethod]
    [DataRow("text/html")] [DataRow("image/svg+xml")] [DataRow("text/css")]
    public async Task UnexpectedMimeIsRejectedEvenForOtherwiseValidPayload(string mime)
    {
        using var h = new BrandingHarness(SyntheticBranding.Dark with { LogoContentType = mime, ColorsContentType = mime });
        var snapshot = await h.Service.RefreshAsync(); Assert.IsNull(snapshot.Logo); Assert.IsNull(snapshot.Background);
    }

    [TestMethod]
    public async Task EncodedResponsesAndOversizedPngOrJsonAreRejected()
    {
        foreach (var fixture in new[]
        {
            SyntheticBranding.Dark with { ContentEncoding = "gzip" },
            new SyntheticBranding(new byte[SsrsBrandingService.MaxLogoBytes + 1], new byte[SsrsBrandingService.MaxColorsBytes * 2]),
        })
        {
            using var h = new BrandingHarness(fixture);
            var snapshot = await h.Service.RefreshAsync(); Assert.IsNull(snapshot.Logo); Assert.IsNull(snapshot.Background);
        }
    }

    [TestMethod]
    public void PngValidationChecksCrcDimensionsContainerAndDecodedPixels()
    {
        var valid = SyntheticBranding.WideLogo; Assert.IsTrue(PngValidation.Valid(valid));
        Assert.IsTrue(PngValidation.Valid(SyntheticBranding.CompactLogo));
        Assert.IsFalse(PngValidation.Valid(valid[..20])); Assert.IsFalse(PngValidation.Valid(valid.Concat(new byte[] { 0 }).ToArray()));
        var badCrc = valid.ToArray(); badCrc[40] ^= 1; Assert.IsFalse(PngValidation.Valid(badCrc));
        foreach (var width in new uint[] { 0, 4097, uint.MaxValue })
        {
            var huge = valid.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16, 4), width);
            BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(29, 4), PngValidation.Crc(huge.AsSpan(12, 17)));
            Assert.IsFalse(PngValidation.Valid(huge));
        }
        // A valid CRC cannot disguise a broken compressed IDAT stream.
        var damaged = valid.ToArray(); var offset = 8;
        while (!damaged.AsSpan(offset + 4, 4).SequenceEqual("IDAT"u8)) { offset += (int)BinaryPrimitives.ReadUInt32BigEndian(damaged.AsSpan(offset, 4)) + 12; }
        var size = (int)BinaryPrimitives.ReadUInt32BigEndian(damaged.AsSpan(offset, 4));
        damaged[offset + 8] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(damaged.AsSpan(offset + 8 + size, 4), PngValidation.Crc(damaged.AsSpan(offset + 4, size + 4)));
        Assert.IsFalse(PngValidation.Valid(damaged));
    }

    [TestMethod]
    [DataRow("#183a53", "#ffffff", "#FFFFFF")]
    [DataRow("#e9ddaf", "#213951", "#213951")]
    [DataRow("#808080", null, "#000000")]
    [DataRow("#FFFFFF", "#FFFFFF", "#000000")]
    [DataRow("#000000", "#111111", "#FFFFFF")]
    [DataRow("#183A53", "var(--evil)", "#FFFFFF")]
    public void PaletteUsesSecondaryAndAccessibleForeground(string background, string? supplied, string expected)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { @interface = new { secondary = background, secondaryContrast = supplied } });
        var palette = BrandingColors.Parse(bytes);
        Assert.AreEqual(background.ToUpperInvariant(), palette.Item1); Assert.AreEqual(expected, palette.Item2);
        Assert.IsTrue(BrandingColors.Contrast(palette.Item1!, palette.Item2!) >= 4.5);
    }

    [TestMethod]
    [DataRow("[]")] [DataRow("null")] [DataRow("{\"interface\":[]}")]
    [DataRow("{\"interface\":{\"secondary\":\"red\"}}")]
    [DataRow("{\"interface\":{\"secondary\":\"#fff\"}}")]
    [DataRow("{\"interface\":{\"secondary\":\"#GGGGGG\"}}")]
    [DataRow("{\"interface\":{\"secondary\":\"#112233;background:url(https://evil.invalid)\"}}")]
    [DataRow("{\"interface\":{\"secondary\":\"rgb(0,0,0)\"}}")]
    [DataRow("{\"interface\":{\"secondary\":\"#112233\",\"secondary\":\"#445566\"}}")]
    public void MalformedOrInjectedPaletteIsRejected(string json) =>
        Assert.ThrowsExactly<JsonException>(() => BrandingColors.Parse(Encoding.UTF8.GetBytes(json)));

    [TestMethod]
    public async Task AuthenticatedRoutesServeOnlyVersionPinnedValidatedResourcesWithExistingSecurityHeaders()
    {
        await using var factory = WithBranding(SyntheticBranding.Dark); using var user = await factory.Login();
        var service = factory.Services.GetRequiredService<SsrsBrandingService>();
        var snapshot = await service.RefreshAsync();
        var html = await user.Http.GetStringAsync(await user.Url());
        var doc = new HtmlParser().ParseDocument(html);
        var brand = doc.QuerySelector(".brand")!;
        Assert.AreEqual("/", brand.GetAttribute("href")); Assert.AreEqual("Staff reports", brand.GetAttribute("aria-label"));
        Assert.IsNotNull(brand.QuerySelector(".brand-fallback[hidden]"));
        Assert.AreEqual("", brand.QuerySelector("img")!.GetAttribute("alt"));
        Assert.IsNotNull(doc.QuerySelector(".breadcrumbs")); Assert.IsNotNull(doc.QuerySelector(".account form[action='/signout']"));
        var logoPath = brand.QuerySelector("img")!.GetAttribute("src")!;
        using var response = await user.Http.GetAsync(logoPath);
        Assert.AreEqual("image/png", response.Content.Headers.ContentType!.MediaType);
        Assert.AreSequenceEqual(snapshot.Logo, await response.Content.ReadAsByteArrayAsync());
        Assert.AreEqual("no-store", response.Headers.CacheControl!.ToString());
        Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("style-src 'self';", csp); Assert.DoesNotContain("unsafe-inline", csp);
        var cssPath = doc.QuerySelector("link[href$='theme.css']")!.GetAttribute("href")!;
        using var css = await user.Http.GetAsync(cssPath);
        Assert.AreEqual("text/css", css.Content.Headers.ContentType!.MediaType); Assert.AreEqual(snapshot.Css, await css.Content.ReadAsStringAsync());
        Assert.Contains("--ssrs-header-background:#183A53;", snapshot.Css);
        Assert.Contains("--ssrs-header-foreground:#FFFFFF;", snapshot.Css);
        Assert.MatchesRegex(@"^\.shell-header\{(?:--ssrs-header-[a-z-]+:#[0-9A-F]{6};)+\}\n$", snapshot.Css);
        Assert.DoesNotContain("synthetic.invalid", html);
        foreach (var path in new[] { "/branding/logo", "/branding/colors", "/branding/https://evil.invalid", "/branding/notaversion/theme.css", "/branding/" + snapshot.Version + "/anything" })
        { Assert.AreEqual(HttpStatusCode.NotFound, (await user.Http.GetAsync(path)).StatusCode); }
        using var anonymous = factory.Browser();
        Assert.AreEqual(HttpStatusCode.Found, (await anonymous.GetAsync(logoPath)).StatusCode);
        using var denied = await factory.Login("outsider");
        Assert.AreEqual(HttpStatusCode.Found, (await denied.Http.GetAsync(cssPath)).StatusCode);
        factory.Clock.Advance(TimeSpan.FromMinutes(10)); factory.Mock.Branding = SyntheticBranding.Light;
        var next = await service.RefreshAsync(); Assert.AreNotEqual(snapshot.Version, next.Version);
        Assert.AreSequenceEqual(snapshot.Logo, await user.Http.GetByteArrayAsync(logoPath));
        Assert.AreEqual(snapshot.Css, await user.Http.GetStringAsync(cssPath));
        Assert.AreSequenceEqual(next.Logo, await user.Http.GetByteArrayAsync("/branding/" + next.Version + "/logo.png"));
    }

    [TestMethod]
    public async Task MissingResourcesPreserveDefaultMarkupAndNeverExposeBrokenImage()
    {
        await using var factory = new PortalFactory(); using var user = await factory.Login();
        var service = factory.Services.GetRequiredService<SsrsBrandingService>(); await service.RefreshAsync();
        var doc = new HtmlParser().ParseDocument(await user.Http.GetStringAsync("/"));
        Assert.IsNull(doc.QuerySelector(".brand-logo")); Assert.IsNull(doc.QuerySelector(".brand-fallback[hidden]"));
        Assert.Contains("Staff reports", doc.QuerySelector(".brand")!.TextContent);
        Assert.IsNull(doc.QuerySelector("link[href$='theme.css']"));
        Assert.DoesNotContain(o => o.Operation.Contains("Brand", StringComparison.Ordinal), factory.Mock.Observations);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task PartialResourcesRenderIndependentlyThroughActualRazorLayout(bool logo, bool colors)
    {
        await using var factory = WithBranding(new(logo ? SyntheticBranding.WideLogo : null, colors ? SyntheticBranding.Dark.Colors : null));
        using var user = await factory.Login();
        var snapshot = await factory.Services.GetRequiredService<SsrsBrandingService>().RefreshAsync();
        var doc = new HtmlParser().ParseDocument(await user.Http.GetStringAsync("/"));
        Assert.AreEqual(logo, doc.QuerySelector(".brand-logo") is not null);
        Assert.AreEqual(logo, doc.QuerySelector(".brand-fallback[hidden]") is not null);
        Assert.AreEqual(colors, doc.QuerySelector("link[href$='theme.css']") is not null);
        using var image = await user.Http.GetAsync("/branding/" + snapshot.Version + "/logo.png");
        Assert.AreEqual(logo ? HttpStatusCode.OK : HttpStatusCode.NotFound, image.StatusCode);
        foreach (var count in factory.Mock.BrandingCalls.Values)
        {
            Assert.AreEqual(1, count);
        }
    }

    [TestMethod]
    public async Task VersionHistoryIsBoundedAndNoEndpointCanStartRemoteRequests()
    {
        using var h = new BrandingHarness(SyntheticBranding.Dark);
        var old = await h.Service.RefreshAsync();
        for (var i = 0; i < 5; i++)
        {
            h.Clock.Advance(TimeSpan.FromMinutes(10));
            h.Mock.Branding = new(null, Encoding.UTF8.GetBytes("{\"interface\":{\"secondary\":\"#12340" + i + "\"}}"));
            await h.Service.RefreshAsync();
        }
        Assert.IsNull(h.Service.Find(old.Version)); Assert.IsNull(h.Service.Find("https://evil.invalid"));
        var calls = h.Mock.BrandingCalls["logo"];
        h.Clock.Advance(TimeSpan.FromHours(1));
        Assert.IsNotNull(h.Service.Find((await h.Service.RefreshAsync()).Version));
        Assert.AreEqual(calls + 1, h.Mock.BrandingCalls["logo"]);
        foreach (var message in h.Logger.Messages)
        {
            Assert.DoesNotContain("synthetic.invalid", message);
        }
    }

    internal static PortalFactory WithBranding(SyntheticBranding fixture, TimeProvider? clock = null) =>
        new(configureServices: services =>
        {
            services.AddSingleton(new SyntheticSsrsHandler { Branding = fixture });
            if (clock is not null) { services.AddSingleton(clock); }
        });

    private sealed class BrandingHarness : IDisposable
    {
        public SyntheticSsrsHandler Mock { get; } = new();
        public Clock Clock { get; } = new();
        public CaptureLogger<SsrsBrandingService> Logger { get; } = new();
        public SsrsBrandingService Service { get; }
        private readonly HttpClient _client;
        private readonly TestLifetime _lifetime = new();
        public BrandingHarness(SyntheticBranding fixture)
        {
            Mock.Branding = fixture; _client = new HttpClient(Mock) { Timeout = Timeout.InfiniteTimeSpan };
            Service = new(_client, new PortalOptions { ReportServer = "https://synthetic.invalid/ReportServer" }, Clock, Logger, _lifetime);
        }
        public void Dispose() { _lifetime.StopApplication(); _client.Dispose(); _lifetime.Dispose(); }
    }

    internal sealed class TestLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => _stop.Token;
        public CancellationToken ApplicationStopped => _stop.Token;
        public void StopApplication() => _stop.Cancel();
        public void Dispose() => _stop.Dispose();
    }
}
