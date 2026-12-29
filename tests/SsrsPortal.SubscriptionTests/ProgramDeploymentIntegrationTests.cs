using System.Diagnostics;
using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Clc.Deployment.AspNetCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SsrsPortal.Configuration;

namespace SsrsPortal.SubscriptionTests;

[TestClass]
[DoNotParallelize]
public sealed class ProgramDeploymentIntegrationTests
{
    private const string SyntheticReleaseSourceCommit = "1111111111111111111111111111111111111111";

    public required TestContext TestContext { get; set; }
    private ArtifactDirectory? ownedArtifacts;

    private string CreateArtifacts(string prefix)
    {
        ownedArtifacts = new ArtifactDirectory(Path.Combine(RepositoryRoot(), "artifacts"), prefix);
        TestContext.WriteLine("Deployment test artifacts: " + ownedArtifacts.DirectoryPath);
        return ownedArtifacts.DirectoryPath;
    }

    [TestCleanup]
    public void CleanSuccessfulArtifacts()
    {
        ownedArtifacts?.Finish(TestContext.CurrentTestOutcome);
    }

    private sealed class ArtifactDirectory(string parent, string prefix)
    {
        public string DirectoryPath { get; } = Directory.CreateDirectory(Path.Combine(parent, prefix + "-" + Guid.NewGuid().ToString("N"))).FullName;

        public void Finish(UnitTestOutcome outcome)
        {
            if (outcome == UnitTestOutcome.Passed) { Directory.Delete(DirectoryPath, recursive: true); }
        }
    }

