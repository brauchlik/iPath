using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// DEP1: the create-admin host command as an operator runs it: the API host as a process (Production environment) against
// a fresh database, with its arguments, redirected standard input, console answer and exit code. Both providers.
public abstract class CreateAdminCommandTests(Func<TestDatabase> newDatabase) : IAsyncLifetime
{
    private const string Password = "First-Admin-Pass-77!";
    private const string Email = "first.admin@example.test";
    private const string UserName = "first-admin";

    private TestDatabase _database = null!;
    private string? _skip;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = newDatabase();
        try
        {
            await _database.StartAsync();
        }
        catch (DockerUnavailableException ex)
        {
            _skip = $"Docker is not reachable, tests skipped: {ex.Message}";
            return;
        }

        await using var db = Context();
        await db.Database.MigrateAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _database.DisposeAsync();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_PasswordFromInput_ConfirmedActiveSystemAdminMustChangePasswordAndNothingLeaksPassword()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName, "--by", "ops-admin");

        exit.Should().Be(0, output);
        output.Should().Contain("Admin created").And.NotContain(Password).And.NotContain(Email);
        await using var db = Context();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == Email, Ct);
        (user.EmailConfirmed, user.Status, user.MustChangePassword).Should().Be((true, AccountStatus.Active, true));
        user.PasswordHash.Should().NotBeNullOrEmpty().And.NotContain(Password);
        new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash!, Password).Should().NotBe(PasswordVerificationResult.Failed);
        (await RolesOfAsync(db, user.Id)).Should().BeEquivalentTo([Roles.User, Roles.Admin]);
        await AssertAuditedAsync(db, user.Id, "ops-admin");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_Generate_PasswordShownOnceWorksAndIsNotStoredAnywhereElse()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync(null, "create-admin", Email, UserName, "--generate-password");

        exit.Should().Be(0, output);
        var generated = Regex.Match(output, @"Generated password \(shown once, not stored\): (\S+)").Groups[1].Value;
        generated.Should().NotBeNullOrEmpty();
        Regex.Count(output, Regex.Escape(generated)).Should().Be(1, "shown once");
        await using var db = Context();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == Email, Ct);
        new PasswordHasher<User>().VerifyHashedPassword(user, user.PasswordHash!, generated).Should().NotBe(PasswordVerificationResult.Failed);
        user.MustChangePassword.Should().BeTrue();
        (await db.AuditLog.ToListAsync(Ct)).Should().NotContain(e => (e.Payload ?? string.Empty).Contains(generated));
    }

    // S1 rule R5 (the architect): read-only mode is for site maintenance, not for the operator; the CLI does not go through HTTP and is not blocked.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_WhileTheSiteIsReadOnly_IsNotBlocked()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        await using (var setup = Context())
        {
            var settings = iPath.Domain.Communities.SystemSettings.CreateDefaults();
            settings.Update(settings.Settings with { ReadOnly = true, ReadOnlyMessage = "Moving the server." }, DateTimeOffset.UtcNow);
            setup.SystemSettings.Add(settings);
            await setup.SaveChangesAsync(Ct);
        }

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName);

        exit.Should().Be(0, output);
        await using var db = Context();
        (await db.Users.CountAsync(u => u.Email == Email, Ct)).Should().Be(1);
    }

    // Break check: letting the command create a second admin without --force turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_AdminExists_RefusedWithoutForceAllowedWithIt()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        (await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName)).Exit.Should().Be(0);

        var refused = await RunAsync($"{Password}\n{Password}\n", "create-admin", "second@example.test", "second-admin");
        var forced = await RunAsync($"{Password}\n{Password}\n", "create-admin", "second@example.test", "second-admin", "--force");

        refused.Exit.Should().Be(1, refused.Output);
        refused.Output.Should().Contain("--force");
        forced.Exit.Should().Be(0, forced.Output);
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(2);
        (await db.AuditLog.Where(e => e.Action == "AdminCreatedWithForce").ToListAsync(Ct)).Should().ContainSingle()
            .Which.Payload.Should().Be("{\"ExistingAdmins\":1,\"Via\":\"CLI\",\"Operator\":\"" + Environment.UserName + "\"}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_RefusedWithoutForce_ChangesNothing()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        (await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName)).Exit.Should().Be(0);
        await using var before = Context();
        var users = await before.Users.CountAsync(Ct);
        var audit = await before.AuditLog.CountAsync(Ct);

        var (exit, _) = await RunAsync($"{Password}\n{Password}\n", "create-admin", "second@example.test", "second-admin");

        exit.Should().Be(1);
        await using var db = Context();
        (await db.Users.CountAsync(Ct), await db.AuditLog.CountAsync(Ct)).Should().Be((users, audit));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Email, "other-name", "email address")]
    [InlineData("other@example.test", UserName, "user name")]
    public async Task CreateAdmin_EmailOrUserNameTaken_ExitNonZeroNothingCreated(string email, string userName, string expected)
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        await CreatePlainAccountAsync();

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", email, userName);

        exit.Should().Be(1, output);
        output.Should().Contain(expected).And.Contain("exists already");
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(1);
        (await db.UserRoles.CountAsync(Ct)).Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("short1!\nshort1!\n", "breaks the rules")]
    [InlineData("First-Admin-Pass-77!\nDifferent-Pass-88!\n", "differ")]
    [InlineData("\n\n", "differ")]
    public async Task CreateAdmin_WeakOrMismatchedPassword_ExitNonZeroNothingCreated(string input, string expected)
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync(input, "create-admin", Email, UserName);

        exit.Should().Be(1, output);
        output.Should().Contain(expected);
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
    }

    // Break check: reading the password from an argument (a "--password" flag) turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_PasswordAsArgument_NotAccepted()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName, "--password", Password);

        exit.Should().NotBe(0, output);
        await using var db = Context();
        (await db.Users.CountAsync(Ct)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_NoMailSettings_StillWorks()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName, includeMail: false);

        exit.Should().Be(0, output);
    }

    // FI1: a fresh install gets a "Default Community", set as the default, and its first admin manages it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_EmptyDatabase_CreatesDefaultCommunitySetsItAndMakesTheAdminItsManagerAudited()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName);

        exit.Should().Be(0, output);
        await using var db = Context();
        var community = await db.Communities.AsNoTracking().SingleAsync(Ct);
        (community.Name, community.Slug, community.AcceptsRegistrations).Should().Be(("Default Community", "default-community", false));
        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).DefaultCommunityId.Should().Be(community.Id);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == Email, Ct);
        var membership = await db.CommunityMemberships.AsNoTracking().SingleAsync(Ct);
        (membership.CommunityId, membership.UserId, membership.Role).Should().Be((community.Id, user.Id, CommunityRole.Admin));
        var audit = await db.AuditLog.AsNoTracking().ToListAsync(Ct);
        audit.Should().Contain(e => e.Action == "Created" && e.ObjectId == community.Id.ToString() && e.UserId == "system");
        audit.Should().Contain(e => e.Action == "DefaultCommunityChanged" && e.UserId == "system");
        audit.Should().Contain(e => e.Action == "MemberAdded" && e.ObjectId == community.Id.ToString() && e.UserId == "system"
            && (e.Payload ?? string.Empty).Contains("\"Role\":\"Admin\""));
    }

    // Break check: creating the community on every run turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_SecondAdminWithForce_JoinsTheExistingDefaultAsMemberAndCreatesNoSecondCommunity()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        (await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName)).Exit.Should().Be(0);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", "second@example.test", "second-admin", "--force");

        exit.Should().Be(0, output);
        await using var db = Context();
        var community = await db.Communities.AsNoTracking().SingleAsync(Ct);
        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).DefaultCommunityId.Should().Be(community.Id);
        var second = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "second@example.test", Ct);
        (await db.CommunityMemberships.AsNoTracking().SingleAsync(m => m.UserId == second.Id, Ct)).Role.Should().Be(CommunityRole.Member);
        (await db.CommunityMemberships.CountAsync(Ct)).Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_CommunityExistsWithoutDefault_CreatesNothingAndSetsNoDefault()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        await AddCommunityAsync("Existing Community", "existing", makeDefault: false);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName);

        exit.Should().Be(0, output);
        await using var db = Context();
        (await db.Communities.AsNoTracking().SingleAsync(Ct)).Name.Should().Be("Existing Community");
        (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(Ct))?.DefaultCommunityId.Should().BeNull();
        (await db.CommunityMemberships.CountAsync(Ct)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_ExistingDefaultCommunity_AdminJoinsItAndNothingElseChanges()
    {
        Assert.SkipWhen(_skip is not null, _skip ?? string.Empty);
        var existing = await AddCommunityAsync("Existing Community", "existing", makeDefault: true);

        var (exit, output) = await RunAsync($"{Password}\n{Password}\n", "create-admin", Email, UserName);

        exit.Should().Be(0, output);
        await using var db = Context();
        (await db.Communities.AsNoTracking().SingleAsync(Ct)).Id.Should().Be(existing);
        (await db.SystemSettings.AsNoTracking().SingleAsync(Ct)).DefaultCommunityId.Should().Be(existing);
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Email == Email, Ct);
        (await db.CommunityMemberships.AsNoTracking().SingleAsync(Ct)).Should().Match<CommunityMembership>(m => m.CommunityId == existing && m.UserId == user.Id);
        (await db.AuditLog.Where(e => e.Action == "DefaultCommunityChanged").CountAsync(Ct)).Should().Be(1, "only the setup's own change");
    }

    private async Task<Guid> AddCommunityAsync(string name, string slug, bool makeDefault)
    {
        await using var db = Context();
        var community = Community.Create(Guid.CreateVersion7(), new CommunityValues(name, null, slug, null, false), DateTimeOffset.UtcNow).Value;
        db.Communities.Add(community);
        if (makeDefault)
        {
            var settings = SystemSettings.CreateDefaults();
            settings.SetDefaultCommunity(community.Id, DateTimeOffset.UtcNow);
            db.SystemSettings.Add(settings);
        }

        await db.SaveChangesAsync(Ct);
        return community.Id;
    }

    private static async Task AssertAuditedAsync(AppDbContext db, Guid userId, string @operator)
    {
        var audit = await db.AuditLog.Where(e => e.ObjectId == userId.ToString()).ToListAsync(Ct);
        audit.Should().Contain(e => e.Action == "RoleGranted" && e.UserId == "system"
            && e.Payload == "{\"Role\":\"Admin\",\"Via\":\"CLI\",\"Operator\":\"" + @operator + "\"}");
        audit.Should().Contain(e => e.Action == "PasswordChanged" && e.UserId == "system"
            && e.Payload == "{\"Kind\":\"ServerCliReset\",\"Via\":\"CLI\",\"Operator\":\"" + @operator + "\"}");
        (await db.AuditLog.ToListAsync(Ct)).Should().NotContain(e => (e.Payload ?? string.Empty).Contains(Password));
        audit.Should().NotContain(e => e.Action == "AdminCreatedWithForce");
    }

    private static async Task<List<string>> RolesOfAsync(AppDbContext db, Guid userId) =>
        await (from ur in db.UserRoles
               join r in db.Roles on ur.RoleId equals r.Id
               where ur.UserId == userId
               select r.Name!).ToListAsync(Ct);

    private async Task CreatePlainAccountAsync()
    {
        await using var db = Context();
        var user = User.Register(Guid.CreateVersion7(), UserName, Email, RegistrationMethods.EmailAndPassword, emailVerified: true, DateTimeOffset.UtcNow);
        user.NormalizedEmail = Email.ToUpperInvariant();
        user.NormalizedUserName = UserName.ToUpperInvariant();
        user.SecurityStamp = Guid.NewGuid().ToString();
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
    }

    private AppDbContext Context()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseIPathDatabase(_database.Provider, _database.ConnectionString);
        return new AppDbContext(options.Options, new OperationClock(TimeProvider.System), new SystemCurrentUser(), new ProvenAccount(), JobWakeUp.None);
    }


    private Task<(int Exit, string Output)> RunAsync(string? input, string command, string email, string userName, string? flag = null, string? flagValue = null, bool includeMail = true)
    {
        var args = new List<string> { command, email, userName };
        if (flag is not null)
        {
            args.Add(flag);
        }

        if (flagValue is not null)
        {
            args.Add(flagValue);
        }

        return CliHost.RunAsync(_database.Provider, _database.ConnectionString, input, [.. args], includeMail, Ct);
    }
}

