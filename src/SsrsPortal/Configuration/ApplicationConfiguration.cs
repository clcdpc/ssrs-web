using SsrsPortal.Core;
using SsrsPortal.Logging;
using SsrsPortal.Security;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.Configuration;

// Pure binding/validation: no service registration, database, HTTP, logging or key writes.
internal sealed record ApplicationConfiguration(PortalOptions Portal, CatalogMonitorOptions Monitor, EntraOptions Entra,
    SubscriptionOptions Subscriptions, PersistentKeyOptions Keys)
{
    internal static ApplicationConfiguration Read(IConfigurationRoot configuration, bool development)
    {
        var portal = ReadSection<PortalOptions>(configuration, "Portal", value => value.Validate(development));
        var monitor = ReadSection<CatalogMonitorOptions>(configuration, "CatalogMonitor", value => value.Validate(), required: false);
        var entra = ReadSection<EntraOptions>(configuration, "Entra", value => value.Validate(portal.TestAuth));
        if (ConfigurationContract.HasKey(configuration, "Subscriptions:MaxLinkCharacters"))
        {
            throw ConfigurationDiagnostics.Error("Subscriptions.MaxLinkCharacters.Remove",
                "Remove Subscriptions:MaxLinkCharacters. Configure Portal:MaxReportLinkQueryBytes and Portal:MaxReportLinkUrlBytes to match the commissioned site.");
        }
        var subscriptions = ReadSection<SubscriptionOptions>(configuration, "Subscriptions", value => value.Validate(), required: false);
        try { FileLoggingOptions.Validate(configuration); }
        catch (InvalidOperationException exception)
        {
            throw ConfigurationDiagnostics.Error("Logging.File.Invalid", exception.Message);
        }
        var keys = ExternalConfigurationLoader.Bind<PersistentKeyOptions>(configuration, "DataProtection", required: false);
        if (ConfigurationContract.HasKey(configuration, "DataProtection:KeyRingPath"))
        {
            keys.Validate();
        }
        else if (!development)
        {
            keys.KeyRingPath = Path.Combine(ProgramDataPath.Paths.ApplicationDataDirectory, "Keys");
        }
        return new(portal, monitor, entra, subscriptions, keys);
    }

    private static T ReadSection<T>(IConfigurationRoot configuration, string section, Action<T> validate, bool required = true) where T : new()
    {
        try
        {
            var options = ExternalConfigurationLoader.Bind<T>(configuration, section, required);
            validate(options);
            return options;
        }
        catch (InvalidOperationException exception) when (ConfigurationDiagnostics.Code(exception) is null)
        {
            throw ConfigurationDiagnostics.Error(section + ".Invalid", exception.Message);
        }
    }
}

internal static class ConfigurationDiagnostics
{
    internal static InvalidOperationException Error(string code, string message)
    {
        return new InvalidOperationException(message) { Data = { [nameof(ConfigurationDiagnostics)] = code } };
    }

    internal static string? Code(InvalidOperationException error) => error.Data[nameof(ConfigurationDiagnostics)] as string;
}

internal sealed class PersistentKeyOptions
{
    internal const string ApplicationName = "clc-ssrs-web";
    public string KeyRingPath { get; set; } = "";
    internal void Validate()
    {
        if (!Path.IsPathFullyQualified(KeyRingPath) ||
            (OperatingSystem.IsWindows() && !System.Text.RegularExpressions.Regex.IsMatch(KeyRingPath, "\\A[A-Za-z]:\\\\")))
        {
            throw ConfigurationDiagnostics.Error("DataProtection.KeyRingPath.Invalid",
                "DataProtection:KeyRingPath must be an absolute local path outside application content.");
        }
    }
}
