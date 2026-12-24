using System.Text.RegularExpressions;
using Clc.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using NLog;
using NLog.Layouts;
using NLog.Targets;
using NLog.Targets.Wrappers;
using SsrsPortal.Configuration;
using SsrsPortal.Core;
using SsrsPortal.Logging;
using SsrsPortal.Mock;
using SsrsPortal.Soap;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace SsrsPortal.Tests;

[TestClass]
[DoNotParallelize] // Actual stderr capture must exclude concurrent tests.
public sealed class FileLoggingTests
{
    [TestMethod]
    public async Task ILoggerWritesCategoryTemplatePropertiesScopesAndFullExceptionChainOnce()
    {
        await using var host = new PortalFactory();
        using var browser = host.Browser();
        var logger = Logger(host);
        using (logger.BeginScope(new Dictionary<string, object?> { ["Trace"] = "trace-sentinel", ["ReportPath"] = "/Polaris/Holds Ratio" }))
        using (logger.BeginScope("named-scope"))
        {
            logger.LogError(ThrownException(), "Execution diagnostic sentinel {Operation}; duration {DurationMs}.", "Render", 1842);
        }
        var text = Read(host);
        foreach (var expected in new[] { "SsrsPortal.LoggingProbe", "[ERROR]", "trace-sentinel", "/Polaris/Holds Ratio", "Render", "\"DurationMs\":1842", "{Operation}", "named-scope", "outer exception sentinel", "inner exception sentinel", nameof(ThrowRoot), "InvalidOperationException", "Inner exception" })
        {
            Assert.Contains(expected, text);
        }
        Assert.ContainsSingle(Regex.Matches(text, "Message=Execution diagnostic sentinel"));
        Assert.MatchesRegex(@"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2} \[ERROR\]", text);
    }

    [TestMethod]
    public async Task DefaultLevelsCaptureApplicationDebugAndSuppressFrameworkInformation()
    {
        await using var host = new PortalFactory(); using var browser = host.Browser();
        var factory = host.Services.GetRequiredService<ILoggerFactory>();
        factory.CreateLogger("SsrsPortal.Probe").LogDebug("application debug sentinel");
        factory.CreateLogger("Microsoft.AspNetCore.Probe").LogInformation("framework information sentinel");
        factory.CreateLogger("Microsoft.AspNetCore.Probe").LogWarning("framework warning sentinel");
        factory.CreateLogger("System.Net.Http.HttpClient.Probe").LogInformation("http information sentinel");
        var text = Read(host);
        Assert.Contains("application debug sentinel", text); Assert.Contains("framework warning sentinel", text);
        Assert.DoesNotContain("framework information sentinel", text); Assert.DoesNotContain("http information sentinel", text);
    }

    [TestMethod]
    public async Task ExternalFileControlsLevelsAndRetentionAndCannotBeOverriddenByHostSettings()
    {
        await using var host = new PortalFactory(new()
        {
            ["Logging:LogLevel:SsrsPortal"] = "Warning", ["Logging:File:RetentionDays"] = "7"
        }, hostSettings: new() { ["Logging:LogLevel:SsrsPortal"] = "Trace", ["Logging:File:RetentionDays"] = "1" });
        var directory = DirectoryFor(host);
        Directory.CreateDirectory(directory);
        var retained = Path.Combine(directory, DailyFileName(DateTime.Today.AddDays(-5)));
        var expired = Path.Combine(directory, DailyFileName(DateTime.Today.AddDays(-8)));
        File.WriteAllText(retained, "recent");
        File.WriteAllText(expired, "expired");
        using var browser = host.Browser();
        var logger = Logger(host); logger.LogDebug("filtered debug sentinel"); logger.LogWarning("retained warning sentinel");
        var text = Read(host);
        Assert.DoesNotContain("filtered debug sentinel", text); Assert.Contains("retained warning sentinel", text);
        Assert.IsTrue(File.Exists(retained));
        Assert.IsFalse(File.Exists(expired));
    }

    [TestMethod]
    public void ProductionDirectoryUsesCommonApplicationDataWithConfigAndLogsAsSiblings()
    {
        var paths = ClcApplicationPaths.Resolve(Program.ApplicationDirectoryName);
        var expected = Path.Combine(paths.ApplicationDataDirectory, "Logs");
        Assert.AreEqual(expected, ApplicationLogging.ConventionalDirectory);
        Assert.AreEqual(paths.ConfigurationFilePath, ExternalConfigurationLoader.ConventionalPath);
        Assert.AreEqual(paths.ApplicationDataDirectory, Path.GetDirectoryName(Path.GetDirectoryName(ExternalConfigurationLoader.ConventionalPath)));
    }

