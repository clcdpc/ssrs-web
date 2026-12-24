using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Clc.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SsrsPortal.Configuration;
using SsrsPortal.Core;
using SsrsPortal.Logging;
using SsrsPortal.Security;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ExternalConfigurationTests
{
    [TestMethod]
    [DataRow("MaxArchiveFiles", "1", false)]
    [DataRow("MaxArchiveFiles", "10000", false)]
    [DataRow("MaxArchiveFiles", "-1", false)]
    [DataRow("MaxArchiveFiles", "0", false)]
    [DataRow("MaxArchiveFiles", "10001", false)]
    [DataRow("MaxArchiveFiles", "1.5", false)]
    [DataRow("RetentionDays", "1", true)]
    [DataRow("RetentionDays", "3650", true)]
    [DataRow("RetentionDays", "+2", false)]
    [DataRow("MaxFileSizeBytes", "1024", false)]
    [DataRow("MaxFileSizeBytes", "1073741824", false)]
    [DataRow("Rotation", "Daily", false)]
    public async Task ReadOnlyDeploymentConfigurationAndStartupAgreeOnFileOptions(string setting, string value, bool accepted)
    {
        await using var factory = new PortalFactory(new() { ["Logging:File:" + setting] = value });
        var bytes = File.ReadAllBytes(factory.ConfigurationFile.Path);
        using var snapshot = ExternalConfigurationLoader.Load(factory.ConfigurationFile.Path);
        var directory = Path.Combine(Path.GetDirectoryName(factory.ConfigurationFile.Path)!, "Logs");
        if (accepted)
        {
            _ = ApplicationConfiguration.Read(snapshot, development: true);
            Assert.IsFalse(Directory.Exists(directory));
            using var browser = factory.Browser();
        }
        else
        {
            var validationError = Assert.ThrowsExactly<InvalidOperationException>(() => ApplicationConfiguration.Read(snapshot, development: true));
            Assert.IsFalse(Directory.Exists(directory));
            var startupError = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
            Assert.AreEqual(validationError.Message, startupError.Message);
            Assert.IsFalse(Directory.Exists(directory));
        }
        Assert.AreSequenceEqual(bytes, File.ReadAllBytes(factory.ConfigurationFile.Path));
    }

    [TestMethod]
    public void NormalPathUsesCommonApplicationDataAndHasNoEnvironmentSpecificSuffix()
    {
        var packagePaths = ClcApplicationPaths.Resolve(Program.ApplicationDirectoryName);
        var verifiedPaths = ProgramDataPath.Paths;
        Assert.AreEqual(packagePaths.ConfigurationFilePath, verifiedPaths.ConfigurationFilePath);
        Assert.AreEqual(packagePaths.ConfigurationFilePath, ExternalConfigurationLoader.ConventionalPath);
        Assert.AreEqual(Path.GetFullPath(packagePaths.ConfigurationFilePath), Path.GetFullPath(ExternalConfigurationLoader.ConventionalPath));
        Assert.AreEqual(Path.Combine(packagePaths.ApplicationDataDirectory, "Logs"), ApplicationLogging.ConventionalDirectory);
        var packageRoot = Path.GetDirectoryName(packagePaths.ApplicationDataDirectory)!;
        var nativeRoot = ProgramDataPath.ResolveLegacyRoot();
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        Assert.IsTrue(string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(nativeRoot)), pathComparison),
            "ClcApplicationPaths CommonApplicationData must resolve to the same root as the legacy native ProgramData check.");
        Assert.IsTrue(Path.IsPathFullyQualified(ExternalConfigurationLoader.ConventionalPath));
    }

    [TestMethod]
    public async Task ApplicationDataCommandRunsBeforeConfigurationAndHostStartup()
    {
        var paths = ClcApplicationPaths.Resolve(Program.ApplicationDirectoryName);
        var missingDirectory = Path.Combine(Path.GetTempPath(), "ssrs-config-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(missingDirectory);
        var missingConfiguration = Path.Combine(missingDirectory, "application.json");
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["SsrsPortal__TestConfigurationFile"] = missingConfiguration;
        start.Environment.Remove("ProgramData");

        try
        {
            var valid = await RunCommand(start, "--clc-appdata-directory");
            Assert.AreEqual(0, valid.ExitCode);
            Assert.AreEqual(paths.ApplicationDataDirectory + Environment.NewLine, valid.StandardOutput);
            Assert.IsEmpty(valid.StandardError);
            Assert.IsFalse(File.Exists(missingConfiguration));

            var spoofedProgramData = Path.Combine(missingDirectory, "spoofed-programdata");
            start.Environment["ProgramData"] = spoofedProgramData;
            var spoofed = await RunCommand(start, "--clc-appdata-directory");
            if (OperatingSystem.IsWindows())
            {
                Assert.AreEqual(1, spoofed.ExitCode);
                Assert.IsEmpty(spoofed.StandardOutput);
                Assert.Contains("Unable to resolve the application's CommonApplicationData directory.", spoofed.StandardError);
            }
            else
            {
                Assert.AreEqual(0, spoofed.ExitCode);
                Assert.AreEqual(paths.ApplicationDataDirectory + Environment.NewLine, spoofed.StandardOutput);
                Assert.IsEmpty(spoofed.StandardError);
            }
            Assert.IsFalse(Directory.Exists(spoofedProgramData));
            start.Environment.Remove("ProgramData");

            if (OperatingSystem.IsWindows())
            {
                start.Environment.TryGetValue("SystemDrive", out var originalSystemDrive);
                var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                var forgedSystemDrive = string.Equals(systemDrive, "Z:\\", StringComparison.OrdinalIgnoreCase) ? "Y:" : "Z:";
                start.Environment["SystemDrive"] = forgedSystemDrive;
                var rejected = await RunCommand(start, "--clc-appdata-directory");
                Assert.AreEqual(1, rejected.ExitCode);
                Assert.IsEmpty(rejected.StandardOutput);
                Assert.Contains("Unable to resolve the application's CommonApplicationData directory.", rejected.StandardError);
                Assert.IsFalse(File.Exists(missingConfiguration));
                if (originalSystemDrive is null) { start.Environment.Remove("SystemDrive"); }
                else { start.Environment["SystemDrive"] = originalSystemDrive; }
            }

            var malformed = await RunCommand(start, "--clc-appdata-directory=SECRET_COMMAND_SENTINEL");
            Assert.AreEqual(2, malformed.ExitCode);
            Assert.IsEmpty(malformed.StandardOutput);
            Assert.Contains("Use --clc-appdata-directory alone", malformed.StandardError);
            Assert.DoesNotContain("SECRET_COMMAND_SENTINEL", malformed.StandardError);
            Assert.IsFalse(File.Exists(missingConfiguration));
        }
        finally
        {
            Directory.Delete(missingDirectory, recursive: true);
        }
    }

    [TestMethod]
    public void UnrelatedArgumentsRemainUnhandledWhenNativePathResolutionWouldFail()
    {
        if (!OperatingSystem.IsWindows()) { return; }

        var originalSystemDrive = Environment.GetEnvironmentVariable("SystemDrive");
        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var forgedSystemDrive = string.Equals(systemDrive, "Z:\\", StringComparison.OrdinalIgnoreCase) ? "Y:" : "Z:";
        try
        {
            Environment.SetEnvironmentVariable("SystemDrive", forgedSystemDrive);
            Assert.IsFalse(ApplicationPathCommandLine.TryHandle(["--urls", "http://127.0.0.1:7443"], out var exitCode));
            Assert.AreEqual(0, exitCode);
        }
        finally { Environment.SetEnvironmentVariable("SystemDrive", originalSystemDrive); }
    }

    private static async Task<ProcessResult> RunCommand(ProcessStartInfo template, string argument)
    {
        var start = new ProcessStartInfo(template.FileName)
        {
            WorkingDirectory = template.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.Environment.Clear();
        foreach (var value in template.ArgumentList) { start.ArgumentList.Add(value); }
        start.ArgumentList.Add(argument);
        foreach (var variable in template.Environment) { start.Environment[variable.Key] = variable.Value; }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("The configuration command process did not start.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            throw;
        }
        return new(process.ExitCode, await standardOutput, await standardError);
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

    [TestMethod]
    public async Task ValidExternalFileBindsExistingOptionsAndDefaults()
    {
        await using var factory = new PortalFactory(new() { ["Portal:CatalogSeconds"] = "321" });
        // Omit optional settings to exercise code defaults rather than fixture values.
        factory.ConfigurationFile.Document["Portal"]!.AsObject().Remove("RequestSeconds");
        factory.ConfigurationFile.Document.Remove("CatalogMonitor");
        factory.ConfigurationFile.Save();
        using var browser = factory.Browser();
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/TestLogin")).StatusCode);
        var portal = factory.Services.GetRequiredService<PortalOptions>();
        Assert.IsTrue(portal.UseMock); Assert.IsTrue(portal.TestAuth);
        Assert.AreEqual("https://synthetic.invalid/ReportServer", portal.ReportServer);
        Assert.AreSequenceEqual(["/Training"], portal.AllowedRoots);
        Assert.AreEqual(321, portal.CatalogSeconds); Assert.AreEqual(30, portal.RequestSeconds);
        Assert.AreEqual(AuthenticationTests.Client, factory.Services.GetRequiredService<EntraOptions>().ClientId);
        var monitor = factory.Services.GetRequiredService<CatalogMonitorOptions>();
        Assert.IsFalse(monitor.Enabled); Assert.AreEqual(30, monitor.IntervalSeconds); Assert.AreEqual(5, monitor.CommandTimeoutSeconds);
    }

    [TestMethod]
    [DataRow(16000)]
    [DataRow(null)]
    public void LegacySubscriptionLinkLimitRequiresExplicitMigration(int? limit)
    {
        using var factory = new PortalFactory();
        factory.ConfigurationFile.Document["Subscriptions"] = new JsonObject { ["Enabled"] = false, ["MaxLinkCharacters"] = JsonValue.Create(limit) };
        factory.ConfigurationFile.Save();
        Assert.Contains("Remove Subscriptions:MaxLinkCharacters", Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    [DataRow("0", "4096")]
    [DataRow("2048", "2047")]
    [DataRow("2048", "229377")]
    public void InvalidReportLinkLimitsRejectStartup(string query, string url)
    {
        using var factory = new PortalFactory(new() { ["Portal:MaxReportLinkQueryBytes"] = query, ["Portal:MaxReportLinkUrlBytes"] = url });
        Assert.Contains("MaxReportLinkQueryBytes", Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    public async Task DisabledMonitorAndSubscriptionsKeepNullOptionalStringSemantics()
    {
        await using var factory = new PortalFactory();
        factory.ConfigurationFile.Document["CatalogMonitor"] = new JsonObject
        { ["Enabled"] = false, ["ConnectionString"] = null, ["IntervalSeconds"] = 30, ["CommandTimeoutSeconds"] = 5 };
        factory.ConfigurationFile.Document["Subscriptions"] = new JsonObject { ["Enabled"] = false };
        factory.ConfigurationFile.Document["Subscriptions"]!["ConnectionString"] = null;
        factory.ConfigurationFile.Document["Subscriptions"]!["PostmarkServerToken"] = null;
        factory.ConfigurationFile.Document["Subscriptions"]!["PortalBaseUrl"] = null;
        factory.ConfigurationFile.Document["Subscriptions"]!["From"] = null;
        factory.ConfigurationFile.Document["Subscriptions"]!["MessageStream"] = null;
        factory.ConfigurationFile.Document["Entra"]!["ClientSecret"] = null;
        factory.ConfigurationFile.Save();

        using var browser = factory.Browser();
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/TestLogin")).StatusCode);
        Assert.IsFalse(factory.Services.GetRequiredService<CatalogMonitorOptions>().Enabled);
        Assert.IsNull(factory.Services.GetRequiredService<CatalogMonitorOptions>().ConnectionString);
        var subscriptions = factory.Services.GetRequiredService<SubscriptionOptions>();
        Assert.IsFalse(subscriptions.Enabled);
        Assert.IsNull(subscriptions.ConnectionString);
        Assert.IsNull(subscriptions.PostmarkServerToken);
        Assert.IsNull(subscriptions.PortalBaseUrl);
        Assert.IsNull(subscriptions.From);
        Assert.IsNull(subscriptions.MessageStream);
        subscriptions.Validate();
    }

    [TestMethod]
    [DataRow("CatalogMonitor", "{\"Enabled\":null}")]
    [DataRow("CatalogMonitor", "[]")]
    [DataRow("CatalogMonitor", "null")]
    [DataRow("Subscriptions", "{\"Enabled\":null,\"Workers\":null,\"PostmarkServerToken\":42}")]
    [DataRow("Subscriptions", "[]")]
    [DataRow("Subscriptions", "{}")]
    [DataRow("Subscriptions", "null")]
    public async Task OptionalSectionsKeepPriorJsonBinderAndOptionsValidationSemantics(string section, string json)
    {
        await using var factory = new PortalFactory();
        factory.ConfigurationFile.Document[section] = JsonNode.Parse(json);
        factory.ConfigurationFile.Save();

        using var priorConfiguration = (ConfigurationRoot)new ConfigurationBuilder()
            .AddJsonFile(factory.ConfigurationFile.Path, optional: false, reloadOnChange: false).Build();
        var prior = ApplicationConfiguration.Read(priorConfiguration, development: true);

        using var browser = factory.Browser();
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/TestLogin")).StatusCode);
        var monitor = factory.Services.GetRequiredService<CatalogMonitorOptions>();
        var subscriptions = factory.Services.GetRequiredService<SubscriptionOptions>();
        Assert.AreEqual(prior.Monitor.Enabled, monitor.Enabled);
        Assert.AreEqual(prior.Monitor.IntervalSeconds, monitor.IntervalSeconds);
        Assert.AreEqual(prior.Monitor.CommandTimeoutSeconds, monitor.CommandTimeoutSeconds);
        Assert.AreEqual(prior.Monitor.ConnectionString, monitor.ConnectionString);
        Assert.AreEqual(prior.Subscriptions.Enabled, subscriptions.Enabled);
        Assert.AreEqual(prior.Subscriptions.Workers, subscriptions.Workers);
        Assert.AreEqual(prior.Subscriptions.PostmarkServerToken, subscriptions.PostmarkServerToken);
    }

    [TestMethod]
    [DataRow("CatalogMonitor", "{\"Enabled\":true,\"ConnectionString\":\"invalid\"}")]
    [DataRow("Subscriptions", "{\"Enabled\":true,\"ConnectionString\":\"invalid\"}")]
    public async Task OptionalSubsystemsStillRejectValuesThroughTheirExistingValidators(string section, string json)
    {
        await using var factory = new PortalFactory();
        factory.ConfigurationFile.Document[section] = JsonNode.Parse(json);
        factory.ConfigurationFile.Save();
        Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
    }

    [TestMethod]
    [DataRow("utf8")]
    [DataRow("utf16le")]
    [DataRow("utf16be")]
    [DataRow("utf32le")]
    [DataRow("utf32be")]
    public async Task SupportedBomEncodingsMatchPriorJsonBinderAndDoNotRewriteTheFile(string encodingName)
    {
        await using var factory = new PortalFactory();
        var text = File.ReadAllText(factory.ConfigurationFile.Path);
        var encoded = EncodeWithBom(text, encodingName);
        File.WriteAllBytes(factory.ConfigurationFile.Path, encoded);

        using var priorConfiguration = (ConfigurationRoot)new ConfigurationBuilder()
            .AddJsonFile(factory.ConfigurationFile.Path, optional: false, reloadOnChange: false).Build();
        var prior = ApplicationConfiguration.Read(priorConfiguration, development: true);

        using var browser = factory.Browser();
        Assert.AreEqual(HttpStatusCode.OK, (await browser.GetAsync("/TestLogin")).StatusCode);
        Assert.AreEqual(prior.Portal.ReportServer, factory.Services.GetRequiredService<PortalOptions>().ReportServer);
        Assert.AreEqual(prior.Entra.ClientId, factory.Services.GetRequiredService<EntraOptions>().ClientId);
        Assert.AreEqual(prior.Monitor.IntervalSeconds, factory.Services.GetRequiredService<CatalogMonitorOptions>().IntervalSeconds);
        Assert.AreEqual(prior.Subscriptions.Workers, factory.Services.GetRequiredService<SubscriptionOptions>().Workers);
        Assert.AreSequenceEqual(encoded, File.ReadAllBytes(factory.ConfigurationFile.Path));
    }

    [TestMethod]
    [DataRow("utf8-truncated")]
    [DataRow("utf8-invalid")]
    [DataRow("utf16le-surrogate")]
    [DataRow("utf16be-surrogate")]
    [DataRow("utf32le-truncated")]
    [DataRow("utf32be-invalid-scalar")]
    public async Task MalformedBomEncodingsFailRedactedAndLeaveSourceBytesUnchanged(string failureKind)
    {
        await using var factory = new PortalFactory();
        var bytes = MalformedEncoding(failureKind);
        File.WriteAllBytes(factory.ConfigurationFile.Path, bytes);
        var before = File.ReadAllBytes(factory.ConfigurationFile.Path);

        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("invalid JSON", error.Message);
        Assert.DoesNotContain("SECRET_ENCODING_SENTINEL", error.ToString() + string.Join('\n', factory.Logs.Messages));
        Assert.AreSequenceEqual(before, File.ReadAllBytes(factory.ConfigurationFile.Path));
    }

    private static byte[] EncodeWithBom(string text, string encodingName)
    {
        Encoding encoding = encodingName switch
        {
            "utf8" => new UTF8Encoding(true, true),
            "utf16le" => new UnicodeEncoding(false, true, true),
            "utf16be" => new UnicodeEncoding(true, true, true),
            "utf32le" => new UTF32Encoding(false, true, true),
            "utf32be" => new UTF32Encoding(true, true, true),
            _ => throw new ArgumentOutOfRangeException(nameof(encodingName))
        };
        return encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
    }

    private static byte[] MalformedEncoding(string failureKind)
    {
        const string json = "{\"AllowedHosts\":\"SECRET_ENCODING_SENTINEL\"}";
        return failureKind switch
        {
            "utf8-truncated" => [0xef, 0xbb],
            "utf8-invalid" => Encoding.UTF8.GetBytes(json).Append((byte)0xff).ToArray(),
            "utf16le-surrogate" => new UnicodeEncoding(false, true, true).GetPreamble()
                .Concat(new UnicodeEncoding(false, false, true).GetBytes(json)).Concat(new byte[] { 0x00, 0xd8 }).ToArray(),
            "utf16be-surrogate" => new UnicodeEncoding(true, true, true).GetPreamble()
                .Concat(new UnicodeEncoding(true, false, true).GetBytes(json)).Concat(new byte[] { 0xd8, 0x00 }).ToArray(),
            "utf32le-truncated" => new UTF32Encoding(false, true, true).GetPreamble()
                .Concat(new UTF32Encoding(false, false, true).GetBytes(json)).Append((byte)0x01).ToArray(),
            "utf32be-invalid-scalar" => new UTF32Encoding(true, true, true).GetPreamble()
                .Concat(new UTF32Encoding(true, false, true).GetBytes(json)).Concat(new byte[] { 0x00, 0x11, 0x00, 0x00 }).ToArray(),
            _ => throw new ArgumentOutOfRangeException(nameof(failureKind))
        };
    }

    [TestMethod]
    public async Task MissingFileStopsStartupAndDoesNotCreateAReplacement()
    {
        await using var factory = new PortalFactory();
        File.Delete(factory.ConfigurationFile.Path);
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("Required external configuration file is missing", error.Message);
        Assert.Contains("application.Example.json", error.Message);
        Assert.IsNull(error.InnerException);
        Assert.IsFalse(File.Exists(factory.ConfigurationFile.Path));
    }

    [TestMethod]
    public async Task MalformedJsonFailsWithActionableRedactedDiagnostics()
    {
        await using var factory = new PortalFactory();
        File.WriteAllText(factory.ConfigurationFile.Path, "{\"Entra\":{\"ClientSecret\":\"SECRET_JSON_SENTINEL\"}, SECRET_PARSE_SENTINEL }");
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("invalid JSON", error.Message); Assert.Contains("restart", error.Message);
        Assert.IsNull(error.InnerException);
        Assert.DoesNotContain("SECRET_", error.ToString() + string.Join('\n', factory.Logs.Messages));
    }

    [TestMethod]
    [DataRow("false")]
    [DataRow("42")]
    [DataRow("null")]
    [DataRow("{\"host\":\"portal.example.invalid\"}")]
    [DataRow("[\"portal.example.invalid\"]")]
    [DataRow("\"  \"")]
    public async Task AllowedHostsMustBeANonemptyJsonStringForNormalStartup(string value)
    {
        await using var factory = new PortalFactory();
        File.WriteAllText(factory.ConfigurationFile.Path, "{\"AllowedHosts\":" + value + "}");
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.DoesNotContain("portal.example.invalid", error.ToString());
    }

    [TestMethod]
    [DataRow("AllowedHosts")]
    [DataRow("Portal")]
    [DataRow("Portal:ReportServer")]
    [DataRow("Portal:ReportAccessPolicy")]
    [DataRow("Portal:AllowedRoots")]
    [DataRow("Entra")]
    [DataRow("Entra:ClientId")]
    [DataRow("Entra:AllowedTenantIds")]
    public async Task MissingRequiredSectionOrValueStopsStartup(string key)
    {
        await using var factory = new PortalFactory();
        var parts = key.Split(':');
        var parent = parts.Length == 1 ? factory.ConfigurationFile.Document : factory.ConfigurationFile.Document[parts[0]]!.AsObject();
        parent.Remove(parts[^1]); factory.ConfigurationFile.Save();
        Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
    }

    [TestMethod]
    [DataRow("Portal", "AllowedRoots")]
    [DataRow("Entra", "AllowedTenantIds")]
    public async Task NullRequiredArraysFailClearly(string section, string key)
    {
        await using var factory = new PortalFactory();
        factory.ConfigurationFile.Document[section]![key] = null; factory.ConfigurationFile.Save();
        Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
    }

    [TestMethod]
    [DataRow("Portal:ReportServer", "http://ssrs.example.invalid/ReportServer")]
    [DataRow("Portal:ReportServer", "https://user:SECRET_URI_SENTINEL@ssrs.example.invalid/ReportServer")]
    [DataRow("Portal:ReportServer", "https://ssrs.example.invalid/Reports")]
    [DataRow("Portal:ReportServer", "https://ssrs.example.invalid/ReportServer?secret=SECRET_QUERY_SENTINEL")]
    [DataRow("Portal:ReportServer", "https://ssrs.example.invalid/ReportServer#secret")]
    [DataRow("Portal:ReportAccessPolicy", "Other")]
    [DataRow("Portal:AllowedRoots:0", "/Training/../Other")]
    [DataRow("Portal:ExcludedPrefixes:0", "/Training/")]
    [DataRow("Portal:RequestSeconds", "121")]
    [DataRow("Portal:MaxSoapBytes", "67108865")]
    [DataRow("Portal:MaxOutputBytes", "33554433")]
    [DataRow("Portal:MaxMetadataItems", "10001")]
    [DataRow("Portal:MaxOptions", "10001")]
    [DataRow("Portal:MaxParameters", "201")]
    [DataRow("Portal:MaxStreams", "201")]
    [DataRow("Portal:MaxConcurrentSoap", "33")]
    [DataRow("Portal:MaxSessions", "501")]
    [DataRow("Portal:MaxSessionsPerUser", "11")]
    [DataRow("Portal:SessionMinutes", "61")]
    [DataRow("Portal:CatalogSeconds", "3601")]
    [DataRow("Portal:MaxAggregateSessionBytes", "536870913")]
    [DataRow("Portal:RequestSeconds", "SECRET_BINDER_SENTINEL")]
    [DataRow("Portal:UseMock", "SECRET_BOOLEAN_SENTINEL")]
    [DataRow("Logging:LogLevel:Default", "SECRET_LOG_LEVEL_SENTINEL")]
    [DataRow("Entra:ClientId", "SECRET_CLIENT_SENTINEL")]
    [DataRow("Entra:AllowedTenantIds:0", "SECRET_TENANT_SENTINEL")]
    [DataRow("Entra:AllowedTenantIds:0", "00000000-0000-0000-0000-000000000000")]
    [DataRow("Entra:AllowedTenantIds:0", "9188040d-6c67-4c5b-b112-36a304b66dad")]
    [DataRow("Entra:AllowedTenantIds:1", AuthenticationTests.Tenant)]
    [DataRow("CatalogMonitor:IntervalSeconds", "4")]
    [DataRow("CatalogMonitor:CommandTimeoutSeconds", "121")]
    public async Task InvalidOperationalValuesFailBeforeAnyNetworkAndNeverEchoValues(string key, string value)
    {
        await using var factory = new PortalFactory(new() { [key] = value, ["Entra:ClientSecret"] = "SECRET_CLIENT_CREDENTIAL_SENTINEL" });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.IsNull(error.InnerException);
        Assert.DoesNotContain("SECRET_", error.ToString() + string.Join('\n', factory.Logs.Messages));
    }

    [TestMethod]
    [DataRow(4096)]
    [DataRow(65535)]
    public async Task UndersizedSessionReportsTheSupportedStartupRange(int bytes)
    {
        await using var factory = new PortalFactory(new() { ["Portal:MaxSessionBytes"] = bytes.ToString() });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("Portal:MaxSessionBytes must be between 65536 and 67108864 bytes", error.Message);
    }

    [TestMethod]
    [DataRow(33554432)]
    [DataRow(92274687)]
    public async Task UnusableAggregateBudgetReportsItsCalculatedStartupMinimum(long aggregate)
    {
        await using var factory = new PortalFactory(new() { ["Portal:MaxAggregateSessionBytes"] = aggregate.ToString() });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("Portal:MaxAggregateSessionBytes must be at least 92274688 bytes", error.Message);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("SECRET_SQL_SYNTAX_SENTINEL")]
    [DataRow("Server=sql.invalid;Database=ReportServer;User ID=SECRET_USER_SENTINEL;Password=SECRET_SQL_SENTINEL;Encrypt=true")]
    [DataRow("Server=sql.invalid;Database=ReportServer;Integrated Security=true;Encrypt=false")]
    [DataRow("Server=sql.invalid;Database=ReportServer;Integrated Security=true;Encrypt=true;TrustServerCertificate=true")]
    public async Task InvalidEnabledSqlMonitorStopsStartupWithoutDisclosingCredentials(string connection)
    {
        await using var factory = new PortalFactory(new()
        {
            ["CatalogMonitor:Enabled"] = "true", ["CatalogMonitor:ConnectionString"] = connection
        });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("CatalogMonitor", error.Message); Assert.IsNull(error.InnerException);
        Assert.DoesNotContain("SECRET_", error.ToString() + string.Join('\n', factory.Logs.Messages));
    }

    [TestMethod]
    [DataRow("Portal", "ApprovedReports")]
    [DataRow("Entra", "TenantId")]
    [DataRow("Entra", "GroupId")]
    public async Task ObsoleteKeysAreRejectedEvenWhenEmpty(string section, string key)
    {
        await using var factory = new PortalFactory();
        factory.ConfigurationFile.Document[section]![key] = new JsonArray(); factory.ConfigurationFile.Save();
        Assert.Contains(section + ":" + key, Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    public async Task ExternalFileIsAuthoritativeOverEnvironmentCommandLineAndAppsettingsWithoutArrayMerging()
    {
        using var file = new TestConfigurationFile();
        var directory = Path.GetDirectoryName(file.Path)!;
        File.WriteAllText(Path.Combine(directory, "appsettings.json"), """
            { "AllowedHosts":"attacker.invalid", "Portal":{"UseMock":false,"AllowedRoots":["/Appsettings","/Stale"]},
              "Entra":{"AllowedTenantIds":["00000000-0000-0000-0000-000000000099"]} }
            """);
        // A unique prefix lets this test exercise the environment provider without changing
        // process-global operational variables used by concurrently running factories.
        var prefix = "SSRS_CONFIGURATION_REGRESSION_" + Guid.NewGuid().ToString("N") + "_";
        var variables = new Dictionary<string, string>
        {
            ["Portal__TestAuth"] = "false", ["Portal__ExcludedPrefixes__2"] = "/Stale",
            ["Entra__ClientSecret"] = "SECRET_ENV_SENTINEL", ["Logging__LogLevel__Default"] = "Trace",
            ["Logging__File__Enabled"] = "false", ["Logging__File__RetentionDays"] = "1"
        };
        try
        {
            foreach (var pair in variables) { Environment.SetEnvironmentVariable(prefix + pair.Key, pair.Value); }
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Development", ContentRootPath = directory,
                Args = ["--urls", "http://127.0.0.1:41234", "--Portal:UseMock", "false", "--Portal:AllowedRoots:1", "/CommandLine",
                    "--Entra:ClientId", "SECRET_ARG_SENTINEL", "--SsrsPortal:TestConfigurationFile", file.Path]
            });
            builder.Configuration.AddEnvironmentVariables(prefix);
            ExternalConfigurationLoader.AddTo(builder);
            await using var app = builder.Build();
            var portal = ExternalConfigurationLoader.Bind<PortalOptions>(app.Configuration, "Portal");
            var entra = ExternalConfigurationLoader.Bind<EntraOptions>(app.Configuration, "Entra");
            portal.Validate(true); entra.Validate(true);
            Assert.IsTrue(portal.UseMock); Assert.IsTrue(portal.TestAuth);
            Assert.AreSequenceEqual(["/Training"], portal.AllowedRoots);
            Assert.AreEqual(2, portal.ExcludedPrefixes.Length);
            Assert.AreEqual(AuthenticationTests.Client, entra.ClientId); Assert.IsEmpty(entra.ClientSecret);
            Assert.AreEqual(2, entra.AllowedTenantIds.Length);
            Assert.AreEqual("localhost", app.Configuration["AllowedHosts"]);
            Assert.AreEqual("Information", app.Configuration["Logging:LogLevel:Default"]);
            Logging.FileLoggingOptions.Validate(app.Configuration);
            Assert.IsNull(app.Configuration["Logging:File:Enabled"]);
            Assert.IsNull(app.Configuration["Logging:File:RetentionDays"]);
            Assert.AreEqual("http://127.0.0.1:41234", app.Configuration[WebHostDefaults.ServerUrlsKey]);
            Assert.IsTrue(app.Environment.IsDevelopment());
        }
        finally
        {
            foreach (var key in variables.Keys) { Environment.SetEnvironmentVariable(prefix + key, null); }
        }
    }

    [TestMethod]
    public async Task ObsoleteKeysInDiscardedProvidersStillFailClearly()
    {
        await using var factory = new PortalFactory(hostSettings: new() { ["Entra:GroupId"] = "SECRET_LEGACY_SENTINEL" });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("Entra:GroupId", error.Message); Assert.DoesNotContain("SECRET_", error.ToString());
    }

    [TestMethod]
    public async Task OperationalFileCannotDeclareItsOwnTestPathOverride()
    {
        await using var factory = new PortalFactory(new() { [ExternalConfigurationLoader.TestFileKey] = "SECRET_PATH_SENTINEL" });
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser());
        Assert.Contains("must not appear in application.json", error.Message);
        Assert.DoesNotContain("SECRET_", error.ToString());
    }

    [TestMethod]
    public async Task DevelopmentCanUseRealSsrsAndEntraAndRequiresAClientSecret()
    {
        await using var factory = new PortalFactory(AuthenticationTests.RealAuthSettings());
        using var browser = factory.Browser();
        Assert.IsExactInstanceOfType<HttpClientHandler>(factory.Services.GetRequiredService<HttpMessageHandler>());
        Assert.AreEqual(HttpStatusCode.NotFound, (await browser.GetAsync("/TestLogin")).StatusCode);
        factory.Services.GetRequiredService<PortalOptions>().Validate(false);
        factory.Services.GetRequiredService<EntraOptions>().Validate(false);
        await using var missingSecret = new PortalFactory(new(AuthenticationTests.RealAuthSettings()) { ["Entra:ClientSecret"] = "" });
        Assert.Contains("ClientSecret", Assert.ThrowsExactly<InvalidOperationException>(() => missingSecret.Browser()).Message);
    }

    [TestMethod]
    public async Task HostFilteringUsesOnlyExternalAllowedHosts()
    {
        await using var factory = new PortalFactory(new() { ["AllowedHosts"] = "portal.example.invalid" },
            hostSettings: new() { ["AllowedHosts"] = "*" });
        using var browser = factory.Browser();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await browser.GetAsync("/TestLogin")).StatusCode);
        using var approved = new HttpRequestMessage(HttpMethod.Get, "/TestLogin");
        approved.Headers.Host = "portal.example.invalid";
        Assert.AreEqual(HttpStatusCode.OK, (await browser.SendAsync(approved)).StatusCode);
    }

    [TestMethod]
    [DataRow("Production")]
    [DataRow("production")]
    [DataRow("Staging")]
    public async Task NonDevelopmentRejectsTheTestPathBeforeReadingAnyFile(string environment)
    {
        await using var factory = new PortalFactory(AuthenticationTests.RealAuthSettings(), environment);
        File.Delete(factory.ConfigurationFile.Path);
        Assert.Contains("test-only", Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("relative/application.json")]
    public async Task TestOverrideRejectsBlankAndRelativePaths(string path)
    {
        await using var factory = new PortalFactory(hostSettings: new() { [ExternalConfigurationLoader.TestFileKey] = path });
        Assert.Contains("absolute temporary file path", Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, true)]
    public void ProductionValidationRejectsSyntheticSettingsReadFromTheExternalFile(bool mock, bool testAuth)
    {
        using var file = new TestConfigurationFile(new() { ["Portal:UseMock"] = mock.ToString(), ["Portal:TestAuth"] = testAuth.ToString() });
        using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonFile(file.Path, optional: false, reloadOnChange: false).Build();
        var portal = ExternalConfigurationLoader.Bind<PortalOptions>(configuration, "Portal");
        Assert.Contains("require Development", Assert.ThrowsExactly<InvalidOperationException>(() => portal.Validate(false)).Message);
    }

    [TestMethod]
    public async Task SyntheticAuthenticationRequiresSyntheticSsrsEvenInDevelopment()
    {
        await using var factory = new PortalFactory(new() { ["Portal:UseMock"] = "false" });
        Assert.Contains("requires synthetic SOAP", Assert.ThrowsExactly<InvalidOperationException>(() => factory.Browser()).Message);
    }

    [TestMethod]
    public async Task ConcurrentHostsHaveIndependentFilesAndNoReloadAndCleanUpOnDisposal()
    {
        var first = new PortalFactory(new() { ["Portal:CatalogSeconds"] = "111" });
        var second = new PortalFactory(new() { ["Portal:CatalogSeconds"] = "222" });
        var firstPath = first.ConfigurationFile.Path; var secondPath = second.ConfigurationFile.Path;
        try
        {
            Assert.AreNotEqual(firstPath, secondPath);
            await Task.WhenAll(Task.Run(() => { using var client = first.Browser(); }), Task.Run(() => { using var client = second.Browser(); }));
            Assert.AreEqual(111, first.Services.GetRequiredService<PortalOptions>().CatalogSeconds);
            Assert.AreEqual(222, second.Services.GetRequiredService<PortalOptions>().CatalogSeconds);
            first.ConfigurationFile.Document["Portal"]!["CatalogSeconds"] = 333; first.ConfigurationFile.Save();
            Assert.AreEqual(111, first.Services.GetRequiredService<PortalOptions>().CatalogSeconds);
            Assert.AreEqual("111", first.Services.GetRequiredService<IConfiguration>()["Portal:CatalogSeconds"]);
            Assert.AreNotSame(first.Mock, second.Mock);
        }
        finally
        {
            await first.DisposeAsync(); await second.DisposeAsync();
        }
        Assert.IsFalse(File.Exists(firstPath)); Assert.IsFalse(File.Exists(secondPath));
    }
}
