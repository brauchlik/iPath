using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// The grant-role host command's service: the bootstrap admin of a fresh installation, audited as the system via the CLI.
public abstract class RoleBootstrapTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Admin", false)]
    [InlineData("developer", true)]
    [InlineData("QuestionnaireAdmin", false)]
    public async Task Grant_ExistingAccountInAnyCase_GrantedAndAuditedAsSystemViaCli(string role, bool upperCaseEmail)
    {
        var account = await _factory.CreateAccountAsync("bootstrap", Ct, password: null);
        var now = _factory.Time.GetUtcNow();
        var expectedRole = role == "Admin" ? Roles.Admin : role == "QuestionnaireAdmin" ? Roles.QuestionnaireAdmin : Roles.Developer;

        var outcome = await GrantAsync(upperCaseEmail ? account.Email.ToUpperInvariant() : account.Email, role);

        outcome.Should().Be(RoleBootstrapOutcome.Granted);
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().Contain(expectedRole);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "RoleGranted").Which.Should().BeEquivalentTo(new
        {
            UserId = ActingUser.System,
            OccurredOn = now,
            Payload = $"{{\"Role\":\"{expectedRole}\",\"Via\":\"CLI\",\"Operator\":\"ops-user\"}}",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_AlreadyInRole_NothingChangesAndNoSecondAuditEntry()
    {
        var account = await _factory.CreateAccountAsync("bootstraptwice", Ct, password: null, roles: Roles.Admin);

        var outcome = await GrantAsync(account.Email, Roles.Admin);

        outcome.Should().Be(RoleBootstrapOutcome.AlreadyInRole);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().NotContain(e => e.Action == "RoleGranted");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("nobody@example.test", "Admin", RoleBootstrapOutcome.UnknownAccount)]
    [InlineData("", "Admin", RoleBootstrapOutcome.UnknownAccount)]
    [InlineData("nobody@example.test", "User", RoleBootstrapOutcome.UnknownRole)]
    [InlineData("nobody@example.test", "Root", RoleBootstrapOutcome.UnknownRole)]
    public async Task Grant_UnknownAccountOrRole_Refused(string email, string role, RoleBootstrapOutcome expected)
    {
        (await GrantAsync(email, role)).Should().Be(expected);
    }

    // Fix 8: an account that cannot sign in gets the role only when the operator insists.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("banned")]
    [InlineData("disabled")]
    [InlineData("unconfirmed")]
    [InlineData("locked")]
    public async Task Grant_AccountThatCannotSignIn_RefusedWithoutForceGrantedWithIt(string state)
    {
        var account = await _factory.CreateAccountAsync("blocked", Ct, confirmed: state != "unconfirmed", password: null);
        switch (state)
        {
            case "banned":
                await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
                break;
            case "disabled":
                await _factory.SetStatusAsync(account.Id, AccountStatus.Disabled, Ct);
                break;
            case "locked":
                await _factory.SaveAsync(db => db.Users.Find(account.Id)!.LockByAdmin(_factory.Time.GetUtcNow()), Ct);
                break;
        }

        (await GrantAsync(account.Email, Roles.Admin)).Should().Be(RoleBootstrapOutcome.CannotSignIn);
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().NotContain(Roles.Admin);

        (await GrantAsync(account.Email, Roles.Admin, force: true)).Should().Be(RoleBootstrapOutcome.Granted);
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().Contain(Roles.Admin);
    }

    // Fix 8: the account changes between the decision and the save (a ban): the save fails on the concurrency stamp, the
    // next attempt reads the account again and decides again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_AccountBannedBeforeTheSave_ReadAgainAndRefused()
    {
        var account = await _factory.CreateAccountAsync("racedban", Ct, password: null);
        var saves = 0;

        var outcome = await GrantAsync(account.Email, Roles.Admin, beforeSave: async () =>
        {
            if (++saves == 1)
            {
                await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
            }
        });

        outcome.Should().Be(RoleBootstrapOutcome.CannotSignIn);
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().NotContain(Roles.Admin);
        (await _factory.FindUserAsync(account.Id, Ct)).Status.Should().Be(AccountStatus.Banned);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(1, RoleBootstrapOutcome.Granted)]
    [InlineData(RoleBootstrap.Attempts, RoleBootstrapOutcome.ConcurrentChange)]
    public async Task Grant_ChangedConcurrently_RetriedUpToTheAttempts(int conflicts, RoleBootstrapOutcome expected)
    {
        var account = await _factory.CreateAccountAsync("racedgrant", Ct, password: null);
        var saves = 0;

        var outcome = await GrantAsync(account.Email, Roles.Developer, beforeSave: async () =>
        {
            if (++saves <= conflicts)
            {
                await _factory.SaveAsync(db => db.Users.Find(account.Id)!.ConcurrencyStamp = Guid.NewGuid().ToString(), Ct);
            }
        });

        outcome.Should().Be(expected);
        (await _factory.RolesOfAsync(account.Id, Ct)).Contains(Roles.Developer).Should().Be(expected == RoleBootstrapOutcome.Granted);
        (await _factory.AuditOfAsync(account.Id, Ct)).Count(e => e.Action == "RoleGranted").Should().Be(expected == RoleBootstrapOutcome.Granted ? 1 : 0);
    }

    private async Task<RoleBootstrapOutcome> GrantAsync(string email, string role, bool force = false, Func<Task>? beforeSave = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RoleBootstrap>()
            .GrantAsync(new RoleBootstrapRequest(email, role, "ops-user", force, beforeSave), Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteRoleBootstrapTests(SqliteApiFactory factory) : RoleBootstrapTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresRoleBootstrapTests(PostgresApiFactory factory) : RoleBootstrapTests(factory), IClassFixture<PostgresApiFactory>;