    [TestMethod]
    public async Task FilesAreCreatedInFixtureDirectoryAndSurviveHostShutdownWithLifecycleEvents()
    {
        using var configuration = new TestConfigurationFile();
        var directory = Path.Combine(Path.GetDirectoryName(configuration.Path)!, "Logs");
        Assert.IsFalse(Directory.Exists(directory));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", Args = ["--SsrsPortal:TestConfigurationFile", configuration.Path] });
        using var output = new StderrCapture();
        using var logging = ApplicationLogging.Create(builder);
        Assert.IsFalse(Directory.Exists(directory));
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        builder.Services.AddHostedService<DisposalLoggingService>();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        await using (var app = builder.Build())
        {
            logging.ObserveLifetime(app);
            await app.StartAsync();
            app.Logger.LogWarning("survives shutdown sentinel");
            await app.StopAsync();
        }
        logging.Dispose();
        var text = ReadDirectory(directory);
        Assert.Contains("Application bootstrap started", output.ToString()); Assert.DoesNotContain("Application bootstrap started", text);
        Assert.Contains("Application started", text); Assert.Contains("SERVICE_STOP_SENTINEL", text); Assert.Contains("SERVICE_DISPOSAL_SENTINEL", text);
        Assert.Contains("Application stopping", text); Assert.Contains("Application stopped", text); Assert.Contains("survives shutdown sentinel", text);
        Assert.IsTrue(File.Exists(Path.Combine(directory, ".clc-logging-writer.lock")));
        foreach (var path in Directory.GetFiles(directory))
        {
            if (Path.GetFileName(path) != ".clc-logging-writer.lock")
            {
                Assert.MatchesRegex(@"^\d{4}-\d{2}-\d{2}\.log$", Path.GetFileName(path));
            }
        }
        // Closed handles permit deletion, as required by fixture cleanup and recycling.
        foreach (var path in Directory.GetFiles(directory)) { using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
    }

    [TestMethod]
    [DataRow("Logging:File:Rotation", "Hourly")]
    [DataRow("Logging:File:Rotation", "Daily")]
    [DataRow("Logging:File:MaxArchiveFiles", "17")]
    [DataRow("Logging:File:MaxArchiveFiles", "0")]
    [DataRow("Logging:File:MaxArchiveFiles", "10001")]
    [DataRow("Logging:File:MaxArchiveFiles", "1.5")]
    [DataRow("Logging:File:MaxArchiveFiles", "SECRET_ARCHIVE_SENTINEL")]
    [DataRow("Logging:File:RetentionDays", "-1")]
    [DataRow("Logging:File:RetentionDays", "0")]
    [DataRow("Logging:File:RetentionDays", "3651")]
    [DataRow("Logging:File:MaxFileSizeBytes", "52428800")]
    [DataRow("Logging:File:MaxFileSizeBytes", "0")]
    [DataRow("Logging:File:MaxFileSizeBytes", "-100")]
    [DataRow("Logging:File:MaxFileSizeBytes", "1073741825")]
    [DataRow("Logging:File:MaxFileSizeBytes", "SECRET_SIZE_SENTINEL")]
    [DataRow("Logging:File:Enabled", "SECRET_BOOLEAN_SENTINEL")]
    [DataRow("Logging:File:Path", "SECRET_PATH_SENTINEL")]
    [DataRow("Logging:LogLevel:SsrsPortal", "SECRET_LEVEL_SENTINEL")]
    [DataRow("Logging:LogLevel:SsrsPortal", "1")]
    public async Task InvalidOptionsFailStartupSafelyAndAreCapturedByBootstrap(string key, string value)
    {
        using var output = new StderrCapture();
        await using var host = new PortalFactory(new() { [key] = value });
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        Assert.IsNull(exception.InnerException);
        var text = output.ToString();
        Assert.IsFalse(Directory.Exists(DirectoryFor(host)));
        Assert.Contains("Application startup or hosting failed", text); Assert.Contains("Logging", text);
        Assert.DoesNotContain("SECRET_", text + exception);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BootstrapRecordsMissingOrMalformedConfigurationWithoutEchoingSecrets(bool malformed)
    {
        using var output = new StderrCapture();
        await using var host = new PortalFactory();
        if (malformed) { File.WriteAllText(host.ConfigurationFile.Path, "{\"ClientSecret\":\"SECRET_JSON_SENTINEL\",SECRET_PARSE_SENTINEL}"); }
        else { File.Delete(host.ConfigurationFile.Path); }
        Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        var text = output.ToString();
        Assert.IsFalse(Directory.Exists(DirectoryFor(host)));
        Assert.Contains("Application bootstrap started", text); Assert.Contains("Application startup or hosting failed", text);
        Assert.Contains(malformed ? "invalid JSON" : "configuration file is missing", text);
        Assert.DoesNotContain("SECRET_", text);
        Assert.ContainsSingle(Regex.Matches(text, "Message=Application startup or hosting failed"));
    }

    [TestMethod]
    public void UnwritableLogDestinationFailsExplicitlyAndHasSafeProcessFallback()
    {
        using var fixture = new TestConfigurationFile();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs"), "collision");
        using var logging = CreateLogging(fixture, verify: false);
        var exception = Assert.ThrowsExactly<InvalidOperationException>(logging.VerifyFileLogging);
        using var output = new StringWriter(); ApplicationLogging.Fallback(exception, output);
        Assert.Contains("Logs", exception.Message); Assert.Contains("permissions", output.ToString());
        Assert.DoesNotContain("ClientSecret", output.ToString());
    }

    [TestMethod]
    public async Task UnreadableConfigurationIsLoggedBeforeNormalInitialization()
    {
        using var output = new StderrCapture();
        await using var host = new PortalFactory(new() { ["Entra:ClientSecret"] = "UNREADABLE_SECRET_SENTINEL" });
        using (var locked = File.Open(host.ConfigurationFile.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
            var text = output.ToString();
            Assert.IsFalse(Directory.Exists(DirectoryFor(host)));
            Assert.Contains("configuration file cannot be read", text); Assert.DoesNotContain("UNREADABLE_SECRET_SENTINEL", text);
        }
    }

    [TestMethod]
    public async Task HostingStartupFailureRetainsExceptionOnceAndFiltersCredentials()
    {
        using var output = new StderrCapture();
        await using var host = new PortalFactory(configureServices: services => services.AddHostedService<FailingStartupService>());
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        var text = ReadDirectory(DirectoryFor(host));
        Assert.Contains("Application startup or hosting failed", text); Assert.Contains(nameof(FailingStartupService), text);
        Assert.ContainsSingle(Regex.Matches(text, "InvalidOperationException: dependency initialization sentinel"));
        Assert.DoesNotContain("DEPENDENCY_PASSWORD_SENTINEL", text + exception + output);
    }

    [TestMethod]
    public void RuntimeWriteFailureUsesSafeFallbackAndRecoversWithoutRestart()
    {
        using var fixture = new TestConfigurationFile(); using var output = new StderrCapture();
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs");
        using var logging = CreateLogging(fixture);
        var target = logging.Factory.Configuration!.FindTargetByName<FileTarget>("file")!;
        var original = target.FileName;
        var blocked = Path.Combine(directory, "blocked"); Directory.CreateDirectory(blocked);
        target.FileName = Layout.FromLiteral(blocked);
        logging.Factory.GetLogger("SsrsPortal.Fallback").Error(new Exception("Useful failure Password=RUNTIME_SECRET_SENTINEL"), "Runtime fallback sentinel");
        logging.Flush();
        Assert.Contains("Message=Runtime fallback sentinel", output.ToString()); Assert.Contains("Useful failure", output.ToString());
        Assert.DoesNotContain("Runtime fallback sentinel", ReadDirectory(directory));
        Assert.DoesNotContain("RUNTIME_SECRET_SENTINEL", output.ToString());
        target.FileName = original;
        logging.Factory.GetLogger("SsrsPortal.Fallback").Warn("FILE_RECOVERED_SENTINEL"); logging.Flush();
        Assert.Contains("FILE_RECOVERED_SENTINEL", ReadDirectory(directory));
        Assert.DoesNotContain("FILE_RECOVERED_SENTINEL", output.ToString());
    }

    [TestMethod]
    public void RequestCookiesAuthorizationAntiforgeryAndOidcCodesAreFilteredEvenWithoutLabels()
    {
        using var fixture = new TestConfigurationFile();
        var context = new DefaultHttpContext { TraceIdentifier = "HTTP_TRACE_SENTINEL" };
        context.Request.Path = "/signin-oidc";
        context.Request.Headers.Cookie = "__Host-Portal=COOKIE_SECRET_SENTINEL";
        context.Request.Headers.Authorization = "Bearer HEADER_SECRET_SENTINEL";
        context.Request.Headers["RequestVerificationToken"] = "CSRF_SECRET_SENTINEL";
        context.Request.QueryString = new QueryString("?code=OIDC_CODE_SENTINEL&state=OIDC_STATE_SENTINEL");
        var accessor = new HttpContextAccessor { HttpContext = context };
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs");
        try
        {
            using var logging = CreateLogging(fixture, accessor);
            logging.Factory.GetLogger("SsrsPortal.RequestProbe").Error(new Exception("Useful context COOKIE_SECRET_SENTINEL HEADER_SECRET_SENTINEL CSRF_SECRET_SENTINEL OIDC_CODE_SENTINEL OIDC_STATE_SENTINEL"), "Request diagnostic");
            logging.Flush();
            var text = ReadDirectory(directory);
            foreach (var secret in new[] { "COOKIE_SECRET_SENTINEL", "HEADER_SECRET_SENTINEL", "CSRF_SECRET_SENTINEL", "OIDC_CODE_SENTINEL", "OIDC_STATE_SENTINEL" }) { Assert.DoesNotContain(secret, text); }
            Assert.Contains("Useful context", text); Assert.Contains("HTTP_TRACE_SENTINEL", text);
        }
        finally { accessor.HttpContext = null; }
    }

    [TestMethod]
    public async Task DisablingFileOutputUsesSafeStderrWithoutCreatingPersistentFiles()
    {
        using var output = new StderrCapture();
        await using var host = new PortalFactory(new() { ["Logging:File:Enabled"] = "false" }); using var browser = host.Browser();
        Logger(host).LogWarning("disabled file output sentinel");
        Logging(host).Flush();
        var text = output.ToString();
        Assert.Contains("Application bootstrap started", text); Assert.Contains("disabled file output sentinel", text);
        Assert.Contains("Persistent file logging disabled", text); Assert.IsFalse(Directory.Exists(DirectoryFor(host)));
    }

    [TestMethod]
    [DataRow("ClientSecret")]
    [DataRow("Password")]
    [DataRow("access_token")]
    [DataRow("refresh_token")]
    [DataRow("id_token")]
    [DataRow("Cookie")]
    [DataRow("AuthenticationCookie")]
    [DataRow("ClientAssertion")]
    [DataRow("CodeVerifier")]
    [DataRow("Authorization")]
    [DataRow("RequestVerificationToken")]
    [DataRow("__RequestVerificationToken")]
    [DataRow("AntiforgeryToken")]
    public async Task AuthenticationSecretsAreRemovedFromPropertiesTemplatesScopesAndRawExceptions(string key)
    {
        const string secret = "AUTHENTICATION_SECRET_SENTINEL";
        await using var host = new PortalFactory(); using var browser = host.Browser();
        var logger = Logger(host);
        using (logger.BeginScope(new Dictionary<string, object?> { [key] = secret, ["ReportPath"] = "/Training/Useful Report" }))
        {
            var exception = new InvalidOperationException("Useful SQL and fault context; " + key + "=" + secret, new Exception("Bearer BEARER_SECRET_SENTINEL"));
            logger.LogError(exception, "Useful operation {" + key + "}; report {ReportPath}.", secret, "/Training/Useful Report");
        }
        var text = Read(host);
        Assert.DoesNotContain(secret, text); Assert.DoesNotContain("BEARER_SECRET_SENTINEL", text);
        Assert.Contains("Useful SQL and fault context", text); Assert.Contains("/Training/Useful Report", text); Assert.Contains("[redacted]", text);
    }

    [TestMethod]
    public async Task ConfiguredSecretAndNestedAuthenticationPropertiesCannotBypassFiltering()
    {
        await using var host = new PortalFactory(new() { ["Entra:ClientSecret"] = "CONFIGURED_SECRET_SENTINEL" }); using var browser = host.Browser();
        Logger(host).LogError(new Exception("Useful root CONFIGURED_SECRET_SENTINEL"), "Useful nested context {Context}",
            new Dictionary<string, object?> { ["Operation"] = "Render", ["Credentials"] = new Dictionary<string, object?> { ["Password"] = "NESTED_SECRET_SENTINEL" } });
        var text = Read(host);
        Assert.DoesNotContain("CONFIGURED_SECRET_SENTINEL", text); Assert.DoesNotContain("NESTED_SECRET_SENTINEL", text); Assert.Contains("Render", text);
    }

    [TestMethod]
    public async Task ProtocolTraceSettingsCannotEnableRawAuthenticationProtocolDiagnostics()
    {
        await using var host = new PortalFactory(new() { ["Logging:LogLevel:Microsoft.AspNetCore.Authentication"] = "Trace" }); using var browser = host.Browser();
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectHandler").LogDebug("RAW_PROTOCOL_SENTINEL");
        Assert.DoesNotContain("RAW_PROTOCOL_SENTINEL", Read(host));
    }

    [TestMethod]
    public async Task ProtocolSecurityFloorStillHonorsStricterExternalLevels()
    {
        await using var host = new PortalFactory(new() { ["Logging:LogLevel:Microsoft.AspNetCore.Authentication"] = "Error" }); using var browser = host.Browser();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.AspNetCore.Authentication.Probe");
        logger.LogWarning("FILTERED_PROTOCOL_WARNING_SENTINEL"); logger.LogError("RETAINED_PROTOCOL_ERROR_SENTINEL");
        var text = Read(host);
        Assert.DoesNotContain("FILTERED_PROTOCOL_WARNING_SENTINEL", text); Assert.Contains("RETAINED_PROTOCOL_ERROR_SENTINEL", text);
    }

    [TestMethod]
    public async Task ApplicationSignInAndTenantRoleRejectionsAreUsefulWithoutAuthenticationSecrets()
    {
        await using var host = new PortalFactory(); using var accepted = await host.Login(); using var rejected = await host.Login("unknown-tenant");
        var text = Read(host);
        Assert.Contains("Application sign-in completed", text); Assert.Contains("Application sign-in rejected", text);
        Assert.Contains("00000000-0000-0000-0000-000000000099", text); Assert.Contains("TenantApproved", text); Assert.Contains("HasRole", text);
    }

    [TestMethod]
    public async Task DebugLogsContainSoapFaultsReportParametersAndRequestReferenceWithoutBrowserDetails()
    {
        await using var host = new PortalFactory(); using var user = await host.Login();
        var id = await user.Id();
        var input = Harness.Inputs(); input.Values!["note"] = ["REPORT_PARAMETER_SENTINEL"];
        using (var response = await user.Post("/api/reports/" + id + "/run", input)) { response.EnsureSuccessStatusCode(); }
        host.Mock.Failure = MockFailure.Fault; host.Mock.FailOperation = "GetItemParameters";
        using var failed = await user.Post("/api/reports/" + id + "/parameters", input);
        var json = await failed.Content.ReadAsStringAsync();
        var text = Read(host);
        Assert.Contains("REPORT_PARAMETER_SENTINEL", text); Assert.Contains("ReportPath", text); Assert.Contains("GetItemParameters", text);
        Assert.Contains("faultstring", text); Assert.Contains("private SQL", text); Assert.Contains("ReportService2010.asmx", text);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        Assert.Contains(document.RootElement.GetProperty("trace").GetString()!, text);
        Assert.DoesNotContain("private SQL", json); Assert.DoesNotContain("Demonstration row", text);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InteractionPrivacySuppressesFaultsAndExceptionChainsInPersistentLogs(bool explicitDiagnostics)
    {
        await using var host = new PortalFactory(new() { ["Portal:Diagnostics:Enabled"] = explicitDiagnostics.ToString() });
        using var browser = host.Browser();
        var failure = FailureDiagnostics.Attach(new InvalidOperationException("PRIVATE_EXECUTION_SENTINEL",
            new Exception("PRIVATE_REPORT_VALUE_SENTINEL")),
            new SoapDiagnostic("ToggleItem", "https://synthetic.invalid/ReportServer/ReportExecution2005.asmx", "interaction-soap-reference")
            {
                SuppressContent = true, HttpStatus = 500, Failure = "soap-fault",
                FaultMessage = "PRIVATE_TOGGLE_SENTINEL", FaultXml = "<fault>PRIVATE_REPORT_VALUE_SENTINEL</fault>"
            });
        FailureDiagnostics.Log(Logger(host), host.Services.GetRequiredService<PortalOptions>(), failure, "service", "interaction-request-reference");
        var text = Read(host);
        Assert.Contains("ToggleItem", text); Assert.Contains("interaction-soap-reference", text);
        Assert.Contains("interaction-request-reference", text); Assert.Contains("HTTP Status: 500", text);
        Assert.Contains("Exception content omitted for report interaction privacy.", text);
        foreach (var value in new[] { "PRIVATE_EXECUTION_SENTINEL", "PRIVATE_REPORT_VALUE_SENTINEL", "PRIVATE_TOGGLE_SENTINEL", "<fault>" })
        {
            Assert.DoesNotContain(value, text);
        }
    }

    [TestMethod]
    public async Task VeryLargeDiagnosticsAndArraysAreBoundedWithExplicitTruncation()
    {
        await using var host = new PortalFactory(); using var browser = host.Browser();
        Logger(host).LogError(new Exception(new string('x', 300000) + "END_EXCEPTION_SENTINEL"), "Large {Payload}; values {Values}", new string('y', 300000), Enumerable.Range(0, 10000).ToArray());
        var text = Read(host);
        Assert.Contains("[truncated]", text); Assert.DoesNotContain("END_EXCEPTION_SENTINEL", text);
        Assert.IsTrue(text.Length < SafeLogLayout.MaximumEventCharacters + 16000);
    }

    [TestMethod]
    public void AggregateExceptionsCannotExpandEveryChildBeforeApplyingDiagnosticLimits()
    {
        using var fixture = new TestConfigurationFile();
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs");
        using var logging = CreateLogging(fixture);
        var children = Enumerable.Range(0, 1000).Select(_ => new CountingMessageException()).ToArray();
        logging.Factory.GetLogger("SsrsPortal.AggregateProbe").Error(new AggregateException("Bounded aggregate diagnostic", children), "Aggregate failure sentinel");
        logging.Flush();
        var text = ReadDirectory(directory);
        Assert.Contains("Aggregate failure sentinel", text); Assert.Contains("AggregateException", text); Assert.Contains("[truncated]", text);
        Assert.IsTrue(children.Sum(child => child.MessageReads) <= 16, "Formatting must not evaluate messages for children beyond the 16-child limit.");
    }

    [TestMethod]
    public void DeepAggregateMessagesCannotBypassTheExceptionDepthLimit()
    {
        var leaf = new CountingMessageException();
        Exception graph = leaf;
        for (var depth = 0; depth < 1000; depth++) { graph = new AggregateException("Nested aggregate", graph); }
        var text = FailureDiagnostics.ExceptionText(graph, 65536);
        Assert.Contains("AggregateException", text); Assert.Contains("[truncated]", text);
        Assert.AreEqual(0, leaf.MessageReads); Assert.IsTrue(text.Length <= 65536);
        var ordinary = FailureDiagnostics.ExceptionText(new AggregateException("Useful ordinary aggregate context", new InvalidOperationException("Useful ordinary cause")), 65536);
        Assert.Contains("Useful ordinary aggregate context", ordinary); Assert.Contains("Useful ordinary cause", ordinary);
    }

    [TestMethod]
    public async Task ConcurrentHostsStayIsolatedAndDisposingOneDoesNotStopTheOther()
    {
        var first = new PortalFactory(); var second = new PortalFactory();
        var firstDirectory = DirectoryFor(first); var secondDirectory = DirectoryFor(second);
        try
        {
            await Task.WhenAll(Task.Run(() => { using var browser = first.Browser(); Logger(first).LogWarning("FIRST_HOST_SENTINEL"); }),
                Task.Run(() => { using var browser = second.Browser(); Logger(second).LogWarning("SECOND_HOST_SENTINEL"); }));
            var firstText = Read(first); var secondText = Read(second);
            Assert.Contains("FIRST_HOST_SENTINEL", firstText); Assert.DoesNotContain("SECOND_HOST_SENTINEL", firstText);
            Assert.Contains("SECOND_HOST_SENTINEL", secondText); Assert.DoesNotContain("FIRST_HOST_SENTINEL", secondText);
            await first.DisposeAsync();
            Logger(second).LogWarning("SECOND_HOST_AFTER_DISPOSE_SENTINEL");
            Assert.Contains("SECOND_HOST_AFTER_DISPOSE_SENTINEL", Read(second));
        }
        finally { await first.DisposeAsync(); await second.DisposeAsync(); }
        Assert.IsFalse(Directory.Exists(firstDirectory)); Assert.IsFalse(Directory.Exists(secondDirectory));
    }

    private static string DailyFileName(DateTime date) =>
        date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log";

    [TestMethod]
    public void DailyFilesUseEventDateAndAppendAcrossRestartWithoutSizeRotation()
    {
        using var fixture = new TestConfigurationFile();
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs");
        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);
        using (var logging = CreateLogging(fixture))
        {
            var logger = logging.Factory.GetLogger("SsrsPortal.Rotation");
            logger.Log(new LogEventInfo(NLog.LogLevel.Info, logger.Name, "YESTERDAY_SENTINEL") { TimeStamp = yesterday });
            Assert.AreEqual(0, logging.Factory.Configuration!.FindTargetByName<FileTarget>("file")!.ArchiveAboveSize);
            for (var i = 0; i < 12; i++)
            {
                logger.Info("ROLLOVER_{0:D2} {1}", i, new string('x', 600));
                logging.Flush();
            }
        }
        Assert.Contains("YESTERDAY_SENTINEL", File.ReadAllText(Path.Combine(directory, DailyFileName(yesterday))));
        using (var logging = CreateLogging(fixture)) { logging.Factory.GetLogger("SsrsPortal.Rotation").Info("AFTER_RECYCLE_SENTINEL"); }
        var current = File.ReadAllText(Path.Combine(directory, DailyFileName(today)));
        Assert.DoesNotContain("YESTERDAY_SENTINEL", current);
        for (var i = 0; i < 12; i++) { Assert.ContainsSingle(Regex.Matches(current, "ROLLOVER_" + i.ToString("D2"))); }
        Assert.Contains("AFTER_RECYCLE_SENTINEL", current);
        Assert.AreEqual(2, Directory.GetFiles(directory, "*.log").Length);
    }

    [TestMethod]
    public void DefaultRetentionUsesFilenameDatesAndLeavesLegacyAndNumberedLogsAlone()
    {
        using var fixture = new TestConfigurationFile();
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs");
        Directory.CreateDirectory(directory);
        var today = DateTime.Today;
        var expired = Path.Combine(directory, DailyFileName(today.AddDays(-31)));
        File.WriteAllText(expired, "expired");
        string[] preserved = [DailyFileName(today.AddDays(-30)), "ssrs-web-2000-01-01.log", "ssrs-web-2000-01-01.001.log", "2000-01-01.001.log"];
        foreach (var name in preserved)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, "preserved");
            File.SetLastWriteTime(path, today.AddDays(-45));
        }
        using (var logging = CreateLogging(fixture)) { logging.Factory.GetLogger("SsrsPortal.Retention").Info("CURRENT_SENTINEL"); }
        Assert.IsFalse(File.Exists(expired));
        foreach (var name in preserved)
        {
            Assert.AreEqual("preserved", File.ReadAllText(Path.Combine(directory, name)));
        }
        Assert.Contains("CURRENT_SENTINEL", ReadDirectory(directory));
    }

    [TestMethod]
    public void BootstrapCannotDeleteFilesBeforeReadingAnOperatorsLongerRetention()
    {
        using var fixture = new TestConfigurationFile(new() { ["Logging:File:RetentionDays"] = "90" });
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs"); Directory.CreateDirectory(directory);
        var older = Path.Combine(directory, DailyFileName(DateTime.Today.AddDays(-45)));
        File.WriteAllText(older, "RETAIN_LONGER_SENTINEL"); File.SetLastWriteTime(older, DateTime.Now.AddDays(-45)); File.SetCreationTime(older, DateTime.Now.AddDays(-45));
        var builder = LoggingBuilder(fixture);
        using var logging = ApplicationLogging.Create(builder);
        Assert.IsTrue(File.Exists(older));
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        Assert.IsTrue(File.Exists(older));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("{}")]
    [DataRow("true")]
    [DataRow("123")]
    [DataRow("\"SECRET_FILE_SHAPE_SENTINEL\"")]
    [DataRow("{\"Enabled\":[]}")]
    [DataRow("{\"RetentionDays\":{\"nested\":1}}")]
    [DataRow("{\"MaxArchiveFiles\":null}")]
    public async Task MalformedFileOptionsObjectsFailWithoutFallbackToDefaults(string json)
    {
        await using var host = new PortalFactory();
        host.ConfigurationFile.Document["Logging"] = System.Text.Json.Nodes.JsonNode.Parse("{\"File\":" + json + "}"); host.ConfigurationFile.Save();
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        Assert.Contains("Logging:File", exception.Message);
        Assert.DoesNotContain("SECRET_", exception.ToString());
    }

    [TestMethod]
    public async Task CredentialCollectionsAndSecretsAtTruncationBoundariesRemainFiltered()
    {
        const string secret = "TRUNCATION_SECRET_SENTINEL";
        await using var host = new PortalFactory(new() { ["Entra:ClientSecret"] = secret }); using var browser = host.Browser();
        var logger = Logger(host);
        using (logger.BeginScope(new Dictionary<string, object?> { ["Cookie"] = new[] { "COLLECTION_COOKIE_SENTINEL" } }))
        {
            logger.LogError(new Exception(new string('x', 65520) + secret), "Cookie context {Cookie}; useful {Context}",
                new Microsoft.Extensions.Primitives.StringValues("COLLECTION_COOKIE_SENTINEL"), new string('y', 8180) + secret);
        }
        var text = Read(host);
        Assert.DoesNotContain("COLLECTION_COOKIE_SENTINEL", text); Assert.DoesNotContain("TRUNCATION_", text);
        Assert.Contains("[truncated]", text);
    }

    [TestMethod]
    public void OverlappingWriterCannotPassReadinessUntilFirstWriterCloses()
    {
        using var stderr = new StderrCapture();
        using var fixture = new TestConfigurationFile();
        using var first = CreateLogging(fixture);
        using var next = CreateLogging(fixture, verify: false);
        var original = ReadDirectory(first.DirectoryPath);
        Assert.ThrowsExactly<InvalidOperationException>(next.VerifyFileLogging);
        Assert.Contains("logging-ready-", stderr.ToString());
        Assert.AreEqual(original, ReadDirectory(first.DirectoryPath));
        first.Dispose();
        next.VerifyFileLogging();
        Assert.AreEqual(2, Regex.Matches(ReadDirectory(next.DirectoryPath), "Message=Persistent file logging configured/verified").Count);
    }

    [TestMethod]
    public void NativeReadinessBypassesMicrosoftNoneAndChecksANewMarkerOnEachAttempt()
    {
        using var fixture = new TestConfigurationFile(new() { ["Logging:LogLevel:Default"] = "None", ["Logging:LogLevel:SsrsPortal"] = "None" });
        using var logging = CreateLogging(fixture);
        var first = ReadDirectory(logging.DirectoryPath);
        Assert.Contains("Persistent file logging configured/verified", first);
        var target = logging.Factory.Configuration!.FindTargetByName<FileTarget>("file")!;
        var blocked = Path.Combine(logging.DirectoryPath, "blocked"); Directory.CreateDirectory(blocked);
        target.FileName = Layout.FromLiteral(blocked);
        using var stderr = new StderrCapture();
        var error = Assert.ThrowsExactly<InvalidOperationException>(logging.VerifyFileLogging);
        Assert.IsNull(error.InnerException); Assert.Contains("Startup stopped", error.Message);
        Assert.Contains("logging-ready-", stderr.ToString());
        Assert.AreEqual(first, ReadDirectory(logging.DirectoryPath)); // The previous marker cannot satisfy a later probe.
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CurrentFileCollisionOrExclusiveLockPreventsReadiness(bool locked)
    {
        using var fixture = new TestConfigurationFile();
        var directory = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, DailyFileName(DateTime.Today));
        if (!locked) { Directory.CreateDirectory(path); }
        using var lease = locked ? new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None) : null;
        using var logging = CreateLogging(fixture, verify: false);
        var error = Assert.ThrowsExactly<InvalidOperationException>(logging.VerifyFileLogging);
        Assert.IsNull(error.InnerException); Assert.Contains("permissions, file locks", error.Message);
    }

