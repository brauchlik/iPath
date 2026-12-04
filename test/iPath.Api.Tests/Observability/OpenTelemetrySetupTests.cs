using iPath.Api.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace iPath.Api.Tests.Observability;

public sealed class OpenTelemetrySetupTests
{
    private const string DeadEndpoint = "http://127.0.0.1:1";

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_NotConfigured_RegistersNoProvider()
    {
        using var app = Build();

        app.Services.GetService<TracerProvider>().Should().BeNull();
        app.Services.GetService<MeterProvider>().Should().BeNull();
        app.Services.GetService<LoggerProvider>().Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_LogsFlagWithoutEnabled_RegistersNoProvider()
    {
        using var app = Build(("OpenTelemetry:Logs:Enabled", "true"));

        app.Services.GetService<TracerProvider>().Should().BeNull();
        app.Services.GetService<MeterProvider>().Should().BeNull();
        app.Services.GetService<LoggerProvider>().Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_Enabled_RegistersTracingAndMetricsButNoLogs()
    {
        using var app = Build(("OpenTelemetry:Enabled", "true"));

        app.Services.GetService<TracerProvider>().Should().NotBeNull();
        app.Services.GetService<MeterProvider>().Should().NotBeNull();
        app.Services.GetService<LoggerProvider>().Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_LogsFlagFalse_RegistersNoLogProvider()
    {
        using var app = Build(("OpenTelemetry:Enabled", "true"), ("OpenTelemetry:Logs:Enabled", "false"));

        app.Services.GetService<LoggerProvider>().Should().BeNull();
        app.Services.GetServices<ILoggerProvider>().Should().NotContain(p => p is OpenTelemetryLoggerProvider);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_BothFlags_RegistersLogProvider()
    {
        using var app = Build(("OpenTelemetry:Enabled", "true"), ("OpenTelemetry:Logs:Enabled", "true"));

        app.Services.GetService<TracerProvider>().Should().NotBeNull();
        app.Services.GetService<MeterProvider>().Should().NotBeNull();
        app.Services.GetService<LoggerProvider>().Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AddOptionalOpenTelemetry_EmptyEndpointAsInThePortainerStack_StillBuilds()
    {
        using var app = Build(("OpenTelemetry:Enabled", "true"), ("OTEL_EXPORTER_OTLP_ENDPOINT", string.Empty), ("OTEL_EXPORTER_OTLP_HEADERS", string.Empty));

        app.Services.GetService<TracerProvider>().Should().NotBeNull();
    }

    private static WebApplication Build(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var values = new Dictionary<string, string?> { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = DeadEndpoint };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.AddOptionalOpenTelemetry();
        return builder.Build();
    }
}
