using System.Diagnostics;
using iPath.Application.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// MV1: `move-legacy-images` as an operator would run it: the host as a process on a Sqlite file with a synthetic share folder.
// The copying itself is tested through the host (LegacyImageMoveTests); this checks the command line: the explicit flag, the
// --target guard, the options, the lock, exit codes, and that a refusal touches nothing.
public sealed class MoveLegacyImagesCommandTests : IDisposable
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-moveimg-{Guid.NewGuid():N}.db");
    private readonly string _files = Directory.CreateTempSubdirectory("ipath-moveimg-files-").FullName;
    private readonly string _share = Directory.CreateTempSubdirectory("ipath-moveimg-share-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();

    private string Target => Path.GetFileName(_database);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm", $"{_database}.import-lock" })
        {
            File.Delete(file);
        }

        Directory.Delete(_files, recursive: true);
        Directory.Delete(_share, recursive: true);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Move_WithoutTheFlag_IsRefusedWithExit2_NothingMigratedNothingOpened(bool withTarget)
    {
        var args = withTarget ? new[] { "move-legacy-images", "--target", Target } : ["move-legacy-images"];

        var (exit, output) = await RunAsync(args, _share);

        exit.Should().Be(2, output);
        output.Should().Contain("copies image files from the old share").And.Contain("--i-understand-this-copies-files");
        output.Should().NotContain("Target database", "the host is not even built");
        File.Exists(_database).Should().BeFalse("nothing was migrated");
        Directory.EnumerateFileSystemEntries(_files).Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(_share).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("-i")]
    [InlineData("-I")]
    public async Task Move_OneLetterAliasOfTheConfirmation_DoesNotConfirm(string alias)
    {
        var (exit, output) = await RunAsync(["move-legacy-images", "--target", Target, alias], _share);

        exit.Should().NotBe(0, output);
        output.Should().NotContain("This run:");
        File.Exists(_database).Should().BeFalse("nothing was migrated");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_WithTheFlagButWithoutTarget_IsRefusedWithExit2_NothingMigrated()
    {
        var (exit, output) = await RunAsync(["move-legacy-images", "--i-understand-this-copies-files"], _share);

        exit.Should().Be(2, output);
        output.Should().Contain("Refused, nothing written").And.Contain($"--target {Target}");
        File.Exists(_database).Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("--concurrency", "5")]
    [InlineData("--concurrency", "0")]
    [InlineData("--limit", "0")]
    [InlineData("--stop-after", "0")]
    public async Task Move_InvalidOption_IsRefusedWithExit2_NothingMigrated(string option, string value)
    {
        var (exit, output) = await RunAsync(["move-legacy-images", "--target", Target, "--i-understand-this-copies-files", option, value], _share);

        exit.Should().Be(2, output);
        File.Exists(_database).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_WithoutTheFlag_RunsReadOnly_CountsOnly()
    {
        await MigrateAsync();

        var (exit, output) = await RunAsync(["move-legacy-images", "--estimate"], _share);

        exit.Should().Be(0, output);
        output.Should().Contain("Estimate (nothing written)").And.Contain("0 images").And.NotContain(_share);
        Directory.EnumerateFileSystemEntries(_files).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_DatabaseNotMigrated_IsRefusedWithExit2_AndTheFileIsNotCreated()
    {
        var (exit, output) = await RunAsync(["move-legacy-images", "--estimate"], _share);

        exit.Should().Be(2, output);
        output.Should().Contain("The database is not migrated");
        File.Exists(_database).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ShareFolderMissing_ExitIsOneAndThePathIsNotPrinted()
    {
        await MigrateAsync();
        var gone = Path.Combine(_share, "not-there");

        var (exit, output) = await RunAsync(["move-legacy-images", "--target", Target, "--i-understand-this-copies-files"], gone);

        exit.Should().Be(1, output);
        output.Should().Contain("does not exist or cannot be reached").And.NotContain(gone);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_WhileTheImportLockIsHeld_IsRefusedWithExit2()
    {
        await MigrateAsync();
        await using var held = await ImportLock.TryAcquireAsync(new DatabaseSettings(DatabaseProvider.Sqlite, ConnectionString, true), Ct);
        held.Should().NotBeNull();

        var (exit, output) = await RunAsync(["move-legacy-images", "--target", Target, "--i-understand-this-copies-files"], _share);

        exit.Should().Be(2, output);
        output.Should().Contain("The import lock is not available");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_WithFlagAndTarget_EmptyDatabase_FinishesWithExit0()
    {
        var (exit, output) = await RunAsync(["move-legacy-images", "--target", Target, "--i-understand-this-copies-files"], _share);

        exit.Should().Be(0, output);
        output.Should().Contain("rows 0").And.NotContain(_share);
    }

    private async Task MigrateAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        await db.Database.MigrateAsync(Ct);
    }

    private async Task<(int Exit, string Output)> RunAsync(string[] args, string? share)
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
        start.Environment["ConnectionStrings__Sqlite"] = ConnectionString;
        start.Environment["App__PublicBaseUrl"] = ApiFactory.PublicBaseUrl;
        start.Environment["Mail__SenderAddress"] = ApiFactory.SenderAddress;
        start.Environment["Files__Root"] = _files;
        if (share is not null)
        {
            start.Environment["Files__LegacyImages__Folder"] = share;
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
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