    [TestMethod]
    public async Task FailedPersistentReadinessNeverStartsHostedServicesOrServesThePortal()
    {
        var service = new StartupWitness();
        await using var host = new PortalFactory(configureServices: services => services.AddSingleton<IHostedService>(service));
        File.WriteAllText(DirectoryFor(host), "Logs collision");
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        Assert.Contains("Persistent file logging cannot write", error.Message);
        Assert.IsFalse(service.Started);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AsyncQueueCapturesRequestAndScopeSecretsOnTheProducingThreadForFileAndFallback(bool fallback)
    {
        using var stderr = new StderrCapture();
        using var fixture = new TestConfigurationFile();
        var accessor = new HttpContextAccessor();
        using var logging = CreateLogging(fixture, accessor);
        var configuration = logging.Factory.Configuration!;
        var file = configuration.FindTargetByName<FileTarget>("file")!;
        Assert.AreSame(file.Layout, configuration.FindTargetByName<ConsoleTarget>("stderr")!.Layout);
        var route = Assert.ContainsSingle(rule => rule.LoggerNamePattern == "*" && rule.Targets.Count > 0, configuration.LoggingRules);
        var queue = Assert.IsExactInstanceOfType<AsyncTargetWrapper>(route.Targets.Single());
        Assert.AreEqual(256, queue.QueueLimit); Assert.AreEqual(AsyncTargetWrapperOverflowAction.Block, queue.OverflowAction);
        Assert.AreEqual(1, queue.BatchSize); Assert.AreEqual(10, queue.TimeToSleepBetweenBatches);
        Assert.IsExactInstanceOfType<FallbackGroupTarget>(queue.WrappedTarget);
        if (fallback)
        {
            var blocked = Path.Combine(logging.DirectoryPath, "blocked"); Directory.CreateDirectory(blocked);
            file.FileName = Layout.FromLiteral(blocked);
        }
        var request = new DefaultHttpContext { TraceIdentifier = "QUEUED_TRACE_SENTINEL" };
        request.Request.Headers.Cookie = "session=REQUEST_ONLY_SECRET_SENTINEL";
        accessor.HttpContext = request;
        try
        {
            using (ScopeContext.PushProperty("Password", "SCOPE_ONLY_SECRET_SENTINEL"))
            using (ScopeContext.PushNestedState("QUEUED_SCOPE_SENTINEL"))
            {
                logging.Factory.GetLogger("SsrsPortal.AsyncProbe").Error(
                    new Exception("Useful queued failure REQUEST_ONLY_SECRET_SENTINEL SCOPE_ONLY_SECRET_SENTINEL"), "Queued diagnostic sentinel");
            }
        }
        finally { accessor.HttpContext = null; }
        logging.Flush();
        var text = fallback ? stderr.ToString() : ReadDirectory(logging.DirectoryPath);
        Assert.Contains("Useful queued failure", text); Assert.Contains("QUEUED_TRACE_SENTINEL", text); Assert.Contains("QUEUED_SCOPE_SENTINEL", text);
        Assert.DoesNotContain("REQUEST_ONLY_SECRET_SENTINEL", text); Assert.DoesNotContain("SCOPE_ONLY_SECRET_SENTINEL", text);
    }

    [TestMethod]
    public async Task ProductionRegistrationClearsDefaultProvidersAndAddsOneNLogProviderWhileFixturesRetainCapture()
    {
        using var fixture = new TestConfigurationFile();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", Args = ["--SsrsPortal:TestConfigurationFile", fixture.Path] });
        using var logging = ApplicationLogging.Create(builder);
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        await using (var app = builder.Build())
        {
            Assert.IsInstanceOfType<NLog.Extensions.Logging.NLogLoggerProvider>(Assert.ContainsSingle(app.Services.GetServices<ILoggerProvider>()));
            app.Services.GetRequiredService<ILogger<FileLoggingTests>>().LogWarning("SINGLE_PROVIDER_SENTINEL");
            logging.Flush();
            Assert.ContainsSingle(Regex.Matches(ReadDirectory(logging.DirectoryPath), "Message=SINGLE_PROVIDER_SENTINEL"));
        }
        await using var host = new PortalFactory(); using var browser = host.Browser();
        var providers = host.Services.GetServices<ILoggerProvider>().ToArray();
        Assert.AreEqual(2, providers.Length); Assert.ContainsSingle(providers.OfType<NLog.Extensions.Logging.NLogLoggerProvider>());
        Assert.Contains(host.Logs, providers);
        Logger(host).LogWarning("CAPTURE_PROVIDER_SENTINEL"); Assert.Contains(message => message.Contains("CAPTURE_PROVIDER_SENTINEL", StringComparison.Ordinal), host.Logs.Messages);
    }

    [TestMethod]
    [DataRow("Microsoft.AspNetCore.Authentication.OpenIdConnect", "Trace")]
    [DataRow("Microsoft.IdentityModel.Protocols", "Debug")]
    [DataRow("Microsoft.IdentityModel.Protocols", "Error")]
    public async Task ExplicitProtocolChildCategoriesCannotBypassFloorOrStricterLevels(string category, string level)
    {
        await using var host = new PortalFactory(new() { ["Logging:LogLevel:" + category] = level }); using var browser = host.Browser();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category + ".Probe");
        logger.LogTrace("PROTOCOL_TRACE_SECRET_SENTINEL"); logger.LogDebug("PROTOCOL_DEBUG_SECRET_SENTINEL");
        logger.LogWarning("PROTOCOL_WARNING_SENTINEL"); logger.LogError("PROTOCOL_ERROR_SENTINEL");
        var text = Read(host);
        Assert.DoesNotContain("PROTOCOL_TRACE_SECRET_SENTINEL", text); Assert.DoesNotContain("PROTOCOL_DEBUG_SECRET_SENTINEL", text);
        Assert.AreEqual(level != "Error", text.Contains("PROTOCOL_WARNING_SENTINEL", StringComparison.Ordinal));
        Assert.Contains("PROTOCOL_ERROR_SENTINEL", text);
    }