    [TestMethod]
    public async Task OverlappingArtifactDirectoriesRetainOnlyFailedRuns()
    {
        var parent = CreateArtifacts("artifact-cleanup");
        var runs = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => new ArtifactDirectory(parent, "run"))));
        var diagnostic = Path.Combine(runs[1].DirectoryPath, "diagnostic.txt");
        File.WriteAllText(diagnostic, "retained");
        runs[1].Finish(UnitTestOutcome.Failed);
        runs[0].Finish(UnitTestOutcome.Passed);
        Assert.IsFalse(Directory.Exists(runs[0].DirectoryPath));
        Assert.AreEqual("retained", File.ReadAllText(diagnostic));
    }

    [TestMethod]
    public void LocalBuildHasOnlySyntheticDeploymentMetadata()
    {
        var metadata = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(attribute => attribute.Key.StartsWith("Clc.", StringComparison.Ordinal))
            .ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
        Assert.AreEqual(4, metadata.Count);
        Assert.AreEqual("ssrs-web", metadata["Clc.ApplicationId"]);
        Assert.AreEqual("Synthetic", metadata["Clc.IdentityKind"]);
        Assert.AreEqual("synthetic-local", metadata["Clc.ReleaseId"]);
        Assert.AreEqual(new string('0', 40), metadata["Clc.SourceCommit"]);
    }

    [TestMethod]
    public void UnboundReleaseCannotDiscoverOrValidateDeployedStorage()
    {
        var assembly = CreateIdentityAssembly("ssrs-web", "v1-0-0-dev-1", SyntheticReleaseSourceCommit, "Release", null, null);
        Assert.IsTrue(ClcApplicationIdentity.ReadFromAssembly(assembly, "ssrs-web").IsRelease);
        Assert.ThrowsExactly<InvalidOperationException>(() => DeploymentContract.ReleaseDirectoryName(assembly));
        Assert.AreEqual("ReleaseTarget.Invalid", DeploymentContract.ValidateRequest(new(Path.GetTempPath(), "Production"), assembly));
    }

    [TestMethod]
    [DataRow("v1.0.0-dev.1", "ssrs-web-dev")]
    [DataRow("v1.0.0", "ssrs-web-production")]
    public void ValidCompiledTargetUsesTheApplicationDirectory(string tag, string target)
    {
        Assert.AreEqual("clc-ssrs-web", DeploymentContract.ReleaseDirectoryName(CreateIdentityAssembly("ssrs-web", tag.Replace('.', '-'), SyntheticReleaseSourceCommit, "Release", tag, target)));
        Assert.AreEqual("clc-ssrs-web", Program.ApplicationDirectoryName);
        Assert.AreEqual("clc-ssrs-web", PersistentKeyOptions.ApplicationName);
    }

    [TestMethod]
    [DataRow("another-app", "v1-0-0-dev-1", SyntheticReleaseSourceCommit)]
    [DataRow("ssrs-web", "v1-0-0-dev-2", SyntheticReleaseSourceCommit)]
    [DataRow("ssrs-web", "synthetic-local", SyntheticReleaseSourceCommit)]
    [DataRow("ssrs-web", "v1-0-0-dev-1", "0000000000000000000000000000000000000000")]
    public void InvalidCompiledIdentityCannotSelectTheApplicationDirectory(string applicationId, string releaseId, string sourceCommit)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => DeploymentContract.ReleaseDirectoryName(CreateIdentityAssembly(applicationId, releaseId, sourceCommit, "Release")));
    }

    [TestMethod]
    [DataRow("", "ssrs-web-dev")]
    [DataRow("v1.0.0-dev.1", "")]
    [DataRow("v1.0.0-dev.1", "ssrs-web-production")]
    [DataRow("v1.0.0", "ssrs-web-dev")]
    [DataRow("v1.0.0-beta.1", "")]
    [DataRow("v1.0.0-rc.1", "")]
    [DataRow("v1.0.0-dev.9999", "ssrs-web-dev")]
    public void InvalidOrArtifactOnlyReleaseCannotSelectAnApplicationDirectory(string tag, string target)
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => DeploymentContract.ReleaseDirectoryName(CreateIdentityAssembly("ssrs-web", tag.Replace('.', '-'), SyntheticReleaseSourceCommit, "Release", tag, target)));
    }

    [TestMethod]
    [DataRow("", "ssrs-web-dev", "v1-0-0-dev-1")]
    [DataRow("v1.0.0-dev.1", "", "v1-0-0-dev-1")]
    [DataRow("v1.0.0-dev.1", "ssrs-web-production", "v1-0-0-dev-1")]
    [DataRow("v1.0.0-dev.1", "ssrs-web-dev", "v1-0-0-dev-2")]
    [DataRow("v1.0.0", "ssrs-web-dev", "v1-0-0")]
    [DataRow("v1.0.0-beta.1", "ssrs-web-dev", "v1-0-0-beta-1")]
    [DataRow("v1.0.0-dev.9999", "ssrs-web-dev", "v1-0-0-dev-9999")]
    public async Task ActualReleaseBuildRejectsMissingInvalidOrOverriddenTarget(string tag, string target, string releaseId)
    {
        var repository = RepositoryRoot();
        var artifacts = CreateArtifacts("invalid-release-binding");
        var result = await RunProcess("dotnet", repository,
            ["build", Path.Combine(repository, "src", "SsrsPortal", "SsrsPortal.csproj"), "-c", "Release", "--artifacts-path", artifacts,
                "-p:RestoreLockedMode=true", "-p:ClcIdentityKind=Release", "-p:ClcReleaseId=" + releaseId, "-p:ClcSourceCommit=" + SyntheticReleaseSourceCommit,
                "-p:ClcReleaseTag=" + tag, "-p:ClcTargetId=" + target],
            timeout: TimeSpan.FromMinutes(2), preserveEnvironment: true);
        Assert.AreNotEqual(0, result.ExitCode);
        StringAssert.Contains(result.StandardOutput + result.StandardError, "CLC release tag, release ID and deployment target must agree.");
    }

    [TestMethod]
    [DataRow("v1.0.0-beta.1")]
    [DataRow("v1.0.0-rc.1")]
    public async Task ActualArtifactOnlyReleaseCannotDiscoverValidateOrStart(string tag)
    {
        var repository = RepositoryRoot();
        var artifacts = CreateArtifacts("artifact-only-release");
        var publish = Path.Combine(artifacts, "publish");
        var result = await RunProcess("dotnet", repository,
            ["publish", Path.Combine(repository, "src", "SsrsPortal", "SsrsPortal.csproj"), "-c", "Release", "--artifacts-path", Path.Combine(artifacts, "build"),
                "--output", publish, "-p:RestoreLockedMode=true", "-p:ClcIdentityKind=Release", "-p:ClcReleaseId=" + tag.Replace('.', '-'), "-p:ClcSourceCommit=" + SyntheticReleaseSourceCommit,
                "-p:ClcReleaseTag=" + tag, "-p:ClcTargetId="],
            timeout: TimeSpan.FromMinutes(2), preserveEnvironment: true);
        Assert.AreEqual(0, result.ExitCode, result.StandardOutput + result.StandardError);
        var validation = await RunValidator(publish, Path.Combine(artifacts, "application.json"));
        Assert.IsFalse(validation.Valid);
        Assert.AreEqual("ReleaseIdentity.Invalid", validation.Diagnostic);
        foreach (var arguments in new[] { new[] { "--clc-appdata-directory" }, new[] { "--validate-deployment", "--environment", "Production" }, new[] { "--environment", "Production", "--urls", "http://127.0.0.1:1" } })
        {
            var rejected = await RunPublishedArguments(publish, arguments);
            Assert.AreNotEqual(0, rejected.ExitCode, tag + " must remain artifact-only.");
            Assert.IsFalse(rejected.StandardOutput.Contains("clc-ssrs-web", StringComparison.Ordinal));
        }
    }

    [TestMethod]
    [DataRow("v1.0.0-dev.1", "ssrs-web-dev")]
    [DataRow("v1.0.0", "ssrs-web-production")]
    public async Task PublishedReleaseEntryPointValidatesAndServesAnonymousConventionalReadiness(string releaseTag, string targetId)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        {
            Assert.Inconclusive("The native ProgramData and DPAPI fixture requires an isolated GitHub-hosted Windows runner.");
        }

        var repository = RepositoryRoot();
        var artifacts = CreateArtifacts("program-release-acceptance");
        var releaseId = releaseTag.Replace('.', '-');
        var syntheticIdentity = PrepareSyntheticReleaseIdentity(releaseId, repository);
        var sourceCommit = syntheticIdentity.SourceCommit;
        var publish = Path.Combine(artifacts, "publish");
        var publishResult = await RunProcess("dotnet", repository,
            ["publish", Path.Combine(repository, "src", "SsrsPortal", "SsrsPortal.csproj"), "--configuration", "Release",
                "--artifacts-path", Path.Combine(artifacts, "build"), "--output", publish,
                "-p:RestoreLockedMode=true", "-p:ClcIdentityKind=Release", "-p:ClcReleaseTag=" + releaseTag, "-p:ClcTargetId=" + targetId, "-p:ClcReleaseId=" + syntheticIdentity.ReleaseId,
                "-p:ClcSourceCommit=" + syntheticIdentity.SourceCommit],
            timeout: TimeSpan.FromMinutes(2), preserveEnvironment: true);
        Assert.AreEqual(0, publishResult.ExitCode, publishResult.StandardOutput + publishResult.StandardError);
        var publishedExample = Path.Combine(publish, "application.Example.json");
        Assert.IsTrue(File.Exists(publishedExample), "The first-run example must be present in the release publish.");
        CollectionAssert.AreEqual(File.ReadAllBytes(Path.Combine(repository, "src", "SsrsPortal", "application.Example.json")),
            File.ReadAllBytes(publishedExample));
        Assert.IsFalse(File.Exists(Path.Combine(publish, "application.json")), "Operational configuration must stay outside publish output.");
        var publishedIdentity = ReadPublishedIdentity(Path.Combine(publish, "SsrsPortal.dll"));
        Assert.AreEqual("ssrs-web", publishedIdentity.ApplicationId);
        Assert.AreEqual(syntheticIdentity.ReleaseId, publishedIdentity.ReleaseId);
        Assert.AreEqual(sourceCommit, publishedIdentity.SourceCommit);
        Assert.AreEqual("Release", publishedIdentity.Kind);
        Assert.AreEqual(releaseTag, publishedIdentity.ReleaseTag);
        Assert.AreEqual(targetId, publishedIdentity.TargetId);
        Assert.IsTrue(publishedIdentity.IsRelease);

        var forbiddenOverride = Path.Combine(artifacts, "override", "application.json");
        var developmentOverride = await RunPublishedArguments(publish,
            ["--environment", "Development", "--SsrsPortal:TestConfigurationFile", forbiddenOverride]);
        Assert.AreNotEqual(0, developmentOverride.ExitCode);
        StringAssert.Contains(developmentOverride.StandardError, "Release startup requires Production or Staging.");
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(forbiddenOverride)), "Released bytes must reject Development path overrides before configuration or logging.");

        var programData = ProgramDataPath.Root;
        Assert.IsTrue(Path.IsPathFullyQualified(programData), "CommonApplicationData must resolve to a fully qualified Windows path.");
        Assert.AreEqual(programData, InToolkitMinimalEnvironment(() => ProgramDataPath.Root),
            "The OS-known ProgramData path must stay identical when toolkit-only environment variables are absent.");
        LocalFileSystemPolicy.RequireLocalPhysicalPath(programData, "Synthetic ProgramData test parent");
        var conventionalRoot = Path.Combine(programData, "clc-ssrs-web");
        var stagingRoot = "";
        var ownsStaging = false;
        var ownsRoot = false;
        var markerName = "codex-test-owner-" + Guid.NewGuid().ToString("N") + ".txt";
        var markerValue = "synthetic-release-readiness-test:" + Guid.NewGuid().ToString("N");
        var process = (Process?)null;
        string? root = null;
        try
        {
            stagingRoot = CreateOwnedEmptySibling(programData);
            ownsStaging = true;
            Assert.AreEqual(0, Directory.GetFileSystemEntries(stagingRoot).Length, "The unique sibling must be empty before atomic ownership transfer.");
            try
            {
                // Directory.Move is an atomic same-volume create-new operation: it fails if
                // an operational namespace already exists and never inspects its contents.
                Directory.Move(stagingRoot, conventionalRoot);
                ownsStaging = false;
                ownsRoot = true;
                root = conventionalRoot;
            }
            catch (IOException)
            {
                Assert.Inconclusive("Skipped actual Program acceptance: the conventional ProgramData namespace already exists and was left untouched.");
            }

            var marker = Path.Combine(root!, markerName);
            WriteCreateNew(marker, markerValue);
            var configDirectory = Path.Combine(root!, "Config");
            var keyDirectory = Path.Combine(root!, "Keys");
            var logDirectory = Path.Combine(root!, "Logs");
            var configPath = Path.Combine(configDirectory, "application.json");
            var discovery = await RunPublishedArguments(publish, ["--clc-appdata-directory"]);
            Assert.AreEqual(0, discovery.ExitCode);
            Assert.AreEqual(root! + Environment.NewLine, discovery.StandardOutput);
            Assert.AreEqual("", discovery.StandardError);
            Assert.IsFalse(Directory.Exists(configDirectory), "Path discovery must not bootstrap configuration.");
            Assert.IsFalse(Directory.Exists(logDirectory), "Path discovery must not initialize logging.");

            var missingValidation = await RunValidator(publish, configPath);
            Assert.IsFalse(missingValidation.Valid, "Read-only preflight must reject missing configuration.");
            Assert.AreEqual("ConfigurationFile.Missing", missingValidation.Diagnostic);
            Assert.IsFalse(Directory.Exists(configDirectory), "Read-only preflight must not bootstrap configuration.");
            Assert.IsFalse(Directory.Exists(keyDirectory), "Read-only preflight must not create keys.");

            var hiddenExample = Path.Combine(artifacts, "hidden-example.json");
            File.Move(publishedExample, hiddenExample);
            try
            {
                // Keep the example hidden so even a regression cannot copy it to a second directory.
                var localSettings = Path.Combine(publish, "appsettings.json");
                File.WriteAllText(localSettings, """{"ClcConfiguration":{"ApplicationDirectoryName":"unexpected-portal-root"}}""");
                try
                {
                    var redirected = await RunPublishedArguments(publish, ["--clc-appdata-directory"]);
                    Assert.AreEqual(1, redirected.ExitCode);
                    Assert.AreEqual("", redirected.StandardOutput);
                    var rejected = await RunPublishedArguments(publish, []);
                    Assert.AreNotEqual(0, rejected.ExitCode);
                    StringAssert.Contains(rejected.StandardError, "Remove deployment-local appsettings.json");
                    Assert.IsFalse(Directory.Exists(configDirectory));
                    Assert.IsFalse(Directory.Exists(Path.Combine(programData, "unexpected-portal-root")));
                }
                finally { File.Delete(localSettings); }

                var noExample = await RunPublishedArguments(publish, []);
                Assert.AreNotEqual(0, noExample.ExitCode);
                StringAssert.Contains(noExample.StandardError, "Configuration bootstrap example file is missing");
                Assert.IsFalse(Directory.Exists(configDirectory), "A missing example must not leave a configuration file.");
            }
            finally { File.Move(hiddenExample, publishedExample); }

            var firstRun = await RunPublishedArguments(publish, []);
            Assert.AreNotEqual(0, firstRun.ExitCode);
            StringAssert.Contains(firstRun.StandardError, "Created external application configuration from the example");
            CollectionAssert.AreEqual(File.ReadAllBytes(publishedExample), File.ReadAllBytes(configPath), "Bootstrap must copy exact example bytes.");
            File.WriteAllText(configPath, File.ReadAllText(configPath).Replace(
                "\"ClientSecret\": \"REPLACE_ME\"", "\"ClientSecret\": \"SECRET_BOOTSTRAP_SENTINEL\"", StringComparison.Ordinal));
            Assert.IsTrue(File.ReadAllText(configPath).Contains("SECRET_BOOTSTRAP_SENTINEL", StringComparison.Ordinal));
            var starterBytes = File.ReadAllBytes(configPath);
            var placeholders = await RunPublishedArguments(publish, []);
            Assert.AreNotEqual(0, placeholders.ExitCode);
            StringAssert.Contains(placeholders.StandardError, "placeholder REPLACE_ME");
            Assert.IsFalse((placeholders.StandardOutput + placeholders.StandardError).Contains("SECRET_BOOTSTRAP_SENTINEL", StringComparison.Ordinal));
            CollectionAssert.AreEqual(starterBytes, File.ReadAllBytes(configPath), "Rejected placeholders must not rewrite the starter file.");
            StringAssert.Contains(placeholders.StandardError, "Application bootstrap started");
            StringAssert.Contains(placeholders.StandardError, "Application startup or hosting failed");
            Assert.IsFalse(Directory.Exists(logDirectory), "Failures before configured logging must remain stderr-only without replay files.");

            var configuration = AcceptanceConfiguration();
            var configurationText = configuration.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            var configurationBytes = Encoding.UTF8.GetBytes(configurationText);
            File.WriteAllText(configPath, configurationText);
            LocalFileSystemPolicy.RequireLocalPhysicalPath(configPath, "Synthetic conventional configuration");
            var directValidation = InvokePublishedValidation(Path.Combine(publish, "SsrsPortal.dll"), configPath);
            Assert.IsTrue(directValidation.Valid, directValidation.Diagnostic);
            var toolkitEnvironmentValidation = InToolkitMinimalEnvironment(() =>
                InvokePublishedValidation(Path.Combine(publish, "SsrsPortal.dll"), configPath));
            Assert.IsTrue(toolkitEnvironmentValidation.Valid, toolkitEnvironmentValidation.Diagnostic);

            var success = await RunValidator(publish, configPath);
            Assert.IsTrue(success.Valid, success.Diagnostic);

            var keyConfiguration = configuration.DeepClone().AsObject();
            var keySettings = new JsonObject { ["KeyRingDirectory"] = keyDirectory };
            keyConfiguration["DataProtection"] = keySettings;
            File.WriteAllText(configPath, keyConfiguration.ToJsonString());
            var unknownKeySetting = await RunValidator(publish, configPath);
            Assert.AreEqual("DataProtection.UnknownSetting", unknownKeySetting.Diagnostic);
            var unknownKeyStartup = await RunPublishedArguments(publish, []);
            Assert.AreNotEqual(0, unknownKeyStartup.ExitCode);
            StringAssert.Contains(unknownKeyStartup.StandardError, "Remove unrecognized settings from DataProtection");

            keySettings.Remove("KeyRingDirectory");
            var managedApplication = Path.Combine(root!, "Application");
            keySettings["KeyRingPath"] = Path.Combine(managedApplication, "Keys");
            var overlappingConfiguration = Encoding.UTF8.GetBytes(keyConfiguration.ToJsonString());
            File.WriteAllBytes(configPath, overlappingConfiguration);
            var overlap = await RunValidator(publish, configPath);
            Assert.AreEqual("DataProtection.KeyRingPath.OverlapsApplication", overlap.Diagnostic);
            CollectionAssert.AreEqual(overlappingConfiguration, File.ReadAllBytes(configPath));
            Assert.IsFalse(Directory.Exists(managedApplication), "Staged validation must leave the installed application path untouched.");
            File.WriteAllBytes(configPath, configurationBytes);
            Assert.IsFalse(Directory.Exists(keyDirectory), "Configuration validation must not create or require a key directory.");
            Directory.CreateDirectory(keyDirectory);
            LocalFileSystemPolicy.RequireLocalPhysicalPath(keyDirectory, "Synthetic persistent key ring");
            var emptyKeys = FileInventory(keyDirectory);

            // Validation must reject a nonconventional configuration path before any file access.
            var legacyRoot = Path.Combine(artifacts, "clc-" + targetId);
            var legacyConfig = await RunValidator(publish, Path.Combine(legacyRoot, "Config", "application.json"));
            Assert.AreEqual("ConfigurationPath.Mismatch", legacyConfig.Diagnostic);
            AssertInventory(emptyKeys, keyDirectory);
            Assert.IsFalse(Directory.Exists(logDirectory), "Validate-only must not initialize file logging.");

            foreach (var encoding in BomEncodings())
            {
                var encoded = EncodeWithPreamble(configurationText, encoding);
                File.WriteAllBytes(configPath, encoded);
                var bomValidation = await RunValidator(publish, configPath);
                Assert.IsTrue(bomValidation.Valid, bomValidation.Diagnostic);
                CollectionAssert.AreEqual(encoded, File.ReadAllBytes(configPath), encoding.WebName + " validation must leave source bytes unchanged.");
                AssertInventory(emptyKeys, keyDirectory);
                Assert.IsFalse(Directory.Exists(logDirectory), "Validate-only encoding detection must not initialize logging.");
            }
            var malformedUtf8 = EncodeWithPreamble(configurationText, new UTF8Encoding(true, true)).Append((byte)0xff).ToArray();
            File.WriteAllBytes(configPath, malformedUtf8);
            var malformedEncodingValidation = await RunValidator(publish, configPath);
            Assert.IsFalse(malformedEncodingValidation.Valid);
            Assert.AreEqual("ConfigurationFile.Invalid", malformedEncodingValidation.Diagnostic);
            CollectionAssert.AreEqual(malformedUtf8, File.ReadAllBytes(configPath));
            AssertInventory(emptyKeys, keyDirectory);
            Assert.IsFalse(Directory.Exists(logDirectory), "Malformed validate-only encoding must not initialize logging.");
            File.WriteAllBytes(configPath, configurationBytes);

            foreach (var validationIntent in new[] { "--Validate-Deployment", "--validate-deployment=unexpected" })
            {
                var intentResult = await RunPublishedArguments(publish, [validationIntent]);
                Assert.AreEqual(1, intentResult.ExitCode);
                Assert.AreEqual("", intentResult.StandardError);
                Assert.IsLessThan(8192, Encoding.UTF8.GetByteCount(intentResult.StandardOutput));
                var intent = ValidatorResponse.Read(intentResult.StandardOutput);
                Assert.IsFalse(intent.Valid);
                Assert.AreEqual("InvalidValidationArguments", intent.Diagnostic);
            }
            AssertInventory(emptyKeys, keyDirectory);
            Assert.IsFalse(Directory.Exists(logDirectory), "Malformed validation-intent variants must not start the web host.");

            var spoofedProgramData = Path.Combine(artifacts, "spoofed-programdata");
            var spoofedPathValidation = await RunValidator(publish, configPath, programDataOverride: spoofedProgramData);
            Assert.IsFalse(spoofedPathValidation.Valid);
            Assert.AreEqual("ConfigurationPath.Unavailable", spoofedPathValidation.Diagnostic);
            Assert.IsFalse(Directory.Exists(spoofedProgramData), "ProgramData environment values cannot redirect the conventional path.");
            AssertInventory(emptyKeys, keyDirectory);

            var systemDriveRoot = Path.GetPathRoot(Environment.SystemDirectory);
            Assert.IsTrue(systemDriveRoot is { Length: >= 2 } && char.IsAsciiLetter(systemDriveRoot[0]) && systemDriveRoot[1] == ':');
            var spoofedSystemDrive = string.Equals(systemDriveRoot[..2], "Z:", StringComparison.OrdinalIgnoreCase) ? "Y:" : "Z:";
            var systemDriveValidation = await RunValidator(publish, configPath, systemDriveOverride: spoofedSystemDrive);
            Assert.IsFalse(systemDriveValidation.Valid);
            Assert.AreEqual("ConfigurationPath.Unavailable", systemDriveValidation.Diagnostic);
            AssertInventory(emptyKeys, keyDirectory);
            Assert.IsFalse(Directory.Exists(logDirectory), "A spoofed SystemDrive cannot redirect configuration validation or logging.");
            var rejectedAddress = ReserveLoopbackAddress();
            using (var rejectedHost = StartPublishedProgram(publish, rejectedAddress, spoofedSystemDrive))
            {
                try
                {
                    Assert.IsTrue(rejectedHost.WaitForExit(10000), "A web process with a forged SystemDrive must fail closed promptly.");
                    Assert.AreNotEqual(0, rejectedHost.ExitCode);
                }
                finally { if (!rejectedHost.HasExited) { StopPublishedProgram(rejectedHost); } }
            }
            Assert.IsFalse(Directory.Exists(logDirectory), "A rejected forged SystemDrive must not create logging output.");
            AssertInventory(emptyKeys, keyDirectory);

            var invalidConfiguration = configuration.DeepClone().AsObject();
            invalidConfiguration["AllowedHosts"] = false;
            File.WriteAllText(configPath, invalidConfiguration.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var failure = await RunValidator(publish, configPath);
            Assert.IsFalse(failure.Valid);
            Assert.AreEqual("AllowedHosts.Invalid", failure.Diagnostic);
            AssertInventory(emptyKeys, keyDirectory);
            Assert.IsFalse(Directory.Exists(logDirectory), "Rejected validate-only inputs must not create logs.");

            using (var sqlSink = new TcpListener(IPAddress.Loopback, 0))
            {
                sqlSink.Start();
                var sqlPort = ((IPEndPoint)sqlSink.LocalEndpoint).Port;
                var enabledConfiguration = configuration.DeepClone().AsObject();
                enabledConfiguration["CatalogMonitor"]!["Enabled"] = true;
                enabledConfiguration["CatalogMonitor"]!["ConnectionString"] =
                    $"Server=127.0.0.1,{sqlPort};Database=ReportServer;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;Connect Timeout=1";
                enabledConfiguration["Subscriptions"]!["Enabled"] = true;
                enabledConfiguration["Subscriptions"]!["ConnectionString"] =
                    $"Server=127.0.0.1,{sqlPort};Database=SsrsWeb;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=1";
                enabledConfiguration["Subscriptions"]!["PostmarkServerToken"] = "synthetic-validator-token";
                enabledConfiguration["Subscriptions"]!["PortalBaseUrl"] = "https://reports.example.invalid";
                enabledConfiguration["Subscriptions"]!["From"] = "reports@example.invalid";
                enabledConfiguration["Subscriptions"]!["MessageStream"] = "outbound";
                File.WriteAllText(configPath, enabledConfiguration.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

                var enabledValidation = await RunValidator(publish, configPath);
                Assert.IsTrue(enabledValidation.Valid, enabledValidation.Diagnostic);
                Assert.IsFalse(sqlSink.Pending(), "Validate-only must not establish SQL connections for enabled options.");
                AssertInventory(emptyKeys, keyDirectory);
                Assert.IsFalse(Directory.Exists(logDirectory), "Validate-only with enabled options must not initialize logging.");
            }

            configuration["Portal"]!["Diagnostics"] = new JsonObject { ["ShowDetailsInBrowser"] = true };
            File.WriteAllText(configPath, configuration.ToJsonString());
            var diagnosticFailure = await RunValidator(publish, configPath);
            Assert.IsFalse(diagnosticFailure.Valid);
            Assert.AreEqual("Portal.Diagnostics.ShowDetailsInBrowser.MustBeFalse", diagnosticFailure.Diagnostic);
            var failedStartup = await RunPublishedArguments(publish, ["--environment", "Production", "--urls", ReserveLoopbackAddress()]);
            Assert.AreNotEqual(0, failedStartup.ExitCode);
            StringAssert.Contains(failedStartup.StandardError, "Portal:Diagnostics:ShowDetailsInBrowser");
            AssertInventory(emptyKeys, keyDirectory);

            // The staged location is external to the installed Application, but is this process's actual content root.
            keySettings["KeyRingPath"] = publish;
            File.WriteAllText(configPath, keyConfiguration.ToJsonString());
            var stagedPathValidation = await RunValidator(publish, configPath);
            Assert.IsTrue(stagedPathValidation.Valid, stagedPathValidation.Diagnostic);
            var overlappingStartup = await RunPublishedArguments(publish, []);
            Assert.AreNotEqual(0, overlappingStartup.ExitCode);
            StringAssert.Contains(overlappingStartup.StandardError, "key directory must be outside application content");
            AssertInventory(emptyKeys, keyDirectory);

            configuration["Portal"]!["Diagnostics"]!["ShowDetailsInBrowser"] = false;
            File.WriteAllText(configPath, configuration.ToJsonString());
            var correctedValidation = await RunValidator(publish, configPath);
            Assert.IsTrue(correctedValidation.Valid, correctedValidation.Diagnostic);
            Directory.Delete(keyDirectory);
            var missingKeyStartup = await RunPublishedArguments(publish, ["--environment", "Production", "--urls", ReserveLoopbackAddress()]);
            Assert.AreNotEqual(0, missingKeyStartup.ExitCode);
            Assert.IsFalse(Directory.Exists(keyDirectory), "The runtime requires a provisioned key directory.");
            Directory.CreateDirectory(keyDirectory);

            var address = ReserveLoopbackAddress();
            process = StartPublishedProgram(publish, address);
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromSeconds(2) };
            var readiness = await WaitForReadiness(client, process, address, TimeSpan.FromSeconds(30));
            AssertReadiness(readiness, publishedIdentity);
            Assert.IsTrue(Directory.Exists(logDirectory), "The actual host should initialize its conventional Logs directory.");
            var startupLogs = string.Join('\n', Directory.GetFiles(logDirectory, "*.log").Select(path =>
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            }));
            StringAssert.Contains(startupLogs, "Persistent file logging configured/verified");
            Assert.IsFalse(startupLogs.Contains("Application bootstrap started", StringComparison.Ordinal), "Bootstrap stderr must not be replayed into configured files.");
            Assert.IsTrue(Directory.GetFiles(keyDirectory, "key-*.xml").Length > 0, "The runtime identity should persist a key at startup.");

            string protectedCookie;
            var keysBeforeCookieProbe = FileInventory(keyDirectory);
            using (var keyServices = CreateDataProtectionServices(keyDirectory))
            {
                var protector = keyServices.GetRequiredService<IDataProtectionProvider>().CreateProtector("future-version-probe");
                protectedCookie = protector.Protect("valid-current-ciphertext");
                Assert.AreEqual("valid-current-ciphertext", protector.Unprotect(protectedCookie));
            }
            AssertInventory(keysBeforeCookieProbe, keyDirectory);

            var retainedKeys = FileInventory(keyDirectory);
            var retainedConfiguration = File.ReadAllBytes(configPath);
            StopPublishedProgram(process);
            process.Dispose();
            process = null;
            AssertInventory(retainedKeys, keyDirectory);
            CollectionAssert.AreEqual(retainedConfiguration, File.ReadAllBytes(configPath));

            var retainedValidation = await RunValidator(publish, configPath);
            Assert.IsTrue(retainedValidation.Valid, retainedValidation.Diagnostic);
            AssertInventory(retainedKeys, keyDirectory);

            var originalKeyFiles = FileInventory(keyDirectory);
            foreach (var keyPath in originalKeyFiles.Keys.Where(path => Path.GetFileName(path).StartsWith("key-", StringComparison.OrdinalIgnoreCase)))
            { SetFutureAppDecryptorVersion(keyPath); }
            var futureVersionKeys = FileInventory(keyDirectory);
            var logsBeforeFutureVersion = FileInventory(logDirectory);
            try
            {
                var futureVersionValidation = await RunValidator(publish, configPath);
                Assert.IsTrue(futureVersionValidation.Valid, "Application startup owns retained-key validation.");
                AssertInventory(futureVersionKeys, keyDirectory);
                AssertInventory(logsBeforeFutureVersion, logDirectory);

                var rejectedRuntimeAddress = ReserveLoopbackAddress();
                using (var rejectedRuntime = StartPublishedProgram(publish, rejectedRuntimeAddress))
                {
                    Assert.IsTrue(rejectedRuntime.WaitForExit(10000), "The fresh Release process must reject an unbindable retained decryptor before hosting or protecting.");
                    Assert.AreNotEqual(0, rejectedRuntime.ExitCode);
                }
                AssertInventory(futureVersionKeys, keyDirectory);
                CollectionAssert.AreEqual(retainedConfiguration, File.ReadAllBytes(configPath), "Rejected startup must preserve the conventional configuration bytes.");
                AssertStartupLogsDoNotExposeRetainedKeyMetadata(logDirectory);
            }
            finally
            {
                foreach (var original in originalKeyFiles) { File.WriteAllBytes(original.Key, original.Value); }
            }
            AssertInventory(retainedKeys, keyDirectory);

            configuration["Deployment"] = new JsonObject { ["ConfigurationRevision"] = "REPLACE_ME" };
            configuration["DataProtection"] = new JsonObject { ["KeyStoreCompatibilityId"] = "REPLACE_ME" };
            File.WriteAllText(configPath, configuration.ToJsonString());
            var legacyConfigurationBytes = File.ReadAllBytes(configPath);
            var legacyValidation = await RunValidator(publish, configPath);
            Assert.IsTrue(legacyValidation.Valid, legacyValidation.Diagnostic);
            var secondAddress = ReserveLoopbackAddress();
            process = StartPublishedProgram(publish, secondAddress);
            var restartedReadiness = await WaitForReadiness(client, process, secondAddress, TimeSpan.FromSeconds(30));
            AssertReadiness(restartedReadiness, publishedIdentity);
            StopPublishedProgram(process);
            process.Dispose();
            process = null;
            AssertInventory(retainedKeys, keyDirectory);
            CollectionAssert.AreEqual(legacyConfigurationBytes, File.ReadAllBytes(configPath));
        }
        finally
        {
            if (process is { HasExited: false })
            {
                try { process.Kill(entireProcessTree: true); process.WaitForExit(10000); }
                catch (InvalidOperationException) { }
            }
            process?.Dispose();
            if (ownsStaging && Directory.Exists(stagingRoot))
            {
                if (Directory.GetFileSystemEntries(stagingRoot).Length == 0) { Directory.Delete(stagingRoot); }
            }
            if (ownsRoot && root is not null) { CleanupOwnedProgramData(root, markerName, markerValue); }
        }
    }

    [TestMethod]
    public async Task SyntheticReleaseIdentityDoesNotReadOrMutateDirtyGitState()
    {
        var artifacts = CreateArtifacts("synthetic-identity-regression");
        var repository = Path.Combine(artifacts, "controlled-repository");
        Directory.CreateDirectory(repository);
        var poisonedWorkspace = Path.Combine(artifacts, "poisoned-parent-git-state");
        var poisonedGitDirectory = Path.Combine(poisonedWorkspace, ".git");
        var poisonedObjects = Path.Combine(poisonedGitDirectory, "objects");
        Directory.CreateDirectory(Path.Combine(poisonedObjects, "aa"));
        var poisonedIndex = Path.Combine(poisonedGitDirectory, "index");
        var poisonedIndexBytes = Encoding.UTF8.GetBytes("synthetic poisoned parent index");
        var poisonedObjectPath = Path.Combine(poisonedObjects, "aa", "synthetic-object-sentinel");
        var poisonedObjectBytes = Encoding.UTF8.GetBytes("synthetic poisoned parent object directory");
        File.WriteAllBytes(poisonedIndex, poisonedIndexBytes);
        File.WriteAllBytes(poisonedObjectPath, poisonedObjectBytes);
        var oldGitEnvironment = new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_OBJECT_DIRECTORY", "GIT_INDEX_FILE", "GIT_ALTERNATE_OBJECT_DIRECTORIES" }
            .ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.OrdinalIgnoreCase);
        try
        {
            Environment.SetEnvironmentVariable("GIT_DIR", poisonedGitDirectory);
            Environment.SetEnvironmentVariable("GIT_WORK_TREE", poisonedWorkspace);
            Environment.SetEnvironmentVariable("GIT_OBJECT_DIRECTORY", poisonedObjects);
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", poisonedIndex);
            Environment.SetEnvironmentVariable("GIT_ALTERNATE_OBJECT_DIRECTORIES", poisonedObjects);
            await RunSyntheticGit(repository, artifacts, "init", "--quiet");
            await RunSyntheticGit(repository, artifacts, "-c", "user.name=Synthetic test", "-c", "user.email=test@example.invalid",
                "commit", "--allow-empty", "--quiet", "-m", "Synthetic controlled baseline");
            var sentinel = Path.Combine(repository, "untracked-sentinel.txt");
            var sentinelContents = Encoding.UTF8.GetBytes("Synthetic untracked content; contains no operational values.");
            File.WriteAllBytes(sentinel, sentinelContents);

            var before = GitStateSnapshot(repository);
            var syntheticIdentity = PrepareSyntheticReleaseIdentity("v1-0-0-dev-1", repository);
            Assert.AreEqual(SyntheticReleaseSourceCommit, syntheticIdentity.SourceCommit);
            Assert.AreEqual(40, syntheticIdentity.SourceCommit.Length);
            Assert.IsTrue(syntheticIdentity.SourceCommit.All(character => character == '1'));
            var identityAssembly = CreateIdentityAssembly("ssrs-web", syntheticIdentity.ReleaseId, syntheticIdentity.SourceCommit, "Release");
            Assert.IsTrue(ClcApplicationIdentity.ReadFromAssembly(identityAssembly, "ssrs-web").IsRelease);
            Assert.IsFalse(Encoding.UTF8.GetString(sentinelContents).Contains(syntheticIdentity.SourceCommit, StringComparison.Ordinal));
            Assert.IsTrue(File.Exists(sentinel), "The fixture sentinel remains untracked in its isolated test repository.");
            Assert.IsTrue(File.ReadAllBytes(Path.Combine(repository, ".git", "index")).Length > 0);
            AssertGitState(before, repository);
            CollectionAssert.AreEqual(sentinelContents, File.ReadAllBytes(sentinel));
            CollectionAssert.AreEqual(poisonedIndexBytes, File.ReadAllBytes(poisonedIndex));
            CollectionAssert.AreEqual(poisonedObjectBytes, File.ReadAllBytes(poisonedObjectPath));
        }
        finally
        {
            foreach (var variable in oldGitEnvironment)
            { Environment.SetEnvironmentVariable(variable.Key, variable.Value); }
        }
        foreach (var file in Directory.GetFiles(artifacts, "*", SearchOption.AllDirectories))
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            { throw new InvalidOperationException("Reparse point found in the owned synthetic Git fixture; cleanup stopped."); }
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private static JsonObject AcceptanceConfiguration() => new()
    {
        ["AllowedHosts"] = "localhost;127.0.0.1",
        ["Portal"] = new JsonObject
        {
            ["UseMock"] = false, ["TestAuth"] = false,
            ["ReportServer"] = "https://127.0.0.1:1/ReportServer", ["ReportAccessPolicy"] = "GlobalBlocklist",
            ["AllowedRoots"] = new JsonArray("/Synthetic"), ["ExcludedPrefixes"] = new JsonArray()
        },
        ["Entra"] = new JsonObject
        {
            ["ClientId"] = Guid.NewGuid().ToString("D"), ["ClientSecret"] = "synthetic-unused-secret",
            ["AllowedTenantIds"] = new JsonArray("00000000-0000-0000-0000-000000000123")
        },
        ["CatalogMonitor"] = new JsonObject { ["Enabled"] = false, ["ConnectionString"] = null },
        ["Subscriptions"] = new JsonObject
        {
            ["Enabled"] = false, ["ConnectionString"] = null, ["PostmarkServerToken"] = null,
            ["PortalBaseUrl"] = null, ["From"] = null, ["MessageStream"] = null
        },
        ["Logging"] = new JsonObject
        {
            ["File"] = new JsonObject { ["Enabled"] = true, ["RetentionDays"] = 30 },
            ["LogLevel"] = new JsonObject { ["Default"] = "Information", ["Microsoft"] = "Warning", ["Microsoft.AspNetCore"] = "Warning" }
        }
    };

    private static Encoding[] BomEncodings() =>
    [
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true)
    ];

    private static byte[] EncodeWithPreamble(string text, Encoding encoding) =>
        encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();

    private static ServiceProvider CreateDataProtectionServices(string keyDirectory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        PersistentKeys.Configure(services, keyDirectory);
        return services.BuildServiceProvider();
    }

    private static void SetFutureAppDecryptorVersion(string keyPath)
    {
        var document = XDocument.Load(keyPath);
        var encrypted = document.Descendants(XName.Get("encryptedSecret", "http://schemas.asp.net/2015/03/dataProtection")).Single();
        var parts = ((string)encrypted.Attribute("decryptorType")!).Split(',');
        var versionIndex = Array.FindIndex(parts, part => part.TrimStart().StartsWith("Version=", StringComparison.OrdinalIgnoreCase));
        if (versionIndex < 0) { throw new InvalidDataException("Generated app decryptor identity omitted its assembly version."); }
        parts[versionIndex] = " Version=999.0.0.0";
        encrypted.SetAttributeValue("decryptorType", string.Join(',', parts));
        document.Save(keyPath);
    }

    private static async Task<ValidatorResponse> RunValidator(string publish, string configPath,
        string? programDataOverride = null, string? systemDriveOverride = null)
    {
        var start = NewProcess(DotnetHost(), publish, preserveEnvironment: false);
        foreach (var argument in new[] { Path.Combine(publish, "SsrsPortal.dll"), "--validate-deployment", "--configuration-path", configPath,
            "--environment", "Production" }) { start.ArgumentList.Add(argument); }
        if (programDataOverride is not null) { start.Environment["ProgramData"] = programDataOverride; }
        if (systemDriveOverride is not null) { start.Environment["SystemDrive"] = systemDriveOverride; }
        var result = await RunProcess(start, TimeSpan.FromSeconds(15));
        Assert.AreEqual("", result.StandardError, "The validation child must keep diagnostics off stderr.");
        Assert.IsLessThan(8192, Encoding.UTF8.GetByteCount(result.StandardOutput), "Validation stdout must be bounded to 8 KiB.");
        Assert.IsFalse(result.StandardOutput.Contains("synthetic-unused-secret", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(result.StandardOutput);
        CollectionAssert.AreEquivalent(new[] { "validationContractVersion", "valid", "diagnostic" },
            document.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        var response = ValidatorResponse.Read(result.StandardOutput);
        Assert.AreEqual(2, response.ValidationContractVersion);
        if (response.Valid) { Assert.IsNull(response.Diagnostic); }
        Assert.AreEqual(response.Valid ? 0 : 1, result.ExitCode, result.StandardOutput + result.StandardError);
        return response;
    }

    private static Task<ProcessResult> RunPublishedArguments(string publish, string[] arguments)
    {
        var start = NewProcess(DotnetHost(), publish, preserveEnvironment: false);
        start.ArgumentList.Add(Path.Combine(publish, "SsrsPortal.dll"));
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        return RunProcess(start, TimeSpan.FromSeconds(15));
    }

    private static Process StartPublishedProgram(string publish, string address, string? systemDriveOverride = null)
    {
        var start = NewProcess(DotnetHost(), publish, preserveEnvironment: false);
        start.ArgumentList.Add(Path.Combine(publish, "SsrsPortal.dll"));
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(address);
        if (systemDriveOverride is not null) { start.Environment["SystemDrive"] = systemDriveOverride; }
        var process = Process.Start(start) ?? throw new InvalidOperationException("Published web process did not start.");
        _ = DrainBounded(process.StandardOutput, 32768);
        _ = DrainBounded(process.StandardError, 32768);
        return process;
    }

    private static async Task<JsonDocument> WaitForReadiness(HttpClient client, Process process, string address, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        Exception? last = null;
        while (!deadline.IsCancellationRequested)
        {
            if (process.HasExited) { throw new InvalidOperationException("Published Program exited before readiness was served."); }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, address + "/health/ready");
                request.Headers.TryAddWithoutValidation("Cookie", "__Host-Portal=invalid");
                using var response = await client.SendAsync(request, deadline.Token);
                var bytes = await response.Content.ReadAsByteArrayAsync(deadline.Token);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    Assert.IsLessThan(4096, bytes.Length, "Readiness response must be bounded to 4 KiB.");
                    Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
                    Assert.IsTrue(response.Headers.CacheControl?.NoStore);
                    Assert.IsFalse(response.Headers.Contains("Set-Cookie"));
                    Assert.IsNull(response.Headers.Location);
                    Assert.AreEqual(0, response.Headers.WwwAuthenticate.Count);
                    return JsonDocument.Parse(bytes);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException) { last = exception; }
            await Task.Delay(200, deadline.Token);
        }
        throw new TimeoutException("Published Program did not become ready within the bounded loopback deadline.", last);
    }

    private static void AssertReadiness(JsonDocument readiness, PublishedIdentity identity)
    {
        using (readiness)
        {
            var root = readiness.RootElement;
            CollectionAssert.AreEquivalent(new[] { "readinessContractVersion", "status", "applicationId", "releaseId", "sourceCommit",
                "runtimeEnvironment" }, root.EnumerateObject().Select(property => property.Name).ToArray());
            Assert.AreEqual(2, root.GetProperty("readinessContractVersion").GetInt32());
            Assert.AreEqual("ready", root.GetProperty("status").GetString());
            Assert.AreEqual(identity.ApplicationId, root.GetProperty("applicationId").GetString());
            Assert.AreEqual(identity.ReleaseId, root.GetProperty("releaseId").GetString());
            Assert.AreEqual(identity.SourceCommit, root.GetProperty("sourceCommit").GetString());
            Assert.AreEqual("Production", root.GetProperty("runtimeEnvironment").GetString());
        }
    }

    private static string ReserveLoopbackAddress()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string CreateOwnedEmptySibling(string parent)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var path = Path.Combine(parent, "clc-ssrs-web-codex-test-" + Guid.NewGuid().ToString("N"));
            if (CreateDirectoryExclusive(path, IntPtr.Zero)) { return path; }
            var error = Marshal.GetLastWin32Error();
            if (error != 183) { throw new Win32Exception(error, "Could not create the private empty ProgramData sibling."); }
        }
        throw new IOException("Could not allocate a unique ProgramData sibling after five attempts.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateDirectoryW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryExclusive(string path, IntPtr securityAttributes);

    private static void StopPublishedProgram(Process process)
    {
        if (process.HasExited) { return; }
        process.Kill(entireProcessTree: true);
        if (!process.WaitForExit(10000)) { throw new TimeoutException("Published Program did not stop within the bounded cleanup deadline."); }
    }

    private static Dictionary<string, byte[]> FileInventory(string directory) => Directory.GetFiles(directory)
        .ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static void AssertInventory(Dictionary<string, byte[]> expected, string directory)
    {
        var actual = FileInventory(directory);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var file in expected) { CollectionAssert.AreEqual(file.Value, actual[file.Key]); }
    }

    private static void AssertStartupLogsDoNotExposeRetainedKeyMetadata(string logDirectory)
    {
        foreach (var path in Directory.GetFiles(logDirectory, "*.log"))
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(path));
            Assert.IsFalse(text.Contains("decryptorType", StringComparison.OrdinalIgnoreCase), "Startup logs must not disclose retained key XML metadata.");
            Assert.IsFalse(text.Contains("999.0.0.0", StringComparison.Ordinal), "Startup logs must not disclose a rejected assembly identity.");
        }
    }

    private static void WriteCreateNew(string path, string value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(value);
    }

    private static void CleanupOwnedProgramData(string root, string markerName, string markerValue)
    {
        var marker = Path.Combine(root, markerName);
        if (!File.Exists(marker) || File.ReadAllText(marker) != markerValue)
        { throw new InvalidOperationException("Synthetic ProgramData ownership marker is missing or changed; cleanup stopped."); }

        var expectedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { root, Path.Combine(root, "Config"), Path.Combine(root, "Keys"), Path.Combine(root, "Logs") };
        foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
        {
            if (!expectedDirectories.Contains(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            { throw new InvalidOperationException("Unexpected or reparse-point directory found in synthetic ProgramData; cleanup stopped."); }
        }

        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        foreach (var file in files)
        {
            if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            { throw new InvalidOperationException("Reparse-point file found in synthetic ProgramData; cleanup stopped."); }
            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            var known = relative.Equals(markerName, StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("Config/application.json", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(relative, @"\AKeys/key-[a-f0-9-]{36}\.xml\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                relative.Equals("Logs/.clc-logging-writer.lock", StringComparison.Ordinal) ||
                Regex.IsMatch(relative, @"\ALogs/[0-9]{4}-[0-9]{2}-[0-9]{2}\.log\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!known) { throw new InvalidOperationException("Unexpected file found in synthetic ProgramData; cleanup stopped."); }
        }

        foreach (var file in files) { File.Delete(file); }
        foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
        { Directory.Delete(directory, recursive: false); }
        Directory.Delete(root, recursive: false);
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        { if (File.Exists(Path.Combine(directory.FullName, "SsrsPortal.slnx"))) { return directory.FullName; } }
        throw new InvalidOperationException("Repository root could not be located.");
    }

    private static PublishedIdentity ReadPublishedIdentity(string assemblyPath)
    {
        var loadContext = new PublishedAssemblyLoadContext(assemblyPath);
        try
        {
            var assembly = loadContext.LoadPublishedAssembly(assemblyPath);
            var package = loadContext.LoadFromAssemblyName(new AssemblyName("Clc.Deployment.AspNetCore"));
            var type = package.GetType("Clc.Deployment.AspNetCore.ClcApplicationIdentity", throwOnError: true)!;
            var read = type.GetMethod("ReadFromAssembly", BindingFlags.Public | BindingFlags.Static)!;
            var identity = read.Invoke(null, [assembly, "ssrs-web"])!;
            string ReadString(string name) => (string)type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public)!.GetValue(identity)!;
            var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(attribute => attribute.Key, attribute => attribute.Value);
            var isRelease = (bool)type.GetProperty("IsRelease", BindingFlags.Instance | BindingFlags.Public)!.GetValue(identity)!;
            return new(ReadString("ApplicationId"), ReadString("ReleaseId"), ReadString("SourceCommit"),
                metadata["Clc.IdentityKind"]!, metadata["Clc.ReleaseTag"]!, metadata["Clc.TargetId"]!, isRelease);
        }
        finally { loadContext.Unload(); }
    }

    private static ValidatorResponse InvokePublishedValidation(string assemblyPath, string configPath)
    {
        var loadContext = new PublishedAssemblyLoadContext(assemblyPath);
        try
        {
            var assembly = loadContext.LoadPublishedAssembly(assemblyPath);
            var contractType = assembly.GetType("SsrsPortal.Configuration.DeploymentContract", throwOnError: true)!;
            var tryRun = contractType.GetMethod("TryRun", BindingFlags.Static | BindingFlags.NonPublic)!;
            string[] arguments = ["--validate-deployment", "--configuration-path", configPath, "--environment", "Production"];
            using var output = new StringWriter();
            object[] inputs = [arguments, assembly, output, 0];
            try { Assert.AreEqual(true, tryRun.Invoke(null, inputs)); }
            catch (TargetInvocationException exception)
            {
                throw new InvalidOperationException("Published direct validation threw " + exception.InnerException?.GetType().FullName +
                    " at " + exception.InnerException?.StackTrace);
            }
            var response = ValidatorResponse.Read(output.ToString());
            Assert.AreEqual(response.Valid ? 0 : 1, (int)inputs[3]);
            return response;
        }
        finally { loadContext.Unload(); }
    }

    private static T InToolkitMinimalEnvironment<T>(Func<T> action)
    {
        var inherited = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(entry => entry.Key.ToString()!, entry => entry.Value?.ToString(), StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var name in inherited.Keys) { Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process); }
            foreach (var name in new[] { "SystemRoot", "WINDIR" })
            {
                if (inherited.TryGetValue(name, out var value) && value is not null)
                { Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process); }
            }
            return action();
        }
        finally
        {
            foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(key => key.ToString()!))
            { Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process); }
            foreach (var variable in inherited.Where(pair => pair.Value is not null))
            { Environment.SetEnvironmentVariable(variable.Key, variable.Value, EnvironmentVariableTarget.Process); }
        }
    }

    private sealed record PublishedIdentity(string ApplicationId, string ReleaseId, string SourceCommit, string Kind, string ReleaseTag, string TargetId, bool IsRelease);

    private sealed class PublishedAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver resolver;
        internal PublishedAssemblyLoadContext(string assemblyPath) : base("ssrs-published-identity-test", isCollectible: true)
        { resolver = new AssemblyDependencyResolver(assemblyPath); }
        internal Assembly LoadPublishedAssembly(string path)
        {
            using var stream = File.OpenRead(path);
            return LoadFromStream(stream);
        }
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var path = resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadPublishedAssembly(path);
        }
    }

    private static async Task RunSyntheticGit(string repository, string settingsRoot, params string[] arguments)
    {
        var emptyConfiguration = Path.Combine(settingsRoot, "empty-git-config");
        var emptyTemplates = Path.Combine(settingsRoot, "empty-git-templates");
        var emptyHooks = Path.Combine(settingsRoot, "empty-git-hooks");
        if (!File.Exists(emptyConfiguration)) { using (File.Create(emptyConfiguration)) { } }
        Directory.CreateDirectory(emptyTemplates);
        Directory.CreateDirectory(emptyHooks);

        var start = NewProcess("git", repository, preserveEnvironment: false);
        start.Environment["GIT_CONFIG_GLOBAL"] = emptyConfiguration;
        start.Environment["GIT_CONFIG_SYSTEM"] = emptyConfiguration;
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_TEMPLATE_DIR"] = emptyTemplates;
        var allowedGitEnvironment = new HashSet<string>(["GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM", "GIT_CONFIG_NOSYSTEM", "GIT_TEMPLATE_DIR"],
            StringComparer.OrdinalIgnoreCase);
        Assert.IsFalse(start.Environment.Keys.Any(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase) && !allowedGitEnvironment.Contains(name)),
            "Synthetic Git children must not inherit repository, index, or object directory overrides.");
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(repository);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("core.hooksPath=" + emptyHooks);
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        var result = await RunProcess(start, TimeSpan.FromSeconds(30));
        Assert.AreEqual(0, result.ExitCode, result.StandardOutput + result.StandardError);
    }

    private static (string ReleaseId, string SourceCommit) PrepareSyntheticReleaseIdentity(string releaseId, string sourceRepository)
    {
        if (string.IsNullOrWhiteSpace(releaseId) || string.IsNullOrWhiteSpace(sourceRepository))
        { throw new ArgumentException("Synthetic acceptance identity inputs are required."); }
        return (releaseId, SyntheticReleaseSourceCommit);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" \t")]
    [DataRow("application.json")]
    public void PublishedCompanionRejectsNonAbsoluteValidatorPathBeforeCallingApplication(string invalidPath)
    {
        var validationCalls = 0;
        string? Validate(DeploymentValidationRequest request)
        {
            validationCalls++;
            return null;
        }
        string[] arguments = ["--validate-deployment", "--configuration-path", Path.GetTempPath(), "--environment", "Production"];
        Assert.IsTrue(ClcDeploymentValidator.TryRun(arguments, Validate, TextWriter.Null, out var exitCode));
        Assert.AreEqual(0, exitCode);
        Assert.AreEqual(1, validationCalls);

        arguments[2] = invalidPath;
        using var output = new StringWriter();
        Assert.IsTrue(ClcDeploymentValidator.TryRun(arguments, Validate, output, out exitCode));
        Assert.AreEqual(1, exitCode);
        var response = ValidatorResponse.Read(output.ToString());
        Assert.AreEqual(2, response.ValidationContractVersion);
        Assert.IsFalse(response.Valid);
        Assert.AreEqual("InvalidValidationArguments", response.Diagnostic);
        Assert.AreEqual(1, validationCalls);
    }

    private static Assembly CreateIdentityAssembly(string applicationId, string releaseId, string sourceCommit, string kind, string? releaseTag = "v1.0.0-dev.1", string? targetId = "ssrs-web-dev")
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Clc.SyntheticIdentity." + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        foreach (var pair in new[]
        {
            new KeyValuePair<string, string?>("Clc.ApplicationId", applicationId),
            new KeyValuePair<string, string?>("Clc.ReleaseId", releaseId),
            new KeyValuePair<string, string?>("Clc.SourceCommit", sourceCommit),
            new KeyValuePair<string, string?>("Clc.IdentityKind", kind),
            new KeyValuePair<string, string?>("Clc.ReleaseTag", releaseTag),
            new KeyValuePair<string, string?>("Clc.TargetId", targetId)
        })
        {
            if (pair.Value is null) { continue; }
            var constructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
            assembly.SetCustomAttribute(new CustomAttributeBuilder(constructor, [pair.Key, pair.Value]));
        }
        return assembly;
    }

    private static Dictionary<string, byte[]> GitStateSnapshot(string repository)
    {
        var gitDirectory = Path.Combine(repository, ".git");
        var objectDirectory = Path.Combine(gitDirectory, "objects");
        var paths = new[] { Path.Combine(gitDirectory, "index") }
            .Concat(Directory.GetFiles(objectDirectory, "*", SearchOption.AllDirectories));
        return paths.ToDictionary(path => Path.GetRelativePath(gitDirectory, path), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);
    }

    private static void AssertGitState(Dictionary<string, byte[]> expected, string repository)
    {
        var actual = GitStateSnapshot(repository);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var file in expected) { CollectionAssert.AreEqual(file.Value, actual[file.Key]); }
    }

    private static Task<ProcessResult> RunProcess(string executable, string workingDirectory, string[] arguments,
        TimeSpan timeout, bool preserveEnvironment)
    {
        var start = NewProcess(executable, workingDirectory, preserveEnvironment);
        foreach (var argument in arguments) { start.ArgumentList.Add(argument); }
        return RunProcess(start, timeout);
    }

    private static async Task<ProcessResult> RunProcess(ProcessStartInfo start, TimeSpan timeout)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Child process did not start.");
        var stdout = DrainBounded(process.StandardOutput, 32768);
        var stderr = DrainBounded(process.StandardError, 32768);
        using var deadline = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(deadline.Token); }
        catch
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            throw;
        }
        return new(process.ExitCode, await stdout, await stderr);
    }

    private static ProcessStartInfo NewProcess(string executable, string workingDirectory, bool preserveEnvironment)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (!preserveEnvironment)
        {
            var inherited = new[] { "SystemRoot", "WINDIR" }.ToDictionary(key => key,
                key => Environment.GetEnvironmentVariable(key), StringComparer.OrdinalIgnoreCase);
            start.Environment.Clear();
            foreach (var variable in inherited.Where(pair => pair.Value is not null)) { start.Environment[variable.Key] = variable.Value!; }
        }
        return start;
    }

    private static string DotnetHost()
    {
        var configured = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (configured is not null && Path.IsPathFullyQualified(configured) && File.Exists(configured)) { return configured; }
        var roots = new[] { Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") };
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var candidate = Path.Combine(root!, "dotnet.exe");
            if (File.Exists(candidate)) { return candidate; }
        }
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(entry, "dotnet.exe");
            if (File.Exists(candidate)) { return candidate; }
        }
        throw new FileNotFoundException("The installed dotnet.exe host could not be located for the isolated Windows acceptance child.");
    }

    private static async Task<string> DrainBounded(StreamReader reader, int maximumCharacters)
    {
        var output = new StringBuilder(Math.Min(maximumCharacters, 4096));
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer)) != 0)
        {
            var remaining = maximumCharacters - output.Length;
            if (remaining > 0) { output.Append(buffer, 0, Math.Min(remaining, count)); }
        }
        return output.ToString();
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
