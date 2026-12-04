using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.ApiTokens;

// RateLimiting:ApiTokenFailures:{PermitLimit,Window}. After PermitLimit refused tokens within Window, an address gets 429 before the database is asked.
public sealed record ApiTokenThrottleSettings(int PermitLimit, TimeSpan Window)
{
    public const int DefaultPermitLimit = 20;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(10);

    public static ApiTokenThrottleSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("RateLimiting:ApiTokenFailures");
        return new(section.GetValue("PermitLimit", DefaultPermitLimit), section.GetValue("Window", DefaultWindow));
    }
}

// A sliding count of refused "ipt_" tokens per client address, in memory (one process, ADR 0001, like PairingCodes). It protects the database
// and the log from a guessing client; it does not protect the secret (256 bits), and nothing locks a token, so seeing a display prefix
// never lets anyone disable a working token.
public sealed class ApiTokenFailureThrottle(ApiTokenThrottleSettings settings, TimeProvider time)
    : FailureThrottle(settings.PermitLimit, settings.Window, time);

// ADMIN2FA1: the same count, also used for the wrong authenticator codes of one account (key: the account id), so there is one pattern, not two.
public class FailureThrottle(int permitLimit, TimeSpan window, TimeProvider time)
{
    private readonly Dictionary<string, Queue<DateTimeOffset>> _failures = [];
    private readonly Lock _lock = new();
    private DateTimeOffset _lastPrune;

    // The time to wait when the address is over the limit; null when it may go on.
    public TimeSpan? RetryAfter(string key)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (!_failures.TryGetValue(key, out var queue))
            {
                return null;
            }

            Drop(queue, now);
            return queue.Count >= permitLimit ? queue.Peek() + window - now : null;
        }
    }

    public int PermitLimit => permitLimit;

    // The number of failures in the window after this one.
    public int RecordFailure(string key)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            if (now - _lastPrune >= window)
            {
                _lastPrune = now;
                foreach (var stale in _failures.Where(e => Drop(e.Value, now) == 0).Select(e => e.Key).ToList())
                {
                    _failures.Remove(stale);
                }
            }

            if (!_failures.TryGetValue(key, out var queue))
            {
                _failures[key] = queue = new Queue<DateTimeOffset>();
            }

            Drop(queue, now);
            queue.Enqueue(now);
            return queue.Count;
        }
    }

    private int Drop(Queue<DateTimeOffset> queue, DateTimeOffset now)
    {
        while (queue.Count > 0 && queue.Peek() + window <= now)
        {
            queue.Dequeue();
        }

        return queue.Count;
    }
}