    [TestMethod]
    [DataRow("NLog", "Trace")]
    [DataRow("NLog", "Error")]
    [DataRow("NLog.Extensions.Logging.NLogLoggerProvider", "Trace")]
    [DataRow("NLog.Extensions.Logging.NLogLoggerProvider", "Error")]
    public async Task ProviderSpecificProtocolSettingsStillRespectSecurityAndOperatorFloors(string provider, string level)
    {
        await using var host = new PortalFactory(new() { ["Logging:" + provider + ":LogLevel:Microsoft.IdentityModel.Protocols"] = level });
        using var browser = host.Browser();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.IdentityModel.Protocols.Probe");
        logger.LogDebug("PROVIDER_PROTOCOL_DEBUG_SECRET_SENTINEL"); logger.LogWarning("PROVIDER_PROTOCOL_WARNING_SENTINEL");
        logger.LogError("PROVIDER_PROTOCOL_ERROR_SENTINEL");
        var text = Read(host);
        Assert.DoesNotContain("PROVIDER_PROTOCOL_DEBUG_SECRET_SENTINEL", text);
        Assert.AreEqual(level != "Error", text.Contains("PROVIDER_PROTOCOL_WARNING_SENTINEL", StringComparison.Ordinal));
        Assert.Contains("PROVIDER_PROTOCOL_ERROR_SENTINEL", text);
    }

