using iPath.Api.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace iPath.Api.Tests.Observability;

// The real wiring: the host builder runs AddOptionalOpenTelemetry, the logging configuration is a bound configuration
// section, and only the exporter is replaced by an in-memory one (added after the privacy processor).
public sealed class LogExportTests
{
    private sealed record SecretCommand(string Text);

    // Settings that try to lower every floor, by alias and by type name of the provider and for all providers.
    private static readonly Dictionary<string, string?> HostileLevels = new()
    {
        ["Logging:LogLevel:Default"] = "Trace",
        ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Default"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Wolverine"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Microsoft.AspNetCore"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Microsoft.EntityFrameworkCore"] = "Trace",
        ["Logging:OpenTelemetry:LogLevel:Microsoft.AspNetCore.DataProtection"] = "Trace",
        ["Logging:OpenTelemetry.Logs.OpenTelemetryLoggerProvider:LogLevel:Default"] = "Trace",
        ["Logging:OpenTelemetry.Logs.OpenTelemetryLoggerProvider:LogLevel:Wolverine"] = "Trace",
    };

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Host_LogsEnabled_RegistersTheOpenTelemetryLoggerProvider()
    {
        using var host = Build(out _);

        host.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Export_WolverineInvocationFailed_ReplacesPayloadWithTypeName()
    {
        using var host = Build(out var exported);

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Wolverine.Runtime.WolverineRuntime")
            .LogError("Invocation of {Message} failed!", new SecretCommand("patient has a rash"));

        var record = exported.Should().ContainSingle().Subject;
        record.Attributes!.Single(a => a.Key == "Message").Value.Should().Be(typeof(SecretCommand).FullName);
        record.Attributes!.Select(a => a.Value?.ToString()).Should().NotContain(v => v!.Contains("rash"));
        record.FormattedMessage.Should().BeNull();
        record.Body.Should().Be(MessagePayload.WolverineInvocationFailedTemplate);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Export_RenderedPayload_KeepsOnlyTypeName()
    {
        using var host = Build(out var exported);

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Wolverine.Runtime.WolverineRuntime")
            .LogError("Invocation of {Message} failed!", "AddComment { Text = patient has a rash }");

        exported.Single().Attributes!.Single(a => a.Key == "Message").Value.Should().Be("AddComment");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Export_OtherTemplateWithSameProperty_IsNotTouched()
    {
        using var host = Build(out var exported);

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.Api.Something").LogWarning("Handled {Message}", "kept");

        exported.Single().Attributes!.Single(a => a.Key == "Message").Value.Should().Be("kept");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Export_ExceptionRecord_KeepsOnlyTheExceptionType()
    {
        using var host = Build(out var exported);

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.Api.Something")
            .LogError(new InvalidOperationException("patient name Mustermann"), "Failed {Count}", 3);

        var record = exported.Should().ContainSingle().Subject;
        record.Exception.Should().BeNull();
        record.Attributes!.Should().Contain(a => a.Key == "exception.type" && (string?)a.Value == typeof(InvalidOperationException).FullName);
        record.Attributes!.Should().NotContain(a => a.Key == "exception.message" || a.Key == "exception.stacktrace");
        record.Attributes!.Select(a => a.Value?.ToString()).Should().NotContain(v => v!.Contains("Mustermann"));
        record.Attributes!.Should().Contain(a => a.Key == "Count");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Export_ScopeAround_ScopeValuesAreNotExported()
    {
        using var host = Build(out var exported);
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("iPath.Api.Something");

        using (logger.BeginScope(new Dictionary<string, object> { ["RequestPath"] = "/cb?code=secret" }))
        {
            logger.LogWarning("Something {Count}", 3);
        }

        var scopes = 0;
        exported.Should().ContainSingle().Subject.ForEachScope((_, _) => scopes++, 0);
        scopes.Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("iPath.Api.Something", LogLevel.Debug, false)]
    [InlineData("iPath.Api.Something", LogLevel.Information, true)]
    [InlineData("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Information, false)]
    [InlineData("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning, true)]
    [InlineData("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.Information, false)]
    [InlineData("Microsoft.AspNetCore.Routing.EndpointMiddleware", LogLevel.Error, true)]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Information, false)]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning, true)]
    [InlineData("Wolverine.Runtime.WolverineRuntime", LogLevel.Information, false)]
    [InlineData("Wolverine.Runtime.WolverineRuntime", LogLevel.Error, true)]
    [InlineData("Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager", LogLevel.Debug, false)]
    [InlineData("Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager", LogLevel.Information, true)]
    public void Export_ConfigurationTriesToLowerTheFloors_PinnedFiltersWin(string category, LogLevel level, bool expectedExported)
    {
        using var host = Build(out var exported);

        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category).Log(level, "something happened {Count}", 1);

        exported.Count.Should().Be(expectedExported ? 1 : 0);
    }

    private static WebApplication Build(out List<LogRecord> exported)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        var values = new Dictionary<string, string?>(HostileLevels)
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:Logs:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:1",
        };
        builder.Configuration.AddInMemoryCollection(values);
        builder.AddOptionalOpenTelemetry();
        var list = new List<LogRecord>();
        builder.Services.ConfigureOpenTelemetryLoggerProvider(b => b.AddInMemoryExporter(list));
        exported = list;
        return builder.Build();
    }
}
