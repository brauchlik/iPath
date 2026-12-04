using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Persistence;

// WAL lets readers go on while the single writer writes. The journal mode is stored in the database file, so setting
// it once at startup, before EF migrations and the job workers open their connections, covers every later connection.
internal sealed class SqliteJournalMode(DatabaseSettings database, ILogger<SqliteJournalMode> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        var mode = (string?)await command.ExecuteScalarAsync(cancellationToken);
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SQLite refused WAL journal mode; it reports '{mode}'.");
        }

        logger.LogInformation("SQLite journal mode is {JournalMode}", mode);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
