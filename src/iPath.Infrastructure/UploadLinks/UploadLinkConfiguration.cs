using iPath.Application.UploadLinks;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.UploadLinks;

// Uploads:LinkLifetimeHours, read once at startup: below 1 stops the host; above 168 is capped (one warning at start, UploadLinkSettings.WarnIfCapped).
public static class UploadLinkConfiguration
{
    public static UploadLinkSettings FromConfiguration(IConfiguration configuration)
    {
        var hours = configuration.GetValue(UploadLinkSettings.LifetimeKey, UploadLinkSettings.DefaultLifetimeHours);
        if (hours < 1)
        {
            throw new InvalidOperationException($"'{UploadLinkSettings.LifetimeKey}' must be at least 1 (hours); the default is {UploadLinkSettings.DefaultLifetimeHours}, the most {UploadLinkSettings.MaxLifetimeHours}.");
        }

        return UploadLinkSettings.From(hours);
    }
}