public sealed class SqliteCreateAdminCommandTests() : CreateAdminCommandTests(() => new SqliteTestDatabase());

public sealed class PostgresCreateAdminCommandTests() : CreateAdminCommandTests(() => new PostgresTestDatabase());

// After the command the account signs in only with a new password: the real login endpoint asks for the change. The
// command runs against the database of a running test host (--force: other tests of the class may have made admins).
public abstract class CreateAdminSignInTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAdmin_ThenSignIn_AsksForANewPasswordFirst()
    {
        factory.SkipIfUnavailable();
        var email = $"cli-admin-{Guid.NewGuid():N}@example.test";
        var password = "Sign-In-First-Pass-77!";

        var (exit, output) = await CliHost.RunAsync(
            factory.Backend.Database.Provider, factory.Backend.Database.ConnectionString, $"{password}\n{password}\n",
            ["create-admin", email, $"cli-{Guid.NewGuid():N}"[..20], "--force"], includeMail: true, Ct);

        exit.Should().Be(0, output);
        var response = await factory.CreateBrowser().LoginAsync(email, password, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("code").GetString().Should().Be("Account.PasswordChangeRequired");
    }
}

public sealed class SqliteCreateAdminSignInTests(SqliteApiFactory factory) : CreateAdminSignInTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCreateAdminSignInTests(PostgresApiFactory factory) : CreateAdminSignInTests(factory), IClassFixture<PostgresApiFactory>;
