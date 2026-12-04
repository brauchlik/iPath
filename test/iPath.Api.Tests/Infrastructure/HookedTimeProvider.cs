using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Infrastructure;

// The fake clock with one hook for a known race: a job worker that starts its poll wait only after the test moved the
// clock. While deferral is on, every one-shot timer with exactly that due time is armed only when the test releases
// it, as if its owner had started waiting at that moment.
public sealed class HookedTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly Lock _lock = new();
    private readonly List<DeferredTimer> _deferred = [];
    private TimeSpan? _deferredDueTime;

    public int DeferredCount
    {
        get
        {
            lock (_lock)
            {
                return _deferred.Count;
            }
        }
    }

    public void DeferTimers(TimeSpan dueTime)
    {
        lock (_lock)
        {
            _deferredDueTime = dueTime;
        }
    }

    public void ReleaseDeferredTimers()
    {
        List<DeferredTimer> timers;
        lock (_lock)
        {
            _deferredDueTime = null;
            timers = [.. _deferred];
            _deferred.Clear();
        }

        foreach (var timer in timers)
        {
            timer.Arm();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_lock)
        {
            if (_deferredDueTime == dueTime && period == Timeout.InfiniteTimeSpan)
            {
                var timer = new DeferredTimer(this, callback, state, dueTime);
                _deferred.Add(timer);
                return timer;
            }
        }

        return base.CreateTimer(callback, state, dueTime, period);
    }

    private ITimer CreateArmedTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, dueTime, period);

    private sealed class DeferredTimer(HookedTimeProvider clock, TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        private readonly Lock _lock = new();
        private ITimer? _armed;
        private bool _disposed;
        private TimeSpan _dueTime = dueTime;
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public void Arm()
        {
            lock (_lock)
            {
                if (!_disposed && _armed is null)
                {
                    _armed = clock.CreateArmedTimer(callback, state, _dueTime, _period);
                }
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_lock)
            {
                if (_armed is not null)
                {
                    return _armed.Change(dueTime, period);
                }

                (_dueTime, _period) = (dueTime, period);
                return !_disposed;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _armed?.Dispose();
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