    public static IEnumerable<object[]> ProtocolWildcardSettings()
    {
        foreach (var section in new[] { "Logging:LogLevel", "Logging:NLog:LogLevel", "Logging:NLog.Extensions.Logging.NLogLoggerProvider:LogLevel" })
        foreach (var (pattern, category) in new[]
        {
            ("Microsoft.IdentityModel*", "Microsoft.IdentityModel.Protocols.Probe"),
            ("Microsoft.AspNetCore.Authentication*", "Microsoft.AspNetCore.Authentication.OpenIdConnect.Probe"),
            ("Microsoft.*.Protocols.Probe", "Microsoft.IdentityModel.Protocols.Probe"),
            ("*IdentityModel.Protocols.Probe", "Microsoft.IdentityModel.Protocols.Probe"),
            ("Microsoft*", "Microsoft.IdentityModel.Protocols.Probe"),
            ("Microsoft.IdentityModel*Probe", "microsoft.identitymodel.protocols.probe")
        })
        foreach (var level in new[] { "Trace", "Error", "None" })
        {
            yield return [section, pattern, category, level];
        }
    }

    [TestMethod]
    [DynamicData(nameof(ProtocolWildcardSettings))]
    public async Task MicrosoftFiltersPreserveProtocolFloorAndNativeWildcardOperatorLevels(string section, string pattern, string category, string level)
    {
        using var fixture = new TestConfigurationFile(new()
        {
            [section + ":" + pattern] = level, ["Logging:LogLevel:SsrsPortal"] = "Trace"
        });
        var builder = LoggingBuilder(fixture);
        using var logging = ApplicationLogging.Create(builder);
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        builder.WebHost.UseTestServer();
        await using var host = builder.Build();
        var services = host.Services;
        // Exercise the primary Microsoft filters independently of the NLog safeguard.
        var configuration = logging.Factory.Configuration!;
        foreach (var guard in configuration.LoggingRules.Where(rule => rule.FinalMinLevel is not null).ToArray())
        {
            configuration.LoggingRules.Remove(guard);
        }
        logging.Factory.ReconfigExistingLoggers();
        Assert.IsTrue(logging.Factory.GetLogger(category).IsTraceEnabled);
        var factory = services.GetRequiredService<ILoggerFactory>();
        var logger = factory.CreateLogger(category);
        Assert.IsFalse(logger.IsEnabled(LogLevel.Trace)); Assert.IsFalse(logger.IsEnabled(LogLevel.Debug));
        Assert.IsFalse(logger.IsEnabled(LogLevel.Information));
        Assert.AreEqual(level == "Trace", logger.IsEnabled(LogLevel.Warning));
        Assert.AreEqual(level != "None", logger.IsEnabled(LogLevel.Error));
        logger.LogTrace("WILDCARD_PROTOCOL_TRACE_SENTINEL"); logger.LogDebug("WILDCARD_PROTOCOL_DEBUG_SENTINEL");
        logger.LogInformation("WILDCARD_PROTOCOL_INFO_SENTINEL"); logger.LogWarning("WILDCARD_PROTOCOL_WARNING_SENTINEL");
        logger.LogError("WILDCARD_PROTOCOL_ERROR_SENTINEL"); logger.LogCritical("WILDCARD_PROTOCOL_CRITICAL_SENTINEL");
        factory.CreateLogger("SsrsPortal.Probe").LogTrace("WILDCARD_APPLICATION_TRACE_SENTINEL");
        factory.CreateLogger("SsrsPortal.Probe").LogDebug("WILDCARD_APPLICATION_DEBUG_SENTINEL");
        factory.CreateLogger("System.Net.Http.HttpClient.Probe").LogInformation("WILDCARD_FRAMEWORK_INFO_SENTINEL");
        factory.CreateLogger("System.Net.Http.HttpClient.Probe").LogWarning("WILDCARD_FRAMEWORK_WARNING_SENTINEL");
        logging.Flush();
        var text = ReadDirectory(logging.DirectoryPath);
        foreach (var suppressed in new[] { "TRACE", "DEBUG", "INFO" })
        {
            Assert.DoesNotContain("WILDCARD_PROTOCOL_" + suppressed + "_SENTINEL", text);
        }
        Assert.AreEqual(level == "Trace" ? 1 : 0, Regex.Matches(text, "Message=WILDCARD_PROTOCOL_WARNING_SENTINEL").Count);
        Assert.AreEqual(level != "None" ? 1 : 0, Regex.Matches(text, "Message=WILDCARD_PROTOCOL_ERROR_SENTINEL").Count);
        Assert.AreEqual(level != "None" ? 1 : 0, Regex.Matches(text, "Message=WILDCARD_PROTOCOL_CRITICAL_SENTINEL").Count);
        Assert.ContainsSingle(Regex.Matches(text, "Message=WILDCARD_APPLICATION_TRACE_SENTINEL"));
        Assert.ContainsSingle(Regex.Matches(text, "Message=WILDCARD_APPLICATION_DEBUG_SENTINEL"));
        Assert.DoesNotContain("WILDCARD_FRAMEWORK_INFO_SENTINEL", text);
        Assert.ContainsSingle(Regex.Matches(text, "Message=WILDCARD_FRAMEWORK_WARNING_SENTINEL"));
    }

