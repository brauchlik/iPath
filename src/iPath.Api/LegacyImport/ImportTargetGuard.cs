using iPath.Infrastructure;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace iPath.Api.LegacyImport;

// A command that writes names its database: --target must equal the resolved database name. Checked before the host
// migrates, because a migration is a write too.
internal static class ImportTargetGuard
{
    public const string FlagDescription = "The database name this run writes to (Postgres: the database; Sqlite: the file name without folder); required unless the run is read-only";

    public static bool Allows(IServiceProvider services, string? stated, bool readOnly)
    {
        var target = ImportTarget.From(services.GetRequiredService<DatabaseSettings>());
        Console.WriteLine($"Target database: {target.Describe()}");
        var settings = services.GetRequiredService<DatabaseSettings>();
        if (settings.Provider == DatabaseProvider.Sqlite && new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Refused, nothing written: give the Sqlite Data Source as a file path, not as a file: URI.");
            Environment.ExitCode = 2;
            return false;
        }

        if (target.Database.Length == 0)
        {
            Console.Error.WriteLine("Refused, nothing written: name the database in the connection string (Database=...).");
            Environment.ExitCode = 2;
            return false;
        }

        if (readOnly || target.Matches(stated))
        {
            return true;
        }

        var problem = string.IsNullOrEmpty(stated) ? "no --target was given" : "--target does not match";
        Console.Error.WriteLine($"Refused, nothing written: {problem}. This run would write to {target.Describe()}. To confirm, add: --target {target.Database}");
        Environment.ExitCode = 2;
        return false;
    }

    // IMPORT-PRIVACY1: an import step that throws something unexpected is reported by the exception TYPE and a fixed text, never by its
    // message: a driver or conversion message can name a legacy value (a duplicate key, an unparsable number, a name). The default
    // handler would print the message and the stack; the run's own audit and logs already hold ids and counts only.
    public static bool Unexpected(Exception exception)
    {
        Console.Error.WriteLine(
            $"The import stopped because of an unexpected error ({exception.GetType().Name}). Its message is not printed, because it can name legacy data; "
            + "a real run that had not committed rolled back, and rows already committed stay. Check the database and the legacy connection, then run the command again.");
        Environment.ExitCode = 2;
        return false;
    }

    // A writing run brings the database up to date as the host would; a read-only run never migrates, so it needs a
    // database that is already current.
    public static async Task<bool> PrepareAsync(IServiceProvider services, bool readOnly, CancellationToken ct)
    {
        if (!readOnly)
        {
            await services.PrepareDatabaseAsync(ct);
            return true;
        }

        return await RequireMigratedAsync(services, ct);
    }

    public static async Task<bool> RequireMigratedAsync(IServiceProvider services, CancellationToken ct)
    {
        if (await services.IsMigratedAsync(ct))
        {
            return true;
        }

        Console.Error.WriteLine("The database is not migrated: run the host or a writing command first. Nothing was changed.");
        Environment.ExitCode = 2;
        return false;
    }

    // One import at a time per database: a writing command holds the lock for its whole run. Null (exit code 2) when it is
    // not available.
    public static async Task<IImportLockHandle?> TryLockAsync(IServiceProvider services, CancellationToken ct)
    {
        var held = await ImportLock.TryAcquireAsync(services.GetRequiredService<DatabaseSettings>(), ct);
        if (held is null)
        {
            Console.Error.WriteLine(LegacyContentPreconditions.LockHeld);
            Environment.ExitCode = 2;
        }

        return held;
    }
}
