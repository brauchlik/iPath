using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace iPath.Infrastructure.Persistence;

// Sqlite's built-in lower() and upper() fold ASCII only, so "ärzt" would miss "Ärztlicher"; Postgres folds Unicode.
// A user function with the same name and arity replaces the built-in on that connection.
internal sealed class SqliteUnicodeCaseInterceptor : DbConnectionInterceptor
{
    public static readonly SqliteUnicodeCaseInterceptor Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Register(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection);
        return Task.CompletedTask;
    }

    private static void Register(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite)
        {
            return;
        }

        sqlite.CreateFunction("lower", (string? value) => value?.ToLowerInvariant(), isDeterministic: true);
        sqlite.CreateFunction("upper", (string? value) => value?.ToUpperInvariant(), isDeterministic: true);
    }
}
