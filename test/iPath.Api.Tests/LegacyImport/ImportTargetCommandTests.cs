using System.Diagnostics;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using iPath.Application.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace iPath.Api.Tests.LegacyImport;

// FX1: the import commands that write must be told which database they write to. The API host runs as a process against a
// Sqlite file, as an operator runs it; the legacy database is not configured, so a run that passes the target check ends
// on that precondition (exit 1), which tells it apart from a refusal (exit 2).
public sealed class ImportTargetCommandTests : IDisposable
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-target-{Guid.NewGuid():N}.db");

    private readonly Dictionary<string, string> _environment = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string FileName => Path.GetFileName(_database);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
        {
            File.Delete(file);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-content")]
    [InlineData("import-legacy-structure")]
    [InlineData("import-legacy-users")]
    [InlineData("abandon-legacy-run")]
    public async Task Import_WithoutTarget_IsRefusedWithExit2_NamingTheTargetAndTheArgument(string command)
    {
        var (exit, output) = await RunAsync(command);

        exit.Should().Be(2, output);
        output.Should().Contain($"Target database: Sqlite, database {FileName}");
        output.Should().Contain($"--target {FileName}");
        output.Should().NotContain(Path.GetDirectoryName(_database)!, "the folder is not part of the target");
        File.Exists(_database).Should().BeFalse("the refusal comes before the host migrates");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-content")]
    [InlineData("import-legacy-structure")]
    [InlineData("import-legacy-users")]
    [InlineData("abandon-legacy-run")]
    public async Task Import_WithAnotherTarget_IsRefusedWithExit2(string command)
    {
        var (exit, output) = await RunAsync(command, "--target", "other.db");

        exit.Should().Be(2, output);
        output.Should().Contain("--target does not match").And.Contain($"--target {FileName}");
        File.Exists(_database).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AbandonLegacyRun_WithTheRightTarget_PrintsCountsOnly()
    {
        var (exit, output) = await RunAsync("abandon-legacy-run", "--target", FileName, "--group", "7");

        exit.Should().Be(0, output);
        output.Should().Contain("Abandoned 0 unfinished command-line run(s) of legacy group 7.");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-users")]
    [InlineData("import-legacy-structure")]
    [InlineData("abandon-legacy-run")]
    public async Task WritingCommand_WhileTheImportLockIsHeld_IsRefusedWithExit2(string command)
    {
        await using var held = await ImportLock.TryAcquireAsync(new DatabaseSettings(DatabaseProvider.Sqlite, new SqliteConnectionStringBuilder { DataSource = _database }.ToString(), true), Ct);
        held.Should().NotBeNull();

        var (exit, output) = await RunAsync(command, "--target", FileName);

        exit.Should().Be(2, output);
        output.Should().Contain("The import lock is not available");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-users", "--dry-run")]
    [InlineData("import-legacy-content", "--estimate")]
    [InlineData("abandon-legacy-run", "--target", "x.db")]
    public async Task Import_SqliteDataSourceAsFileUri_IsRefusedWithExit2(params string[] args)
    {
        _environment["ConnectionStrings__Sqlite"] = new SqliteConnectionStringBuilder { DataSource = "file:x.db", Pooling = false }.ToString();

        var (exit, output) = await RunAsync(args);

        exit.Should().Be(2, output);
        output.Should().Contain("not as a file: URI");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportContent_WithTheRightTarget_RunsPastTheCheck()
    {
        var (exit, output) = await RunAsync("import-legacy-content", "--target", FileName);

        exit.Should().Be(1, output);
        output.Should().Contain($"Target database: Sqlite, database {FileName}").And.Contain("The legacy database is not configured.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportContent_EstimateWithoutTarget_RunsAndStillPrintsTheTarget()
    {
        await MigrateAsync(behind: 0);

        var (exit, output) = await RunAsync("import-legacy-content", "--estimate");

        exit.Should().Be(1, output);
        output.Should().Contain($"Target database: Sqlite, database {FileName}").And.Contain("The legacy database is not configured.");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-users", "--dry-run")]
    [InlineData("import-legacy-structure", "--dry-run")]
    [InlineData("import-legacy-content", "--estimate")]
    [InlineData("check-legacy-images", "--estimate")]
    public async Task ReadOnlyRun_MissingSqliteFile_IsRefusedWithExit2_AndTheFileIsNotCreated(string command, string flag)
    {
        var (exit, output) = await RunAsync(command, flag);

        exit.Should().Be(2, output);
        output.Should().Contain("The database is not migrated");
        File.Exists(_database).Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-users", "--dry-run")]
    [InlineData("import-legacy-structure", "--dry-run")]
    [InlineData("import-legacy-content", "--estimate")]
    [InlineData("check-legacy-images", "--estimate")]
    public async Task ReadOnlyRun_DatabaseOneMigrationBehind_IsRefusedWithExit2_AndNothingChanges(string command, string flag)
    {
        await MigrateAsync(behind: 1);
        var before = await SnapshotAsync();

        var (exit, output) = await RunAsync(command, flag);

        exit.Should().Be(2, output);
        output.Should().Contain("The database is not migrated");
        (await SnapshotAsync()).Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadOnlyRun_CurrentDatabase_RunsPastTheCheckAndWritesNothing()
    {
        await MigrateAsync(behind: 0);
        var before = await SnapshotAsync();

        var (exit, output) = await RunAsync("import-legacy-content", "--estimate");

        exit.Should().Be(1, output);
        output.Should().Contain("The legacy database is not configured.");
        (await SnapshotAsync()).Should().Equal(before);
    }

    private async Task MigrateAsync(int behind)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString());
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        if (behind == 0)
        {
            await db.Database.MigrateAsync(Ct);
            return;
        }

        var target = db.Database.GetMigrations().SkipLast(behind).Last();
        await db.GetService<IMigrator>().MigrateAsync(target, Ct);
    }

    // The schema and the applied migrations, as one list of lines.
    private async Task<List<string>> SnapshotAsync()
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        await connection.OpenAsync(Ct);
        var lines = new List<string>();
        foreach (var query in new[] { "SELECT name || '|' || COALESCE(sql, '') FROM sqlite_master ORDER BY name", "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = query;
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                lines.Add(reader.GetString(0));
            }
        }

        return lines;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("import-legacy-content", "--target", "x")]
    [InlineData("import-legacy-users", "--dry-run")]
    [InlineData("import-legacy-content", "--estimate")]
    public async Task Import_PostgresConnectionStringWithoutDatabase_IsRefusedWithExit2(params string[] args)
    {
        _environment["Database__Provider"] = "Postgres";
        _environment["ConnectionStrings__Postgres"] = "Host=localhost;Port=1;Username=u;Password=p";

        var (exit, output) = await RunAsync(args);

        exit.Should().Be(2, output);
        output.Should().Contain("name the database in the connection string (Database=...)");
        output.Should().NotContain("--target \n").And.NotContain("To confirm");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ImportTarget_Postgres_DescribesProviderHostAndDatabaseOnly()
    {
        var settings = new DatabaseSettings(DatabaseProvider.Postgres, "Host=db.example.test;Port=5432;Database=ipath;Username=importer;Password=s3cret-value", true);

        var target = ImportTarget.From(settings);

        target.Describe().Should().Be("Postgres, host db.example.test, database ipath");
        target.Describe().Should().NotContain("s3cret-value").And.NotContain("importer");
        target.Matches("ipath").Should().BeTrue();
        target.Matches("IPATH").Should().BeFalse("Postgres names are case sensitive");
        target.Matches(null).Should().BeFalse();
    }

    private async Task<(int Exit, string Output)> RunAsync(params string[] args)
    {
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var hostOutput = Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "bin", testOutput.Parent!.Name, testOutput.Name);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = hostOutput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(hostOutput, "iPath.Api.dll"));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["Database__Provider"] = "Sqlite";
        start.Environment["ConnectionStrings__Sqlite"] = new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();
        start.Environment["App__PublicBaseUrl"] = ApiFactory.PublicBaseUrl;
        start.Environment["Mail__SenderAddress"] = ApiFactory.SenderAddress;
        start.Environment["Files__Root"] = Path.Combine(Path.GetTempPath(), $"ipath-target-files-{Guid.NewGuid():N}");
        foreach (var (key, value) in _environment)
        {
            start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return (process.ExitCode, await stdout + await stderr);
    }
}
