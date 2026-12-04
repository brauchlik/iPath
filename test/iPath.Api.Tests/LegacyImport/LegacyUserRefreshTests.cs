using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// I1 item 1: a re-run updates imported accounts in place (the old system wins), never deletes one, and never touches a
// protected account (taken over, KeepOnReimport, Admin role, community admin). Status is never relaxed, a lockout never
// cleared. Clashes keep the maintainer's rule; an account whose row now clashes stays as it is and keeps its names.
public abstract class LegacyUserRefreshTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_ChangedLegacyRow_UpdatedInPlaceKeepingIdRolesMembershipsAndContent()
    {
        var row = LegacyAccounts.Row("refresh");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        var community = await _factory.CreateCommunityAsync(Ct);
        await _factory.AddMembershipAsync(community.Id, before.Id, CommunityRole.Member, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await _factory.SaveAsync(db => db.GroupMembers.Add(GroupMember.Import(Guid.CreateVersion7(), group.Id, before.Id, _factory.Time.GetUtcNow())), Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, before.Id, CaseState.Published, Ct);
        await _factory.AddCommentAsync(@case.Id, before.Id, "Text", _factory.Time.GetUtcNow(), Ct);
        var newName = TestAccounts.NewUserName("refreshed");
        var newEmail = Mailpit.Recipient("refreshed");
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed'), username = '{newName}', email = '{newEmail}'", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Updated = 1, Unchanged = 0, Kept = 0 });
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { before.Id, UserName = newName, Email = newEmail, NormalizedEmail = newEmail.ToUpperInvariant() });
        (await ProfileAsync(after.Id)).FirstName.Should().Be("Changed");
        (await _factory.RolesOfAsync(after.Id, Ct)).Should().Equal(Roles.User);
        (await _factory.MembershipAsync(community.Id, after.Id, Ct)).Should().NotBeNull();
        var rows = await _factory.WithDbContextAsync(async db =>
            (await db.GroupMembers.CountAsync(m => m.UserId == after.Id, Ct), await db.Cases.CountAsync(c => c.OwnerId == after.Id, Ct), await db.Comments.CountAsync(c => c.AuthorId == after.Id, Ct)));
        rows.Should().Be((1, 1, 1));
    }

    // N1a P3 (b): the import's profile refresh carries no message preference, so a user who turned messages off keeps it off.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_ProfileChangedInLegacy_KeepsTheMessagePreference()
    {
        var row = LegacyAccounts.Row("prefkeep");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == userId).Update(db.UserProfiles.Single(p => p.Id == userId).ToValues() with { InAppMessagesBlocked = true }), Ct);
        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Updated.Should().Be(1);
        var profile = await ProfileAsync(userId);
        profile.FirstName.Should().Be("Changed");
        profile.InAppMessagesBlocked.Should().BeTrue();

        var again = await _factory.ImportLegacyAsync(connection, Ct);

        again.Should().BeEquivalentTo(new { Updated = 0, Unchanged = 1 }, "the preference alone is no legacy change");
        (await ProfileAsync(userId)).InAppMessagesBlocked.Should().BeTrue();
    }

    // X1 (b): the Consultant flag is iPath's own; an import never relaxes it, and it alone is no legacy change.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_ConsultantSetInIPath_KeptAndCountedUnchanged()
    {
        var row = LegacyAccounts.Row("consultkeep");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == userId).Update(db.UserProfiles.Single(p => p.Id == userId).ToValues() with { IsConsultant = true }), Ct);

        var unchanged = await _factory.ImportLegacyAsync(connection, Ct);

        unchanged.Should().BeEquivalentTo(new { Updated = 0, Unchanged = 1, Kept = 0 }, "the flag alone is no legacy change");
        (await ProfileAsync(userId)).IsConsultant.Should().BeTrue();

        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);
        var updated = await _factory.ImportLegacyAsync(connection, Ct);

        updated.Updated.Should().Be(1);
        var profile = await ProfileAsync(userId);
        profile.FirstName.Should().Be("Changed");
        profile.IsConsultant.Should().BeTrue();
    }

    // NOTIF1 P2: the default notification filter is iPath's own (in the profile's JSON); a refresh keeps it, and it alone is no legacy change.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_DefaultNotificationFilterSetInIPath_KeptAndCountedUnchanged()
    {
        var row = LegacyAccounts.Row("filterkeep");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == userId).SetNotificationBodySites(["C34", "C18.1"]), Ct);

        var unchanged = await _factory.ImportLegacyAsync(connection, Ct);

        unchanged.Should().BeEquivalentTo(new { Updated = 0, Unchanged = 1 }, "the filter alone is no legacy change");
        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);
        var updated = await _factory.ImportLegacyAsync(connection, Ct);

        updated.Updated.Should().Be(1);
        var profile = await ProfileAsync(userId);
        profile.FirstName.Should().Be("Changed");
        profile.NotificationBodySites.Should().Equal("C34", "C18.1");
    }

    // TASKMAIL1: "Email me about tasks" is iPath's own (in the profile's JSON; imported accounts have false, the import never writes it). A refresh of an
    // unchanged legacy profile counts it unchanged; a refresh of a profile that really changed rewrites the other fields and keeps the choice
    // (UserProfile.Update copies it; the comparison alone would not be enough).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_EmailTaskAlertsSetInIPath_KeptAndCountedUnchanged_ThenKeptWhenTheLegacyProfileChanged()
    {
        var row = LegacyAccounts.Row("taskmailkeep");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        (await ProfileAsync(userId)).EmailTaskAlerts.Should().BeFalse("the import never writes it");
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == userId).SetEmailTaskAlerts(true), Ct);

        var unchanged = await _factory.ImportLegacyAsync(connection, Ct);

        unchanged.Should().BeEquivalentTo(new { Updated = 0, Unchanged = 1 }, "the switch alone is no legacy change");
        (await ProfileAsync(userId)).EmailTaskAlerts.Should().BeTrue();
        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);
        var updated = await _factory.ImportLegacyAsync(connection, Ct);

        updated.Updated.Should().Be(1);
        var profile = await ProfileAsync(userId);
        profile.FirstName.Should().Be("Changed");
        profile.EmailTaskAlerts.Should().BeTrue();
    }

    // E1 (the import owner's condition): the bounce flag and the digest's two columns are iPath's own. A refresh that rewrites the
    // account (a changed address) and a refresh that changes nothing leave all three exactly as they were.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_AlertFlagAndDigestColumnsSet_NeverSetOrClearedByTheRefresh()
    {
        var row = LegacyAccounts.Row("mailcols");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        var suspended = _factory.Time.GetUtcNow().AddDays(-3);
        var digest = _factory.Time.GetUtcNow().AddDays(-1);
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.AlertsSuspendedOn, suspended).SetProperty(u => u.DigestSentOn, digest).SetProperty(u => u.DigestNudgedCount, 4), Ct));
        var before = await MailColumnsAsync(userId);

        var unchanged = await _factory.ImportLegacyAsync(connection, Ct);

        unchanged.Should().BeEquivalentTo(new { Updated = 0, Unchanged = 1 }, "the columns alone are no legacy change");
        (await MailColumnsAsync(userId)).Should().Be(before);
        before.Should().Be((suspended, digest, 4));

        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET email = '{Mailpit.Recipient("mailcols2")}', data = REPLACE(data, 'Legacy', 'Changed')", Ct);

        var updated = await _factory.ImportLegacyAsync(connection, Ct);

        updated.Updated.Should().Be(1);
        (await MailColumnsAsync(userId)).Should().Be(before);

        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET status = 2", Ct);
        (await _factory.ImportLegacyAsync(connection, Ct)).Updated.Should().Be(1);
        (await MailColumnsAsync(userId)).Should().Be(before, "a status change rewrites the account too");
    }

    private Task<(DateTimeOffset? Suspended, DateTimeOffset? Digest, int? Count)> MailColumnsAsync(Guid userId) =>
        _factory.WithDbContextAsync(async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == userId, Ct);
            return (u.AlertsSuspendedOn, u.DigestSentOn, u.DigestNudgedCount);
        });

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_NothingChangedInLegacy_AllUnchangedAndNoAccountRowWritten()
    {
        var rows = new[] { LegacyAccounts.Row("same1"), LegacyAccounts.Row("same2") with { Status = 2 }, LegacyAccounts.Row("same3") with { DenyAccess = true, DenyReason = "Spam" } };
        var connection = await _factory.ImportAsync(legacy, Ct, rows);
        var before = await AccountStateAsync(rows);
        _factory.Time.Advance(TimeSpan.FromMinutes(5));

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Updated = 0, Unchanged = 3, Kept = 0, StatusNotRelaxed = 0 });
        (await AccountStateAsync(rows)).Should().Equal(before);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("username", true)]
    [InlineData("email", true)]
    [InlineData("status", true)]
    [InlineData("profile", false)]
    public async Task ReRun_FieldChanged_SecurityStampRotatedOnlyForStatusEmailOrUserName(string field, bool rotated)
    {
        var row = LegacyAccounts.Row("stamp");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        var change = field switch
        {
            "username" => $"username = '{TestAccounts.NewUserName("stamped")}'",
            "email" => $"email = '{Mailpit.Recipient("stamped")}'",
            "status" => "status = 2",
            _ => "data = REPLACE(data, 'Legacy', 'Changed')",
        };
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET {change}", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Updated.Should().Be(1);
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        (after.SecurityStamp != before.SecurityStamp).Should().Be(rotated);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("taken over")]
    [InlineData("keep marker")]
    [InlineData("admin role")]
    [InlineData("community admin")]
    public async Task ReRun_ProtectedAccount_NeverChangedAndNothingRemoved(string protection)
    {
        var row = LegacyAccounts.Row("protected");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        var community = await _factory.CreateCommunityAsync(Ct);
        switch (protection)
        {
            case "taken over":
                await LegacyImportTests.TakeOverAsync(_factory, row, "legacy password");
                break;
            case "keep marker":
                await _factory.SaveAsync(db => db.Users.Single(u => u.Id == userId).ChangedByAdmin(), Ct);
                break;
            case "admin role":
                await AddRoleWithoutMarkerAsync(userId, Roles.Admin);
                break;
            default:
                await _factory.AddMembershipAsync(community.Id, userId, CommunityRole.Admin, Ct);
                break;
        }

        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        await LegacyMySql.ExecuteAsync(
            connection,
            $"UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed'), username = '{TestAccounts.NewUserName("over")}', status = 2",
            Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Kept = 1, Updated = 0, Unchanged = 0 });
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { before.UserName, before.Status, before.SecurityStamp, before.ConcurrencyStamp, before.LegacyPasswordHash });
        (await ProfileAsync(userId)).FirstName.Should().Be("Legacy");
        if (protection == "admin role")
        {
            (await _factory.RolesOfAsync(userId, Ct)).Should().Contain(Roles.Admin);
        }

        if (protection == "community admin")
        {
            (await _factory.MembershipAsync(community.Id, userId, Ct))!.Role.Should().Be(CommunityRole.Admin);
        }
    }

    // The Admin role is only ever added: an account that left legacy group 1 keeps it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_AccountLeftLegacyGroup1_KeepsTheAdminRole()
    {
        var row = LegacyAccounts.Row("leftadmin");
        var connection = await legacy.CreateDatabaseAsync(Ct, row);
        await LegacyMySql.ExecuteAsync(connection, $"INSERT INTO group_member (group_id, user_id, status) VALUES (1, {row.Id}, 0)", Ct);
        await _factory.ImportLegacyAsync(connection, Ct);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        (await _factory.RolesOfAsync(userId, Ct)).Should().Contain(Roles.Admin);
        await LegacyMySql.ExecuteAsync(connection, "DELETE FROM group_member; UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed')", Ct);

        await _factory.ImportLegacyAsync(connection, Ct);

        (await _factory.RolesOfAsync(userId, Ct)).Should().Contain(Roles.Admin);
    }

    // Coordinator addition 1: the import may tighten a status, never relax it (a ban or disable made here stays).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("imported banned", AccountStatus.Banned)]
    [InlineData("imported disabled", AccountStatus.Disabled)]
    [InlineData("expired takeover", AccountStatus.Disabled)]
    public async Task ReRun_StricterStatusHereThanInLegacy_NeverRelaxed(string how, AccountStatus expected)
    {
        var row = how switch
        {
            "imported banned" => LegacyAccounts.Row("norelax") with { DenyAccess = true, DenyReason = "Legacy deny" },
            "imported disabled" => LegacyAccounts.Row("norelax") with { Status = 2 },
            _ => LegacyAccounts.Row("norelax"),
        };
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        if (how == "expired takeover")
        {
            await _factory.SaveAsync(db => db.Users.Single(u => u.Id == userId).ExpireTakeover(_factory.Time.GetUtcNow()), Ct);
        }

        var newName = TestAccounts.NewUserName("relaxed");
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET status = 0, info = REPLACE(info, '<denyaccess>1</denyaccess>', '<denyaccess>0</denyaccess>'), username = '{newName}'", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Updated = 1, StatusNotRelaxed = 1 });
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { UserName = newName, Status = expected });
        if (expected == AccountStatus.Banned)
        {
            after.BanReason.Should().Be("Legacy deny");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_LegacyBansAnActiveAccount_BannedWithTheReasonAndStampRotated()
    {
        var row = LegacyAccounts.Row("tighten");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        await LegacyMySql.ExecuteAsync(connection, "UPDATE person SET info = REPLACE(REPLACE(info, '<denyaccess>0</denyaccess>', '<denyaccess>1</denyaccess>'), '<denyreason></denyreason>', '<denyreason>Spam</denyreason>')", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Updated = 1, StatusNotRelaxed = 0 });
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { Status = AccountStatus.Banned, BanReason = "Spam" });
        after.SecurityStamp.Should().NotBe(before.SecurityStamp);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_LockedOutAccount_LockoutNeverCleared()
    {
        var row = LegacyAccounts.Row("lockedout");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        using (var browser = _factory.CreateBrowser())
        {
            for (var i = 0; i < 5; i++)
            {
                (await browser.LoginAsync(row.Email, "Wrong-password-1", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }
        }

        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        before.LockoutEnd.Should().NotBeNull("five wrong passwords lock the account out");
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET username = '{TestAccounts.NewUserName("lockedout")}'", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Updated.Should().Be(1);
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { before.LockoutEnd, before.AccessFailedCount });
    }

    // Fix round: a legacy row deleted or gone (or, the maintainer's rule, no longer with access or content) tightens the account:
    // Disabled and no legacy password, never deleted. An unusable row (an invalid address) leaves it as it is.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("gone", true)]
    [InlineData("deleted", true)]
    [InlineData("no access and no content", true)]
    [InlineData("invalid email", false)]
    public async Task ReRun_LegacyRowGoneDeletedOrUnusable_NeverDeletedTightenedWhenGone(string what, bool disabled)
    {
        var row = LegacyAccounts.Row("orphan");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var before = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        var change = what switch
        {
            "gone" => $"DELETE FROM person WHERE id = {row.Id}",
            "deleted" => $"UPDATE person SET deleted = 1, data = REPLACE(data, 'Legacy', 'Changed') WHERE id = {row.Id}",
            "no access and no content" => $"DELETE FROM group_member WHERE user_id = {row.Id}",
            _ => $"UPDATE person SET email = 'not an address' WHERE id = {row.Id}",
        };
        await LegacyMySql.ExecuteAsync(connection, change, Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Orphaned.Should().BeGreaterThanOrEqualTo(1);
        report.Updated.Should().Be(0);
        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        after.Should().BeEquivalentTo(new { before.Id, before.Email, before.UserName });
        (await ProfileAsync(after.Id)).FirstName.Should().Be("Legacy");
        if (disabled)
        {
            report.OrphansDisabled.Should().BeGreaterThanOrEqualTo(1);
            after.Should().BeEquivalentTo(new { Status = AccountStatus.Disabled, LegacyPasswordHash = (string?)null });
            after.SecurityStamp.Should().NotBe(before.SecurityStamp);
        }
        else
        {
            after.Should().BeEquivalentTo(new { before.Status, before.ConcurrencyStamp, before.LegacyPasswordHash });
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_BannedAccountWhoseRowIsGone_StaysBannedLosesTheLegacyPassword()
    {
        var row = LegacyAccounts.Row("bannedorphan") with { DenyAccess = true, DenyReason = "Legacy deny" };
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        await LegacyMySql.ExecuteAsync(connection, $"DELETE FROM person WHERE id = {row.Id}", Ct);

        await _factory.ImportLegacyAsync(connection, Ct);

        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Should().BeEquivalentTo(new { Status = AccountStatus.Banned, BanReason = "Legacy deny", LegacyPasswordHash = (string?)null });
    }

    // The maintainer's rule (fix round): in no group (group 1 counts) and the sender of no object or annotation: not imported.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("nothing", false)]
    [InlineData("a case", true)]
    [InlineData("a comment", true)]
    [InlineData("group 1 only", true)]
    public async Task Import_PersonInNoGroup_ImportedOnlyWithContentOrGroup1(string has, bool imported)
    {
        var row = LegacyAccounts.Row("noaccess") with { NoAccess = true };
        var connection = await legacy.CreateDatabaseAsync(Ct, row);
        var sql = has switch
        {
            "a case" => $"INSERT INTO objects (id, type_id, sender_id, group_id, class) VALUES ({LegacyMySql.NextId()}, 0, {row.Id}, 5, 'case')",
            "a comment" => $"INSERT INTO annotation (id, object_id, sender_id) VALUES ({LegacyMySql.NextId()}, 1, {row.Id})",
            "group 1 only" => $"INSERT INTO group_member (group_id, user_id, status) VALUES (1, {row.Id}, 0)",
            _ => null,
        };
        if (sql is not null)
        {
            await LegacyMySql.ExecuteAsync(connection, sql, Ct);
        }

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        (await _factory.FindByLegacyIdAsync(row.Id, Ct) is not null).Should().Be(imported);
        report.Skipped.GetValueOrDefault(LegacySkipReasons.NoAccessNoContent).Should().Be(imported ? 0 : 1);
    }

    // Fix round (the maintainer): title, subspecialisation, qualification, position and the registration date are imported; all but
    // the title are not part of the profile API, so an edit through it keeps them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProfileEdit_AfterImportWithHiddenFields_HiddenFieldsKept()
    {
        var row = LegacyAccounts.Row("extras") with { Title = "Dr. med.", Subspecialisation = "Dermatopathology", Qualification = "FMH", Position = "Chief" };
        await _factory.ImportAsync(legacy, Ct, row);
        var userId = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id;
        // The synthetic rows are entered 2010-01-01 10:00 legacy server time (Europe/Zurich, UTC+1 in winter).
        var registeredOn = new DateTimeOffset(2010, 1, 1, 9, 0, 0, TimeSpan.Zero);
        (await ProfileAsync(userId)).Data.Should().BeEquivalentTo(new { Title = "Dr. med.", Subspecialisation = "Dermatopathology", Qualification = "FMH", Position = "Chief", LegacyRegisteredOn = (DateTimeOffset?)registeredOn });
        var (admin, _) = await _factory.SignedInClientAsync("profileadmin", Ct, Roles.Admin);

        var response = await admin.PutProfileAsync($"/api/users/{userId}/profile", new { firstName = "Edited", familyName = "Here", title = "Prof." }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await ProfileAsync(userId)).Data.Should().BeEquivalentTo(new { FirstName = "Edited", Title = "Prof.", Subspecialisation = "Dermatopathology", Qualification = "FMH", Position = "Chief", LegacyRegisteredOn = (DateTimeOffset?)registeredOn });
        (await _factory.FindUserAsync(userId, Ct)).CreatedOn.Should().NotBe(registeredOn, "CreatedOn stays the import's");
    }

    // A's new address belongs to an account made in iPath: A stays as it is, and its current names stay claimed, so B,
    // which now wants A's old address, is skipped too, and then C, which wants B's current name (repeat until stable).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_NewAddressTakenInIPath_AccountUnchangedAndItsNamesStayClaimedUntilStable()
    {
        var native = await _factory.CreateAccountAsync("clashnative", Ct);
        var a = LegacyAccounts.Row("clash-a");
        var b = LegacyAccounts.Row("clash-b");
        var connection = await _factory.ImportAsync(legacy, Ct, a, b);
        var c = LegacyAccounts.Row("clash-c") with { UserName = b.UserName.ToUpperInvariant() };
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET email = '{native.Email}' WHERE id = {a.Id}; UPDATE person SET email = '{a.Email}', username = '{TestAccounts.NewUserName("clash-b2")}' WHERE id = {b.Id}", Ct);
        await LegacyMySql.InsertAsync(connection, Ct, c);

        var report = await _factory.ImportLegacyAsync(connection, Ct);
        var again = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Imported = 0, Updated = 0, ClashKept = 2 });
        report.Duplicates.Select(d => (d.LegacyId, d.Reason)).Should().BeEquivalentTo(new[]
        {
            (a.Id, LegacySkipReasons.EmailOfAnotherAccount),
            (b.Id, LegacySkipReasons.EmailOfAnotherAccount),
            (c.Id, LegacySkipReasons.UserNameOfAnotherAccount),
        });
        again.Duplicates.Should().BeEquivalentTo(report.Duplicates, "the resolution is deterministic");
        (await _factory.FindByLegacyIdAsync(a.Id, Ct))!.Email.Should().Be(a.Email);
        (await _factory.FindByLegacyIdAsync(b.Id, Ct))!.Should().BeEquivalentTo(new { b.Email, b.UserName });
        (await _factory.FindByLegacyIdAsync(c.Id, Ct)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_TwoAccountsSwapEmailAndUserName_BothUpdated()
    {
        var a = LegacyAccounts.Row("swap-a");
        var b = LegacyAccounts.Row("swap-b");
        var connection = await _factory.ImportAsync(legacy, Ct, a, b);
        await LegacyMySql.ExecuteAsync(
            connection,
            $"UPDATE person SET email = CASE id WHEN {a.Id} THEN '{b.Email}' ELSE '{a.Email}' END, username = CASE id WHEN {a.Id} THEN '{b.UserName}' ELSE '{a.UserName}' END WHERE id IN ({a.Id}, {b.Id})",
            Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Should().BeEquivalentTo(new { Updated = 2, ClashKept = 0 });
        report.Duplicates.Should().BeEmpty();
        (await _factory.FindByLegacyIdAsync(a.Id, Ct))!.Should().BeEquivalentTo(new { b.Email, b.UserName });
        (await _factory.FindByLegacyIdAsync(b.Id, Ct))!.Should().BeEquivalentTo(new { a.Email, a.UserName });
    }

    // A legacy row may not take the address of another imported account that keeps it (its own row unchanged).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReRun_RowWantsTheAddressOfAnotherImportedAccount_OlderClaimWinsNothingOverwritten()
    {
        var a = LegacyAccounts.Row("steal-a");
        var b = LegacyAccounts.Row("steal-b");
        var connection = await _factory.ImportAsync(legacy, Ct, a, b);
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET email = '{a.Email}' WHERE id = {b.Id}", Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Duplicates.Should().ContainSingle().Which.Should().BeEquivalentTo(new { LegacyId = b.Id, Reason = LegacySkipReasons.DuplicateEmail, ClashesWith = (int?)a.Id });
        (await _factory.FindByLegacyIdAsync(a.Id, Ct))!.Email.Should().Be(a.Email);
        (await _factory.FindByLegacyIdAsync(b.Id, Ct))!.Email.Should().Be(b.Email);
    }

    private async Task AddRoleWithoutMarkerAsync(Guid userId, string role)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await users.AddToRoleAsync((await users.FindByIdAsync(userId.ToString()))!, role)).Succeeded.Should().BeTrue();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
    }

    private Task<List<string>> AccountStateAsync(LegacyRow[] rows) => _factory.WithDbContextAsync(async db =>
    {
        var ids = rows.Select(r => r.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => db.UserLogins.Any(l => l.UserId == u.Id && l.LoginProvider == LoginProviders.Legacy && ids.Contains(l.ProviderKey)))
            .OrderBy(u => u.Id)
            .ToListAsync(Ct);
        var userIds = users.Select(u => u.Id).ToList();
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => userIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, Ct);
        return users.Select(u => $"{u.Id}|{u.ConcurrencyStamp}|{u.SecurityStamp}|{u.LegacyPasswordHash}|{u.ModifiedOn:O}|{u.Status}|{profiles[u.Id].ModifiedOn:O}").ToList();
    });

    private Task<UserProfile> ProfileAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == userId, Ct));

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLegacyUserRefreshTests(SqliteApiFactory factory, LegacyMySql legacy)
    : LegacyUserRefreshTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyUserRefreshTests(PostgresApiFactory factory, LegacyMySql legacy)
    : LegacyUserRefreshTests(factory, legacy), IClassFixture<PostgresApiFactory>;
