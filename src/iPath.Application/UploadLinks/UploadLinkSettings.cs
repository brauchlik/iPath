using Microsoft.Extensions.Logging;

namespace iPath.Application.UploadLinks;

// Uploads:LinkLifetimeHours (UPLINK1): how long a new upload link lives. Default 24, at most 168 (a larger configured value is capped, with one warning at start).
// Config only, no admin UI.
public sealed record UploadLinkSettings(int ConfiguredHours, int LifetimeHours)
{
    public const string LifetimeKey = "Uploads:LinkLifetimeHours";
    public const int DefaultLifetimeHours = 24;
    public const int MaxLifetimeHours = 168;

    public static UploadLinkSettings From(int configuredHours) =>
        new(configuredHours, Math.Min(configuredHours, MaxLifetimeHours));

    public TimeSpan Lifetime => TimeSpan.FromHours(LifetimeHours);

    public void WarnIfCapped(ILogger logger)
    {
        if (ConfiguredHours > LifetimeHours)
        {
            logger.LogWarning("'{Key}' is {Configured} hours; upload links live at most {Max} hours, so that is used", LifetimeKey, ConfiguredHours, LifetimeHours);
        }
    }
}
