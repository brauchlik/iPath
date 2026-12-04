using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace iPath.Infrastructure.LegacyImport;

// The database an import writes to, as far as it may be shown: never a user name, password or connection string. Sqlite has
// no host; its database is the file name without the folder.
public sealed record ImportTarget(DatabaseProvider Provider, string? Host, string Database)
{
    public static ImportTarget From(DatabaseSettings settings)
    {
        if (settings.Provider == DatabaseProvider.Postgres)
        {
            var builder = new NpgsqlConnectionStringBuilder(settings.ConnectionString);
            return new ImportTarget(settings.Provider, builder.Host, builder.Database ?? string.Empty);
        }

        return new ImportTarget(settings.Provider, null, Path.GetFileName(new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource));
    }

    public string Describe() => Host is null ? $"{Provider}, database {Database}" : $"{Provider}, host {Host}, database {Database}";

    public bool Matches(string? stated) =>
        !string.IsNullOrEmpty(stated) && string.Equals(stated, Database, Provider == DatabaseProvider.Sqlite ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
