using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Security;

// iPath is one process (ground rules). Account requests with the same key (an address, an account, all registrations)
// run one after the other here, so they never meet as a concurrency conflict, and a burst of wrong passwords is
// counted one by one. A conflict with a writer outside the gate (a concurrency conflict, or a row the change refers to
// that was deleted meanwhile, as an import re-run does) is run again on fresh data.
public sealed class AccountGate
{
    private const int Attempts = 3;

    private readonly Dictionary<string, Turnstile> _turnstiles = [];

    public Task<T> RunAsync<T>(string key, Func<Task<T>> action, CancellationToken ct) => RunAsync([key], action, ct);

    // Takes the turns in the order given. Every caller that takes more than one key must use the same order (an
    // account before a community), so two requests never wait for each other.
    public async Task<T> RunAsync<T>(IReadOnlyList<string> keys, Func<Task<T>> action, CancellationToken ct)
    {
        var entered = new List<(string Key, Turnstile Turnstile, bool Held)>(keys.Count);
        try
        {
            foreach (var key in keys)
            {
                var turnstile = Enter(key);
                entered.Add((key, turnstile, false));
                await turnstile.Semaphore.WaitAsync(ct);
                entered[^1] = (key, turnstile, true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await action();
                }
                catch (Exception e) when (attempt < Attempts && (e is DbUpdateConcurrencyException || DbExceptions.IsForeignKeyViolation(e)))
                {
                }
            }
        }
        finally
        {
            for (var i = entered.Count - 1; i >= 0; i--)
            {
                var (key, turnstile, held) = entered[i];
                if (held)
                {
                    turnstile.Semaphore.Release();
                }

                Leave(key, turnstile);
            }
        }
    }

    private Turnstile Enter(string key)
    {
        lock (_turnstiles)
        {
            if (!_turnstiles.TryGetValue(key, out var turnstile))
            {
                turnstile = new Turnstile();
                _turnstiles[key] = turnstile;
            }

            turnstile.Waiting++;
            return turnstile;
        }
    }

    private void Leave(string key, Turnstile turnstile)
    {
        lock (_turnstiles)
        {
            if (--turnstile.Waiting == 0)
            {
                _turnstiles.Remove(key);
                turnstile.Semaphore.Dispose();
            }
        }
    }

    private sealed class Turnstile
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int Waiting { get; set; }
    }
}
