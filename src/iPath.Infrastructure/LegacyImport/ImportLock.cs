using System.Data;
using System.Security.Cryptography;
using System.Text;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace iPath.Infrastructure.LegacyImport;

// A held import lock. IsHeld is false once the Postgres session that holds it is gone (the server then released the lock).
public interface IImportLockHandle : IAsyncDisposable
{
    bool IsHeld { get; }
}

// One legacy import at a time per database. The lock belongs to the database, not to the machine or the OS user: Postgres
// holds a session-level advisory lock on a connection of its own (the server frees it when that connection ends, however the
// process dies); Sqlite holds an exclusive file next to the database file. Null from TryAcquireAsync: not available,
// whether because another run holds it or because it cannot be taken (an unreadable leftover file, no write access, a
// database that cannot be reached).
public static class ImportLock
{
    private const int KeepAliveSeconds = 30;

    // Advisory locks are per database already, so the key does not name the host: any spelling of the address (localhost,
    // 127.0.0.1, an FQDN, a pooler's port) that reaches the database conflicts.
    public static readonly long AdvisoryKey = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("ipath-legacy-import")));

    public static async Task<IImportLockHandle?> TryAcquireAsync(DatabaseSettings settings, CancellationToken ct) =>
        settings.Provider == DatabaseProvider.Postgres
            ? await TryAcquirePostgresAsync(settings.ConnectionString, ct)
            : TryAcquireSqlite(settings.ConnectionString);

    public static string SqliteLockPath(string connectionString) =>
        Path.GetFullPath(new SqliteConnectionStringBuilder(connectionString).DataSource) + ".import-lock";

    private static async Task<IImportLockHandle?> TryAcquirePostgresAsync(string connectionString, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, KeepAlive = KeepAliveSeconds };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(@key)", connection);
            command.Parameters.AddWithValue("key", AdvisoryKey);
            if ((bool)(await command.ExecuteScalarAsync(ct))!)
            {
                return new PostgresLock(connection);
            }
        }
        catch (NpgsqlException)
        {
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private static IImportLockHandle? TryAcquireSqlite(string connectionString)
    {
        var dataSource = new SqliteConnectionStringBuilder(connectionString).DataSource;
        if (string.IsNullOrEmpty(dataSource) || dataSource.Contains(":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return new NoLock();
        }

        try
        {
            return new FileLock(new FileStream(SqliteLockPath(connectionString), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed class PostgresLock(NpgsqlConnection connection) : IImportLockHandle
    {
        public bool IsHeld => connection.State == ConnectionState.Open;

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }

    private sealed class FileLock(FileStream file) : IImportLockHandle
    {
        public bool IsHeld => true;

        public ValueTask DisposeAsync() => file.DisposeAsync();
    }

    private sealed class NoLock : IImportLockHandle
    {
        public bool IsHeld => true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
