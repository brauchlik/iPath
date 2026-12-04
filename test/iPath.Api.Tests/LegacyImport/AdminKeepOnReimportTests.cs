using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// Done-when item 7 (A4 fix 6): every admin command on an imported account marks it, and a re-run of the A4 import
// keeps the account as the admin left it, while the legacy data changed in between. "none" is the control: an
// untouched imported account is updated in place (I1), so the test can tell kept from updated.
public abstract class AdminKeepOnReimportTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    // X15 (H1): the route of every command row; the theory below runs one row per key. MembershipRuleTableTests.KeepOnReimportTables_CoverEveryAdminWriteToAnAccount
    // fails when an admin write to an account is in neither this table nor the membership rule table.
    public static readonly IReadOnlyDictionary<string, string> CommandRoutes = new Dictionary<string, string>
    {
        ["ban"] = "POST /api/admin/users/{id:guid}/ban",
        ["unban"] = "POST /api/admin/users/{id:guid}/unban",
        ["lock"] = "POST /api/admin/users/{id:guid}/lock",
        ["unlock"] = "POST /api/admin/users/{id:guid}/unlock",
        ["grant-role"] = "PUT /api/admin/users/{id:guid}/roles/{role}",
        ["revoke-role"] = "DELETE /api/admin/users/{id:guid}/roles/{role}",
        ["username"] = "PUT /api/admin/users/{id:guid}/username",
        ["email"] = "PUT /api/admin/users/{id:guid}/email",
        ["reactivate"] = "POST /api/admin/users/{id:guid}/reactivate",
        ["password"] = "PUT /api/admin/users/{id:guid}/password",
        ["restore-alerts"] = "POST /api/admin/mail/suspended/{id:guid}/restore",
        ["add-member"] = "POST /api/communities/{id:guid}/members",
        ["appoint-admin"] = "PUT /api/communities/{id:guid}/members/{userId:guid}/role",
        ["remove-member"] = "DELETE /api/communities/{id:guid}/members/{userId:guid}",
        ["profile"] = "PUT /api/users/{id:guid}/profile",
        ["group-rows-ban"] = "PUT /api/groups/{id:guid}/member-rows",
        ["user-groups-remove"] = "PUT /api/admin/users/{id:guid}/group-memberships",
        ["community-rows-ban"] = "PUT /api/communities/{id:guid}/member-rows",
        ["user-communities-remove"] = "PUT /api/admin/users/{id:guid}/community-memberships",
    };

    // The theory runs exactly the commands of CommandRoutes, plus the control without a command and the unchanged profile save (fix round
    // S1: a route listed without a running row is impossible).
    public static TheoryData<string> Commands() => new(["none", .. CommandRoutes.Keys, "profile-unchanged"]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Commands))]
    public async Task AdminCommand_OnImportedAccount_ReRunKeepsTheAccountAsTheAdminLeftIt(string command)
    {
        var row = LegacyAccounts.Row("keep") with { Status = command == "reactivate" ? 2 : 0, DenyAccess = command == "unban", DenyReason = "Legacy deny" };
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var user = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        var (admin, _) = await _factory.SignedInClientAsync("keepadmin", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Keep");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var newName = TestAccounts.NewUserName("kept");
        var newEmail = Mailpit.Recipient("kept");
        await PrepareAsync(command, row, user.Id, community.Id, group.Id);

        var response = command switch
        {
            "none" => null,
            "ban" => await admin.PostAsJsonAsync($"/api/admin/users/{user.Id}/ban", new { reason = "Admin ban" }, Ct),
            "unban" => await admin.PostAsJsonAsync($"/api/admin/users/{user.Id}/unban", new { reason = "Admin unban" }, Ct),
            "lock" => await admin.PostAsync($"/api/admin/users/{user.Id}/lock", null, Ct),
            "unlock" => await admin.PostAsync($"/api/admin/users/{user.Id}/unlock", null, Ct),
            "grant-role" => await admin.PutAsync($"/api/admin/users/{user.Id}/roles/Developer", null, Ct),
            "revoke-role" => await admin.DeleteAsync($"/api/admin/users/{user.Id}/roles/Developer", Ct),
            "username" => await admin.PutAsJsonAsync($"/api/admin/users/{user.Id}/username", new { userName = newName }, Ct),
            "email" => await admin.PutAsJsonAsync($"/api/admin/users/{user.Id}/email", new { email = newEmail }, Ct),
            "reactivate" => await admin.PostAsJsonAsync($"/api/admin/users/{user.Id}/reactivate", new { email = newEmail }, Ct),
            "password" => await admin.PutAsJsonAsync($"/api/admin/users/{user.Id}/password", new { password = TestAccounts.OtherPassword }, Ct),
            "restore-alerts" => await admin.PostAsync($"/api/admin/mail/suspended/{user.Id}/restore", null, Ct),
            "add-member" => await admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId = user.Id }, Ct),
            "appoint-admin" => await admin.PutAsJsonAsync($"/api/communities/{community.Id}/members/{user.Id}/role", new { role = "Admin" }, Ct),
            "remove-member" => await admin.DeleteAsync($"/api/communities/{community.Id}/members/{user.Id}", Ct),
            "group-rows-ban" => await admin.PutAsJsonAsync($"/api/groups/{group.Id}/member-rows", new { items = new[] { new { userId = user.Id, role = "Banned", banReason = "Keep", expectedRole = "Member" } } }, Ct),
            "user-groups-remove" => await admin.PutAsJsonAsync($"/api/admin/users/{user.Id}/group-memberships", new { items = new[] { new { groupId = group.Id, role = "None", expectedRole = "Member" } } }, Ct),
            "community-rows-ban" => await admin.PutAsJsonAsync($"/api/communities/{community.Id}/member-rows", new { items = new[] { new { userId = user.Id, role = "Banned", banReason = "Keep", expectedRole = "Member" } } }, Ct),
            "user-communities-remove" => await admin.PutAsJsonAsync($"/api/admin/users/{user.Id}/community-memberships", new { items = new[] { new { communityId = community.Id, role = "None", expectedRole = "Member" } } }, Ct),
            // X1 (a): the admin's profile edit marks the account, also one awaiting its takeover, but only when something changed.
            _ => await PutProfileAsync(admin, user.Id, command == "profile" ? "Renamed" : null),
        };
        // M1 (B1): the imported account awaits its takeover, so it cannot act. The community writers refuse to make it a member or an
        // admin, and removing it does not pin it against the re-import: the re-run updates it like an untouched account.
        var notKept = command is "password" or "add-member" or "appoint-admin" or "remove-member" or "profile-unchanged"
            or "group-rows-ban" or "user-groups-remove" or "community-rows-ban" or "user-communities-remove";
        if (command is "add-member" or "appoint-admin")
        {
            (await response!.ProblemCodeAsync(Ct)).Should().Be("Community.UserCannotAct");
        }
        else if (command == "password")
        {
            (await response!.ProblemCodeAsync(Ct)).Should().Be("Account.PasswordSetAwaitsTakeover");
        }
        else
        {
            response?.IsSuccessStatusCode.Should().BeTrue(response is null ? string.Empty : await response.Content.ReadAsStringAsync(Ct));
        }

        await LegacyMySql.ExecuteAsync(
            connection,
            $"UPDATE person SET data = REPLACE(data, 'Legacy', 'Changed'), username = 'reimported-{row.Id}', email = 'reimported-{row.Id}@{Mailpit.AcceptedDomain}'",
            Ct);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        var after = (await _factory.FindByLegacyIdAsync(row.Id, Ct))!;
        if (command == "none" || notKept)
        {
            report.Should().BeEquivalentTo(new { Updated = 1, Kept = 0 });
            after.UserName.Should().Be($"reimported-{row.Id}");
            return;
        }

        report.Should().BeEquivalentTo(new { Updated = 0, Kept = 1 });
        after.Should().BeEquivalentTo(new { user.Id, KeepOnReimport = true });
        after.UserName.Should().NotBe($"reimported-{row.Id}");
        await AssertTheAdminsChangeStaysAsync(command, after, newName, newEmail, community.Id);
    }

    private async Task PrepareAsync(string command, LegacyRow row, Guid userId, Guid communityId, Guid groupId)
    {
        switch (command)
        {
            case "unlock":
                using (var browser = _factory.CreateBrowser())
                {
                    for (var i = 0; i < 5; i++)
                    {
                        (await browser.LoginAsync(row.Email, "Wrong-password-1", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
                    }
                }

                break;
            case "revoke-role":
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                    (await users.AddToRoleAsync((await users.FindByIdAsync(userId.ToString()))!, Roles.Developer)).Succeeded.Should().BeTrue();
                    await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
                }

                break;
            case "restore-alerts":
                await _factory.SaveAsync(db => db.Users.Single(u => u.Id == userId).SuspendAlerts("5.1.1", _factory.Time.GetUtcNow()), Ct);
                break;
            case "remove-member" or "community-rows-ban" or "user-communities-remove":
                await _factory.AddMembershipAsync(communityId, userId, CommunityRole.Member, Ct);
                break;
            case "group-rows-ban" or "user-groups-remove":
                await _factory.AddGroupMemberAsync(groupId, userId, Ct);
                break;
        }

        (await _factory.FindUserAsync(userId, Ct)).KeepOnReimport.Should().BeFalse("only the admin's command may set the marker");
    }

    private async Task AssertTheAdminsChangeStaysAsync(string command, User after, string newName, string newEmail, Guid communityId)
    {
        switch (command)
        {
            case "ban":
                after.Should().BeEquivalentTo(new { Status = AccountStatus.Banned, BanReason = "Admin ban" });
                break;
            case "unban":
                after.Status.Should().Be(AccountStatus.Active);
                break;
            case "lock":
                after.IsLockedByAdmin.Should().BeTrue();
                break;
            case "unlock":
                after.Should().BeEquivalentTo(new { LockoutEnd = (DateTimeOffset?)null, AccessFailedCount = 0 });
                break;
            case "grant-role":
                (await _factory.RolesOfAsync(after.Id, Ct)).Should().Contain(Roles.Developer);
                break;
            case "revoke-role":
                (await _factory.RolesOfAsync(after.Id, Ct)).Should().NotContain(Roles.Developer);
                break;
            case "username":
                after.UserName.Should().Be(newName);
                break;
            case "email" or "reactivate":
                after.Email.Should().Be(newEmail);
                break;
            case "restore-alerts":
                after.AlertsSuspendedOn.Should().BeNull();
                break;
            case "add-member":
                (await _factory.MembershipAsync(communityId, after.Id, Ct))!.Role.Should().Be(CommunityRole.Member);
                break;
            case "appoint-admin":
                (await _factory.MembershipAsync(communityId, after.Id, Ct))!.Role.Should().Be(CommunityRole.Admin);
                break;
            case "remove-member":
                (await _factory.MembershipAsync(communityId, after.Id, Ct)).Should().BeNull();
                break;
        }

        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == after.Id, Ct)))
            .FirstName.Should().Be(command == "profile" ? "Renamed" : "Legacy", "a kept account is never overwritten");
    }

    // The profile as the admin's page loads it, sent back with the first name changed (null: unchanged).
    private async Task<HttpResponseMessage> PutProfileAsync(HttpClient admin, Guid userId, string? firstName)
    {
        var profile = (await admin.GetFromJsonAsync<Dictionary<string, object?>>($"/api/users/{userId}/profile", Ct))!;
        profile.Remove("completeness");
        if (firstName is not null)
        {
            profile["firstName"] = firstName;
        }

        return await admin.PutProfileAsync($"/api/users/{userId}/profile", profile, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminKeepOnReimportTests(SqliteApiFactory factory, LegacyMySql legacy)
    : AdminKeepOnReimportTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminKeepOnReimportTests(PostgresApiFactory factory, LegacyMySql legacy)
    : AdminKeepOnReimportTests(factory, legacy), IClassFixture<PostgresApiFactory>;
