using iPath.Application.Abstractions;

namespace iPath.Infrastructure.Persistence;

// Scoped. Must reach the handler and AppDbContext as the same instance; ConfigureIPath therefore tells Wolverine's
// code generation to resolve it from the message scope instead of constructing it inline.
public sealed class OperationClock(TimeProvider time) : IOperationClock
{
    private DateTimeOffset? _now;

    public DateTimeOffset UtcNow => _now ??= TruncateToMicroseconds(time.GetUtcNow());

    // Postgres stores microseconds; truncating up front keeps every copy of the value equal after a round trip.
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        value.AddTicks(-(value.Ticks % TimeSpan.TicksPerMicrosecond));
}
