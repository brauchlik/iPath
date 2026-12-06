using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using iPath.Domain.ErrorLog;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: the one place that turns an exception or a log message into the text the error log stores. Real data gets into exception
// text (a Postgres unique violation carries the key value in its Detail, a "value too long" error the value, MySql says "Duplicate entry
// '<value>' for key"), so:
//  - a database exception is described by its type, its error code, SQLSTATE, constraint and table names only; its message, Detail, Hint,
//    Where and Data are never read;
//  - no exception's Data dictionary is ever read;
//  - what text remains (a log message, another exception's message) has e-mail addresses and long digit runs replaced;
//  - the length caps are applied after the masking, so a cut never leaves half a mask.
public static partial class ErrorLogText
{
    public const string EmailMask = "[email]";
    public const string NumberMask = "[number]";
    public const string ValueMask = "[value]";
    private const int MaxChainDepth = 10;
    private const string InnerSeparator = "--- inner exception ---";

    // The log message as stored: masked, then capped.
    public static string Message(string? text) =>
        ErrorLogEntry.Truncate(Mask(text ?? string.Empty), ErrorLogEntry.MessageMaxLength);

    // The exception's type name as stored (the outermost exception's).
    public static string? ExceptionType(Exception? exception) =>
        exception is null ? null : ErrorLogEntry.Truncate(exception.GetType().FullName ?? exception.GetType().Name, ErrorLogEntry.ExceptionTypeMaxLength);

    // The stack trace as stored: for the exception and every inner exception (an AggregateException's too) its description, then
    // its own stack trace; masked, then capped.
    public static string? StackTrace(Exception? exception)
    {
        if (exception is null)
        {
            return null;
        }

        var text = new StringBuilder();
        var queue = new Queue<(Exception Exception, int Depth)>();
        queue.Enqueue((exception, 0));
        var first = true;
        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (!first)
            {
                text.AppendLine().AppendLine(InnerSeparator);
            }

            first = false;
            text.Append(Describe(current));
            if (!string.IsNullOrEmpty(current.StackTrace))
            {
                text.AppendLine().Append(current.StackTrace);
            }

            if (depth + 1 >= MaxChainDepth)
            {
                continue;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    queue.Enqueue((inner, depth + 1));
                }
            }
            else if (current.InnerException is { } single)
            {
                queue.Enqueue((single, depth + 1));
            }
        }

        return ErrorLogEntry.Truncate(Mask(text.ToString()), ErrorLogEntry.StackTraceMaxLength);
    }

    // "Type: text" for an ordinary exception (the message, still to be masked); for a database exception its type and codes only.
    public static string Describe(Exception exception)
    {
        var type = exception.GetType().FullName ?? exception.GetType().Name;
        return exception switch
        {
            PostgresException postgres => $"{type}: SQLSTATE {postgres.SqlState}{Named(" constraint", postgres.ConstraintName)}{Named(" table", postgres.TableName)}",
            SqliteException sqlite => $"{type}: SQLite error {sqlite.SqliteErrorCode} (extended {sqlite.SqliteExtendedErrorCode})",
            MySqlException mysql => $"{type}: MySQL error {(int)mysql.ErrorCode}{Named(" SQLSTATE", mysql.SqlState)}",
            DbException db => $"{type}: error code {db.ErrorCode}{Named(" SQLSTATE", db.SqlState)}",
            // Its message repeats the messages of its inner exceptions (a database error's included); they are listed one by one instead.
            AggregateException => type,
            _ when MessageIsKnownSafe(exception) && !string.IsNullOrEmpty(exception.Message) => $"{type}: {exception.Message}",
            _ => type,
        };
    }

    // The message of an exception is stored only where it is known to hold no value a person typed: the types of this application (their messages
    // are written by us, with ids, codes and names of settings), and a short list of framework types with fixed texts. Every other type (parse,
    // argument, key, IO, JSON, XML, URI and every third-party exception) is described by its type name alone: "The input string 'Hans Muster' was
    // not in a correct format" must not reach a row. The exact type counts, not a subclass. Even the listed types are safe only while EF Core's
    // sensitive-data logging stays off (nothing in src/ turns it on).
    private static readonly HashSet<Type> FixedTextTypes =
    [
        typeof(InvalidOperationException), typeof(NotSupportedException), typeof(NotImplementedException), typeof(TimeoutException),
        typeof(OperationCanceledException), typeof(TaskCanceledException), typeof(ObjectDisposedException), typeof(ArgumentNullException),
    ];

    public static bool MessageIsKnownSafe(Exception exception)
    {
        var type = exception.GetType();
        return FixedTextTypes.Contains(type) || type.Assembly.GetName().Name?.StartsWith("iPath.", StringComparison.Ordinal) == true;
    }

    // E-mail addresses, long digit runs and the "key value" phrases of database messages, replaced. GUIDs stay (they are ids). A timestamp or a
    // version written with spaces, dashes or dots is over-masked too ("2026-12-06 12:30" reads "[number]:30"): harmless.
    public static string Mask(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        // Postgres text cannot hold U+0000.
        var masked = PostgresKeyDetail().Replace(text.Replace("\0", string.Empty, StringComparison.Ordinal), "Key " + ValueMask);
        masked = DuplicateEntry().Replace(masked, "Duplicate entry " + ValueMask + " for key");
        masked = Email().Replace(masked, EmailMask);
        return DigitRun().Replace(masked, m => Guid.TryParseExact(m.Value, "D", out _) ? m.Value : NumberMask);
    }

    private static string Named(string label, string? name) => string.IsNullOrEmpty(name) ? string.Empty : $"{label} {name}";

    // "Key (email)=(a@b.example) already exists": the whole phrase, column list and value.
    [GeneratedRegex(@"Key \([^)]*\)=\([^)]*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PostgresKeyDetail();

    // MySql: Duplicate entry 'value' for key 'name'.
    [GeneratedRegex(@"Duplicate entry '.*?' for key", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex DuplicateEntry();

    [GeneratedRegex(@"[\w.+%-]+(?:['’][\w.+%-]+)*@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    // A GUID is kept whole (the first alternative); else seven or more digits, in one run or split by single spaces, dots or dashes
    // (an insurance number, a telephone number, an id), not part of a longer word.
    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b|(?<![0-9A-Za-z])\d(?:[ .\-]?\d){6,}(?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex DigitRun();
}
