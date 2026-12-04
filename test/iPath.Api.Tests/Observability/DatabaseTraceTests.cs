using System.Diagnostics;
using System.Diagnostics.Metrics;
using iPath.Api.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace iPath.Api.Tests.Observability;

public sealed class OpenTelemetryPostgresApiFactory : ApiFactory
{
    public OpenTelemetryPostgresApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
    {
        ExtraSettings = new Dictionary<string, string>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = OpenTelemetryApiFactory.DeadEndpoint,
        };
        ExtraServices = services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(Spans));
            services.ConfigureOpenTelemetryMeterProvider(b => b.AddInMemoryExporter(Metrics));
        };
    }

    public List<Activity> Spans { get; } = [];

    public List<Metric> Metrics { get; } = [];
}

public sealed class DatabaseTraceSetupTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public void AddOptionalOpenTelemetry_NpgsqlSourceAndMeter_RegisteredOnlyWhenEnabled(bool enabled)
    {
        var spans = new List<Activity>();
        var metrics = new List<Metric>();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = enabled ? "true" : "false",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = OpenTelemetryApiFactory.DeadEndpoint,
        });
        builder.AddOptionalOpenTelemetry();
        if (enabled)
        {
            builder.Services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(spans));
            builder.Services.ConfigureOpenTelemetryMeterProvider(b => b.AddInMemoryExporter(metrics));
        }

        using var app = builder.Build();

        if (!enabled)
        {
            app.Services.GetService<TracerProvider>().Should().BeNull();
            app.Services.GetService<MeterProvider>().Should().BeNull();
            return;
        }

        var tracer = app.Services.GetRequiredService<TracerProvider>();
        var meters = app.Services.GetRequiredService<MeterProvider>();
        using var source = new ActivitySource(DatabaseTraceRedaction.SourceName);
        using var meter = new Meter(DatabaseTraceRedaction.SourceName);
        var remote = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded);
        source.StartActivity("npgsql-probe", ActivityKind.Client, remote)?.Dispose();
        meter.CreateCounter<long>("npgsql.probe").Add(1);
        tracer.ForceFlush(5000);
        meters.ForceFlush(5000);

        spans.Should().Contain(a => a.OperationName == "npgsql-probe");
        metrics.Should().Contain(m => m.Name == "npgsql.probe");
    }
}

public sealed class PostgresDatabaseTraceTests(OpenTelemetryPostgresApiFactory factory) : IClassFixture<OpenTelemetryPostgresApiFactory>
{
    private const string Secret = "page-name-patient-secret";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Request_QueryInHandler_SqlSpanIsInTheRequestTrace()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateClient();

        await client.GetAsync($"/api/pages/{Secret}", Ct);
        var request = await WaitForAsync(a => a.Kind == ActivityKind.Server && a.GetTagItem("url.path") as string == $"/api/pages/{Secret}");

        var sql = Snapshot().Where(a => a.Source.Name == "Npgsql" && a.TraceId == request.TraceId).ToList();
        sql.Should().NotBeEmpty();
        Snapshot().Where(a => a.Source.Name == "Npgsql").Should().OnlyContain(a => a.ParentSpanId != default, "startup and job polling spans are dropped");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("DO $$ BEGIN CREATE TEMP TABLE t_dup (k text PRIMARY KEY); INSERT INTO t_dup VALUES ('unique-value-secret'); INSERT INTO t_dup VALUES ('unique-value-secret'); END $$")]
    [InlineData("SELEC 'syntax-value-secret'")]
    public async Task Request_FailedStatement_IsNotExportedWithMessageOrValue(string sql)
    {
        factory.SkipIfUnavailable();
        // The host's tracer provider (the listener for this source) exists only once the host has started.
        var tracer = factory.Services.GetRequiredService<TracerProvider>();
        using var parentSource = new ActivitySource("Wolverine");
        using var parent = parentSource.StartActivity("failed-statement-parent");
        parent.Should().NotBeNull();

        var run = () => factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(sql, Ct));
        await run.Should().ThrowAsync<Exception>();
        parent!.Stop();
        tracer.ForceFlush(5000);

        var exported = Snapshot().Where(a => a.TraceId == parent.TraceId).ToList();
        exported.Should().Contain(a => a.OperationName == "failed-statement-parent");
        exported.Should().NotContain(a => a.Source.Name == "Npgsql");
        exported.SelectMany(a => a.TagObjects.Select(t => t.Value?.ToString()).Concat(a.Events.SelectMany(e => e.Tags.Select(t => t.Value?.ToString()))).Append(a.StatusDescription))
            .Should().NotContain(v => v != null && v.Contains("secret"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Request_QueryWithParameter_SpansAndMetricsHaveNoValueNorConnectionDetails()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateClient();

        await client.GetAsync($"/api/pages/{Secret}", Ct);
        var request = await WaitForAsync(a => a.Kind == ActivityKind.Server && a.GetTagItem("url.path") as string == $"/api/pages/{Secret}");
        factory.Services.GetRequiredService<MeterProvider>().ForceFlush(5000);

        var sql = Snapshot().Where(a => a.Source.Name == "Npgsql").ToList();
        var statement = sql.Where(a => a.TraceId == request.TraceId).Select(a => a.GetTagItem("db.query.text") as string).Single(t => t?.Contains("pages") == true);
        statement.Should().Contain("@name").And.NotContain(Secret);
        var spanTags = sql.SelectMany(a => a.TagObjects).ToList();
        spanTags.Select(t => t.Key).Should().NotContain(["db.npgsql.data_source", "server.address", "server.port", "db.user"]);
        spanTags.Select(t => t.Value?.ToString()).Should().NotContain(v => v!.Contains(Secret) || v.Contains("Username") || v.Contains("127.0.0.1"));
        var metricTags = MetricTags();
        metricTags.Should().NotBeEmpty();
        metricTags.Should().NotContain(v => v.Contains("Host=") || v.Contains("Username") || v.Contains("127.0.0.1"));
    }

    private Activity[] Snapshot()
    {
        lock (factory.Spans)
        {
            return [.. factory.Spans];
        }
    }

    private List<string> MetricTags()
    {
        var tags = new List<string>();
        lock (factory.Metrics)
        {
            foreach (var metric in factory.Metrics.Where(m => m.MeterName == DatabaseTraceRedaction.SourceName))
            {
                foreach (var point in metric.GetMetricPoints())
                {
                    foreach (var tag in point.Tags)
                    {
                        tags.Add($"{tag.Key}={tag.Value}");
                    }
                }
            }
        }

        return tags;
    }

    private async Task<Activity> WaitForAsync(Func<Activity, bool> match)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(10);
        while (true)
        {
            var found = Snapshot().FirstOrDefault(match);
            if (found is not null)
            {
                return found;
            }

            if (TimeProvider.System.GetUtcNow() > deadline)
            {
                throw new TimeoutException("No server span for the request was exported.");
            }

            await Task.Delay(50, Ct);
        }
    }
}
