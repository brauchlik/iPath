using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;

namespace iPath.Api.Observability;

// The Serilog overrides do not apply to the OpenTelemetry log provider; these are their counterpart. Applied as a
// post-configuration of the filter options, after every configuration source, and the rules the configuration may
// have set for this provider are dropped first, so no setting can lower a level.
public static class LogFilterPolicy
{
    private static readonly (string? Category, LogLevel Minimum)[] Rules =
    [
        (null, LogLevel.Information),
        ("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning),
        ("Microsoft.AspNetCore", LogLevel.Warning),
        ("Microsoft.EntityFrameworkCore", LogLevel.Warning),
        ("Wolverine", LogLevel.Warning),
        ("Microsoft.AspNetCore.DataProtection", LogLevel.Information),
    ];

    public static void Pin(LoggerFilterOptions options)
    {
        var provider = typeof(OpenTelemetryLoggerProvider).FullName;
        var configured = options.Rules
            .Where(r => r.ProviderName == provider || r.ProviderName == "OpenTelemetry")
            .ToList();
        foreach (var rule in configured)
        {
            options.Rules.Remove(rule);
        }

        foreach (var (category, minimum) in Rules)
        {
            options.Rules.Add(new LoggerFilterRule(provider, category, minimum, filter: null));
        }
    }
}
