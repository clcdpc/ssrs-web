using System.Globalization;

namespace SsrsPortal.Logging;

// Read-only deployment validation. Clc.Logging alone binds/applies operational options.
internal static class FileLoggingOptions
{
    internal static void Validate(IConfiguration configuration)
    {
        var section = configuration.GetSection("Logging:File");
        if (!section.GetChildren().Any() && ((IConfigurationRoot)configuration).Providers.Any(provider => provider.TryGet("Logging:File", out _)))
        {
            throw new InvalidOperationException("Logging:File must be a nonempty options object; omit the section to use defaults.");
        }
        if (section.Value is not null) { throw new InvalidOperationException("Logging:File must be an options object."); }
        foreach (var child in section.GetChildren())
        {
            // Errors contain only known setting names, never submitted unknown keys or values.
            if (child.Key.Equals("Enabled", StringComparison.OrdinalIgnoreCase))
            {
                if (child.GetChildren().Any() || !bool.TryParse(child.Value, out _))
                { throw new InvalidOperationException("Logging:File:Enabled must be true or false."); }
                continue;
            }
            if (!child.Key.Equals("RetentionDays", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Logging:File supports only Enabled and RetentionDays. Remove MaxFileSizeBytes, MaxArchiveFiles, Rotation and any other unsupported settings.");
            }
            if (child.GetChildren().Any() || !int.TryParse(child.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days is < 1 or > 3650)
            {
                throw new InvalidOperationException("Logging:File:RetentionDays must be an integer between 1 and 3650.");
            }
        }
    }
}
