using System.Collections;
using System.Diagnostics;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// The seed-dev and seed-demo host commands as an operator runs them: the API host started as a process against a
// Sqlite file, with its environment, its console answer and its exit code. Sqlite only; the services behind them
// (SeedServiceTests) are not provider specific. The process gets only the operating system's variables from the test
// runner, and a home folder of its own, so neither the developer's shell (Seed__*, Demo__*, App__*, environment names)
// nor their user secrets reach it. The database is migrated when a test first starts the command, so the tests that
// only read files or call a pure function pay for none.
public sealed partial class SeedCommandTests : IAsyncLifetime
{
    private const string LoopbackBaseUrl = "http://localhost:5173/";

    private const string DemoBaseUrl = "http://localhost:7783/";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);

    private static readonly string[] OperatingSystemVariables =
    [
        "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec", "TEMP", "TMP", "TMPDIR",
        "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "USERPROFILE",
        "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT(x86)",
    ];

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-seed-{Guid.NewGuid():N}.db");

    private string? _home;

    private bool _migrated;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Home => _home ??= Directory.CreateTempSubdirectory("ipath-seed-home-").FullName;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();

    private static string HostOutput
    {
        get
        {
            // The host's own build output: in the test output, JasperFx's command discovery would load the test assemblies.
            var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            return Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "bin", testOutput.Parent!.Name, testOutput.Name);
        }
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
        {
            File.Delete(file);
        }

        if (_home is not null)
        {
            Directory.Delete(_home, recursive: true);
        }

        return ValueTask.CompletedTask;
    }

    private AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        return new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
    }

    private static Dictionary<string, string> CurrentEnvironment() =>
        Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? string.Empty, StringComparer.OrdinalIgnoreCase);

    private Task<(int Exit, string Output)> RunDevAsync(
        string environment,
        IReadOnlyDictionary<string, string>? settings = null,
        IReadOnlyDictionary<string, string>? developerEnvironment = null,
        params string[] arguments) =>
        RunAsync(["seed-dev", "--by", "ops-seed", .. arguments], environment, LoopbackBaseUrl, settings, developerEnvironment);

    private Task<(int Exit, string Output)> RunDemoAsync(string environment, IReadOnlyDictionary<string, string> settings) =>
        RunAsync(["seed-demo"], environment, DemoBaseUrl, settings, null);

    private async Task<(int Exit, string Output)> RunAsync(
        string[] command,
        string environment,
        string publicBaseUrl,
        IReadOnlyDictionary<string, string>? settings,
        IReadOnlyDictionary<string, string>? developerEnvironment)
    {
        var run = await RunSplitAsync(command, environment, publicBaseUrl, settings, developerEnvironment);
        return (run.Exit, run.Stdout + run.Stderr);
    }

    private sealed record CommandRun(int Exit, string Stdout, string Stderr);

    private async Task<CommandRun> RunSplitAsync(
        string[] command,
        string environment,
        string publicBaseUrl,
        IReadOnlyDictionary<string, string>? settings,
        IReadOnlyDictionary<string, string>? developerEnvironment)
    {
        if (!_migrated)
        {
            await using var db = Context();
            await db.Database.MigrateAsync(Ct);
            _migrated = true;
        }

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = HostOutput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(HostOutput, "iPath.Api.dll"));
        foreach (var argument in command)
        {
            start.ArgumentList.Add(argument);
        }

        var developer = developerEnvironment ?? CurrentEnvironment();
        start.Environment.Clear();
        foreach (var name in OperatingSystemVariables)
        {
            if (developer.TryGetValue(name, out var value))
            {
                start.Environment[name] = value;
            }
        }

        start.Environment["APPDATA"] = Home;
        start.Environment["HOME"] = Home;
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_ENVIRONMENT"] = environment;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        start.Environment["Database__Provider"] = "Sqlite";
        start.Environment["ConnectionStrings__Sqlite"] = ConnectionString;
        start.Environment["App__PublicBaseUrl"] = publicBaseUrl;
        start.Environment["Mail__SenderAddress"] = ApiFactory.SenderAddress;
        start.Environment["Files__Root"] = Path.Combine(Home, "files");
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }

        return await WaitAsync(start);
    }

    private static async Task<CommandRun> WaitAsync(ProcessStartInfo start)
    {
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

        return new CommandRun(process.ExitCode, await stdout, await stderr);
    }
}
