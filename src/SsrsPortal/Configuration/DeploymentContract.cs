using System.Reflection;
using Clc.Deployment.AspNetCore;

namespace SsrsPortal.Configuration;

internal static class DeploymentContract
{
    internal static bool EnvironmentSupported(string value) => value is "Production" or "Staging";

    private const string ApplicationId = "ssrs-web";
    internal const string DirectoryName = "clc-" + ApplicationId;

    // Path discovery precedes host registration. Only strictly bound releases may use deployed storage.
    internal static string ReleaseDirectoryName(Assembly assembly)
    {
        if (ClcApplicationIdentity.ReadFromAssembly(assembly, ApplicationId).TargetId is null)
        {
            throw new InvalidOperationException("A compiled SSRS Web deployment target is required.");
        }
        return DirectoryName;
    }

    internal static bool TryRun(string[] args, Assembly applicationAssembly, TextWriter output, out int exitCode) =>
        ClcDeploymentValidator.TryRun(args, request => ValidateRequest(request, applicationAssembly), output, out exitCode);

    internal static string? ValidateRequest(DeploymentValidationRequest request, Assembly applicationAssembly, string? expectedPath = null)
    {
        var identity = ClcApplicationIdentity.ReadFromAssembly(applicationAssembly, ApplicationId);
        if (!identity.IsRelease) { return "ReleaseIdentity.Invalid"; }
        if (identity.TargetId is null) { return "ReleaseTarget.Invalid"; }

        try { ExternalConfigurationLoader.RejectPreLoadSources(null, development: false); }
        catch (InvalidOperationException) { return "ConfigurationSource.Ambiguous"; }

        string applicationRoot;
        try
        {
            var paths = ProgramDataPath.Paths;
            expectedPath ??= paths.ConfigurationFilePath;
            applicationRoot = Path.Combine(paths.ApplicationDataDirectory, "Application");
        }
        catch (InvalidOperationException) { return "ConfigurationPath.Unavailable"; }

        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (request.ConfigurationPath.Length > 4096) { return "ConfigurationPath.Invalid"; }
            if (!string.Equals(Path.GetFullPath(request.ConfigurationPath), Path.GetFullPath(expectedPath), comparison))
            {
                return "ConfigurationPath.Mismatch";
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return "ConfigurationPath.Invalid";
        }

        ApplicationConfiguration settings;
        try
        {
            using var configuration = ExternalConfigurationLoader.Load(request.ConfigurationPath);
            settings = ApplicationConfiguration.Read(configuration, development: false);
        }
        catch (InvalidOperationException exception) { return ConfigurationDiagnostics.Code(exception) ?? "ConfigurationFile.Invalid"; }

        try
        {
            return PersistentKeys.OverlapsApplication(settings.Keys.KeyRingPath, applicationRoot)
                ? "DataProtection.KeyRingPath.OverlapsApplication"
                : null;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return "DataProtection.KeyRingPath.Invalid";
        }
    }
}
