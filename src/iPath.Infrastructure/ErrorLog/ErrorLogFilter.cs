using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: what the error log never stores, because it is not a fault of the server: a client that went away, and the conflicts the API answers
// with 409. Both are decided on the whole exception chain (inner and aggregate exceptions), since the exception that reaches the log is often a
// wrapper. Skipped events never enter the queue, so they cost nothing of the per-minute budget.
public static class ErrorLogFilter
{
    private const int MaxDepth = 10;

    // A cancelled request or operation, a request body that ended early or was refused as a bad request (below 500), a connection the client
    // reset or aborted.
    public static bool IsClientDriven(Exception exception) => Chain(exception).Any(e => e is
        OperationCanceledException
        or BadHttpRequestException { StatusCode: < 500 }
        or ConnectionResetException
        or ConnectionAbortedException);

    // What GlobalExceptionHandler answers as 409: a unique-key or foreign-key violation (wrapped by EF, or raw as EF's own failed-command event
    // carries it) and a concurrency conflict. Only counted as expected inside a request (the sink asks only then): in a job the same exception is
    // a fault.
    public static bool IsExpectedConflict(Exception exception) => Chain(exception).Any(e =>
        e is DbUpdateConcurrencyException
        || DbExceptions.IsUniqueViolation(e)
        || DbExceptions.IsForeignKeyViolation(e)
        || e is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation }
        || e is SqliteException { SqliteExtendedErrorCode: 2067 or 1555 or 787 });

    // The exception and everything below it, outermost first, to a depth of ten.
    public static IEnumerable<Exception> Chain(Exception exception)
    {
        var queue = new Queue<(Exception Exception, int Depth)>();
        queue.Enqueue((exception, 0));
        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            yield return current;
            if (depth + 1 >= MaxDepth)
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
    }
}
