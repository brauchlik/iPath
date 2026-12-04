using iPath.Application.Devices;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Devices;

// Mobile:* read once at startup; a value out of range stops the host instead of being ignored.
public static class MobileConfiguration
{
    public static MobileSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("Mobile");
        var days = section.GetValue("TokenUnusedDays", MobileSettings.DefaultTokenUnusedDays);
        var max = section.GetValue("MaxDevicesPerAccount", MobileSettings.DefaultMaxDevicesPerAccount);
        var overlap = section.GetValue("SyncOverlapSeconds", MobileSettings.DefaultSyncOverlapSeconds);
        var activity = section.GetValue("SyncActivityDays", MobileSettings.DefaultSyncActivityDays);
        var minimum = section.GetValue("MinimumAppVersion", MobileSettings.DefaultMinimumAppVersion)!.Trim();
        var configured = section.GetSection("AllowedOrigins").GetChildren().Select(c => c.Value?.Trim()).Where(v => !string.IsNullOrEmpty(v)).Select(v => v!).ToList();
        var origins = configured.Count == 0 ? [MobileSettings.DefaultAllowedOrigin] : configured;

        if (days < 1 || days > 3650)
        {
            throw new InvalidOperationException("'Mobile:TokenUnusedDays' must be between 1 and 3650.");
        }

        if (max < 1 || max > 100)
        {
            throw new InvalidOperationException("'Mobile:MaxDevicesPerAccount' must be between 1 and 100.");
        }

        if (overlap < 30 || overlap > 3600)
        {
            throw new InvalidOperationException("'Mobile:SyncOverlapSeconds' must be between 30 and 3600.");
        }

        if (activity < 1 || activity > 365)
        {
            throw new InvalidOperationException("'Mobile:SyncActivityDays' must be between 1 and 365.");
        }

        if (minimum.Length == 0 || minimum.Length > 32)
        {
            throw new InvalidOperationException("'Mobile:MinimumAppVersion' must be 1 to 32 characters.");
        }

        // An origin is scheme, host and port: no wildcard, no path (a wildcard would hand the bearer scheme's CORS to any page).
        foreach (var origin in origins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("https" or "http")
                || uri.GetLeftPart(UriPartial.Authority) != origin.TrimEnd('/')
                || !string.IsNullOrEmpty(uri.PathAndQuery.Trim('/')))
            {
                throw new InvalidOperationException("'Mobile:AllowedOrigins' must hold origins such as https://localhost (scheme, host, optional port; no wildcard, no path).");
            }
        }

        return new MobileSettings(days, max, minimum, [.. origins.Select(o => o.TrimEnd('/'))], overlap, activity);
    }
}
