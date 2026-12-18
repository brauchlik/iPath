using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// Done-when item 3: the user admin flows through HTTP, mails read back from Mailpit, and what each change does to the
// account's next request or revalidation. Plus the attacker variations of item 2 that concern accounts.
public abstract class AdminUserTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ban_SignedInUser_SessionEndsAtTheNextRevalidationAndLoginIsRefused()
    {
        var (admin, adminAccount) = await AdminAsync();
        var (browser, account) = await _factory.SignedInClientAsync("banned", Ct);
        var now = _factory.Time.GetUtcNow();

        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = "Spam in cases" }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var again = _factory.CreateBrowser();
        await AccountTests.AssertProblemAsync(await again.LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Forbidden, "Account.Banned");
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { Status = AccountStatus.Banned, BanReason = "Spam in cases" });
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "Banned").Which.Should().BeEquivalentTo(new
        {
            UserId = adminAccount.Id.ToString(),
            OccurredOn = now,
            Payload = "{\"Reason\":\"Spam in cases\",\"OldReason\":null,\"OldStatus\":\"Active\"}",
        });
    }

    // The authorizer reads the account on every request: a banned admin's next admin request is refused, before the
    // cookie is revalidated.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ban_AdminWithALiveSession_NextAdminRequestRefusedAtOnce()
    {
        var (admin, _) = await AdminAsync();
        var (other, otherAccount) = await AdminAsync();

        await admin.PostAsJsonAsync($"/api/admin/users/{otherAccount.Id}/ban", new { reason = "Compromised" }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        await AccountTests.AssertProblemAsync(
            await other.PostAsJsonAsync("/api/admin/users/search", new { }, Ct),
            HttpStatusCode.Forbidden,
            "Account.Banned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unban_BannedAccount_CanSignInAgainAndBothReasonsAudited()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("unbanned", Ct);
        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = "First reason" }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/unban", new { reason = "Appeal accepted" }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        using var browser = _factory.CreateBrowser();
        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { Status = AccountStatus.Active, BanReason = (string?)null });
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "Unbanned")
            .Which.Payload.Should().Be("{\"Reason\":\"Appeal accepted\",\"BanReason\":\"First reason\"}");
    }

    // D1: the reason is optional (blank or absent: none); the ban renews the security stamp, so sessions end.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("  ")]
    [InlineData(null)]
    public async Task Ban_WithoutReason_BannedAuditedWithoutReasonAndStampRenewed(string? reason)
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("noreason", Ct);
        var stamp = (await _factory.FindUserAsync(account.Id, Ct)).SecurityStamp;

        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/unban", new { reason }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        var user = await _factory.FindUserAsync(account.Id, Ct);
        user.SecurityStamp.Should().NotBe(stamp);
        var audit = await _factory.AuditOfAsync(account.Id, Ct);
        audit.Should().ContainSingle(e => e.Action == "Banned").Which.Payload.Should().Be("{\"Reason\":null,\"OldReason\":null,\"OldStatus\":\"Active\"}");
        audit.Should().ContainSingle(e => e.Action == "Unbanned").Which.Payload.Should().Be("{\"Reason\":null,\"BanReason\":null}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ban_ReasonTooLong_400AndNothingChanges()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("longreason", Ct);

        var response = await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = new string('x', 501) }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.ReasonTooLong");
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().NotContain(e => e.Action == "Banned");
    }

    // Fix 5 (review experiment X4): a ban or an admin lock stops the owner's own endpoints on the next request, not only
    // at the next cookie revalidation. Logout stays open.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("ban", "GET /api/account/me", "Account.Banned")]
    [InlineData("ban", "GET /api/account/profile", "Account.Banned")]
    [InlineData("ban", "PUT /api/account/profile", "Account.Banned")]
    [InlineData("ban", "POST /api/account/password/change", "Account.Banned")]
    [InlineData("lock", "GET /api/account/me", "Account.LockedByAdmin")]
    [InlineData("lock", "GET /api/account/profile", "Account.LockedByAdmin")]
    [InlineData("lock", "PUT /api/account/profile", "Account.LockedByAdmin")]
    [InlineData("lock", "POST /api/account/password/change", "Account.LockedByAdmin")]
    public async Task BanOrLock_LiveSession_OwnEndpointsRefusedOnTheNextRequest(string action, string endpoint, string code)
    {
        var (admin, _) = await AdminAsync();
        var (session, account) = await _factory.SignedInClientAsync("selfservice", Ct);
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await (action == "ban"
            ? admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = "Stop now" }, Ct)
            : admin.PostAsync($"/api/admin/users/{account.Id}/lock", null, Ct)).ShouldBeAsync(HttpStatusCode.NoContent);

        var parts = endpoint.Split(' ');
        object? body = parts[0] == "GET" ? null
            : endpoint.EndsWith("profile", StringComparison.Ordinal) ? new { FirstName = "Still", FamilyName = "Here" }
            : new { CurrentPassword = account.Password, NewPassword = TestAccounts.OtherPassword };
        var response = await session.SendJsonAsync(new HttpMethod(parts[0]), parts[1], body, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, code);
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct))).FirstName.Should().Be("Test");
        (await session.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Fix 9 (decision Q3): a user name is no credential, so changing it keeps the account's sessions.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeUserName_LiveSession_GoesOnAfterTheRevalidation()
    {
        var (admin, _) = await AdminAsync();
        var (session, account) = await _factory.SignedInClientAsync("renamedlive", Ct);
        var stamp = (await _factory.FindUserAsync(account.Id, Ct)).SecurityStamp;
        var newName = TestAccounts.NewUserName("renamedlive");

        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = newName }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        var me = await session.GetFromJsonAsync<MyAccountDto>("/api/account/me", JsonOptions, Ct);
        me!.Account.UserName.Should().Be(newName);
        (await _factory.FindUserAsync(account.Id, Ct)).SecurityStamp.Should().Be(stamp);
    }

    // A3's finding: anyone can lock anyone by guessing. The admin's unlock lifts it at once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unlock_AccountLockedByWrongPasswords_TheOwnerCanSignInRightAway()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("unlock", Ct);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync(account.Email, "Wrong-password-1", Ct);
        }

        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the account is locked out");

        await admin.PostAsync($"/api/admin/users/{account.Id}/unlock", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "Unlocked")
            .Which.Payload.Should().Be("{\"WasLockedByAdmin\":false}");
    }

    // An admin's lock: the same answer as a wrong password at login, the session ends at the next revalidation, and
    // neither a password reset nor Google lifts it; only the admin's unlock does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Lock_ByAdmin_LoginRefusedSessionEndsResetAndGoogleDoNotLiftItUnlockDoes()
    {
        var (admin, _) = await AdminAsync();
        var (session, account) = await _factory.SignedInClientAsync("locked", Ct);

        await admin.PostAsync($"/api/admin/users/{account.Id}/lock", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        using var browser = _factory.CreateBrowser();
        var locked = await browser.LoginAsync(account.Email, account.Password, Ct);
        var wrong = await browser.LoginAsync(account.Email, "Wrong-password-1", Ct);
        await AccountTests.AssertSameAnswerAsync(locked, wrong);
        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(0, "a locked account gets no reset mail");
        string token;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            token = await users.GeneratePasswordResetTokenAsync((await users.FindByIdAsync(account.Id.ToString()))!);
        }

        (await browser.PostAsJsonAsync("/api/account/password/reset", new { userId = account.Id, token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(account.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a reset does not lift an admin lock");
        using var google = _factory.CreateBrowser();
        (await google.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct)).Headers.Location!.OriginalString
            .Should().Be("/login?error=Account.LockedByAdmin");

        await admin.PostAsync($"/api/admin/users/{account.Id}/unlock", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await browser.LoginAsync(account.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.AuditOfAsync(account.Id, Ct)).Select(e => (e.Action, e.Payload))
            .Should().ContainInOrder(("Locked", "{}"), ("Unlocked", "{\"WasLockedByAdmin\":true}"));
    }

    // The authorizer reads the roles from the database on every request, not from the cookie: the same session gains
    // and loses the access on its next request.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantAndRevokeRole_SameSession_AccessChangesOnTheNextRequest()
    {
        var (admin, adminAccount) = await AdminAsync();
        var (browser, account) = await _factory.SignedInClientAsync("promoted", Ct);
        (await browser.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await browser.GetAsync("/api/mail/queue", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await admin.PutAsync($"/api/admin/users/{account.Id}/roles/Admin", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsync($"/api/admin/users/{account.Id}/roles/developer", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await browser.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await browser.GetAsync("/api/mail/queue", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await admin.DeleteAsync($"/api/admin/users/{account.Id}/roles/Admin", Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await browser.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await browser.GetAsync("/api/mail/queue", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "Developer stays");
        (await _factory.AuditOfAsync(account.Id, Ct)).Where(e => e.Action.StartsWith("Role", StringComparison.Ordinal))
            .Select(e => (e.UserId, e.Action, e.Payload))
            .Should().BeEquivalentTo([
                (adminAccount.Id.ToString(), "RoleGranted", "{\"Role\":\"Admin\"}"),
                (adminAccount.Id.ToString(), "RoleGranted", "{\"Role\":\"Developer\"}"),
                (adminAccount.Id.ToString(), "RoleRevoked", "{\"Role\":\"Admin\"}")]);
    }

    // QROLE1: the questionnaire admin role is granted and revoked like Developer (no code asked, audited the same); it opens the questionnaires
    // (200) and nothing else the plain user did not have (users, feedback, settings stay 403).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GrantAndRevokeQuestionnaireAdmin_Audited_OpensOnlyTheQuestionnaires()
    {
        const string list = "/api/admin/questionnaires?page=1&pageSize=5";
        var (admin, adminAccount) = await AdminAsync();
        var (browser, account) = await _factory.SignedInClientAsync("qadmin", Ct);
        (await browser.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await admin.PutAsync($"/api/admin/users/{account.Id}/roles/questionnaireadmin", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await _factory.RolesOfAsync(account.Id, Ct)).Should().Contain(Roles.QuestionnaireAdmin);
        (await browser.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await browser.PostAsJsonAsync("/api/admin/users/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await browser.GetAsync("/api/admin/settings", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await browser.PostAsJsonAsync("/api/admin/feedback/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await admin.DeleteAsync($"/api/admin/users/{account.Id}/roles/QuestionnaireAdmin", Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await browser.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _factory.AuditOfAsync(account.Id, Ct)).Where(e => e.Action.StartsWith("Role", StringComparison.Ordinal))
            .Select(e => (e.UserId, e.Action, e.Payload))
            .Should().BeEquivalentTo([
                (adminAccount.Id.ToString(), "RoleGranted", "{\"Role\":\"QuestionnaireAdmin\"}"),
                (adminAccount.Id.ToString(), "RoleRevoked", "{\"Role\":\"QuestionnaireAdmin\"}")]);
    }

    // Attacker variation: changing your own role. Without the system admin's right it is refused like any other role
    // change, for any role and any spelling of the path.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", "/api/admin/users/{0}/roles/Admin")]
    [InlineData("Developer", "/api/admin/users/{0}/roles/Admin")]
    [InlineData("", "/API/ADMIN/USERS/{0}/ROLES/ADMIN")]
    [InlineData("", "/api/admin/users/{0}/roles/Admin/")]
    [InlineData("", "/api//admin/users/{0}/roles/Admin")]
    public async Task GrantRole_ToOneself_WithoutTheRight_Refused403(string role, string path)
    {
        var (browser, account) = await _factory.SignedInClientAsync("selfgrant", Ct, role.Length == 0 ? [] : [role]);

        var response = await browser.PutAsync(string.Format(System.Globalization.CultureInfo.InvariantCulture, path, account.Id), null, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await _factory.RolesOfAsync(account.Id, Ct)).Should().NotContain(Roles.Admin);
        if (!path.Contains("//", StringComparison.Ordinal))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("User")]
    [InlineData("Root")]
    [InlineData("Admin2")]
    public async Task GrantRole_NotAManagedRole_Returns400(string role)
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("badrole", Ct, password: null);

        var response = await admin.PutAsync($"/api/admin/users/{account.Id}/roles/{role}", null, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.UnknownRole");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeUserName_ValidNewName_ChangedAndAuditedWithOldAndNew()
    {
        var (admin, adminAccount) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("rename", Ct, password: null);
        var newName = TestAccounts.NewUserName("renamed");

        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = newName }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { UserName = newName, NormalizedUserName = newName.ToUpperInvariant() });
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "UserNameChanged").Which.Should().BeEquivalentTo(new
        {
            UserId = adminAccount.Id.ToString(),
            Payload = $"{{\"Old\":\"{account.UserName}\",\"New\":\"{newName}\"}}",
        });
    }

    // Attacker variation: another account's name in any case is taken; the account's own name in another case is not.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangeUserName_AnotherAccountsNameInAnyCase_Returns409(bool upperCase)
    {
        var (admin, _) = await AdminAsync();
        var owner = await _factory.CreateAccountAsync("nameowner", Ct, password: null);
        var account = await _factory.CreateAccountAsync("namethief", Ct, password: null);

        var response = await admin.PutAsJsonAsync(
            $"/api/admin/users/{account.Id}/username",
            new { userName = upperCase ? owner.UserName.ToUpperInvariant() : owner.UserName },
            Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.UserNameTaken");
        (await _factory.FindUserAsync(account.Id, Ct)).UserName.Should().Be(account.UserName);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeUserName_OwnNameInAnotherCase_Allowed()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("casechange", Ct, password: null);

        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = account.UserName.ToUpperInvariant() }, Ct)
            .ShouldBeAsync(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).UserName.Should().Be(account.UserName.ToUpperInvariant());
    }

    // The A4 character rule for new names: a look-alike letter, a space or a control character is refused.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("аdmin-lookalike")]
    [InlineData("with space")]
    [InlineData("tab\tname")]
    [InlineData("ab")]
    public async Task ChangeUserName_OutsideTheCharacterRule_Returns400(string userName)
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("badname", Ct, password: null);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.InvalidUserName");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeUserName_WithAt_Returns400AndKeepsTheName()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("atrename", Ct, password: null);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = "renamed@example.test" }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.UserNameContainsAt");
        (await _factory.FindUserAsync(account.Id, Ct)).UserName.Should().Be(account.UserName);
    }

    // Default (brief): the new address is unconfirmed; a confirmation link goes to it, a notice to the old one, and the
    // account signs in again only after confirming. The running session ends at the next revalidation.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeEmail_ConfirmLinkToTheNewAddressNoticeToTheOld_SignInOnlyAfterConfirming()
    {
        var (admin, adminAccount) = await AdminAsync();
        var (session, account) = await _factory.SignedInClientAsync("oldaddress", Ct);
        var newEmail = Mailpit.Recipient("newaddress");

        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/email", new { email = newEmail }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        var notice = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        notice.Subject.Should().Be("Your iPath email address was changed");
        notice.Text.Should().NotContain(newEmail, "the notice does not name the new address");
        var confirm = await _factory.ReceivedMailAsync(newEmail, 1, Ct);
        confirm.Subject.Should().Be("Confirm your new iPath email address");
        var link = TestAccounts.LinkIn(confirm);
        link.Should().BeEquivalentTo(new { Page = "confirm-email", UserId = account.Id });

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var browser = _factory.CreateBrowser();
        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the old address is gone");
        await AccountTests.AssertProblemAsync(await browser.LoginAsync(newEmail, account.Password, Ct), HttpStatusCode.Forbidden, "Account.EmailNotConfirmed");

        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await browser.LoginAsync(newEmail, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "EmailChanged").Which.Should().BeEquivalentTo(new
        {
            UserId = adminAccount.Id.ToString(),
            Payload = $"{{\"Old\":\"{account.Email}\",\"New\":\"{newEmail}\"}}",
        });
    }

    // EMAIL3: an admin's own address does not change here (it would switch at once and lock the admin out); the profile's flow is the way. Another person's address
    // keeps working as above.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeEmail_OwnAccount_IsRefusedAndPointsToTheProfile()
    {
        var (admin, adminAccount) = await AdminAsync();
        var other = await _factory.CreateAccountAsync("also-admin", Ct, roles: Roles.Admin);

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{adminAccount.Id}/email", new { email = Mailpit.Recipient("own-via-admin") }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.OwnEmailViaProfile");
        (await _factory.FindUserAsync(adminAccount.Id, Ct)).Email.Should().Be(adminAccount.Email);
        await admin.PutAsJsonAsync($"/api/admin/users/{other.Id}/email", new { email = Mailpit.Recipient("other-via-admin") }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
    }

    // Attacker variation: another account's address in any case or Unicode form is taken.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("same")]
    [InlineData("upper")]
    [InlineData("spaces")]
    public async Task ChangeEmail_AnotherAccountsAddressInAnySpelling_Returns409(string spelling)
    {
        var (admin, _) = await AdminAsync();
        var owner = await _factory.CreateAccountAsync("mailowner", Ct, password: null);
        var account = await _factory.CreateAccountAsync("mailthief", Ct, password: null);
        var email = spelling switch
        {
            "upper" => owner.Email.ToUpperInvariant(),
            "spaces" => $"  {owner.Email} ",
            _ => owner.Email,
        };

        var response = await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/email", new { email }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.EmailTaken");
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { account.Email, EmailConfirmed = true });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangeEmail_DecomposedSpellingOfAnotherAccountsAddress_Returns409()
    {
        var (admin, _) = await AdminAsync();
        var composed = $"josé-{Guid.NewGuid():N}@{Mailpit.AcceptedDomain}";
        var owner = await _factory.CreateAccountAsync("unicodeowner", Ct, password: null);
        await admin.PutAsJsonAsync($"/api/admin/users/{owner.Id}/email", new { email = composed }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        var account = await _factory.CreateAccountAsync("unicodethief", Ct, password: null);

        var response = await admin.PutAsJsonAsync(
            $"/api/admin/users/{account.Id}/email",
            new { email = composed.Normalize(System.Text.NormalizationForm.FormD) },
            Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.EmailTaken");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReactivateWithEmail_DisabledLegacyAccount_LinkToTheNewAddressReactivates()
    {
        var (admin, adminAccount) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("dormant", Ct);
        await _factory.SetStatusAsync(account.Id, AccountStatus.Disabled, Ct);
        var newEmail = Mailpit.Recipient("revived");

        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/reactivate", new { email = newEmail }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        var mail = await _factory.ReceivedMailAsync(newEmail, 1, Ct);
        mail.Subject.Should().Be("Reactivate your iPath account");
        var link = TestAccounts.LinkIn(mail);
        using var browser = _factory.CreateBrowser();
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(newEmail, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindUserAsync(account.Id, Ct)).Should().BeEquivalentTo(new { Status = AccountStatus.Active, Email = newEmail, EmailConfirmed = true });
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Should().BeEmpty("the old address is dead");
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "ReactivationStarted").Which.Should().BeEquivalentTo(new
        {
            UserId = adminAccount.Id.ToString(),
            Payload = $"{{\"OldEmail\":\"{account.Email}\",\"NewEmail\":\"{newEmail}\"}}",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReactivateWithEmail_ActiveAccount_Returns409AndNoMail()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("active", Ct, password: null);
        var newEmail = Mailpit.Recipient("unused");

        var response = await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/reactivate", new { email = newEmail }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.NotDisabled");
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_ByUserNameEmailNameAndCommunity_FindsInAnyCaseAndPages()
    {
        var (admin, _) = await AdminAsync();
        var marker = Guid.NewGuid().ToString("N")[..10];
        var byName = await _factory.CreateAccountAsync($"sn{marker}", Ct, password: null);
        var byProfile = await _factory.CreateAccountAsync("profile", Ct, password: null);
        await _factory.SaveAsync(db => db.UserProfiles.Find(byProfile.Id)!.Update(new ProfileValues(
            $"Fi{marker}", "Family", null, null, null, null, null, null, null, null)), Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "Search");
        await _factory.AddMembershipAsync(community.Id, byProfile.Id, CommunityRole.Member, Ct);

        var text = await SearchAsync(admin, new { text = marker.ToUpperInvariant() });
        var page2 = await SearchAsync(admin, new { text = marker, page = 2, pageSize = 1 });
        var inCommunity = await SearchAsync(admin, new { communityId = community.Id });
        var email = await SearchAsync(admin, new { text = byName.Email[..20].ToUpperInvariant() });

        text.Items.Select(i => i.Id).Should().BeEquivalentTo([byName.Id, byProfile.Id]);
        text.TotalCount.Should().Be(2);
        page2.Items.Should().ContainSingle();
        page2.Items.Single().Id.Should().NotBe(text.Items.First().Id);
        inCommunity.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { byProfile.Id, FirstName = $"Fi{marker}", Roles = new[] { Roles.User } });
        email.Items.Select(i => i.Id).Should().Contain(byName.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Counts_WithSearchAndCommunity_EqualTheListTotalOfEachChip()
    {
        var (admin, _) = await AdminAsync();
        var marker = Guid.NewGuid().ToString("N")[..10];
        var active = await _factory.CreateAccountAsync($"ca{marker}", Ct, password: null);
        var banned = await _factory.CreateAccountAsync($"cb{marker}", Ct, password: null);
        await _factory.CreateAccountAsync($"co{marker}", Ct, password: null);
        await _factory.SetStatusAsync(banned.Id, AccountStatus.Banned, Ct);
        var unconfirmed = await _factory.CreateAccountAsync($"cu{marker}", Ct, password: null);
        await _factory.SaveAsync(db => db.Users.Find(unconfirmed.Id)!.EmailConfirmed = false, Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "Counts");
        await _factory.AddMembershipAsync(community.Id, unconfirmed.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, active.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, banned.Id, CommunityRole.Member, Ct);
        string[] chips = ["all", "active", "locked", "banned", "notconfirmed", "imported", "admin"];

        foreach (var narrow in new object[] { new { text = marker }, new { text = marker, communityId = community.Id }, new { communityId = community.Id }, new { } })
        {
            var response = await admin.PostAsJsonAsync("/api/admin/users/counts", narrow, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var counts = (await response.Content.ReadFromJsonAsync<UserChipCounts>(JsonOptions, Ct))!;
            var json = System.Text.Json.JsonSerializer.SerializeToElement(narrow);
            foreach (var chip in chips)
            {
                var body = new Dictionary<string, object?> { ["filter"] = chip };
                foreach (var property in json.EnumerateObject())
                {
                    body[property.Name] = property.Value;
                }

                var total = (await SearchAsync(admin, body)).TotalCount;
                var counted = (int)typeof(UserChipCounts).GetProperty(chip, System.Reflection.BindingFlags.IgnoreCase | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.GetValue(counts)!;
                counted.Should().Be(total, "chip {0} for {1}", chip, json);
            }
        }

        var byText = (await (await admin.PostAsJsonAsync("/api/admin/users/counts", new { text = marker }, Ct)).Content.ReadFromJsonAsync<UserChipCounts>(JsonOptions, Ct))!;
        byText.All.Should().Be(4);
        byText.NotConfirmed.Should().Be(1);
        byText.Banned.Should().Be(1);
        var inCommunity = (await (await admin.PostAsJsonAsync("/api/admin/users/counts", new { text = marker, communityId = community.Id }, Ct)).Content.ReadFromJsonAsync<UserChipCounts>(JsonOptions, Ct))!;
        inCommunity.All.Should().Be(3);
        inCommunity.NotConfirmed.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SearchAndCounts_TextOverTheCap_IsCutToItNotRefused()
    {
        var (admin, _) = await AdminAsync();
        var marker = Guid.NewGuid().ToString("N")[..10];
        var account = await _factory.CreateAccountAsync($"cap{marker}", Ct, password: null);
        await _factory.SaveAsync(db => db.UserProfiles.Find(account.Id)!.Update(new ProfileValues(
            null, null, null, null, new string('x', SearchUsersHandler.MaxTextLength) + "tail", null, null, null, null, null)), Ct);
        var long200 = new string('x', SearchUsersHandler.MaxTextLength) + "other";

        var list = await SearchAsync(admin, new { text = long200 });
        var counts = (await (await admin.PostAsJsonAsync("/api/admin/users/counts", new { text = long200 }, Ct)).Content.ReadFromJsonAsync<UserChipCounts>(JsonOptions, Ct))!;

        list.Items.Select(i => i.Id).Should().Contain(account.Id, "the text is cut to the cap, then matched");
        counts.All.Should().Be(list.TotalCount);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public async Task Search_InvalidPage_Returns400(int page, int pageSize)
    {
        var (admin, _) = await AdminAsync();

        var response = await admin.PostAsJsonAsync("/api/admin/users/search", new { page, pageSize }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Admin.InvalidPage");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetUser_Existing_ShowsStatusRolesAndMemberships()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("detail", Ct, password: null, roles: Roles.Developer);
        var community = await _factory.CreateCommunityAsync(Ct, "Detail");
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);

        var detail = await admin.GetFromJsonAsync<UserDetail>($"/api/admin/users/{account.Id}", JsonOptions, Ct);

        detail!.User.Should().BeEquivalentTo(new { account.Id, account.UserName, Roles = new[] { Roles.Developer, Roles.User }, Status = AccountStatus.Active });
        detail.Memberships.Should().ContainSingle().Which.Should().BeEquivalentTo(new { CommunityId = community.Id, community.Slug, Role = CommunityRole.Admin });
    }

    // ADMUSER1: the detail carries the latest SignedIn audit entry of the account; none (never signed in since the audit, or swept): null.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetUser_LastSignInOn_IsTheLatestSignedInEntryOrNull()
    {
        var (admin, _) = await AdminAsync();
        var (_, signedIn) = await _factory.SignedInClientAsync("lastsign", Ct);
        var neverSignedIn = await _factory.CreateAccountAsync("nosign", Ct);

        var with = await admin.GetFromJsonAsync<UserDetail>($"/api/admin/users/{signedIn.Id}", JsonOptions, Ct);
        var without = await admin.GetFromJsonAsync<UserDetail>($"/api/admin/users/{neverSignedIn.Id}", JsonOptions, Ct);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == "SignIn" && e.ObjectId == signedIn.Id.ToString() && e.Action == "SignedIn").ToListAsync(Ct));
        entries.Should().NotBeEmpty();
        with!.LastSignInOn.Should().Be(entries.Max(e => e.OccurredOn));
        without!.LastSignInOn.Should().BeNull();
    }

    // Done-when item 8: the new flows, with the host logging everything down to Verbose, leave no personal data in the
    // logs: no address, user name, profile name, ban reason, search text, link token or mail body.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AdminFlows_LogsCarryNoAddressNameReasonSearchTokenOrMailBody()
    {
        var logsBefore = _factory.Logs.Events.Count;
        var marker = Guid.NewGuid().ToString("N")[..8];
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync($"lg{marker}", Ct);
        var disabled = await _factory.CreateAccountAsync($"ld{marker}", Ct, password: null);
        await _factory.SetStatusAsync(disabled.Id, AccountStatus.Disabled, Ct);
        var (newName, newEmail, revivedEmail) = (TestAccounts.NewUserName($"ln{marker}"), Mailpit.Recipient($"le{marker}"), Mailpit.Recipient($"lr{marker}"));
        var (banReason, unbanReason, search) = ($"Ban-{marker}-reason", $"Unban-{marker}-reason", $"Search{marker}");
        var community = await _factory.CreateCommunityAsync(Ct, "Logs");

        await admin.PostAsJsonAsync("/api/admin/users/search", new { text = search }, Ct).ShouldBeAsync(HttpStatusCode.OK);
        await admin.PostAsJsonAsync("/api/admin/users/search", new { text = account.Email }, Ct).ShouldBeAsync(HttpStatusCode.OK);
        await admin.GetAsync($"/api/admin/users/{account.Id}", Ct).ShouldBeAsync(HttpStatusCode.OK);
        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = banReason }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/unban", new { reason = unbanReason }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PostAsync($"/api/admin/users/{account.Id}/lock", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PostAsync($"/api/admin/users/{account.Id}/unlock", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsync($"/api/admin/users/{account.Id}/roles/Developer", null, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.DeleteAsync($"/api/admin/users/{account.Id}/roles/Developer", Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = newName }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/username", new { userName = account.UserName.ToUpperInvariant() }, Ct)
            .ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsJsonAsync($"/api/admin/users/{disabled.Id}/username", new { userName = account.UserName }, Ct).ShouldBeAsync(HttpStatusCode.Conflict);
        await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/email", new { email = newEmail }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PutAsJsonAsync($"/api/admin/users/{disabled.Id}/email", new { email = newEmail }, Ct).ShouldBeAsync(HttpStatusCode.Conflict);
        await admin.PostAsJsonAsync($"/api/admin/users/{disabled.Id}/reactivate", new { email = revivedEmail }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = Mailpit.Recipient($"lu{marker}") }, Ct).ShouldBeAsync(HttpStatusCode.NotFound);
        var confirm = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(newEmail, 1, Ct));
        var reactivation = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(revivedEmail, 1, Ct));
        var notice = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        using var browser = _factory.CreateBrowser();
        await browser.PostAsJsonAsync("/api/account/confirm-email", new { confirm.UserId, confirm.Token }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        // M1: the changed address must be confirmed first; an account that cannot act is not made a community member.
        await admin.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = newEmail.ToUpperInvariant() }, Ct).ShouldBeAsync(HttpStatusCode.Created);
        await browser.PostAsJsonAsync("/api/account/password/reset", new { reactivation.UserId, reactivation.Token, NewPassword = TestAccounts.OtherPassword }, Ct)
            .ShouldBeAsync(HttpStatusCode.NoContent);
        foreach (var row in await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking()
                     .Where(m => m.Recipient == newEmail || m.Recipient == revivedEmail || m.Recipient == account.Email).ToListAsync(Ct)))
        {
            (await _factory.WaitForMailAsync(row.Id, m => m.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(60), Ct))!.Status.Should().Be(JobStatus.Succeeded);
        }

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains("succeeded on attempt", StringComparison.Ordinal), "the worker's logs must be in the window");
        events.Should().Contain(text => text.Contains("/api/admin/users", StringComparison.Ordinal), "the request logs must be in the window");
        var forbidden = new[]
            {
                account.Email, account.UserName, disabled.Email, disabled.UserName, newName, newEmail, revivedEmail, banReason, unbanReason, search, marker,
                "Test Person",
            }
            .Concat(new[] { confirm, reactivation }.SelectMany(l => new[] { l.Token, Uri.EscapeDataString(l.Token), l.Url }))
            .Concat([notice.Text, notice.HTML]);
        foreach (var secret in forbidden)
        {
            events.Should().NotContain(text => text.Contains(secret, StringComparison.OrdinalIgnoreCase), "no log may carry '{0}'", secret[..Math.Min(secret.Length, 40)]);
        }
    }

    private async Task<PagedResult<UserListItem>> SearchAsync(HttpClient admin, object query)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/users/search", query, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PagedResult<UserListItem>>(JsonOptions, Ct))!;
    }

    internal static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private Task<(HttpClient Client, TestAccount Account)> AdminAsync() => _factory.SignedInClientAsync("admin", Ct, Roles.Admin);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminUserTests(SqliteApiFactory factory) : AdminUserTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminUserTests(PostgresApiFactory factory) : AdminUserTests(factory), IClassFixture<PostgresApiFactory>;
