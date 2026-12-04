using System.Diagnostics;
using iPath.Api.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Exporter;

namespace iPath.Api.Tests.Observability;

public sealed class OtlpSettingsTests
{
    // Empty values (the Portainer defaults) must read as unset, for the options of all three signals.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("OtlpTraceExporter")]
    [InlineData("OtlpMetricExporter")]
    [InlineData("OtlpLogExporter")]
    public void ExporterOptions_EmptyEnvironmentValues_FallBackToTheSdkDefaults(string? signal)
    {
        using var app = Build(("OTEL_EXPORTER_OTLP_ENDPOINT", ""), ("OTEL_EXPORTER_OTLP_PROTOCOL", ""), ("OTEL_EXPORTER_OTLP_HEADERS", ""));

        var options = app.Services.GetRequiredService<IOptionsMonitor<OtlpExporterOptions>>().Get(signal);

        options.Endpoint.Should().Be(new Uri("http://localhost:4317"));
        options.Protocol.Should().Be(OtlpExportProtocol.Grpc);
        options.Headers.Should().BeNullOrEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("OtlpTraceExporter")]
    [InlineData("OtlpMetricExporter")]
    [InlineData("OtlpLogExporter")]
    public void ExporterOptions_ValuesSet_AreUsed(string? signal)
    {
        using var app = Build(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector.test:4317"),
            ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"),
            ("OTEL_EXPORTER_OTLP_HEADERS", "authorization=secret"));

        var options = app.Services.GetRequiredService<IOptionsMonitor<OtlpExporterOptions>>().Get(signal);

        options.Endpoint.Should().Be(new Uri("http://collector.test:4317"));
        options.Protocol.Should().Be(OtlpExportProtocol.Grpc);
        options.Headers.Should().Be("authorization=secret");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("http://collector.test:4317", false)]
    public void WarnIfNoEndpoint_Enabled_WarnsOnlyWithoutAnEndpoint(string endpoint, bool warns)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = endpoint,
        }).Build();
        var logger = new RecordingLogger();

        OpenTelemetrySetup.WarnIfNoEndpoint(logger, configuration);

        logger.Warnings.Should().HaveCount(warns ? 1 : 0);
        if (warns)
        {
            logger.Warnings[0].Should().Contain("localhost:4317").And.Contain("container itself");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void WarnIfNoEndpoint_NotEnabled_StaysQuiet()
    {
        var logger = new RecordingLogger();

        OpenTelemetrySetup.WarnIfNoEndpoint(logger, new ConfigurationBuilder().Build());

        logger.Warnings.Should().BeEmpty();
    }

    // Process-global state (the propagators): restored so no other test sees it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void TraceParentOnly_ActivityWithBaggageAndTraceState_InjectsOnlyTraceparent()
    {
        var textMap = Propagators.DefaultTextMapPropagator;
        var runtime = DistributedContextPropagator.Current;
        try
        {
            TracePropagation.TraceParentOnly();
            using var source = new ActivitySource("test.propagation");
            using var listener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            };
            ActivitySource.AddActivityListener(listener);
            using var activity = source.StartActivity("out")!;
            activity.TraceStateString = "vendor=secret";
            activity.AddBaggage("patient", "Mustermann");

            var viaOpenTelemetry = new Dictionary<string, string>();
            Propagators.DefaultTextMapPropagator.Inject(
                new PropagationContext(activity.Context, new Baggage().SetBaggage("patient", "Mustermann")),
                viaOpenTelemetry,
                (c, k, v) => c[k] = v);
            var viaRuntime = new Dictionary<string, string>();
            DistributedContextPropagator.Current.Inject(activity, viaRuntime, (object? c, string k, string v) => ((Dictionary<string, string>)c!)[k] = v);

            viaOpenTelemetry.Keys.Should().BeEquivalentTo(["traceparent"]);
            viaRuntime.Keys.Should().BeEquivalentTo(["traceparent"]);
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(textMap);
            DistributedContextPropagator.Current = runtime;
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void TraceParentOnly_IncomingBaggageAndTraceState_AreNotRead()
    {
        var textMap = Propagators.DefaultTextMapPropagator;
        var runtime = DistributedContextPropagator.Current;
        try
        {
            TracePropagation.TraceParentOnly();
            var headers = new Dictionary<string, string>
            {
                ["traceparent"] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
                ["tracestate"] = "vendor=secret",
                ["baggage"] = "patient=Mustermann",
            };

            var extracted = Propagators.DefaultTextMapPropagator.Extract(default, headers, (c, k) => c.TryGetValue(k, out var v) ? [v] : []);
            DistributedContextPropagator.Current.ExtractTraceIdAndState(headers, Get, out var traceId, out var traceState);
            var baggage = DistributedContextPropagator.Current.ExtractBaggage(headers, Get);

            extracted.ActivityContext.TraceId.ToString().Should().Be("0af7651916cd43dd8448eb211c80319c");
            extracted.Baggage.GetBaggage().Should().BeEmpty();
            traceId.Should().Contain("0af7651916cd43dd8448eb211c80319c");
            traceState.Should().BeNull();
            baggage.Should().BeNull();
        }
        finally
        {
            Sdk.SetDefaultTextMapPropagator(textMap);
            DistributedContextPropagator.Current = runtime;
        }

        static void Get(object? carrier, string name, out string? value, out IEnumerable<string>? values)
        {
            value = ((Dictionary<string, string>)carrier!).GetValueOrDefault(name);
            values = null;
        }
    }

    private static WebApplication Build(params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var values = new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:Logs:Enabled"] = "true",
        };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(values);
        builder.AddOptionalOpenTelemetry();
        return builder.Build();
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
