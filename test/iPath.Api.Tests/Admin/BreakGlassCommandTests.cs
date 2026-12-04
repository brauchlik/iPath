using System.Diagnostics;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// D1, break glass: the host's admin command as an operator runs it on the server: the API host started as a process
// against a Sqlite file, with its arguments, its (redirected) standard input, its console answer and its exit code.
// Sqlite only; the service behind it (BreakGlass) and the sign-in after a reset are tested on both providers.
public sealed class BreakGlassCommandTests : IAsyncLifetime
{
    private const string NewPassword = "Glass-Broken-77!";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(90);

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"ipath-glass-{Guid.NewGuid():N}.db");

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

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unlock_LockedAccount_LockoutAndEveryAddressBlockClearedAndAudited(bool byUserName)
    {
        var (email, userName) = await CreateAccountAsync(u =>
        {
            u.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(10);
            u.AccessFailedCount = 3;
        });
        await using (var db = Context())
        {
            db.SignInFailures.Add(new SignInFailure(Guid.CreateVersion7(), "10.0.0.1", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10)));
            db.SignInFailures.Add(new SignInFailure(Guid.CreateVersion7(), "10.0.0.2", DateTimeOffset.UtcNow, null));
            await db.SaveChangesAsync(Ct);
        }

        var (exit, output) = await RunAsync(null, "admin", "unlock", byUserName ? userName : email, "--by", "ops-admin");

        exit.Should().Be(0, output);
        output.Should().Contain("Unlocked");
        await using var check = Context();
        var user = await check.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
        (user.LockoutEnd, user.AccessFailedCount).Should().Be((null, 0));
        (await check.SignInFailures.CountAsync(Ct)).Should().Be(0);
        var audit = await check.AuditLog.Where(e => e.ObjectId == user.Id.ToString()).ToListAsync(Ct);
        audit.Should().ContainSingle(e => e.Action == "Unlocked").Which.Should().BeEquivalentTo(new
        {
            UserId = "system",
            Payload = "{\"WasLockedByAdmin\":false,\"Via\":\"CLI\",\"Operator\":\"ops-admin\"}",
        });
        audit.Should().ContainSingle(e => e.Action == "AddressBlocksCleared").Which.Payload.Should().Be("{\"Count\":2,\"Via\":\"CLI\",\"Operator\":\"ops-admin\"}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unban_BannedAccount_ActiveAgainAndAudited()
    {
        var (email, _) = await CreateAccountAsync(u => { }, AccountStatus.Banned);

        var (exit, output) = await RunAsync(null, "admin", "unban", email, "--by", "ops-admin");

        exit.Should().Be(0, output);
        await using var check = Context();
        var user = await check.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
        user.Status.Should().Be(AccountStatus.Active);
        (await check.AuditLog.SingleAsync(e => e.Action == "Unbanned", Ct)).Payload
            .Should().Be("{\"Reason\":null,\"BanReason\":null,\"Via\":\"CLI\",\"Operator\":\"ops-admin\"}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unban_NotBanned_Exit0NothingChanged()
    {
        var (email, _) = await CreateAccountAsync(u => { });

        var (exit, output) = await RunAsync(null, "admin", "unban", email);

        exit.Should().Be(0, output);
        output.Should().Contain("not banned");
        await using var check = Context();
        (await check.AuditLog.CountAsync(e => e.Action == "Unbanned", Ct)).Should().Be(0);
    }

    // Break check: printing the password, or logging it, turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_FromStandardInput_SetMustChangeStampRenewedAuditedNeverPrinted()
    {
        var (email, _) = await CreateAccountAsync(u => { });
        var stampBefore = await StampAsync(email);

        var (exit, output) = await RunAsync($"{NewPassword}\n{NewPassword}\n", "admin", "reset-password", email, "--by", "ops-admin");

        exit.Should().Be(0, output);
        output.Should().NotContain(NewPassword);
        output.Should().NotContain(email, "the account is not repeated on the console or in the logs");
        await using var check = Context();
        var user = await check.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct);
        new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash!, NewPassword).Should().NotBe(PasswordVerificationResult.Failed);
        user.MustChangePassword.Should().BeTrue();
        user.SecurityStamp.Should().NotBe(stampBefore);
        (await check.AuditLog.SingleAsync(e => e.Action == "PasswordChanged", Ct)).Should().BeEquivalentTo(new
        {
            UserId = "system",
            Payload = "{\"Kind\":\"ServerCliReset\",\"Via\":\"CLI\",\"Operator\":\"ops-admin\"}",
        });
    }

    // Break check: a password taken from the command line turns this red. Whatever stands there is never set.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_PasswordAsAnArgument_NotAccepted()
    {
        var (email, _) = await CreateAccountAsync(u => { });
        var hashBefore = await HashAsync(email);

        var (exit, _) = await RunAsync(string.Empty, "admin", "reset-password", email, NewPassword);

        exit.Should().NotBe(0);
        (await HashAsync(email)).Should().Be(hashBefore);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("short\nshort\n", "breaks the rules")]
    [InlineData("Glass-Broken-77!\nGlass-Broken-78!\n", "differ")]
    [InlineData("\n\n", "empty")]
    public async Task ResetPassword_RefusedPassword_Exit1NothingChanged(string input, string message)
    {
        var (email, _) = await CreateAccountAsync(u => { });
        var hashBefore = await HashAsync(email);

        var (exit, output) = await RunAsync(input, "admin", "reset-password", email);

        exit.Should().Be(1, output);
        output.Should().Contain(message);
        (await HashAsync(email)).Should().Be(hashBefore);
        await using var check = Context();
        (await check.AuditLog.CountAsync(e => e.Action == "PasswordChanged", Ct)).Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unlock", null)]
    [InlineData("unban", null)]
    [InlineData("reset-password", $"{NewPassword}\n{NewPassword}\n")]
    public async Task AnyAction_UnknownAccount_PlainMessageExit1(string action, string? input)
    {
        var (exit, output) = await RunAsync(input, "admin", action, "nobody@example.test");

        exit.Should().Be(1, output);
        output.Should().Contain("No account has this email address or user name.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UnknownAction_Exit1()
    {
        var (email, _) = await CreateAccountAsync(u => { });

        var (exit, output) = await RunAsync(null, "admin", "delete", email);

        exit.Should().Be(1, output);
        output.Should().Contain("Unknown action");
    }

    private async Task<(string Email, string UserName)> CreateAccountAsync(Action<User> setUp, AccountStatus status = AccountStatus.Active)
    {
        await using var db = Context();
        var id = Guid.CreateVersion7();
        var email = Mailpit.Recipient("glass");
        var user = User.Register(id, TestAccounts.NewUserName("glass"), email, RegistrationMethods.EmailAndPassword, emailVerified: true, DateTimeOffset.UtcNow);
        user.NormalizedEmail = email.ToUpperInvariant();
        user.NormalizedUserName = user.UserName!.ToUpperInvariant();
        user.SecurityStamp = Guid.NewGuid().ToString();
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        user.LockoutEnabled = true;
        user.PasswordHash = new PasswordHasher<User>().HashPassword(user, TestAccounts.Password);
        setUp(user);
        db.Users.Add(user);
        db.Entry(user).Property(u => u.Status).CurrentValue = status;
        await db.SaveChangesAsync(Ct);
        return (email, user.UserName);
    }

    private async Task<string?> StampAsync(string email)
    {
        await using var db = Context();
        return (await db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct)).SecurityStamp;
    }

    private async Task<string?> HashAsync(string email)
    {
        await using var db = Context();
        return (await db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct)).PasswordHash;
    }

    private AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(DatabaseProvider.Sqlite, ConnectionString);
        return new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
    }

    // Input: written to the process's standard input, which is then closed; null leaves it unredirected.
    private async Task<(int Exit, string Output)> RunAsync(string? input, params string[] args)
    {
        // The host's own build output: in the test output, JasperFx's command discovery would load the test assemblies.
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var hostOutput = Path.Combine(RepositoryPaths.Root, "src", "iPath.Api", "bin", testOutput.Parent!.Name, testOutput.Name);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = hostOutput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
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
        start.Environment["Serilog__MinimumLevel__Default"] = "Verbose";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Ct);
        var stderr = process.StandardError.ReadToEndAsync(Ct);
        if (input is not null)
        {
            await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
        }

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
