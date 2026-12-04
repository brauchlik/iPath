using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// The maintainer's decision (2026-11-01): the legacy admin group (1) is not imported, but its members get the Admin role here.
public abstract class LegacyImportAdminTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_MemberOfGroup1_GetsAdminRoleOthersDoNot()
    {
        var admin = LegacyAccounts.Row("admin");
        var other = LegacyAccounts.Row("other");
        var connection = await legacy.CreateDatabaseAsync(Ct, admin, other);
        await AddToGroupAsync(connection, 1, admin.Id);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(admin.Id)).Should().BeEquivalentTo(Roles.User, Roles.Admin);
        (await RolesOfAsync(other.Id)).Should().BeEquivalentTo(Roles.User);
        report.AdminsGranted.Should().Be(1);
        report.AdminsAlready.Should().Be(0);
        report.AdminGroupMemberships.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_MembershipOfAnotherGroup_NoAdminRole()
    {
        var row = LegacyAccounts.Row("member");
        var connection = await legacy.CreateDatabaseAsync(Ct, row);
        await AddToGroupAsync(connection, 2, row.Id);

        await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(row.Id)).Should().BeEquivalentTo(Roles.User);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportAgain_AdminAlreadyHasTheRole_CountedAndUnchanged()
    {
        var admin = LegacyAccounts.Row("admin");
        var connection = await legacy.CreateDatabaseAsync(Ct, admin);
        await AddToGroupAsync(connection, 1, admin.Id);
        await _factory.ImportLegacyAsync(connection, Ct);

        var again = await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(admin.Id)).Should().BeEquivalentTo(Roles.User, Roles.Admin);
        again.AdminsGranted.Should().Be(0);
        again.AdminsAlready.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportAgain_RemovedFromGroup1InLegacy_KeepsAdminRole()
    {
        var admin = LegacyAccounts.Row("admin");
        var connection = await legacy.CreateDatabaseAsync(Ct, admin);
        await AddToGroupAsync(connection, 1, admin.Id);
        await _factory.ImportLegacyAsync(connection, Ct);
        await LegacyMySql.ExecuteAsync(connection, "DELETE FROM group_member WHERE group_id = 1", Ct);

        var again = await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(admin.Id)).Should().BeEquivalentTo(Roles.User, Roles.Admin);
        again.AdminsGranted.Should().Be(0);
        again.AdminsAlready.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportAgain_AccountTakenOverBeforeItWasAdmin_GetsTheRoleToo()
    {
        var row = LegacyAccounts.Row("late");
        var connection = await legacy.CreateDatabaseAsync(Ct, row);
        await _factory.ImportLegacyAsync(connection, Ct);
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.UserName == row.UserName)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.KeepOnReimport, true), Ct));
        await AddToGroupAsync(connection, 1, row.Id);

        var again = await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(row.Id)).Should().BeEquivalentTo(Roles.User, Roles.Admin);
        again.AdminsGranted.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DryRun_MemberOfGroup1_CountsWithoutWriting()
    {
        var admin = LegacyAccounts.Row("admin");
        var connection = await legacy.CreateDatabaseAsync(Ct, admin);
        await AddToGroupAsync(connection, 1, admin.Id);

        var report = await _factory.ImportLegacyAsync(connection, Ct, dryRun: true);

        report.AdminsGranted.Should().Be(1);
        (await _factory.FindByLegacyIdAsync(admin.Id, Ct)).Should().BeNull();
    }

    // Admin P1: the legacy person fields land in the profile JSON as iPath.NET's SyncImport mapped them (initials from the names).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_PersonFields_MapIntoTheProfile()
    {
        var row = LegacyAccounts.Row("profiled") with
        {
            FirstName = "Anna", FamilyName = "Muster", Institute = "Test Hospital", Phone = "000 00 00", Street = "Teststreet 1",
            Zip = "0000", City = "Testville", Country = "Testland", Specialisation = "Breast pathology",
        };
        var bare = LegacyAccounts.Row("bare") with { FirstName = null, FamilyName = null };
        var connection = await legacy.CreateDatabaseAsync(Ct, row, bare);

        await _factory.ImportLegacyAsync(connection, Ct);

        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        var profile = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == user!.Id, Ct));
        profile.Data.Should().BeEquivalentTo(new iPath.Domain.Accounts.ProfileData
        {
            FirstName = "Anna", FamilyName = "Muster", Initials = "AM", Specialisation = "Breast pathology", Organisation = "Test Hospital",
            Phone = "000 00 00", Street = "Teststreet 1", PostalCode = "0000", City = "Testville", Country = "Testland",
            LegacyRegisteredOn = new DateTimeOffset(2010, 1, 1, 9, 0, 0, TimeSpan.Zero),
        });
        var noName = await _factory.FindByLegacyIdAsync(bare.Id, Ct);
        var noNameProfile = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == noName!.Id, Ct));
        noNameProfile.Data.Initials.Should().Be(bare.UserName[..1], "no names: the first letter of the user name");
    }

    // Fix round R1 and R2: only an account that comes out Active gets the role; the others are listed by legacy id; each grant is audited.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_BannedMemberOfGroup1_NoAdminRoleAndListedInTheReport()
    {
        var banned = LegacyAccounts.Row("bannedadmin") with { DenyAccess = true };
        var active = LegacyAccounts.Row("activeadmin");
        var connection = await legacy.CreateDatabaseAsync(Ct, banned, active);
        await AddToGroupAsync(connection, 1, banned.Id);
        await AddToGroupAsync(connection, 1, active.Id);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        (await RolesOfAsync(banned.Id)).Should().BeEquivalentTo(Roles.User);
        (await RolesOfAsync(active.Id)).Should().BeEquivalentTo(Roles.User, Roles.Admin);
        report.AdminsGranted.Should().Be(1);
        report.Problems.Should().ContainEquivalentOf(new LegacyProblem(banned.Id, "admin", LegacyProblemKinds.AdminNotGranted));
        report.Problems.Should().NotContain(p => p.LegacyId == active.Id && p.Kind == LegacyProblemKinds.AdminNotGranted);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_AdminGrant_IsAuditedPerAccountWithTheLegacyId()
    {
        var admin = LegacyAccounts.Row("auditadmin");
        var other = LegacyAccounts.Row("auditother");
        var connection = await legacy.CreateDatabaseAsync(Ct, admin, other);
        await AddToGroupAsync(connection, 1, admin.Id);

        await _factory.ImportLegacyAsync(connection, Ct);

        var user = await _factory.FindByLegacyIdAsync(admin.Id, Ct);
        var entries = await _factory.AuditOfAsync(user!.Id, Ct);
        var grant = entries.Single(e => e.Action == "RoleGranted");
        grant.Payload.Should().Contain("\"Role\":\"Admin\"").And.Contain("LegacyImport").And.Contain($"\"LegacyId\":{admin.Id}");
        var otherUser = await _factory.FindByLegacyIdAsync(other.Id, Ct);
        (await _factory.AuditOfAsync(otherUser!.Id, Ct)).Should().NotContain(e => e.Action == "RoleGranted");
    }

    // Fix round R5: initials are cut like every other profile field, so a long grapheme cluster cannot abort the import.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LongEmojiNames_DoNotAbortTheImport()
    {
        const string family = "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466";
        var row = LegacyAccounts.Row("emoji") with { FirstName = family, FamilyName = family };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Imported.Should().Be(1);
        report.Problems.Should().ContainEquivalentOf(new LegacyProblem(row.Id, "Initials", LegacyProblemKinds.Truncated));
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        var profile = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == user!.Id, Ct));
        profile.Data.Initials!.Length.Should().BeLessThanOrEqualTo(10);
    }

    private static Task AddToGroupAsync(string connection, int group, int userId) =>
        LegacyMySql.ExecuteAsync(connection, $"INSERT INTO group_member (group_id, user_id, status, sendmail) VALUES ({group}, {userId}, 0, 0)", Ct);

    private async Task<List<string>> RolesOfAsync(int legacyId)
    {
        var user = await _factory.FindByLegacyIdAsync(legacyId, Ct);
        return await _factory.WithDbContextAsync(db => db.UserRoles
            .Where(ur => ur.UserId == user!.Id)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name!)
            .ToListAsync(Ct));
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLegacyImportAdminTests(SqliteApiFactory factory, LegacyMySql legacy)
    : LegacyImportAdminTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyImportAdminTests(PostgresApiFactory factory, LegacyMySql legacy)
    : LegacyImportAdminTests(factory, legacy), IClassFixture<PostgresApiFactory>;
