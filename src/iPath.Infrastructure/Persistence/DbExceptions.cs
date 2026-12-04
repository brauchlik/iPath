using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iPath.Infrastructure.Persistence;

public static class DbExceptions
{
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintForeignKey = 787;
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    public static bool IsUniqueViolation(Exception exception) =>
        exception is DbUpdateException
        {
            // X10 (H1): Postgres reports a primary key like any unique index; Sqlite has its own code for it.
            InnerException: SqliteException { SqliteExtendedErrorCode: SqliteConstraintUnique or SqliteConstraintPrimaryKey }
                or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation },
        };

    // A row the change refers to was deleted at the same time (an import re-run replacing an account).
    public static bool IsForeignKeyViolation(Exception exception) =>
        exception is DbUpdateException
        {
            InnerException: SqliteException { SqliteExtendedErrorCode: SqliteConstraintForeignKey }
                or PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation },
        };

    // Sqlite's write lock stayed taken for the whole busy timeout (the save may wrap it in a DbUpdateException). Nothing is wrong
    // with the row or the work: the same call succeeds once the other writer is done.
    public static bool IsSqliteBusy(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException { SqliteErrorCode: SqliteBusy or SqliteLocked })
            {
                return true;
            }
        }

        return false;
    }

    // The provider decides first, and most of the set is its own: PostgresException.IsTransient (Npgsql 10) is true for
    // 08000, 08001, 08003, 08004, 08006, 08007, 40001, 40P01, 53000, 53100, 53200, 53300, 53400, 55000, 55006, 55P03, 57P01,
    // 57P02, 57P03, 57P05, 58000 and 58030, and NpgsqlException.IsTransient for a lost connection (an inner IOException,
    // SocketException or TimeoutException, which includes the client's command timeout). That set is deliberately kept: wider is
    // the safe side for a job that must not be lost, and Npgsql maintains it.
    //
    // Ours, what the provider does not flag (each has its own test, so removing it turns a test red):
    //  - 57014 query_canceled: the server gave up (an operator's statement_timeout or cancel). Not 08P01 (protocol violation):
    //    it can be deterministic, and a job that fails that way every time would be retried for ever.
    //  - a bare TimeoutException (a pool or open timeout that is not wrapped in an NpgsqlException).
    private static readonly string[] OwnTransientSqlStates = [PostgresErrorCodes.QueryCanceled];

    // A Postgres failure that is only transient (also as the inner exception of a DbUpdateException). Everything that fails the
    // same way on a retry is not in the set: constraint (23), data and syntax (22, 42), permission and authentication (28,
    // 42501) errors.
    //
    // A cancellation is never transient: when our own token fires (the host stops), Npgsql throws an OperationCanceledException
    // that wraps a PostgresException 57014, which must not be mistaken for the server giving up.
    public static bool IsTransientPostgres(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case OperationCanceledException:
                    return false;
                case PostgresException postgres:
                    return postgres.IsTransient || OwnTransientSqlStates.Contains(postgres.SqlState);
                case NpgsqlException { IsTransient: true }:
                case TimeoutException:
                    return true;
            }
        }

        return false;
    }

    // The database, not the job, is the problem: busy (Sqlite) or briefly unavailable (Postgres). The job is left as it is
    // and the worker tries again at its next wake-up or poll.
    public static bool IsTransient(Exception exception) => IsSqliteBusy(exception) || IsTransientPostgres(exception);
}
