using iPath.Application.Devices;

namespace iPath.Infrastructure.ApiTokens;

// TOKEN2: the "Used" audit entry is written once per token, method, route pattern and status within MobileSettings.LastUsedGranularity (5 minutes),
// not once per request, so a client that reads a case page's pictures does not fill the audit log. A different status is a different key, so a
// refusal is never hidden behind earlier successes. In memory (one process, ADR 0001): after a restart the first request of each key is written.
public sealed class ApiTokenUsedGate(TimeProvider time)
{
    private readonly Dictionary<(Guid Token, string Method, string? Route, int Status), DateTimeOffset> _written = [];
    private readonly Lock _lock = new();

    public bool ShouldWrite(Guid tokenId, string method, string? route, int status)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var key = (tokenId, method, route, status);
            if (_written.TryGetValue(key, out var last) && now - last < MobileSettings.LastUsedGranularity)
            {
                return false;
            }

            if (_written.Count > 1_000)
            {
                foreach (var old in _written.Where(e => now - e.Value >= MobileSettings.LastUsedGranularity).Select(e => e.Key).ToList())
                {
                    _written.Remove(old);
                }
            }

            _written[key] = now;
            return true;
        }
    }
}
