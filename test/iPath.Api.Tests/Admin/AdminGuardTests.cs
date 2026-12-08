using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;

namespace iPath.Api.Tests.Admin;

// Default (brief): the last remaining system admin cannot be demoted, banned or locked. "Remaining" means one who can
// still act, by the authorizer's own rule (User.CanAct). Fix 1: every admin command that can take that ability away is
// guarded, the email change too (its new address is unconfirmed). Each test first leaves exactly its own admins in this
// host's database (the tests of a class run one after another).
public abstract class AdminGuardTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> RemovingActions => ["revoke", "ban", "lock", "email"];

    // EMAIL3: an admin's OWN address no longer changes on the admin route at all (409 Account.OwnEmailViaProfile: the profile's flow keeps the old address until
    // the new one is confirmed, and asks the password and the code), so on the own id that refusal comes before the last-admin guard. The assertions that
    // matter stay the same for "email": still an admin, address and confirmation unchanged, the admin can still act. The last-admin guard stays in the handler for
    // the other actions, and for the address of ANOTHER admin (OnAnother_... below).
    private static string RefusalOnOwnAccount(string action) => action == "email" ? "Account.OwnEmailViaProfile" : "Account.LastAdmin";

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(RemovingActions))]
    public async Task OnItself_LastActiveAdmin_Refused409AndStillAdmin(string action)
    {
        var (admin, account) = await _factory.SignedInClientAsync("lastadmin", Ct, Roles.Admin);
        await _factory.KeepOnlyAdminsAsync(Ct, account.Id);

        var response = await ActAsync(admin, action, account.Id);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, RefusalOnOwnAccount(action));
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().Contain(Roles.Admin);
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new
        {
            Status = AccountStatus.Active,
            LockoutEnd = (DateTimeOffset?)null,
            account.Email,
            EmailConfirmed = true,
        });
        (await admin.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the admin can still act");
    }

    // Fix 1, the review of every other admin command: these leave the target able to act, so the last admin may do
    // them to themselves (a user name is no credential and keeps the session; reactivation needs a disabled account,
    // which cannot act anyway; unban, unlock and granting only add).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("username")]
    [InlineData("unlock")]
    [InlineData("grant-developer")]
    public async Task OnItself_LastActiveAdmin_CommandsThatKeepTheAbilityAllowed(string action)
    {
        var (admin, account) = await _factory.SignedInClientAsync("keepsability", Ct, Roles.Admin);
        await _factory.KeepOnlyAdminsAsync(Ct, account.Id);

        (await ActAsync(admin, action, account.Id)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await admin.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The other admin is there but cannot act any more: the actor is the last one. Fix 2: the guard uses the
    // authorizer's rule, so an unconfirmed address (after an email change) and an imported account nobody has taken over
    // count as "cannot act", as a ban and an admin lock do.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("revoke", "ban")]
    [InlineData("revoke", "lock")]
    [InlineData("ban", "ban")]
    [InlineData("revoke", "email")]
    [InlineData("lock", "email")]
    [InlineData("revoke", "unconfirmed")]
    [InlineData("ban", "imported")]
    [InlineData("email", "imported")]
    public async Task OnItself_OtherAdminCannotAct_StillTheLastOne409(string action, string otherBlockedBy)
    {
        var (admin, account) = await _factory.SignedInClientAsync("lastactive", Ct, Roles.Admin);
        var (other, otherAccount) = await _factory.SignedInClientAsync("blockedadmin", Ct, Roles.Admin);
        await _factory.KeepOnlyAdminsAsync(Ct, account.Id, otherAccount.Id);
        switch (otherBlockedBy)
        {
            case "unconfirmed":
                await _factory.SaveAsync(db => db.Users.Find(otherAccount.Id)!.EmailConfirmed = false, Ct);
                break;
            case "imported":
                await _factory.SaveAsync(db => db.Entry(db.Users.Find(otherAccount.Id)!).Property(u => u.ImportedOn).CurrentValue = _factory.Time.GetUtcNow(), Ct);
                break;
            default:
                (await ActAsync(admin, otherBlockedBy, otherAccount.Id)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
        }

        var response = await ActAsync(admin, action, account.Id);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, RefusalOnOwnAccount(action));
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { account.Email, EmailConfirmed = true, Status = AccountStatus.Active });
        other.Dispose();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(RemovingActions))]
    public async Task OnAnother_TwoActiveAdmins_Allowed(string action)
    {
        var (admin, account) = await _factory.SignedInClientAsync("firstadmin", Ct, Roles.Admin);
        var other = await _factory.CreateAccountAsync("secondadmin", Ct, password: null, roles: Roles.Admin);
        await _factory.KeepOnlyAdminsAsync(Ct, account.Id, other.Id);

        (await ActAsync(admin, action, other.Id)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Changing your own role is allowed for a system admin as long as another one remains.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RevokeOwnAdmin_AnotherActiveAdminRemains_AllowedAndTheSessionLosesTheRight()
    {
        var (admin, account) = await _factory.SignedInClientAsync("stepdown", Ct, Roles.Admin);
        var other = await _factory.CreateAccountAsync("remaining", Ct, password: null, roles: Roles.Admin);
        await _factory.KeepOnlyAdminsAsync(Ct, account.Id, other.Id);

        (await ActAsync(admin, "revoke", account.Id)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await admin.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // Two admins demote each other at the same moment. The requests that can remove an admin run one at a time, so the
    // second one meets the first one's change: its actor is no admin any more (403), or its target is the last one
    // (409). Without that, both would read two admins and both would commit. Repeated, as a race needs.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("revoke", "revoke")]
    [InlineData("ban", "lock")]
    [InlineData("lock", "revoke")]
    [InlineData("email", "email")]
    [InlineData("revoke", "email")]
    public async Task OnEachOther_InParallel_ExactlyOneActiveAdminRemains(string first, string second)
    {
        for (var round = 0; round < 5; round++)
        {
            var (a, accountA) = await _factory.SignedInClientAsync("racea", Ct, Roles.Admin);
            var (b, accountB) = await _factory.SignedInClientAsync("raceb", Ct, Roles.Admin);
            await _factory.KeepOnlyAdminsAsync(Ct, accountA.Id, accountB.Id);

            var responses = await Task.WhenAll(ActAsync(a, first, accountB.Id), ActAsync(b, second, accountA.Id));

            responses.Select(r => r.StatusCode).Should().ContainSingle(s => s == HttpStatusCode.NoContent)
                .And.ContainSingle(s => s == HttpStatusCode.Forbidden || s == HttpStatusCode.Conflict);
            var remaining = 0;
            foreach (var id in new[] { accountA.Id, accountB.Id })
            {
                var user = await _factory.FindUserAsync(id, Ct);
                if ((await _factory.RolesOfAsync(id, Ct)).Contains(Roles.Admin) && user.CanAct)
                {
                    remaining++;
                }
            }

            remaining.Should().Be(1);
        }
    }

    private Task<HttpResponseMessage> ActAsync(HttpClient admin, string action, Guid target) => action switch
    {
        "revoke" => admin.DeleteAsync($"/api/admin/users/{target}/roles/Admin", Ct),
        "email" => admin.PutAsJsonAsync($"/api/admin/users/{target}/email", new { email = Mailpit.Recipient("guardmail") }, Ct),
        "username" => admin.PutAsJsonAsync($"/api/admin/users/{target}/username", new { userName = TestAccounts.NewUserName("guardname") }, Ct),
        "unlock" => admin.PostAsync($"/api/admin/users/{target}/unlock", null, Ct),
        "grant-developer" => admin.PutAsync($"/api/admin/users/{target}/roles/Developer", null, Ct),
        "ban" => admin.PostAsJsonAsync($"/api/admin/users/{target}/ban", new { reason = "Guard test" }, Ct),
        "lock" => admin.PostAsync($"/api/admin/users/{target}/lock", null, Ct),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminGuardTests(SqliteApiFactory factory) : AdminGuardTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminGuardTests(PostgresApiFactory factory) : AdminGuardTests(factory), IClassFixture<PostgresApiFactory>;
