using iPath.Application.Files;
using iPath.Application.UploadSessions;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.UploadSessions;

public static class UploadSessionConfiguration
{
    // A value that is not a number or lies outside its range stops the start with a message that names the key (no silent fallback: the chunk size is what clients are told to use).
    public static UploadSessionSettings From(IConfiguration configuration, UploadLimits limits)
    {
        var chunk = Number(configuration, UploadSessionSettings.ChunkBytesKey, UploadSessionSettings.DefaultChunkBytes);
        if (chunk < UploadSessionSettings.MinChunkBytes || chunk > UploadSessionSettings.MaxChunkBytes)
        {
            throw new InvalidOperationException($"'{UploadSessionSettings.ChunkBytesKey}' must be between {UploadSessionSettings.MinChunkBytes} and {UploadSessionSettings.MaxChunkBytes} bytes (1 to 64 MiB).");
        }

        var pending = Number(configuration, UploadSessionSettings.MaxPendingBytesKey, limits.MaxBytes * 2);
        if (pending < 1)
        {
            throw new InvalidOperationException($"'{UploadSessionSettings.MaxPendingBytesKey}' must be positive.");
        }

        var total = Number(configuration, UploadSessionSettings.MaxPendingBytesTotalKey, limits.MaxBytes * 5);
        if (total < 0)
        {
            throw new InvalidOperationException($"'{UploadSessionSettings.MaxPendingBytesTotalKey}' must not be negative (0 turns the total cap off).");
        }

        var hours = Number(configuration, UploadSessionSettings.SessionHoursKey, UploadSessionSettings.DefaultSessionHours);
        if (hours < 1 || hours > UploadSessionSettings.MaxSessionHours)
        {
            throw new InvalidOperationException($"'{UploadSessionSettings.SessionHoursKey}' must be between 1 and {UploadSessionSettings.MaxSessionHours} hours.");
        }

        var idle = Number(configuration, UploadSessionSettings.ChunkIdleSecondsKey, UploadSessionSettings.DefaultChunkIdleSeconds);
        if (idle < UploadSessionSettings.MinChunkIdleSeconds || idle > UploadSessionSettings.MaxChunkIdleSeconds)
        {
            throw new InvalidOperationException($"'{UploadSessionSettings.ChunkIdleSecondsKey}' must be between {UploadSessionSettings.MinChunkIdleSeconds} and {UploadSessionSettings.MaxChunkIdleSeconds} seconds.");
        }

        return new UploadSessionSettings(chunk, pending, TimeSpan.FromHours(hours), total, TimeSpan.FromSeconds(idle));
    }

    private static long Number(IConfiguration configuration, string key, long fallback)
    {
        var text = configuration[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        return long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new InvalidOperationException($"'{key}' must be a whole number.");
    }
}
