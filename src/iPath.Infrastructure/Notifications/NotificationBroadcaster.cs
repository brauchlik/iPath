using System.Threading.Channels;
using iPath.Domain.Notifications;

namespace iPath.Infrastructure.Notifications;

// What a stream learns about a new row: its id and kind, never its content (N1b rule S7).
public sealed record NotificationSignal(Guid Id, NotificationKind Kind);

// The one in-memory broadcaster of the live bell (N1b rule table S): streams are kept per owner, and a signal is only ever
// written to the streams of the row's owner. One process, so no backplane.
public sealed class NotificationBroadcaster
{
    public const int MaxStreamsPerOwner = 5;
    public const int BufferSize = 16;
    public const int LiveBufferSize = 64;

    private readonly Dictionary<Guid, List<NotificationSubscription>> _streams = [];
    private readonly Lock _lock = new();
    private int _total;

    // A sixth stream of one account closes that account's oldest, so a new tab always gets one. Across accounts at most maxStreams
    // are open: beyond that the answer is null (the caller refuses, the client stays on its poll). Never another account's stream.
    // MOB1: a stream with a source key (a paired device's id) replaces the open stream of the same account and key, so a device on a flaky
    // link holds one stream, not five that crowd out the browser's. Streams without a key (the browser) are as before.
    public NotificationSubscription? Subscribe(Guid ownerId, int maxStreams, Guid? sourceKey = null)
    {
        var subscription = new NotificationSubscription(this, ownerId, sourceKey);
        NotificationSubscription? oldest = null;
        lock (_lock)
        {
            var list = _streams.GetValueOrDefault(ownerId);
            if (sourceKey is not null && list?.FindIndex(s => s.SourceKey == sourceKey) is >= 0 and var same)
            {
                oldest = list[same];
                list.RemoveAt(same);
                _total--;
            }

            if (list is { Count: >= MaxStreamsPerOwner })
            {
                oldest = list[0];
                list.RemoveAt(0);
            }
            else if (_total >= maxStreams)
            {
                return null;
            }
            else
            {
                _total++;
            }

            if (list is null)
            {
                list = [];
                _streams[ownerId] = list;
            }

            list.Add(subscription);
        }

        oldest?.Replace();
        return subscription;
    }

    // Called after a committed save only; never blocks (a first publication can fan out thousands of rows).
    public void Publish(IReadOnlyCollection<(Guid OwnerId, NotificationSignal Signal)> rows)
    {
        foreach (var (ownerId, signal) in rows)
        {
            foreach (var subscription in StreamsOf(ownerId))
            {
                subscription.Offer(signal);
            }
        }
    }

    // Sign-out: every stream of the account's browser sessions ends now. A paired device's stream is not a session of the browser; it
    // ends with its own removal (CloseSource) or with the account's status (the heartbeat's check).
    public void CloseAll(Guid ownerId) => Close(ownerId, s => s.SourceKey is null);

    // A device was removed: its stream ends now.
    public void CloseSource(Guid ownerId, Guid sourceKey) => Close(ownerId, s => s.SourceKey == sourceKey);

    private void Close(Guid ownerId, Func<NotificationSubscription, bool> which)
    {
        List<NotificationSubscription> closing;
        lock (_lock)
        {
            if (!_streams.TryGetValue(ownerId, out var list))
            {
                return;
            }

            closing = list.Where(which).ToList();
            list.RemoveAll(s => closing.Contains(s));
            _total -= closing.Count;
            if (list.Count == 0)
            {
                _streams.Remove(ownerId);
            }
        }

        foreach (var subscription in closing)
        {
            subscription.Complete();
        }
    }

    // The owners that have a stream open now: the only users a live event is ever computed for.
    public IReadOnlyList<Guid> OwnersWithStream()
    {
        lock (_lock)
        {
            return [.. _streams.Keys];
        }
    }

    public void PublishLive(Guid ownerId, LiveSignal signal)
    {
        foreach (var subscription in StreamsOf(ownerId))
        {
            subscription.OfferLive(signal);
        }
    }

    public int TotalStreams
    {
        get
        {
            lock (_lock)
            {
                return _total;
            }
        }
    }

    public int StreamCount(Guid ownerId)
    {
        lock (_lock)
        {
            return _streams.TryGetValue(ownerId, out var list) ? list.Count : 0;
        }
    }

    internal void Remove(NotificationSubscription subscription)
    {
        lock (_lock)
        {
            if (_streams.TryGetValue(subscription.OwnerId, out var list) && list.Remove(subscription))
            {
                _total--;
                if (list.Count == 0)
                {
                    _streams.Remove(subscription.OwnerId);
                }
            }
        }
    }

    private List<NotificationSubscription> StreamsOf(Guid ownerId)
    {
        lock (_lock)
        {
            return _streams.TryGetValue(ownerId, out var list) ? [.. list] : [];
        }
    }
}

// One open stream. The buffer is bounded and drops the oldest signal: a signal only says "something changed", and the stream
// re-reads the counts, so a dropped one costs at most a toast.
public sealed class NotificationSubscription : IDisposable
{
    private readonly NotificationBroadcaster _broadcaster;
    private readonly Channel<NotificationSignal> _channel = Channel.CreateBounded<NotificationSignal>(
        new BoundedChannelOptions(NotificationBroadcaster.BufferSize) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private readonly Channel<LiveSignal> _live;
    private int _overflowed;

    internal NotificationSubscription(NotificationBroadcaster broadcaster, Guid ownerId, Guid? sourceKey = null)
    {
        SourceKey = sourceKey;
        _live = Channel.CreateBounded<LiveSignal>(
            new BoundedChannelOptions(NotificationBroadcaster.LiveBufferSize) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Exchange(ref _overflowed, 1));
        _broadcaster = broadcaster;
        OwnerId = ownerId;
    }

    public Guid OwnerId { get; }

    // The paired device this stream belongs to; null for a browser session.
    public Guid? SourceKey { get; }

    public ChannelReader<LiveSignal> Live => _live.Reader;

    // A live signal was dropped because the buffer was full: the stream then says "counts-reset", so nothing stays stale.
    public bool TakeOverflow() => Interlocked.Exchange(ref _overflowed, 0) == 1;

    public ChannelReader<NotificationSignal> Signals => _channel.Reader;

    // Ended because a newer stream of the account took its place (the client then stays on the poll instead of reconnecting).
    public bool Replaced { get; private set; }

    public void Dispose()
    {
        _broadcaster.Remove(this);
        Complete();
    }

    internal void Offer(NotificationSignal signal) => _channel.Writer.TryWrite(signal);

    internal void OfferLive(LiveSignal signal) => _live.Writer.TryWrite(signal);

    internal void Complete()
    {
        _channel.Writer.TryComplete();
        _live.Writer.TryComplete();
    }

    internal void Replace()
    {
        Replaced = true;
        Complete();
    }
}
