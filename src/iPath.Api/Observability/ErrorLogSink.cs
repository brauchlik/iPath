using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using iPath.Application.Devices;
using iPath.Domain.ErrorLog;
using iPath.Infrastructure.ErrorLog;
using Serilog.Core;
using Serilog.Events;

namespace iPath.Api.Observability;

// ERRLOG1: the Serilog sink behind Developer > Errors. It takes Error and Fatal events only, builds the row's text from ErrorLogText (the log
// message after MessagePayloadRedactor, then masked; an exception by type, database codes and constraint/table names; never a body, header,
// cookie, token, query string or an exception's Data) and hands the item to the bounded queue. It does no I/O, never throws, and does not
// listen while the writer itself runs (ErrorLogSuppression), so its own failures cannot come back as events.
// Registered in the web host only (Program): the command-line hosts have no sink.
public sealed class ErrorLogSink(ErrorLogQueue queue, IHttpContextAccessor accessor, BuildInfo build) : ILogEventSink
{
    private const string RequestLoggingSource = "Serilog.AspNetCore.RequestLoggingMiddleware";
    private const string PipelineFailureMessage = "Unhandled exception in the request pipeline";

    // One exception is logged more than once on its way up (Wolverine's "Invocation failed", then the exception handler): the first event is kept.
    private readonly ConditionalWeakTable<Exception, object> _stored = [];

    public void Emit(LogEvent logEvent)
    {
        try
        {
            if (logEvent.Level < LogEventLevel.Error || ErrorLogSuppression.IsActive)
            {
                return;
            }

            if (ItemOf(logEvent) is { } item)
            {
                queue.TryWrite(item);
            }
        }
        catch (Exception e)
        {
            // Console only, the type only.
            Console.Error.WriteLine($"The error log sink failed ({e.GetType().Name}).");
        }
    }

    private ErrorLogItem? ItemOf(LogEvent logEvent)
    {
        // The request log's line for a failed request ("HTTP GET <raw path> responded 500") has the raw path in its text; the failure itself was
        // logged where it was handled. When it carries an exception nobody handled, its text is replaced.
        var fromRequestLog = logEvent.Properties.TryGetValue("SourceContext", out var source) && source is ScalarValue { Value: RequestLoggingSource };
        if (fromRequestLog && logEvent.Exception is null)
        {
            return null;
        }

        var http = accessor.HttpContext;
        if (IsNotAServerFault(logEvent.Exception, http))
        {
            return null;
        }

        if (logEvent.Exception is { } thrown && !_stored.TryAdd(thrown, string.Empty))
        {
            return null;
        }

        var message = fromRequestLog ? PipelineFailureMessage : MessageOf(logEvent);
        var exception = logEvent.Exception;
        var text = ErrorLogText.Message(message);
        if (text.Length == 0)
        {
            text = ErrorLogText.Message(exception is null ? "(no message)" : exception.GetType().FullName);
        }

        return new ErrorLogItem(
            logEvent.Timestamp.ToUniversalTime(),
            logEvent.Level == LogEventLevel.Fatal ? ErrorLogEntry.FatalLevel : ErrorLogEntry.ErrorLevel,
            text,
            ErrorLogText.ExceptionType(exception),
            ErrorLogText.StackTrace(exception),
            http is null ? null : MethodOf(http.Request.Method),
            http is null ? null : ErrorLogRequestPath.Of(http),
            TraceIdOf(logEvent),
            http is null ? null : UserIdOf(http),
            AppVersion());
    }

    // Not stored: a client that went away (cancelled request, aborted upload, early end of the body), and, inside a request, the conflicts the API
    // answers as 409. One predicate for both, so none of it counts against the per-minute budget.
    private static bool IsNotAServerFault(Exception? exception, HttpContext? http)
    {
        if (http?.RequestAborted.IsCancellationRequested == true)
        {
            return true;
        }

        return exception is not null && (ErrorLogFilter.IsClientDriven(exception) || (http is not null && ErrorLogFilter.IsExpectedConflict(exception)));
    }

    // The text of an event of this application is rendered (its own calls pass ids, codes and type names; the Wolverine failure line has its payload
    // reduced to a type name by MessagePayloadRedactor, which runs before this sink). The text of any other source (the framework, a library) is its
    // UNRENDERED template: the template holds no property values by construction, and a library prints what the other end told it.
    private static string MessageOf(LogEvent logEvent)
    {
        var own = logEvent.Properties.TryGetValue("SourceContext", out var source)
            && source is ScalarValue { Value: string context }
            && context.StartsWith("iPath.", StringComparison.Ordinal);
        return own || logEvent.MessageTemplate.Text == MessagePayload.WolverineInvocationFailedTemplate
            ? logEvent.RenderMessage()
            : logEvent.MessageTemplate.Text;
    }

    // GET, POST and the like; anything else is cut to letters.
    private static string? MethodOf(string method)
    {
        var letters = new string(method.Where(char.IsAsciiLetterUpper).Take(ErrorLogEntry.RequestMethodMaxLength).ToArray());
        return letters.Length == 0 ? null : letters;
    }

    private static string? TraceIdOf(LogEvent logEvent)
    {
        if (logEvent.TraceId is { } trace)
        {
            return trace.ToHexString();
        }

        return Activity.Current is { } activity && activity.TraceId != default ? activity.TraceId.ToHexString() : null;
    }

    private static Guid? UserIdOf(HttpContext http) =>
        http.User is { Identity.IsAuthenticated: true } user && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private string AppVersion() =>
        ErrorLogEntry.Truncate(build.Commit == BuildInfo.UnknownCommit ? build.Version : $"{build.Version}+{build.Commit}", ErrorLogEntry.AppVersionMaxLength);
}
