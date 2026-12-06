using System.Threading.Channels;

namespace iPath.Infrastructure.ErrorLog;

// What the sink hands over: already masked and capped (ErrorLogText), already free of everything the request carried but the
// route template, method, trace id and user id.
public sealed record ErrorLogItem(
    DateTimeOffset OccurredOn,
    string Level,
    string Message,
    string? ExceptionType,
    string? StackTrace,
    string? RequestMethod,
    string? RequestPath,
    string? TraceId,
    Guid? UserId,
    string? AppVersion);

// ERRLOG1: the bounded in-memory hand-over between the sink (on whatever thread logged) and the one background writer. Writing never
// waits: when the queue is full the item is dropped and counted, and the writer folds the count into its "row cap" summary row.
public sealed class ErrorLogQueue(ErrorLogOptions options)
{
    private readonly Channel<ErrorLogItem> _channel = Channel.CreateBounded<ErrorLogItem>(
        new BoundedChannelOptions(options.QueueCapacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    private long _dropped;
    private int _pending;

    public ChannelReader<ErrorLogItem> Reader => _channel.Reader;

    // Items handed over and not yet written (or failed): tests wait for 0.
    public int Pending => Volatile.Read(ref _pending);

    public bool TryWrite(ErrorLogItem item)
    {
        Interlocked.Increment(ref _pending);
        if (_channel.Writer.TryWrite(item))
        {
            return true;
        }

        Interlocked.Decrement(ref _pending);
        Interlocked.Increment(ref _dropped);
        return false;
    }

    // The items the queue refused since the last call.
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);

    internal void Done(int count) => Interlocked.Add(ref _pending, -count);
}

// While a flush of the writer runs, nothing it logs (EF Core's failed-command errors included) may reach the sink: the sink's own failures
// must not be logged into itself. Flows with the async context.
public static class ErrorLogSuppression
{
    private static readonly AsyncLocal<bool> Active = new();

    public static bool IsActive => Active.Value;

    public static IDisposable Begin()
    {
        Active.Value = true;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => Active.Value = false;
    }
}
