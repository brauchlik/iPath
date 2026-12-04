using System.Diagnostics;
using iPath.Application.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// IMG1: `check-legacy-images` as an operator runs it: the host as a process on a Sqlite file. The matching itself is tested
// through the host (LegacyImageCheckTests); this checks the command line: the --target guard, the feature being off, counts
// only, exit codes.
public sealed class CheckLegacyImagesCommandTests : IAsyncLifetime
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-checkimg-{Guid.NewGuid():N}.db");
    private readonly string _files = Directory.CreateTempSubdirectory("ipath-checkimg-files-").FullName;
    private readonly string _share = Directory.CreateTempSubdirectory("ipath-checkimg-share-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();

    private string Target => Path.GetFileName(_database);

    public async ValueTask InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        await using var db = new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm", $"{_database}.import-lock" })
        {
            File.Delete(file);
        }

        Directory.Delete(_files, recursive: true);
        Directory.Delete(_share, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_WithoutTarget_RefusedAndNothingWritten()
    {
        var (exit, output) = await RunAsync(["check-legacy-images"], share: _share);

        exit.Should().Be(2, output);
        output.Should().Contain("Refused, nothing written").And.Contain($"--target {Target}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_FolderMissing_ExitIsOneAndThePathIsNotPrinted()
    {
        var gone = Path.Combine(_share, "not-there");

        var (exit, output) = await RunAsync(["check-legacy-images", "--target", Target], share: gone);

        exit.Should().Be(1, output);
        output.Should().Contain("does not exist or cannot be reached").And.NotContain(gone);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_WhileTheImportLockIsHeld_IsRefusedWithExit2()
    {
        await using var held = await ImportLock.TryAcquireAsync(new DatabaseSettings(DatabaseProvider.Sqlite, ConnectionString, true), Ct);
        held.Should().NotBeNull();

        var (exit, output) = await RunAsync(["check-legacy-images", "--target", Target], share: _share);

        exit.Should().Be(2, output);
        output.Should().Contain("The import lock is not available");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_WhileTheImportLockIsHeld_StillRuns()
    {
        await using var held = await ImportLock.TryAcquireAsync(new DatabaseSettings(DatabaseProvider.Sqlite, ConnectionString, true), Ct);
        held.Should().NotBeNull();

        var (exit, output) = await RunAsync(["check-legacy-images", "--estimate"], share: _share);

        exit.Should().Be(0, output);
        output.Should().Contain("Estimate");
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
