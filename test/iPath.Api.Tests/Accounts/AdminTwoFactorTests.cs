using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Accounts;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// ADMIN2FA1 (docs/design/admin-2fa.md). The host runs the real step-up guard (EnforceAdminTwoFactor); every other test class runs with a guard that lets every
// call pass. Codes are made from the secret with the same algorithm an authenticator app uses, at the fake clock's time; a code is single-use, so a test
// moves the clock one step on before it uses the next.
public abstract class AdminTwoFactorTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Route { Password, GrantAdmin, RevokeAdmin, CreateToken, WeakenSettings, MailSettings, SignInGoogle, SignInOidc, PushSave, StorageSave, StorageRemove, StorageDefault, StorageCheck, MailboxSave, MailboxRemove, Email }

    private const string StepUp = "Admin.TwoFactorStepUpRequired";

    // Break checks: skip the guard in one handler (its row of SensitiveRoutes goes red), accept the same code twice (Codes_...), keep the mark after a
    // password change or sign-out (MarkEnds_...), store the secret as shown (Enrolment_...).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Enrolment_RightAndWrongCode_SecretProtected_RecoveryCodesShownOnceAndHashed_MailedAndAudited()
    {
        var (admin, account) = await AdminAsync();

        await AccountTests.AssertProblemAsync(await SetupAsync(admin, "Wrong-password-1!"), HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        var setup = await SetupOkAsync(admin);

        setup.Secret.Should().HaveLength(32);
        setup.Uri.Should().StartWith($"otpauth://totp/iPath:{Uri.EscapeDataString(account.UserName)}?secret={setup.Secret}&issuer=iPath&algorithm=SHA1&digits=6&period=30");
        (await StatusAsync(admin)).Should().BeEquivalentTo(new { Enabled = false, SetupPending = true, Verified = false });

        await AccountTests.AssertProblemAsync(await ConfirmAsync(admin, "000000"), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        var confirmed = await ConfirmAsync(admin, Code(setup.Secret));
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        var codes = (await confirmed.Content.ReadFromJsonAsync<RecoveryCodesDto>(Ct))!.RecoveryCodes;

        codes.Should().HaveCount(10).And.OnlyHaveUniqueItems().And.OnlyContain(c => c.Length == 19 && c[4] == '-');
        var row = await _factory.WithDbContextAsync(db => db.UserTwoFactors.AsNoTracking().SingleAsync(r => r.Id == account.Id, Ct));
        row.ProtectedSecret.Should().NotBeNullOrEmpty().And.NotContain(setup.Secret);
        row.PendingSecret.Should().BeNull();
        row.RecoveryCodeHashes.Split(' ').Should().HaveCount(10)
            .And.BeEquivalentTo(codes.Select(c => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(UserTwoFactor.NormalizeRecoveryCode(c)))).ToLowerInvariant()));
        row.RecoveryCodeHashes.Should().NotContainAny(codes.Select(c => UserTwoFactor.NormalizeRecoveryCode(c)));

        var status = await admin.GetStringAsync("/api/account/two-factor", Ct);
        status.Should().NotContain(setup.Secret).And.NotContain(codes[0]);
        (await StatusAsync(admin)).Should().BeEquivalentTo(new { Enabled = true, RecoveryCodesLeft = 10, SetupPending = false, Verified = true });
        await AccountTests.AssertProblemAsync(await ConfirmAsync(admin, Code(setup.Secret)), HttpStatusCode.Conflict, "Admin.TwoFactorNoSetupPending");

        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Contain("switched on");
        (mail.Text + mail.HTML).Should().NotContain(setup.Secret).And.NotContain(codes[0]);
        var audit = await _factory.AuditOfAsync(account.Id, Ct);
        audit.Should().ContainSingle(e => e.Action == "TwoFactorEnabled");
        audit.Where(e => e.Action.StartsWith("TwoFactor")).Select(e => e.Payload).Should().OnlyContain(p => !p.Contains(setup.Secret));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(LoginProviders.Google)]
    [InlineData(LoginProviders.Oidc)]
    public async Task Passwordless_RecentExternalSignIn_AllowsSetupAndDisable(string provider)
    {
        var account = await _factory.CreateAccountAsync($"tfa-pw-{provider.ToLowerInvariant()}", Ct, password: null, roles: Roles.Admin);
        using var browser = _factory.CreateBrowser();
        (await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, provider: provider), Ct, provider: provider)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        var setup = (await (await SetupAsync(browser, null)).Content.ReadFromJsonAsync<TwoFactorSetupDto>(Ct))!;
        (await ConfirmAsync(browser, Code(setup.Secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(browser)).Verified.Should().BeTrue();

        NextStep();
        (await DisableAsync(browser, null, Code(setup.Secret))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(browser)).Should().BeEquivalentTo(new { Enabled = false, Verified = false });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Passwordless_OldSignIn_IsRefusedUntilFreshSignIn()
    {
        var account = await _factory.CreateAccountAsync("tfa-pw-old", Ct, password: null, roles: Roles.Admin);
        using var old = _factory.CreateBrowser();
        (await old.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        _factory.Time.Advance(TwoFactorChecker.PasswordlessReauthMaxAge + TimeSpan.FromSeconds(1));

        await AccountTests.AssertProblemAsync(await SetupAsync(old, null), HttpStatusCode.Conflict, "Admin.TwoFactorRecentSignInRequired");

        using var fresh = _factory.CreateBrowser();
        (await fresh.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await SetupAsync(fresh, null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PasswordAccount_SignedInWithGoogle_StillNeedsPassword()
    {
        var account = await _factory.CreateAccountAsync("tfa-pw-google", Ct, roles: Roles.Admin);
        using var browser = _factory.CreateBrowser();
        (await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        await AccountTests.AssertProblemAsync(await SetupAsync(browser, "wrong-password-1!"), HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        (await SetupAsync(browser, TestAccounts.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Enrolment_OtherCallers_AreRefused()
    {
        using var anonymous = _factory.CreateBrowser();
        var (user, _) = await _factory.SignedInClientAsync("tfa-u", Ct);

        (await anonymous.GetAsync("/api/account/two-factor", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await AccountTests.AssertProblemAsync(await user.GetAsync("/api/account/two-factor", Ct), HttpStatusCode.Forbidden, "Authorization.Forbidden");
        await AccountTests.AssertProblemAsync(await SetupAsync(user, TestAccounts.Password), HttpStatusCode.Forbidden, "Authorization.Forbidden");
        await AccountTests.AssertProblemAsync(await VerifyAsync(user, "123456"), HttpStatusCode.Forbidden, "Authorization.Forbidden");
    }

    // +-1 step passes, 2 steps off does not, a code is single-use, a wrong one is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Codes_ValidAndNeighbouringStepPass_FarOffWrongAndReusedAreRefused()
    {
        var (admin, account) = await AdminAsync();
        var secret = await EnrolAsync(admin);

        NextStep();
        using var wrong = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await VerifyAsync(wrong, "000000"), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        await AccountTests.AssertProblemAsync(await VerifyAsync(wrong, Code(secret, 2)), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        await AccountTests.AssertProblemAsync(await VerifyAsync(wrong, Code(secret, -2)), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        (await StatusAsync(wrong)).Verified.Should().BeFalse();

        var now = Code(secret);
        (await VerifyAsync(wrong, now)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(wrong)).Verified.Should().BeTrue();

        // The same step again, from another session: refused, even though it is inside the window.
        using var replay = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await VerifyAsync(replay, now), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        NextStep();
        (await VerifyAsync(replay, Code(secret, 1))).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(TimeSpan.FromSeconds(91));
        using var earlier = await SignedInAsync(account);
        (await VerifyAsync(earlier, Code(secret, -1))).StatusCode.Should().Be(HttpStatusCode.OK, "one step back is inside the window and later than the last one used");
    }

    // Each sensitive route, three states of the caller: 2FA not set up, 2FA on but the session without a code, the session verified.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Route.Password)]
    [InlineData(Route.GrantAdmin)]
    [InlineData(Route.RevokeAdmin)]
    [InlineData(Route.CreateToken)]
    [InlineData(Route.WeakenSettings)]
    [InlineData(Route.MailSettings)]
    [InlineData(Route.SignInGoogle)]
    [InlineData(Route.SignInOidc)]
    [InlineData(Route.PushSave)]
    [InlineData(Route.StorageSave)]
    [InlineData(Route.StorageRemove)]
    [InlineData(Route.StorageDefault)]
    [InlineData(Route.StorageCheck)]
    [InlineData(Route.MailboxSave)]
    [InlineData(Route.MailboxRemove)]
    [InlineData(Route.Email)]
    public async Task SensitiveRoutes_NoTwoFactor_UnverifiedSession_VerifiedSession(Route route)
    {
        var (admin, account) = await AdminAsync($"tfa-{route}");

        await AccountTests.AssertProblemAsync(await CallAsync(admin, route), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");

        var secret = await EnrolAsync(admin);
        NextStep();
        using var unverified = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await CallAsync(unverified, route), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(unverified, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);

        var done = await CallAsync(unverified, route);
        done.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.Created, HttpStatusCode.OK);
        (await CallAsync(unverified, route)).StatusCode.Should().NotBe(HttpStatusCode.Forbidden, "the verified session needs no further code");
    }

    // EMAIL3: a system admin's change of their own address goes through the same guard (the other accounts need no code). The change renews the security
    // stamp, which ends the verified mark of the session (as a password change does), so the next request asks for a code again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnEmailChange_SystemAdmin_NeedsTheCodeOfTheSession_OthersNeedNone()
    {
        var (admin, account) = await AdminAsync("tfa-own");
        var newEmail = Mailpit.Recipient("tfa-own-new");
        await AccountTests.AssertProblemAsync(await ChangeOwnEmailAsync(admin, newEmail, account.Password), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");

        var secret = await EnrolAsync(admin);
        NextStep();
        using var unverified = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await ChangeOwnEmailAsync(unverified, newEmail, account.Password), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(unverified, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ChangeOwnEmailAsync(unverified, newEmail, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _factory.ReceivedMailAsync(newEmail, 1, Ct)).Subject.Should().Be("Confirm the new email address of your iPath account");
        await AccountTests.AssertProblemAsync(await ChangeOwnEmailAsync(unverified, newEmail, account.Password), HttpStatusCode.Forbidden, StepUp);

        var (plain, plainAccount) = await _factory.SignedInClientAsync("tfa-plain", Ct);
        (await ChangeOwnEmailAsync(plain, Mailpit.Recipient("tfa-plain-new"), plainAccount.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    // Only what weakens a guard needs the code: the other settings, the Developer role, revoking a token.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OtherAdminFunctions_NeedNoCode_RevokingATokenIsFree()
    {
        var (admin, account) = await AdminAsync();
        var secret = await EnrolAsync(admin);
        var target = await _factory.CreateAccountAsync("tfa-dev", Ct);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, ["questionnaires:read"]);
        NextStep();
        using var unverified = await SignedInAsync(account);

        (await unverified.PutAsync($"/api/admin/users/{target.Id}/roles/Developer", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SaveSettingsAsync(unverified, s => s["contactAddress"] = "help@example.org")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await unverified.DeleteAsync($"/api/admin/api-tokens/{token.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await unverified.GetAsync("/api/admin/api-tokens", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        _ = secret;
    }

    // AI1a: letting case text go to a provider outside the organisation weakens a guard, so switching "allow external AI providers" ON needs the code;
    // switching it off and the other case assist settings do not.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AllowExternalAi_On_NeedsTheCode_OffAndTheOtherCaseAssistSettingsAreFree()
    {
        var (admin, account) = await AdminAsync();
        var secret = await EnrolAsync(admin);
        NextStep();
        using var unverified = await SignedInAsync(account);

        (await SaveSettingsAsync(unverified, s => s["caseAssistEnabled"] = true)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await SaveSettingsAsync(unverified, s => s["allowExternalAi"] = true), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(unverified, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SaveSettingsAsync(unverified, s => s["allowExternalAi"] = true)).StatusCode.Should().Be(HttpStatusCode.OK);
        NextStep();
        using var another = await SignedInAsync(account);

        (await SaveSettingsAsync(another, s => s["allowExternalAi"] = false)).StatusCode.Should().Be(HttpStatusCode.OK, "switching it off weakens nothing");
        (await SaveSettingsAsync(another, s => s["caseAssistEnabled"] = false)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // SIGNIN1: recording the network address of every sign-in (personal data) is sensitive like the external AI switch: on needs the code, off is free.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RecordSignInAddress_On_NeedsTheCode_OffIsFree()
    {
        var (admin, account) = await AdminAsync();
        var secret = await EnrolAsync(admin);
        NextStep();
        using var unverified = await SignedInAsync(account);

        await AccountTests.AssertProblemAsync(await SaveSettingsAsync(unverified, s => s["recordSignInAddress"] = true), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(unverified, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SaveSettingsAsync(unverified, s => s["recordSignInAddress"] = true)).StatusCode.Should().Be(HttpStatusCode.OK);
        NextStep();
        using var another = await SignedInAsync(account);

        (await SaveSettingsAsync(another, s => s["recordSignInAddress"] = false)).StatusCode.Should().Be(HttpStatusCode.OK, "switching it off weakens nothing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MarkEnds_SignOut_PasswordChange_MaximumAge_TwoFactorOff_ReEnrolment_RoleLoss_AndASecondSessionIsNotVerified()
    {
        // Sign-out: the cookie, copied before the sign-out, is still a session but no longer a verified one.
        var (first, account) = await AdminAsync();
        var secret = await EnrolAsync(first);
        NextStep();
        var (session, cookie) = await SignedInWithCookieAsync(account);
        (await VerifyAsync(session, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        using var copy = CookieClient(cookie);
        (await StatusAsync(copy)).Verified.Should().BeTrue();
        (await StatusAsync(first)).Verified.Should().BeTrue("the enrolling session has its own mark");
        using var second = await SignedInAsync(account);
        (await StatusAsync(second)).Verified.Should().BeFalse("a second session of the same admin is not verified");
        (await session.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(copy)).Verified.Should().BeFalse();

        // Password change: the session goes on (it gets a new cookie) and has to show a code again.
        (await StatusAsync(first)).Verified.Should().BeTrue();
        var change = await first.PostAsJsonAsync("/api/account/password/change", new { currentPassword = TestAccounts.Password, newPassword = TestAccounts.OtherPassword }, Ct);
        change.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(first)).Verified.Should().BeFalse();
        NextStep();
        (await VerifyAsync(first, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);

        // The absolute maximum age (12 hours by default), however active the session is.
        _factory.Time.Advance(TimeSpan.FromHours(11));
        (await StatusAsync(first)).Verified.Should().BeTrue();
        _factory.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        (await StatusAsync(first)).Verified.Should().BeFalse();
        await AccountTests.AssertProblemAsync(await CallAsync(first, Route.CreateToken), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(first, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Re-enrolment: needs the password and a fresh code; the other sessions of the earlier set-up end. (The password change ended the older sessions.)
        using var second2 = await SignedInAsync(account, TestAccounts.OtherPassword);
        await AccountTests.AssertProblemAsync(await SetupAsync(first, TestAccounts.OtherPassword), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        NextStep();
        var again = await SetupOkAsync(first, TestAccounts.OtherPassword, Code(secret));
        NextStep();
        (await ConfirmAsync(first, Code(again.Secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(first)).Verified.Should().BeTrue("the confirming session has just shown a code of the new secret");
        (await StatusAsync(second2)).Verified.Should().BeFalse();
        NextStep();
        (await VerifyAsync(second2, Code(secret))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the old secret is gone");
        (await VerifyAsync(second2, Code(again.Secret))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Role loss: another admin takes the role away and gives it back; the old mark does not come back with it.
        var (other, otherAccount) = await AdminAsync("tfa-other");
        var otherSecret = await EnrolAsync(other);
        (await other.PutAsync($"/api/admin/users/{account.Id}/roles/Developer", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await other.DeleteAsync($"/api/admin/users/{account.Id}/roles/Admin", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await other.PutAsync($"/api/admin/users/{account.Id}/roles/Admin", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(second2)).Verified.Should().BeFalse();
        _ = (otherAccount, otherSecret);

        // Switching 2FA off: password and a code; every session of the account ends its mark, and the functions say 2FA is not set up.
        NextStep();
        await AccountTests.AssertProblemAsync(await DisableAsync(second2, TestAccounts.OtherPassword, "000000"), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        await AccountTests.AssertProblemAsync(await DisableAsync(second2, "Wrong-password-1!", Code(again.Secret)), HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        (await DisableAsync(second2, TestAccounts.OtherPassword, Code(again.Secret))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(second2)).Should().BeEquivalentTo(new { Enabled = false, Verified = false });
        await AccountTests.AssertProblemAsync(await CallAsync(first, Route.CreateToken), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");
        var mails = await _factory.ReceivedMailsAsync(account.Email, 3, Ct);
        mails.Select(m => m.Subject).Should().Contain(s => s.Contains("switched off"));
        var audit = await _factory.AuditOfAsync(account.Id, Ct);
        audit.Count(e => e.Action == "TwoFactorEnabled").Should().Be(2);
        audit.Should().ContainSingle(e => e.Action == "TwoFactorDisabled");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Throttle_FiveWrongCodesBlockTheAccount_AuditedOnce_UntilTheWindowPasses()
    {
        var (admin, account) = await AdminAsync();
        var secret = await EnrolAsync(admin);
        NextStep();
        using var other = await SignedInAsync(account);
        for (var i = 0; i < 5; i++)
        {
            await AccountTests.AssertProblemAsync(await VerifyAsync(other, "111111"), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        }

        await AccountTests.AssertProblemAsync(await VerifyAsync(other, Code(secret)), HttpStatusCode.TooManyRequests, "Admin.TwoFactorThrottled");
        await AccountTests.AssertProblemAsync(await VerifyAsync(other, Code(secret)), HttpStatusCode.TooManyRequests, "Admin.TwoFactorThrottled");
        await AccountTests.AssertProblemAsync(await DisableAsync(other, TestAccounts.Password, Code(secret)), HttpStatusCode.TooManyRequests, "Admin.TwoFactorThrottled");
        (await _factory.AuditOfAsync(account.Id, Ct)).Count(e => e.Action == "TwoFactorBlocked").Should().Be(1);

        _factory.Time.Advance(TimeSpan.FromMinutes(16));
        (await VerifyAsync(other, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RecoveryCode_VerifiesOnce_IsAuditedWithoutItsValue_AndNewCodesNeedACode()
    {
        var (admin, account) = await AdminAsync();
        var (secret, codes) = await EnrolWithCodesAsync(admin);
        NextStep();
        using var session = await SignedInAsync(account);

        (await VerifyAsync(session, codes[0].ToLowerInvariant().Replace("-", " "))).StatusCode.Should().Be(HttpStatusCode.OK);
        using var another = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await VerifyAsync(another, codes[0]), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        (await StatusAsync(session)).RecoveryCodesLeft.Should().Be(9);
        var audit = await _factory.AuditOfAsync(account.Id, Ct);
        audit.Should().ContainSingle(e => e.Action == "RecoveryCodeUsed");
        audit.Should().OnlyContain(e => !e.Payload.Contains(UserTwoFactor.NormalizeRecoveryCode(codes[0])));

        await AccountTests.AssertProblemAsync(await RecoveryCodesAsync(session, "000000"), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        NextStep();
        var fresh = (await (await RecoveryCodesAsync(session, Code(secret))).Content.ReadFromJsonAsync<RecoveryCodesDto>(Ct))!.RecoveryCodes;
        fresh.Should().HaveCount(10).And.NotIntersectWith(codes);
        await AccountTests.AssertProblemAsync(await VerifyAsync(another, codes[1]), HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        (await VerifyAsync(another, fresh[0])).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "RecoveryCodesRegenerated");
    }

    // The break-glass command: clears the secret and the recovery codes, audited with the operator; the next call says 2FA is not set up.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CliReset_ClearsTwoFactor_AuditedWithTheOperator_AndTheGuardSaysNotSetUp()
    {
        var (admin, account) = await AdminAsync();
        _ = await EnrolAsync(admin);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var breakGlass = scope.ServiceProvider.GetRequiredService<BreakGlass>();
            (await breakGlass.ResetTwoFactorAsync(account.Email, "operator-a", Ct)).Outcome.Should().Be(BreakGlassOutcome.Done);
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var breakGlass = scope.ServiceProvider.GetRequiredService<BreakGlass>();
            (await breakGlass.ResetTwoFactorAsync(account.Email, "operator-a", Ct)).Outcome.Should().Be(BreakGlassOutcome.NothingToDo);
            (await breakGlass.ResetTwoFactorAsync("nobody@example.org", "operator-a", Ct)).Outcome.Should().Be(BreakGlassOutcome.UnknownAccount);
        }

        var row = await _factory.WithDbContextAsync(db => db.UserTwoFactors.AsNoTracking().SingleAsync(r => r.Id == account.Id, Ct));
        (row.IsEnabled, row.RecoveryCodeHashes, row.PendingSecret).Should().Be((false, string.Empty, (string?)null));
        var disabled = (await _factory.AuditOfAsync(account.Id, Ct)).Single(e => e.Action == "TwoFactorDisabled");
        disabled.Payload.Should().Contain("CLI").And.Contain("operator-a");
        await AccountTests.AssertProblemAsync(await CallAsync(admin, Route.CreateToken), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");
    }

    // The endpoint table: the marked routes are the committed list, none can be reached with a device or API token, and every one has a row in
    // SensitiveRoutes_... above (a route added without the guard, or without a row, fails here or there).
    [Fact(Timeout = TestTimeouts.Flow)]
    public void SensitiveRoutes_AreTheCommittedList_HaveATestRow_AndNoTokenScope()
    {
        var committed = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "test", "iPath.Api.Tests", "Conventions", "SensitiveAdminEndpoints.txt"))
            .Where(l => l.Length > 0).Order(StringComparer.Ordinal).ToList();
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<SensitiveAdminFunction>() is not null)
            .ToList();

        var marked = endpoints
            .Select(e => $"{e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} /{e.RoutePattern.RawText!.Trim('/')} {e.Metadata.GetMetadata<SensitiveAdminFunction>()!.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        marked.Should().Equal(committed);
        endpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<ApiTokenScope>() == null && e.Metadata.GetMetadata<DeviceAllowed>() == null);
        committed.Count.Should().Be(Enum.GetValues<Route>().Length, "every sensitive route has a row in the theory above");
        var guard = typeof(IAdminStepUp);
        guard.Should().NotBeNull();
    }

    // ---- helpers

    // QROLE1: the questionnaire admin's role needs 2FA on every questionnaire call (not set up, then not shown in this session), and sets it up through
    // the same calls; a system admin without 2FA keeps the questionnaires as before; losing the role ends the account's verified sessions.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireAdmin_NeedsTwoFactorOnEveryQuestionnaireCall_SystemAdminDoesNot_RoleLossEndsTheMark()
    {
        const string list = "/api/admin/questionnaires?page=1&pageSize=5";
        var (qadmin, account) = await _factory.SignedInClientAsync("tfa-q", Ct, Roles.QuestionnaireAdmin);
        var (admin, _) = await AdminAsync("tfa-qa");
        var (user, _) = await _factory.SignedInClientAsync("tfa-qu", Ct);

        await AccountTests.AssertProblemAsync(await user.GetAsync(list, Ct), HttpStatusCode.Forbidden, "Authorization.Forbidden");
        (await admin.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "a system admin is not asked for a code here");
        await AccountTests.AssertProblemAsync(await qadmin.GetAsync(list, Ct), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");
        await AccountTests.AssertProblemAsync(await qadmin.PutAsJsonAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}/active", new { active = false }, Ct), HttpStatusCode.Forbidden, "Admin.TwoFactorRequired");

        var secret = await EnrolAsync(qadmin);
        (await qadmin.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the confirming session has shown a code");
        await AccountTests.AssertProblemAsync(await qadmin.GetAsync($"/api/admin/questionnaires/{Guid.CreateVersion7()}", Ct), HttpStatusCode.NotFound, "Questionnaire.NotFound");

        NextStep();
        using var second = await SignedInAsync(account);
        await AccountTests.AssertProblemAsync(await second.GetAsync(list, Ct), HttpStatusCode.Forbidden, StepUp);
        (await VerifyAsync(second, Code(secret))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await second.GetAsync(list, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Granting and revoking the role needs no code from the admin (like Developer); the old mark does not come back with a new grant.
        (await admin.DeleteAsync($"/api/admin/users/{account.Id}/roles/QuestionnaireAdmin", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await second.GetAsync(list, Ct), HttpStatusCode.Forbidden, "Authorization.Forbidden");
        (await admin.PutAsync($"/api/admin/users/{account.Id}/roles/QuestionnaireAdmin", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusAsync(second)).Verified.Should().BeFalse();
        await AccountTests.AssertProblemAsync(await second.GetAsync(list, Ct), HttpStatusCode.Forbidden, StepUp);
    }

    private string Code(string secret, int offset = 0) => Totp.CodeOf(secret, Totp.StepOf(_factory.Time.GetUtcNow()) + offset);

    private void NextStep() => _factory.Time.Advance(TimeSpan.FromSeconds(61));

    private Task<(HttpClient Client, TestAccount Account)> AdminAsync(string prefix = "tfa") => _factory.SignedInClientAsync(prefix, Ct, Roles.Admin);

    private Task<HttpClient> SignedInAsync(TestAccount account, string? password = null) => _factory.SignInAsync(account with { Password = password ?? CurrentPassword(account) }, Ct);

    // The password changed in one test; the account record still names the first.
    private static string CurrentPassword(TestAccount account) => account.Password!;

    private async Task<(HttpClient Client, string Cookie)> SignedInWithCookieAsync(TestAccount account)
    {
        var client = _factory.CreateBrowser();
        var response = await client.LoginAsync(account.Email, account.Password, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var cookie = response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("__Host-iPath=", StringComparison.Ordinal)).Split(';')[0];
        return (client, cookie);
    }

    private HttpClient CookieClient(string cookie)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    private Task<HttpResponseMessage> SetupAsync(HttpClient client, string? password, string? code = null) =>
        client.PostAsJsonAsync("/api/account/two-factor/setup", new { password, code }, Ct);

    private async Task<TwoFactorSetupDto> SetupOkAsync(HttpClient client, string? password = null, string? code = null)
    {
        var response = await SetupAsync(client, password ?? TestAccounts.Password, code);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<TwoFactorSetupDto>(Ct))!;
    }

    private Task<HttpResponseMessage> ConfirmAsync(HttpClient client, string code) => client.PostAsJsonAsync("/api/account/two-factor/confirm", new { code }, Ct);

    private Task<HttpResponseMessage> ChangeOwnEmailAsync(HttpClient client, string newEmail, string? password) =>
        client.PostAsJsonAsync("/api/account/email/change", new { newEmail, currentPassword = password }, Ct);

    private Task<HttpResponseMessage> VerifyAsync(HttpClient client, string code) => client.PostAsJsonAsync("/api/account/two-factor/verify", new { code }, Ct);

    private Task<HttpResponseMessage> DisableAsync(HttpClient client, string? password, string code) => client.PostAsJsonAsync("/api/account/two-factor/disable", new { password, code }, Ct);

    private Task<HttpResponseMessage> RecoveryCodesAsync(HttpClient client, string code) => client.PostAsJsonAsync("/api/account/two-factor/recovery-codes", new { code }, Ct);

    private async Task<TwoFactorStatusDto> StatusAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/account/two-factor", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<TwoFactorStatusDto>(Ct))!;
    }

    // Sets 2FA up for the account the client is signed in as (the password is the test password); the client's session ends up verified.
    private async Task<string> EnrolAsync(HttpClient client) => (await EnrolWithCodesAsync(client)).Secret;

    private async Task<(string Secret, IReadOnlyList<string> Codes)> EnrolWithCodesAsync(HttpClient client)
    {
        var setup = await SetupOkAsync(client);
        var confirmed = await ConfirmAsync(client, Code(setup.Secret));
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        return (setup.Secret, (await confirmed.Content.ReadFromJsonAsync<RecoveryCodesDto>(Ct))!.RecoveryCodes);
    }

    private async Task<HttpResponseMessage> SaveSettingsAsync(HttpClient client, Action<JsonObject> change)
    {
        var current = JsonNode.Parse(await client.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        change(current);
        return await client.PutAsJsonAsync("/api/admin/settings", current, Ct);
    }

    // STORE1: the four sensitive storage routes. A profile is made by the test itself for the removal; reading the settings is free.
    private async Task<HttpResponseMessage> CallStorageAsync(HttpClient client, Route route)
    {
        var root = Path.Combine(Path.GetTempPath(), $"ipath-tfa-storage-{Guid.NewGuid():N}");
        var settings = JsonNode.Parse(await client.GetStringAsync("/api/admin/storage", Ct))!.AsObject();
        var version = settings["version"]!.GetValue<string>();
        var id = $"tfa-{Guid.NewGuid():N}"[..20];
        switch (route)
        {
            case Route.StorageSave:
                return await client.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new { version, type = "FileSystem", fields = new { root } }, Ct);
            case Route.StorageRemove:
                await _factory.SaveAsync(db =>
                {
                    var row = db.SystemSettings.SingleOrDefault();
                    if (row is null)
                    {
                        row = SystemSettings.CreateDefaults();
                        db.SystemSettings.Add(row);
                    }

                    row.SaveStorageProfile(new StorageProfileData(id, "FileSystem", new Dictionary<string, string> { ["root"] = root }, null, null), ["root"], false, _factory.Time.GetUtcNow());
                }, Ct);
                version = JsonNode.Parse(await client.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
                return await client.DeleteAsync($"/api/admin/storage/profiles/{id}?version={version}", Ct);
            case Route.StorageDefault:
                return await client.PutAsJsonAsync("/api/admin/storage/default", new { version, profileId = (string?)null }, Ct);
            default:
                return await client.PostAsJsonAsync("/api/admin/storage/check", new { id, type = "FileSystem", fields = new { root } }, Ct);
        }
    }

    // EMAILIN1: saving and removing a mailbox of the mail import; reading the settings is free. A group for the mailbox and (for the removal) the mailbox itself are made by the test.
    private async Task<HttpResponseMessage> CallMailboxAsync(HttpClient client, Route route)
    {
        var group = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct)).Id, GroupMembershipMode.Own, Ct);
        var id = $"tfa-{Guid.NewGuid():N}"[..20];
        if (route == Route.MailboxRemove)
        {
            await _factory.SaveAsync(db =>
            {
                var row = db.SystemSettings.SingleOrDefault();
                if (row is null)
                {
                    row = SystemSettings.CreateDefaults();
                    db.SystemSettings.Add(row);
                }

                row.SaveMailbox(new MailboxData(id, "Test", "imap.example.org", 993, MailSecurity.Tls, "user", null, null, "INBOX", null, MailboxAfterImport.Delete, null, group.Id, 10, true, true, 50, 20, false), false, _factory.Time.GetUtcNow());
            }, Ct);
            var current = JsonNode.Parse(await client.GetStringAsync("/api/admin/email-import", Ct))!["version"]!.GetValue<string>();
            return await client.DeleteAsync($"/api/admin/email-import/mailboxes/{id}?version={current}", Ct);
        }

        var version = JsonNode.Parse(await client.GetStringAsync("/api/admin/email-import", Ct))!["version"]!.GetValue<string>();
        return await client.PutAsJsonAsync(
            $"/api/admin/email-import/mailboxes/{id}",
            new { version, name = "Test", host = "imap.example.org", port = 993, security = "Tls", userName = "user", afterImport = "Delete", defaultGroupId = group.Id, lookBackDays = 10, publishDirectly = true, requireSenderCheck = true, maxAttachmentMb = 50, maxAttachments = 20, enabled = false },
            Ct);
    }

    // The sensitive call of a route, each time with a change that is sensitive: the target is new, the setting is switched off first.
    private async Task<HttpResponseMessage> CallAsync(HttpClient client, Route route)
    {
        switch (route)
        {
            case Route.Password:
                var target = await _factory.CreateAccountAsync("tfa-pw", Ct);
                return await client.PutAsJsonAsync($"/api/admin/users/{target.Id}/password", new { password = "Fresh-Pw-4Qz!x" }, Ct);
            case Route.Email:
                // EMAIL3 fix round: another person's address (any target) is as sensitive as their password.
                var moved = await _factory.CreateAccountAsync("tfa-em", Ct);
                return await client.PutAsJsonAsync($"/api/admin/users/{moved.Id}/email", new { email = Mailpit.Recipient("tfa-em-new") }, Ct);
            case Route.GrantAdmin:
                var plain = await _factory.CreateAccountAsync("tfa-gr", Ct);
                return await client.PutAsync($"/api/admin/users/{plain.Id}/roles/Admin", null, Ct);
            case Route.RevokeAdmin:
                var admin = await _factory.CreateAccountAsync("tfa-rv", Ct, roles: Roles.Admin);
                return await client.DeleteAsync($"/api/admin/users/{admin.Id}/roles/Admin", Ct);
            case Route.CreateToken:
                return await client.PostAsJsonAsync("/api/admin/api-tokens", new { name = $"Script {Guid.NewGuid():N}"[..20], scopes = new[] { "questionnaires:read" }, expiresInDays = (int?)null }, Ct);
            case Route.MailSettings:
                // Reading stays free; the save sends back what it read (any save is sensitive).
                var read = JsonNode.Parse(await client.GetStringAsync("/api/admin/mail/settings", Ct))!.AsObject();
                var body = new JsonObject();
                foreach (var field in new[] { "host", "port", "security", "userName", "fromAddress", "fromName", "replyTo", "version" })
                {
                    body[field] = read[field]?.DeepClone();
                }

                return await client.PutAsJsonAsync("/api/admin/mail/settings", body, Ct);
            case Route.SignInGoogle or Route.SignInOidc:
                // Reading stays free; the save sends back what it read (any save of the providers is sensitive).
                var providers = JsonNode.Parse(await client.GetStringAsync("/api/admin/sign-in-providers", Ct))!.AsObject();
                var provider = route == Route.SignInGoogle ? "google" : "oidc";
                return await client.PutAsJsonAsync(
                    $"/api/admin/sign-in-providers/{provider}",
                    new { version = providers["version"]!.GetValue<string>(), enabled = false, clientId = (string?)null, authority = (string?)null },
                    Ct);
            case Route.PushSave:
                var push = JsonNode.Parse(await client.GetStringAsync("/api/admin/push", Ct))!.AsObject();
                return await client.PutAsJsonAsync("/api/admin/push", new { version = push["version"]!.GetValue<string>(), enabled = false, projectId = (string?)null }, Ct);
            case Route.StorageSave:
            case Route.StorageRemove:
            case Route.StorageDefault:
            case Route.StorageCheck:
                return await CallStorageAsync(client, route);
            case Route.MailboxSave:
            case Route.MailboxRemove:
                return await CallMailboxAsync(client, route);
            default:
                await _factory.SaveAsync(db =>
                {
                    var settings = db.SystemSettings.SingleOrDefault();
                    if (settings is null)
                    {
                        settings = SystemSettings.CreateDefaults();
                        db.SystemSettings.Add(settings);
                    }

                    settings.Update(settings.Settings with { AdminSetsImportedPasswords = false }, _factory.Time.GetUtcNow());
                }, Ct);
                return await SaveSettingsAsync(client, s => s["adminSetsImportedPasswords"] = true);
        }
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminTwoFactorTests(SqliteTwoFactorApiFactory factory) : AdminTwoFactorTests(factory), IClassFixture<SqliteTwoFactorApiFactory>;

public sealed class PostgresAdminTwoFactorTests(PostgresTwoFactorApiFactory factory) : AdminTwoFactorTests(factory), IClassFixture<PostgresTwoFactorApiFactory>;
