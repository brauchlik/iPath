using System.Diagnostics.Metrics;
using iPath.Domain.Notifications;

namespace iPath.Infrastructure.Push;

// PUSH1: one counter, tagged by the kind of the bell row and the outcome (sent, token_invalid, failed, collapsed, stale). Never a token, an id, a person or a payload.
public static class PushMetrics
{
    public const string MeterName = "iPath.Push";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Counter<long> Messages = Meter.CreateCounter<long>("ipath.push.messages", description: "Push messages by kind and outcome");

    public static void Count(NotificationKind kind, string outcome) =>
        Messages.Add(1, new KeyValuePair<string, object?>("kind", kind.ToString()), new KeyValuePair<string, object?>("outcome", outcome));
}
