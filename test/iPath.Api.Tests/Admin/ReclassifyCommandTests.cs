using System.Diagnostics;
using iPath.Api.Admin;
using iPath.Application.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// F1: `reclassify-files` as an operator runs it: the host as a process on a Sqlite file. The classification itself is
// tested through the host (FileReclassifierTests); this checks the command line: no account argument, dry run by default,
// counts only, exit codes.
public sealed class ReclassifyCommandTests : IAsyncLifetime
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-reclass-{Guid.NewGuid():N}.db");
    private readonly string _files = Directory.CreateTempSubdirectory("ipath-reclass-files-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();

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
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
        {
            File.Delete(file);
        }

        Directory.Delete(_files, recursive: true);
        return ValueTask.CompletedTask;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, "Dry run: examined 0, slides 0")]
    [InlineData(true, "Examined 0, slides 0, changed 0, communities switched on for Slide Scan upload 0.")]
    public async Task Reclassify_EmptyDatabase_CountsOnlyAndExitsZero(bool apply, string expected)
    {
        var (exit, output) = await RunAsync(apply ? ["reclassify-files", "--apply", "--by", "ops"] : ["reclassify-files"]);

        exit.Should().Be(0, output);
        output.Should().Contain(expected);
    }

    // The operator is written to the audit: a fixed label by default (never the OS user or host), and --by is an explicit override.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, "cli")]
    [InlineData("", "cli")]
    [InlineData("  ", "cli")]
    [InlineData("ops-admin", "ops-admin")]
    public void Operator_IsTheFixedLabelUnlessByNamesSomeone(string? by, string expected) =>
        ReclassifyFilesCommand.OperatorOf(by).Should().Be(expected);

    private async Task<(int Exit, string Output)> RunAsync(string[] args)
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
