using System.Data.Common;
using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Host;

// SQLite only: every connection is opened from the one connection string, so EF Core's connection shows the journal
// mode and busy timeout that the job workers and the request handlers get.
public sealed class SqliteDatabaseTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Connection_EfCore_UsesWalAndConfiguredBusyTimeout()
    {
        factory.SkipIfUnavailable();

        var settings = await factory.WithDbContextAsync(async db =>
        {
            await db.Database.OpenConnectionAsync(Ct);
            return await ReadAsync((SqliteConnection)db.Database.GetDbConnection());
        });

        settings.Should().Be(("wal", DatabaseSettings.DefaultSqliteBusyTimeoutSeconds));
    }

    private static async Task<(string JournalMode, int BusyTimeoutSeconds)> ReadAsync(SqliteConnection connection)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        var mode = (string)(await command.ExecuteScalarAsync(Ct))!;
        return (mode, connection.DefaultTimeout);
    }
}
