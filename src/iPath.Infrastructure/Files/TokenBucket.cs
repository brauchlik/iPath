namespace iPath.Infrastructure.Files;

// A rate limit that waits instead of refusing: Take blocks until the amount is paid for, so a long-running copy keeps to
// its average. The wait is a TimeProvider delay, so a test drives it with a fake clock. A take larger than the burst goes
// into debt and the next takers wait it off.
public sealed class TokenBucket
{
    private readonly Lock _gate = new();
    private readonly double _perSecond;
    private readonly double _burst;
    private readonly TimeProvider _time;
    private double _tokens;
    private long _last;

    public TokenBucket(double perSecond, double burst, TimeProvider time)
    {
        (_perSecond, _burst, _time, _tokens, _last) = (perSecond, burst, time, burst, time.GetTimestamp());
    }

    public async Task TakeAsync(long amount, CancellationToken ct)
    {
        var wait = TimeSpan.Zero;
        lock (_gate)
        {
            var now = _time.GetTimestamp();
            _tokens = Math.Min(_burst, _tokens + _time.GetElapsedTime(_last, now).TotalSeconds * _perSecond);
            _last = now;
            _tokens -= amount;
            if (_tokens < 0)
            {
                wait = TimeSpan.FromSeconds(-_tokens / _perSecond);
            }
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, _time, ct);
        }
    }
}
