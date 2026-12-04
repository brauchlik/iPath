using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace iPath.Api.Observability;

public static class OpenTelemetrySetup
{
    public const string SectionName = "OpenTelemetry";

    // Off unless OpenTelemetry:Enabled is true; the exporters read the standard OTEL_EXPORTER_OTLP_* settings. Logs are a
    // second switch (OpenTelemetry:Logs:Enabled) and only count while the first is on. The exporter is added per signal:
    // UseOtlpExporter() would switch the log signal on as well, whatever Logs:Enabled says.
    public static WebApplicationBuilder AddOptionalOpenTelemetry(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue($"{SectionName}:Enabled", false))
        {
            return builder;
        }

        TracePropagation.TraceParentOnly();

        var telemetry = builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(builder.Configuration.GetValue($"{SectionName}:ServiceName", "iPath.Api")!))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation(TraceRedaction.Configure)
                .AddHttpClientInstrumentation(TraceRedaction.Configure)
                .AddSource("Wolverine")
                .AddSource(DatabaseTraceRedaction.SourceName)
                .AddProcessor(new DatabaseTraceRedaction())
                .AddOtlpExporter())
            .WithMetrics(m => DatabaseTraceRedaction.AddNpgsqlMeter(m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddMeter("Wolverine")
                .AddMeter(iPath.Infrastructure.Push.PushMetrics.MeterName))
                .AddOtlpExporter());

        if (builder.Configuration.GetValue($"{SectionName}:Logs:Enabled", false))
        {
            builder.Services.PostConfigure<LoggerFilterOptions>(LogFilterPolicy.Pin);
            telemetry.WithLogging(
                l => l.AddProcessor(new LogPrivacyProcessor()).AddOtlpExporter(),
                o =>
                {
                    o.IncludeFormattedMessage = false;
                    o.IncludeScopes = false;
                    o.ParseStateValues = true;
                });
        }

        return builder;
    }

    public static void WarnIfNoEndpoint(ILogger logger, IConfiguration configuration)
    {
        if (configuration.GetValue($"{SectionName}:Enabled", false) && !HasEndpoint(configuration))
        {
            logger.LogWarning("OpenTelemetry is enabled but OTEL_EXPORTER_OTLP_ENDPOINT is empty: the exporters use http://localhost:4317, which in a container is the container itself");
        }
    }

    private static bool HasEndpoint(IConfiguration configuration) =>
        new[] { "OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "OTEL_EXPORTER_OTLP_LOGS_ENDPOINT" }
            .Any(key => !string.IsNullOrWhiteSpace(configuration[key]));
}
