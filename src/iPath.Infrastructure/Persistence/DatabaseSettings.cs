using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Persistence;

public enum DatabaseProvider
{
    Sqlite,
    Postgres,
}

public sealed record DatabaseSettings(DatabaseProvider Provider, string ConnectionString, bool MigrateOnStartup)
{
    public const string SectionName = "Database";
    public const int DefaultSqliteBusyTimeoutSeconds = 60;

    public static DatabaseSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var provider = section.GetValue(nameof(Provider), DatabaseProvider.Sqlite);
        var connectionString = configuration.GetConnectionString(provider.ToString());
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"Connection string 'ConnectionStrings:{provider}' is not configured.");
        }

        connectionString = provider == DatabaseProvider.Sqlite
            ? WithBusyTimeout(connectionString, section.GetValue("SqliteBusyTimeoutSeconds", DefaultSqliteBusyTimeoutSeconds))
            : DatabaseProviderOptions.WithoutGssEncryption(DatabaseProviderOptions.WithoutJit(connectionString));

        return new DatabaseSettings(provider, connectionString, section.GetValue(nameof(MigrateOnStartup), true));
    }

    // SQLite has one writer. Microsoft.Data.Sqlite retries a busy database for "Default Timeout" seconds; every
    // connection is opened from this connection string, so this is the one place the wait is set. It must outlast the
    // longest write transaction; no transaction stays open while a job runs.
    private static string WithBusyTimeout(string connectionString, int seconds) =>
        new SqliteConnectionStringBuilder(connectionString) { DefaultTimeout = seconds }.ToString();
}
