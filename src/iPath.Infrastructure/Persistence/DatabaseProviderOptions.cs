using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace iPath.Infrastructure.Persistence;

public static partial class DatabaseProviderOptions
{
    public const string SqliteMigrationsAssembly = "iPath.Migrations.Sqlite";
    public const string PostgresMigrationsAssembly = "iPath.Migrations.Postgres";

    public static DbContextOptionsBuilder UseIPathDatabase(
        this DbContextOptionsBuilder options,
        DatabaseProvider provider,
        string connectionString) =>
        provider switch
        {
            DatabaseProvider.Sqlite => options
                .UseSqlite(connectionString, x => x.MigrationsAssembly(SqliteMigrationsAssembly))
                .AddInterceptors(SqliteUnicodeCaseInterceptor.Instance),
            DatabaseProvider.Postgres => options
                .UseNpgsql(connectionString, x => x.MigrationsAssembly(PostgresMigrationsAssembly))
                .UseSnakeCaseNamingConvention(),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, "Unknown database provider."),
        };

    // Postgres compiles a query with JIT when the planner's cost estimate is high, and the case list queries (nested access subqueries)
    // always estimate high: on the volume of the real import JIT cost 1 to 2 s per query for a result of a few milliseconds.
    // "-c jit=off" is appended to the Options startup parameter unless the operator already set jit there. DatabaseSettings calls this
    // once, so every connection of the app (and its pool) has the same string.
    public static string WithoutJit(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var options = builder.Options ?? string.Empty;
        if (!SetsJit().IsMatch(options))
        {
            builder.Options = string.IsNullOrWhiteSpace(options) ? "-c jit=off" : options + " -c jit=off";
        }

        return builder.ConnectionString;
    }

    // Npgsql tries GSS encryption first (default Prefer) and, where libgssapi_krb5 is absent (the container image), logs one harmless
    // "Cannot load library" line per process. iPath never uses Kerberos, so it is switched off unless the operator set it.
    public static string WithoutGssEncryption(string connectionString)
    {
        var raw = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var isSet = raw.Keys.Cast<string>().Any(key => key.Replace(" ", "").ToLowerInvariant() == "gssencryptionmode");
        if (isSet)
        {
            return connectionString;
        }

        return new NpgsqlConnectionStringBuilder(connectionString) { GssEncryptionMode = GssEncryptionMode.Disable }.ConnectionString;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_.])jit\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex SetsJit();
}
