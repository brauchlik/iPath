using System.Collections.Concurrent;

namespace iPath.Api.Cases;

// How many requests of one kind each user has running right now (the upload endpoint, and the case assist call under a key of its own): one slot per
// request, taken before the body is read and given back when the request ends, however it ends.
public sealed class UploadConcurrency
{
    private readonly ConcurrentDictionary<string, int> _active = new();

    public bool TryEnter(string user, int limit)
    {
        var entered = false;
        _active.AddOrUpdate(
            user,
            _ =>
            {
                entered = limit > 0;
                return entered ? 1 : 0;
            },
            (_, current) =>
            {
                entered = current < limit;
                return entered ? current + 1 : current;
            });
        return entered;
    }

    public void Exit(string user)
    {
        while (true)
        {
            if (!_active.TryGetValue(user, out var current))
            {
                return;
            }

            if (current <= 1 ? _active.TryRemove(new KeyValuePair<string, int>(user, current)) : _active.TryUpdate(user, current - 1, current))
            {
                return;
            }
        }
    }

    public int Active(string user) => _active.GetValueOrDefault(user);
}
