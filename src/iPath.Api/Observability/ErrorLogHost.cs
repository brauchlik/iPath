using Serilog;
using Serilog.Events;

namespace iPath.Api.Observability;

// ERRLOG1: the error log is written by the web host only. Program also runs every "dotnet run -- <command>" (import, reclassify, move, create-admin,
// seed, grant-role, codegen, database commands): those hosts never get the sink, so a failure of an import over real data stays on the console and in the
// import's own id-only report. A command is the first argument unless it is an option; "run" is the web host's own command.
public static class ErrorLogHost
{
    public static bool IsWebHost(string[] args) =>
        args.Length == 0 || args[0].StartsWith('-') || string.Equals(args[0], "run", StringComparison.OrdinalIgnoreCase);

    // After the enrichers, so the sink sees the message payload already redacted. No sink registered (a command host): nothing is added.
    public static LoggerConfiguration WriteToErrorLogIfRegistered(this LoggerConfiguration logger, IServiceProvider services) =>
        services.GetService<ErrorLogSink>() is { } sink ? logger.WriteTo.Sink(sink, LogEventLevel.Error) : logger;
}
