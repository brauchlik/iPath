using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Infrastructure.Development;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// seed-dev's service. The Development-only rule lives in the command: SeedCommandTests.
public sealed partial class SeedServiceTests
{

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_EmptyDatabase_CreatesAdminDefaultCommunityAndTermsAuditedAsSystemAndTheAdminCanActWithTheGeneralTermsAccepted()
    {
        var factory = Factory();
        var now = factory.Time.GetUtcNow();

        var report = await SeedAsync(_request);

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Created.Should().HaveCount(5);
        report.Created.Should().NotContain(line => line.Contains(TestAccounts.Password, StringComparison.Ordinal));
        var community = await factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(Ct));
        community.Should().BeEquivalentTo(new
        {
            Name = DevelopmentSeed.CommunityName,
            Slug = DevelopmentSeed.CommunitySlug,
            AcceptsRegistrations = true,
            CreatedOn = now,
            CreatedBy = ActingUser.System,
        });
        (await factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).DefaultCommunityId.Should().Be(community.Id);
        var terms = await factory.WithDbContextAsync(db => db.TermsVersions.AsNoTracking().OrderBy(t => t.ScopeKey == TermsVersion.GeneralScope).ToListAsync(Ct));
        terms.Select(t => (t.CommunityId, t.Version, t.Text, t.CreatedBy)).Should().Equal(
            ((Guid?)community.Id, 1, DevelopmentSeed.CommunityTermsText, ActingUser.System),
            ((Guid?)null, 1, DevelopmentSeed.GeneralTermsText, ActingUser.System));
        terms.Should().OnlyContain(t => t.Text.Contains("development placeholder"));
        (await factory.CommunityAuditAsync(community.Id, Ct)).Select(e => (e.Action, e.UserId))
            .Should().Contain([("Created", ActingUser.System), ("TermsVersionCreated", ActingUser.System)]);

        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var admin = (await users.FindByEmailAsync(_request.Email!))!;
        admin.Should().BeEquivalentTo(new
        {
            _request.UserName,
            EmailConfirmed = true,
            MustAcceptTerms = false,
            CanAct = true,
            CreatedBy = ActingUser.System,
        });
        (await users.CheckPasswordAsync(admin, _request.Password!)).Should().BeTrue();
        (await factory.RolesOfAsync(admin.Id, Ct)).Should().Equal(Roles.Admin, Roles.Developer, Roles.User);
        var general = await factory.WithDbContextAsync(db => db.TermsVersions.AsNoTracking().SingleAsync(t => t.ScopeKey == TermsVersion.GeneralScope, Ct));
        (await factory.WithDbContextAsync(db => db.TermsAcceptances.AsNoTracking().Where(a => a.UserId == admin.Id).ToListAsync(Ct)))
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new { TermsVersionId = general.Id, AcceptedOn = now });
        (await factory.AuditOfAsync(admin.Id, Ct)).Select(e => (e.Action, e.UserId, e.Payload)).Should().BeEquivalentTo(new[]
        {
            ("Registered", ActingUser.System, "{\"Method\":\"Password\"}"),
            ("EmailConfirmed", ActingUser.System, "{}"),
            ("RoleGranted", ActingUser.System, "{\"Role\":\"Admin\",\"Via\":\"CLI\",\"Operator\":\"ops-seed\"}"),
            ("RoleGranted", ActingUser.System, "{\"Role\":\"Developer\",\"Via\":\"CLI\",\"Operator\":\"ops-seed\"}"),
            ("TermsAccepted", ActingUser.System, $"{{\"TermsVersionId\":\"{general.Id}\",\"Scope\":\"General\",\"CommunityId\":null,\"Version\":1}}"),
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SecondTime_ChangesNothingAndSaysSo()
    {
        var factory = Factory();
        await SeedAsync(_request);
        var before = await SnapshotAsync(factory);
        factory.Time.Advance(TimeSpan.FromMinutes(1));

        var report = await SeedAsync(_request);

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Created.Should().BeEmpty();
        report.Skipped.Should().HaveCount(5);
        (await SnapshotAsync(factory)).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_OtherDefaultCommunityAndGeneralTerms_LeftAloneAndReported()
    {
        var factory = Factory();
        var other = await factory.CreateCommunityAsync(Ct, "Elsewhere", acceptsRegistrations: true);
        await factory.SetDefaultCommunityAsync(other.Id, Ct);
        var otherTerms = TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# Somebody else's terms", factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(db => db.TermsVersions.Add(otherTerms), Ct);

        var report = await SeedAsync(_request);

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Skipped.Should().Contain(["Another community is the default community; left alone.", "General terms exist (current version 1); left alone."]);
        (await factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).DefaultCommunityId.Should().Be(other.Id);
        (await factory.WithDbContextAsync(db => db.TermsVersions.AsNoTracking().Where(t => t.ScopeKey == TermsVersion.GeneralScope).ToListAsync(Ct)))
            .Should().ContainSingle().Which.Id.Should().Be(otherTerms.Id);
        var admin = await factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == _request.Email, Ct));
        (await factory.WithDbContextAsync(db => db.TermsAcceptances.AsNoTracking().SingleAsync(a => a.UserId == admin.Id, Ct)))
            .TermsVersionId.Should().Be(otherTerms.Id, "the admin accepts the general terms that are current");
    }

    public static TheoryData<string, string?, string?, string> Conflicts => new()
    {
        { "not-an-address", "seedname", TestAccounts.Password, "Seed:Admin:Email is not a valid address" },
        { "valid", "no spaces allowed", TestAccounts.Password, "Seed:Admin:UserName is not a valid user name" },
        { "valid", "taken", TestAccounts.Password, "Another account has the Seed:Admin:UserName name" },
        { "valid", "seedname", null, "Seed:Admin:Password is not set" },
        { "valid", "seedname", "short", "Seed:Admin:Password does not meet the password rules" },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Conflicts))]
    public async Task Run_AdminCannotBeCreated_FailsAndNothingIsWritten(string email, string? userName, string? password, string failure)
    {
        var factory = Factory();
        var existing = await factory.CreateAccountAsync("existing", Ct);
        var request = new DevelopmentSeedRequest(
            email == "valid" ? Mailpit.Recipient("seed") : email,
            userName switch { "taken" => existing.UserName, "seedname" => TestAccounts.NewUserName("seed"), _ => userName },
            password,
            "ops-seed");
        var auditBefore = await AuditCountAsync(factory);

        var report = await SeedAsync(request);

        report.Failure.Should().StartWith(failure).And.EndWith("nothing changed.");
        var after = await SnapshotAsync(factory);
        after.Should().BeEquivalentTo(new { Users = 1, Communities = 0, Terms = 0, Acceptances = 0, Settings = 0 });
        after.Audit.Should().Be(auditBefore);
    }

    // An account at the seed address must be the account the seed would have created; one that is not is reported and
    // left as it is, and nothing else is written either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("user", "not an Admin")]
    [InlineData("unconfirmed", "cannot act: Account.EmailNotConfirmed")]
    [InlineData("banned", "cannot act: Account.Banned")]
    [InlineData("no-password", "no password")]
    [InlineData("must-accept-terms", "must accept the general terms")]
    public async Task Run_ExistingAccountAtSeedAddressUnusable_FailsSayingWhyAndChangesNothing(string account, string reason)
    {
        var factory = Factory();
        var existing = await factory.CreateAccountAsync(
            "seedexists",
            Ct,
            confirmed: account != "unconfirmed",
            password: account == "no-password" ? null : TestAccounts.Password,
            roles: account == "user" ? [] : [Roles.Admin]);
        if (account == "banned")
        {
            await factory.SetStatusAsync(existing.Id, AccountStatus.Banned, Ct);
        }

        if (account == "must-accept-terms")
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.Id == existing.Id, Ct);
            db.Entry(user).Property(u => u.MustAcceptTerms).CurrentValue = true;
            await db.SaveChangesAsync(Ct);
        }

        var before = await SnapshotAsync(factory);
        factory.Time.Advance(TimeSpan.FromMinutes(1));

        var report = await SeedAsync(_request with { Email = existing.Email });

        report.Failure.Should().StartWith("An account with the Seed:Admin:Email address exists but cannot be used as the development admin (")
            .And.Contain(reason).And.EndWith("nothing changed.");
        (await SnapshotAsync(factory)).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ExistingUsableAdminAndDeveloperAtSeedAddress_LeftAloneAndTheRestCreated()
    {
        var factory = Factory();
        var existing = await factory.CreateAccountAsync("seedadmin", Ct, roles: [Roles.Admin, Roles.Developer]);

        var report = await SeedAsync(_request with { Email = existing.Email });

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Created.Should().HaveCount(4);
        report.Skipped.Should().Equal($"Admin account {existing.UserName} <{existing.Email}> exists; left alone.");
        (await factory.WithDbContextAsync(db => db.Users.CountAsync(Ct))).Should().Be(1);
    }

    // B1's rule holds (an existing account is never changed); the report says how to add the missing role.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ExistingAdminWithoutDeveloperAtSeedAddress_LeftAloneAndSaysHowToAddTheRole()
    {
        var factory = Factory();
        var existing = await factory.CreateAccountAsync("seedadmin", Ct, roles: Roles.Admin);
        var auditBefore = await factory.AuditOfAsync(existing.Id, Ct);

        var report = await SeedAsync(_request with { Email = existing.Email });

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Skipped.Should().Equal(
            $"Admin account {existing.UserName} <{existing.Email}> exists without the Developer role; left alone. To add it: grant-role {existing.Email} Developer");
        (await factory.RolesOfAsync(existing.Id, Ct)).Should().Equal(Roles.Admin, Roles.User);
        (await factory.AuditOfAsync(existing.Id, Ct)).Should().HaveCount(auditBefore.Count);
    }

    // The community the seed would create has its slug free but its name taken: the clear message, not the unique index.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_OtherCommunityNamedIPath_FailsAndNothingIsWritten()
    {
        var factory = Factory();
        var other = Community.Create(
            Guid.CreateVersion7(),
            new CommunityValues(DevelopmentSeed.CommunityName, null, "other-slug", null, AcceptsRegistrations: false),
            factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(db => db.Communities.Add(other), Ct);
        var before = await SnapshotAsync(factory);

        var report = await SeedAsync(_request);

        report.Failure.Should().Be("Another community is named \"iPath\" (with another slug); nothing changed.");
        (await SnapshotAsync(factory)).Should().Be(before);
    }

    // A parallel run saves its community between this run's checks and its save: the unique index catches it, and the
    // run says so instead of throwing, with nothing of its own written.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ParallelRunSavedFirst_FailsAskingToRunAgainAndWritesNothing()
    {
        var factory = Factory();
        factory.Faults.Arm(DevelopmentSeed.CommunityName, Fault.CollidingInsert);

        var report = await SeedAsync(_request);

        report.Failure.Should().Be("Another seed run (or another change) was faster; nothing changed. Run seed-dev again.");
        (await SnapshotAsync(factory)).Should().BeEquivalentTo(new { Users = 0, Communities = 1, Terms = 0, Acceptances = 0, Settings = 0, Audit = 0 });
    }

    // One save: when its commit fails, nothing of the seed is there, the admin included.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CommitFails_NothingIsWritten()
    {
        var factory = Factory();
        factory.Faults.Arm(DevelopmentSeed.CommunityName, Fault.FailCommit);

        var seed = async () => await SeedAsync(_request);

        await seed.Should().ThrowAsync<Exception>();
        (await SnapshotAsync(factory)).Should().Be(new Snapshot(0, 0, 0, 0, 0, 0));
    }

    // Done-when: front-page registration works after seeding, driven by the API's answers only; and the seeded admin signs in,
    // acts as a system admin, and no terms gate holds them back.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task After_Seed_FrontPageRegistrationIsAcceptedAndTheAdminSignsInWithoutTermsGate()
    {
        var factory = Factory();
        await SeedAsync(_request);
        var visitor = factory.CreateBrowser();
        var page = (await visitor.GetFromJsonAsync<RegistrationPageDto>("/api/registration", AdminUserTests.JsonOptions, Ct))!;
        var email = Mailpit.Recipient("front");

        var response = await visitor.PostAsJsonAsync(
            "/api/account/register",
            new
            {
                email,
                password = TestAccounts.Password,
                userName = TestAccounts.NewUserName("front"),
                firstName = "Front",
                familyName = "Page",
                generalTermsVersion = page.GeneralTerms?.Version,
                communityTermsVersion = page.CommunityTerms?.Version,
            },
            Ct);

        page.Should().BeEquivalentTo(new { Open = true, Slug = DevelopmentSeed.CommunitySlug, Name = DevelopmentSeed.CommunityName });
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var applications = await factory.WithDbContextAsync(db => db.CommunityApplications.AsNoTracking()
            .Where(a => db.Users.Any(u => u.Id == a.UserId && u.Email == email))
            .Join(db.Communities, a => a.CommunityId, c => c.Id, (a, c) => new { c.Slug, a.Status })
            .ToListAsync(Ct));
        applications.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Slug = DevelopmentSeed.CommunitySlug, Status = ApplicationStatus.Pending });

        var browser = factory.CreateBrowser();
        var login = await browser.LoginAsync(_request.Email!, _request.Password, Ct);
        var me = await browser.GetAsync("/api/account/me", Ct);
        var settings = await browser.GetAsync("/api/admin/settings", Ct);

        login.StatusCode.Should().Be(HttpStatusCode.NoContent, await login.Content.ReadAsStringAsync(Ct));
        me.StatusCode.Should().Be(HttpStatusCode.OK, await me.Content.ReadAsStringAsync(Ct));
        settings.StatusCode.Should().Be(HttpStatusCode.OK, await settings.Content.ReadAsStringAsync(Ct));
        (await settings.Content.ReadFromJsonAsync<SystemSettingsDto>(AdminUserTests.JsonOptions, Ct))!.DefaultCommunityId.Should().Be(page.Id);
    }

    private ApiFactory Factory()
    {
        _factory.SkipIfUnavailable();
        _ = _factory.Services;
        return _factory;
    }

    // A7: seed-dev --legacy-users. The accounts are imported and not taken over: the weak legacy password signs in as far
    // as the new-password step, by the address-shaped user name too. A later run numbers on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RunLegacy_AfterSeed_ImportedAccountsThatAskForANewPasswordNumberedOn()
    {
        await SeedAsync(_request);

        var first = await LegacySeedAsync(2);
        var second = await LegacySeedAsync(1);

        first.Created.Should().HaveCount(2);
        second.Created.Should().ContainSingle().Which.Should().Contain(DevelopmentLegacySeed.UserName(3));
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == DevelopmentLegacySeed.Email(1), Ct));
        user.Should().BeEquivalentTo(new { UserName = DevelopmentLegacySeed.UserName(1), PasswordHash = (string?)null, TakenOverOn = (DateTimeOffset?)null, MustAcceptTerms = true });
        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.CountAsync(m => m.UserId == user.Id, Ct))).Should().Be(1);
        using var browser = _factory.CreateBrowser();
        var login = await browser.LoginAsync(DevelopmentLegacySeed.UserName(1), DevelopmentLegacySeed.Password, Ct);
        login.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await login.Content.ReadAsStringAsync(Ct)).Should().Contain("Account.PasswordChangeRequired");
    }

    // Fix 4 (review): a database with real imported legacy accounts (a trial import) gets no synthetic ones mixed in.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RunLegacy_RealImportedAccountPresent_FailsAndCreatesNothing()
    {
        await SeedAsync(_request);
        var imported = await _factory.CreateAccountAsync("realimport", Ct);
        await _factory.MakeUnableToActAsync(imported.Id, UnableToAct.AwaitingTakeover);
        var before = await _factory.WithDbContextAsync(db => db.Users.CountAsync(Ct));

        var report = await LegacySeedAsync(1);

        report.Failure.Should().Contain("not legacy sample accounts");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(Ct))).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RunLegacy_NoDefaultCommunity_FailsAndCreatesNothing()
    {
        var report = await LegacySeedAsync(1);

        report.Failure.Should().Contain("default community");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(Ct))).Should().Be(0);
    }

    private async Task<DevelopmentSeedReport> LegacySeedAsync(int count)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevelopmentLegacySeed>().RunAsync(count, Ct);
    }

    private async Task<DevelopmentSeedReport> SeedAsync(DevelopmentSeedRequest request)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevelopmentSeed>().RunAsync(request, Ct);
    }

    // Changes: every ModifiedOn of the seeded tables, so an update that adds no row shows too.
    private sealed record Snapshot(int Users, int Communities, int Terms, int Acceptances, int Settings, int Audit, string Changes = "");

    private static Task<int> AuditCountAsync(ApiFactory factory) => factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));

    private static Task<Snapshot> SnapshotAsync(ApiFactory factory) => factory.WithDbContextAsync(async db => new Snapshot(
        await db.Users.CountAsync(Ct),
        await db.Communities.CountAsync(Ct),
        await db.TermsVersions.CountAsync(Ct),
        await db.TermsAcceptances.CountAsync(Ct),
        await db.SystemSettings.CountAsync(Ct),
        await db.AuditLog.CountAsync(Ct),
        string.Join(
            ",",
            (await db.Users.Select(u => u.ModifiedOn).ToListAsync(Ct))
                .Concat(await db.Communities.Select(c => c.ModifiedOn).ToListAsync(Ct))
                .Concat(await db.SystemSettings.Select(c => c.ModifiedOn).ToListAsync(Ct))
                .Concat(await db.TermsVersions.Select(c => c.ModifiedOn).ToListAsync(Ct))
                .Order()
                .Select(t => t.ToString("O")))));
}
