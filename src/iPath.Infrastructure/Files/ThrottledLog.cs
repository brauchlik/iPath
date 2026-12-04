using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// One log line per (profile, reason) and minute: a store that is down is told once, not once per image request. The line names the profile id and the
// error type, never a key, a file name or a token.
public sealed class ThrottledLog(TimeProvider time)
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _last = [];

    public void Warn(ILogger logger, string profileId, string reason, string what)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            var key = $"{profileId}|{reason}";
            if (_last.TryGetValue(key, out var when) && now - when < Interval)
            {
                return;
            }

            _last[key] = now;
        }

        logger.LogWarning("Storage profile {StorageProfileId}: {What} ({Reason})", profileId, what, reason);
    }
}
