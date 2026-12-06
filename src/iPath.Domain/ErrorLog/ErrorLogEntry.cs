namespace iPath.Domain.ErrorLog;

// ERRLOG1: one Error or Fatal event of the web host, as the developer's error page shows it. The text is built from the exception type,
// the database error code, constraint and table names and the log message, after masking (e-mail addresses and long digit runs are
// replaced); never from a database error's detail, a request body, header, cookie or token. RequestPath is the route template of the
// matched endpoint (for example /api/cases/{id}), never the raw path. No foreign key: UserId is cleared by the daily cleanup once
// the account is gone. The same error within a minute is one row with Count raised. Append-only: no audit fields.
public sealed class ErrorLogEntry
{
    public const int LevelMaxLength = 12;
    public const int MessageMaxLength = 4096;
    public const int StackTraceMaxLength = 16384;
    public const int ExceptionTypeMaxLength = 300;
    public const int RequestMethodMaxLength = 10;
    public const int RequestPathMaxLength = 300;
    public const int TraceIdMaxLength = 64;
    public const int AppVersionMaxLength = 64;

    public const string ErrorLevel = "Error";
    public const string FatalLevel = "Fatal";

    // The text where the length cap cut it.
    public const string TruncationMarker = " … [truncated]";

    public ErrorLogEntry(
        Guid id,
        DateTimeOffset occurredOn,
        string level,
        string message,
        string? exceptionType,
        string? stackTrace,
        string? requestMethod,
        string? requestPath,
        string? traceId,
        Guid? userId,
        string? appVersion,
        int count)
    {
        Id = id;
        OccurredOn = occurredOn;
        Level = level;
        Message = message;
        ExceptionType = exceptionType;
        StackTrace = stackTrace;
        RequestMethod = requestMethod;
        RequestPath = requestPath;
        TraceId = traceId;
        UserId = userId;
        AppVersion = appVersion;
        Count = count;
    }

    public Guid Id { get; private set; }

    public DateTimeOffset OccurredOn { get; private set; }

    public string Level { get; private set; }

    public string Message { get; private set; }

    public string? ExceptionType { get; private set; }

    public string? StackTrace { get; private set; }

    public string? RequestMethod { get; private set; }

    public string? RequestPath { get; private set; }

    public string? TraceId { get; private set; }

    public Guid? UserId { get; private set; }

    public string? AppVersion { get; private set; }

    public int Count { get; private set; }

    // Cuts to maxLength characters including the marker; text that fits stays as it is.
    public static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        // Never cut between the two halves of a surrogate pair (an unpaired one cannot be written as UTF-8).
        var keep = maxLength - TruncationMarker.Length;
        if (keep > 0 && char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return string.Concat(text.AsSpan(0, keep), TruncationMarker);
    }
}