    [TestMethod]
    [DataRow("file")]
    [DataRow("fallback")]
    [DataRow("disabled")]
    public async Task NativeNLogProtocolFloorProtectsTheExistingFileAndStderrRoute(string destination)
    {
        using var stderr = new StderrCapture();
        using var fixture = new TestConfigurationFile(new()
        {
            ["Logging:File:Enabled"] = (destination != "disabled").ToString(),
            ["Logging:NLog:LogLevel:Microsoft.IdentityModel*"] = "Trace",
            ["Logging:NLog:LogLevel:Microsoft.AspNetCore.Authentication*"] = "Trace",
            ["Logging:NLog.Extensions.Logging.NLogLoggerProvider:LogLevel:Microsoft.IdentityModel*"] = "Trace"
        });
        var builder = LoggingBuilder(fixture);
        using var logging = ApplicationLogging.Create(builder);
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        await using var services = builder.Services.BuildServiceProvider();
        var factory = services.GetRequiredService<ILoggerFactory>();
        var configuration = logging.Factory.Configuration!;
        if (destination == "fallback")
        {
            var blocked = Path.Combine(logging.DirectoryPath, "blocked"); Directory.CreateDirectory(blocked);
            configuration.FindTargetByName<FileTarget>("file")!.FileName = Layout.FromLiteral(blocked);
        }
        foreach (var category in new[] { "Microsoft.IdentityModel", "Microsoft.IdentityModel.Protocols.Probe", "Microsoft.AspNetCore.Authentication", "Microsoft.AspNetCore.Authentication.OpenIdConnect.Probe" })
        {
            var logger = logging.Factory.GetLogger(category);
            Assert.IsFalse(logger.IsTraceEnabled); Assert.IsFalse(logger.IsDebugEnabled); Assert.IsFalse(logger.IsInfoEnabled);
            logger.Trace("NATIVE_PROTOCOL_TRACE_SENTINEL"); logger.Debug("NATIVE_PROTOCOL_DEBUG_SENTINEL");
            logger.Info("NATIVE_PROTOCOL_INFO_SENTINEL"); logger.Warn("NATIVE_PROTOCOL_WARNING_SENTINEL");
            logger.Error("NATIVE_PROTOCOL_ERROR_SENTINEL"); logger.Fatal("NATIVE_PROTOCOL_FATAL_SENTINEL");
            var managed = factory.CreateLogger(category);
            Assert.IsFalse(managed.IsEnabled(LogLevel.Trace)); Assert.IsFalse(managed.IsEnabled(LogLevel.Debug));
            managed.LogTrace("MANAGED_PROTOCOL_TRACE_SENTINEL"); managed.LogDebug("MANAGED_PROTOCOL_DEBUG_SENTINEL");
            managed.LogInformation("MANAGED_PROTOCOL_INFO_SENTINEL"); managed.LogWarning("MANAGED_PROTOCOL_WARNING_SENTINEL");
            managed.LogError("MANAGED_PROTOCOL_ERROR_SENTINEL");
        }
        logging.Factory.GetLogger("SsrsPortal.Probe").Debug("NATIVE_APPLICATION_DEBUG_SENTINEL");
        logging.Factory.GetLogger("Microsoft.AspNetCore.Probe").Info("NATIVE_FRAMEWORK_INFO_SENTINEL");
        logging.Flush();
        var text = destination == "file" ? ReadDirectory(logging.DirectoryPath) : stderr.ToString();
        foreach (var suppressed in new[] { "TRACE", "DEBUG", "INFO" })
        {
            Assert.DoesNotContain("NATIVE_PROTOCOL_" + suppressed + "_SENTINEL", text);
            Assert.DoesNotContain("MANAGED_PROTOCOL_" + suppressed + "_SENTINEL", text);
        }
        foreach (var retained in new[] { "WARNING", "ERROR", "FATAL" })
        {
            Assert.AreEqual(4, Regex.Matches(text, "Message=NATIVE_PROTOCOL_" + retained + "_SENTINEL").Count);
        }
        Assert.ContainsSingle(Regex.Matches(text, "Message=NATIVE_APPLICATION_DEBUG_SENTINEL"));
        Assert.ContainsSingle(Regex.Matches(text, "Message=NATIVE_FRAMEWORK_INFO_SENTINEL"));
        Assert.AreEqual(4, Regex.Matches(text, "Message=MANAGED_PROTOCOL_WARNING_SENTINEL").Count);
        Assert.AreEqual(4, Regex.Matches(text, "Message=MANAGED_PROTOCOL_ERROR_SENTINEL").Count);
        if (destination == "fallback") { Assert.DoesNotContain("NATIVE_", ReadDirectory(logging.DirectoryPath)); }
        if (destination == "file") { Assert.DoesNotContain("NATIVE_", stderr.ToString()); }
    }

