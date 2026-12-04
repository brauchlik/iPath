using System.Diagnostics;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// Fix 8: the grant-role host command as an operator runs it: the API host started as a process against a Sqlite file,
// with its arguments, its console answer and its exit code. Sqlite only; the service it calls (RoleBootstrap) is tested
// on both providers.
public sealed class GrantRoleCommandTests : IAsyncLifetime
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-cli-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _database, Pooling = false }.ToString();

    public async ValueTask InitializeAsync()
    {
        await using var db = Context();
        await db.Database.MigrateAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _database, $"{_database}-wal", $"{_database}-shm" })
        {
            File.Delete(file);
        }

        return ValueTask.CompletedTask;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantRole_ExistingAccount_Exit0GrantedAndAuditedWithTheOperator()
    {
        var email = await CreateAccountAsync(AccountStatus.Active);

        var (exit, output) = await RunAsync("grant-role", email.ToUpperInvariant(), "Admin", "--by", "ops-admin");

        exit.Should().Be(0, output);
        output.Should().Contain("Granted Admin.");
        output.Should().NotContain(email, "the address is not repeated on the console or in the logs");
        await using var db = Context();
        (await db.AuditLog.SingleAsync(e => e.Action == "RoleGranted", Ct)).Should().BeEquivalentTo(new
        {
            UserId = "system",
            Payload = "{\"Role\":\"Admin\",\"Via\":\"CLI\",\"Operator\":\"ops-admin\"}",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantRole_AlreadyInRole_Exit0AndNothingChanges()
    {
        var email = await CreateAccountAsync(AccountStatus.Active);
        (await RunAsync("grant-role", email, "Developer")).Exit.Should().Be(0);

        var (exit, output) = await RunAsync("grant-role", email, "developer");

        exit.Should().Be(0, output);
        output.Should().Contain("already has the role");
        await using var db = Context();
        (await db.AuditLog.CountAsync(e => e.Action == "RoleGranted", Ct)).Should().Be(1);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Root", "Unknown role")]
    [InlineData("User", "Unknown role")]
    public async Task GrantRole_UnknownRole_Exit1(string role, string message)
    {
        var email = await CreateAccountAsync(AccountStatus.Active);

        var (exit, output) = await RunAsync("grant-role", email, role);

        exit.Should().Be(1, output);
        output.Should().Contain(message);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantRole_UnknownAccount_Exit1()
    {
        var (exit, output) = await RunAsync("grant-role", "nobody@example.test", "Admin");

        exit.Should().Be(1, output);
        output.Should().Contain("No account has this email address.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantRole_BannedAccount_Exit1WithoutForceExit0WithIt()
    {
        var email = await CreateAccountAsync(AccountStatus.Banned);

        var refused = await RunAsync("grant-role", email, "Admin");
        var forced = await RunAsync("grant-role", email, "Admin", "--force");

        refused.Exit.Should().Be(1, refused.Output);
        refused.Output.Should().Contain("--force");
        forced.Exit.Should().Be(0, forced.Output);
        forced.Output.Should().Contain("Granted Admin.");
    }

    // Arguments missing: the command does not run (JasperFx's usage answer, a non-zero exit).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantRole_ArgumentsMissing_NonZeroExitAndNothingGranted()
    {
        var (exit, output) = await RunAsync("grant-role");

        exit.Should().NotBe(0, output);
        await using var db = Context();
        (await db.AuditLog.CountAsync(e => e.Action == "RoleGranted", Ct)).Should().Be(0);
    }

    private async Task<string> CreateAccountAsync(AccountStatus status)
    {
        await using var db = Context();
        var id = Guid.CreateVersion7();
        var email = Mailpit.Recipient("cli");
        var user = User.Register(id, TestAccounts.NewUserName("cli"), email, RegistrationMethods.EmailAndPassword, emailVerified: true, DateTimeOffset.UtcNow);
        user.NormalizedEmail = email.ToUpperInvariant();
        user.NormalizedUserName = user.UserName!.ToUpperInvariant();
        user.SecurityStamp = Guid.NewGuid().ToString();
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        user.LockoutEnabled = true;
        db.Users.Add(user);
        db.Entry(user).Property(u => u.Status).CurrentValue = status;
        await db.SaveChangesAsync(Ct);
        return email;
    }

    private AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        return new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
    }

    private async Task<(int Exit, string Output)> RunAsync(params string[] args)
    {
        // The host's own build output: in the test output, JasperFx's command discovery would load the test assemblies.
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
