using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace iPath.Api.Observability;

// A failed statement is not exported at all: its exception event and status text come from PostgresException and can hold
// row values ("Key (email)=(x) already exists"); span events cannot be edited, so the span is marked not recorded, which
// the export processors skip. Spans without a parent (startup migrations, job polling, cleanup) are dropped the same way:
// only database calls made for a request are traced. Npgsql's spans carry the statement with placeholders (never parameter values; tracing has no option to add them), the
// duration and the database name. The data source tag is the connection string without the password (host, port, user);
// host and port are infrastructure details a trace does not need.
public sealed class DatabaseTraceRedaction : BaseProcessor<Activity>
{
    public const string SourceName = "Npgsql";

    private static readonly string[] DroppedTags =
        ["db.npgsql.data_source", "db.npgsql.connection_id", "server.address", "server.port", "db.user", "db.connection_string", "net.peer.name", "net.peer.port"];

    // The pool name of the Npgsql metrics is the connection string without the password; only these tags are kept.
    private static readonly string[] MetricTagKeys = ["db.client.connection.state", "db.system.name"];

    public static MeterProviderBuilder AddNpgsqlMeter(MeterProviderBuilder builder) => builder
        .AddMeter(SourceName)
        .AddView(instrument => instrument.Meter.Name == SourceName ? new MetricStreamConfiguration { TagKeys = MetricTagKeys } : null);

    public override void OnEnd(Activity data)
    {
        if (data.Source.Name != SourceName)
        {
            return;
        }

        if (data.ParentSpanId == default || HasFailed(data))
        {
            data.SetStatus(ActivityStatusCode.Error);
            data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            return;
        }

        foreach (var tag in DroppedTags)
        {
            data.SetTag(tag, null);
        }
    }

    private static bool HasFailed(Activity activity) =>
        activity.Status == ActivityStatusCode.Error
        || activity.GetTagItem("error.type") is not null
        || activity.GetTagItem("db.response.status_code") is not null
        || activity.Events.Any(e => e.Name == "exception");
}