    [TestMethod]
    public async Task MicrosoftProtocolFloorPreservesNativeNoMatchLevelsOtherProvidersAndExistingPredicates()
    {
        using var fixture = new TestConfigurationFile();
        var builder = LoggingBuilder(fixture);
        using var logging = ApplicationLogging.Create(builder);
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder);
        var capture = new CaptureProvider(); builder.Logging.AddProvider(capture);
        builder.Services.Configure<LoggerFilterOptions>(options =>
        {
            options.Rules.Clear(); options.MinLevel = LogLevel.Trace;
            options.Rules.Add(new LoggerFilterRule(null, "Microsoft.IdentityModel.Predicate", null, (_, _, level) => level != LogLevel.Warning));
        });
        builder.WebHost.UseTestServer();
        await using var host = builder.Build();
        var services = host.Services;
        var configuration = logging.Factory.Configuration!;
        foreach (var guard in configuration.LoggingRules.Where(rule => rule.FinalMinLevel is not null).ToArray())
        {
            configuration.LoggingRules.Remove(guard);
        }
        logging.Factory.ReconfigExistingLoggers();
        var factory = services.GetRequiredService<ILoggerFactory>();
        factory.CreateLogger("Microsoft.IdentityModel.NoMatch").LogTrace("OTHER_PROVIDER_TRACE_SENTINEL");
        var predicate = factory.CreateLogger("Microsoft.IdentityModel.Predicate");
        predicate.LogWarning("EXISTING_PREDICATE_WARNING_SENTINEL"); predicate.LogError("EXISTING_PREDICATE_ERROR_SENTINEL");
        factory.CreateLogger("SsrsPortal.NoMatch").LogTrace("NO_MATCH_APPLICATION_TRACE_SENTINEL");
        logging.Flush();
        var text = ReadDirectory(logging.DirectoryPath);
        Assert.DoesNotContain("OTHER_PROVIDER_TRACE_SENTINEL", text);
        Assert.Contains(message => message.Contains("OTHER_PROVIDER_TRACE_SENTINEL", StringComparison.Ordinal), capture.Messages);
        Assert.DoesNotContain("EXISTING_PREDICATE_WARNING_SENTINEL", text);
        Assert.ContainsSingle(Regex.Matches(text, "Message=EXISTING_PREDICATE_ERROR_SENTINEL"));
        Assert.ContainsSingle(Regex.Matches(text, "Message=NO_MATCH_APPLICATION_TRACE_SENTINEL"));
    }

    [TestMethod]
    public void FileNameTreatsNLogSyntaxInTheApplicationDirectoryAsLiteral()
    {
        using var fixture = new TestConfigurationFile();
        var root = Path.GetDirectoryName(fixture.Path)!;
        var directory = Path.Combine(root, "literal-${level}"); Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "application.json"); File.Copy(fixture.Path, path);
        var builder = LoggingBuilder(fixture); builder.Configuration[ExternalConfigurationLoader.TestFileKey] = path;
        using var logging = ApplicationLogging.Create(builder);
        ExternalConfigurationLoader.AddTo(builder); logging.Register(builder); logging.VerifyFileLogging();
        Assert.AreEqual(Path.Combine(directory, "Logs"), logging.DirectoryPath);
        Assert.Contains("logging-ready-", ReadDirectory(logging.DirectoryPath));
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "literal-Info")));
    }

    [TestMethod]
    public void ExplicitFileDisablementBypassesEvenAnUnavailableLogsDirectory()
    {
        using var stderr = new StderrCapture();
        using var fixture = new TestConfigurationFile(new() { ["Logging:File:Enabled"] = "false" });
        var collision = Path.Combine(Path.GetDirectoryName(fixture.Path)!, "Logs"); File.WriteAllText(collision, "collision");
        using var logging = CreateLogging(fixture);
        logging.Factory.GetLogger("SsrsPortal.Disabled").Warn("DISABLED_AVAILABLE_SENTINEL"); logging.Flush();
        Assert.Contains("DISABLED_AVAILABLE_SENTINEL", stderr.ToString()); Assert.AreEqual("collision", File.ReadAllText(collision));
    }

    [TestMethod]
    public async Task FatalBypassesNoneAndRedactsConfiguredSecretFromRawDependencyExceptionAndHostingOutput()
    {
        using var stderr = new StderrCapture();
        await using var host = new PortalFactory(new()
        {
            ["Entra:ClientSecret"] = "STARTUP_CONFIGURED_SECRET_SENTINEL", ["Logging:LogLevel:Default"] = "None", ["Logging:LogLevel:SsrsPortal"] = "None"
        }, configureServices: services => services.AddHostedService<SecretStartupService>());
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => host.Browser());
        var text = ReadDirectory(DirectoryFor(host));
        Assert.Contains("Useful configured-secret failure", text); Assert.Contains("Application startup or hosting failed", text);
        Assert.IsNull(error.InnerException); Assert.DoesNotContain("STARTUP_CONFIGURED_SECRET_SENTINEL", text + error + stderr);
    }

    private sealed class SecretStartupService(SsrsPortal.Security.EntraOptions entra) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("Useful configured-secret failure " + entra.ClientSecret);
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class StartupWitness : IHostedService
    {
        internal bool Started { get; private set; }
        public Task StartAsync(CancellationToken cancellationToken) { Started = true; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static WebApplicationBuilder LoggingBuilder(TestConfigurationFile fixture)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [ExternalConfigurationLoader.TestFileKey] = fixture.Path });
        return builder;
    }

    private static ApplicationLogging CreateLogging(TestConfigurationFile fixture, IHttpContextAccessor? requests = null, bool verify = true)
    {
        var builder = LoggingBuilder(fixture);
        var logging = ApplicationLogging.Create(builder, requests);
        try
        {
            ExternalConfigurationLoader.AddTo(builder); logging.Register(builder);
            if (verify) { logging.VerifyFileLogging(); }
            return logging;
        }
        catch { logging.Dispose(); throw; }
    }

    private sealed class StderrCapture : IDisposable
    {
        private readonly TextWriter _previous = Console.Error;
        private readonly StringWriter _output = new();
        internal StderrCapture() { Console.SetError(TextWriter.Synchronized(_output)); }
        public override string ToString() => _output.ToString();
        public void Dispose() { Console.SetError(_previous); _output.Dispose(); }
    }

    private sealed class DisposalLoggingService(ILogger<DisposalLoggingService> logger) : IHostedService, IDisposable
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) { logger.LogWarning("SERVICE_STOP_SENTINEL"); return Task.CompletedTask; }
        public void Dispose() => logger.LogWarning("SERVICE_DISPOSAL_SENTINEL");
    }

    private static Exception ThrownException()
    {
        try { ThrowRoot(); return new Exception(); }
        catch (Exception inner)
        {
            try { throw new InvalidOperationException("outer exception sentinel", inner); }
            catch (Exception outer) { return outer; }
        }
    }
    private static void ThrowRoot() => throw new ArgumentException("inner exception sentinel");
    private sealed class FailingStartupService : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException("dependency initialization sentinel Password=DEPENDENCY_PASSWORD_SENTINEL");
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
    private sealed class CountingMessageException : Exception
    {
        public int MessageReads { get; private set; }
        public override string Message { get { MessageReads++; return "Bounded child diagnostic"; } }
    }
    private static Microsoft.Extensions.Logging.ILogger Logger(PortalFactory host) => host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SsrsPortal.LoggingProbe");
    private static ApplicationLogging Logging(PortalFactory host) => host.Services.GetRequiredService<ApplicationLogging>();
    private static string DirectoryFor(PortalFactory host) => Path.Combine(Path.GetDirectoryName(host.ConfigurationFile.Path)!, "Logs");
    private static string Read(PortalFactory host) { Logging(host).Flush(); return ReadDirectory(DirectoryFor(host)); }
    private static string ReadDirectory(string directory) => string.Join('\n', Directory.GetFiles(directory, "*.log").Order(StringComparer.Ordinal).Select(path =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }));
}
