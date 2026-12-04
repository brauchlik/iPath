using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// The password flows through HTTP, with every mail read back from Mailpit and every link taken from the mail.
public abstract class AccountTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_ValidRequest_CreatesUnconfirmedAccountAndMailsConfirmLink()
    {
        using var browser = _factory.CreateBrowser();
        var now = _factory.Time.GetUtcNow();

        var (email, userName) = await RegisterAsync(browser, "register");

        var mail = await _factory.ReceivedMailAsync(email, 1, Ct);
        mail.Subject.Should().Be("Confirm your iPath email address");
        mail.Text.Should().Contain($"Hello {userName}");
        var link = TestAccounts.LinkIn(mail);
        link.Page.Should().Be("confirm-email");
        var user = await _factory.FindUserAsync(link.UserId, Ct);
        user.Should().BeEquivalentTo(new
        {
            Email = email,
            UserName = userName,
            EmailConfirmed = false,
            Status = AccountStatus.Active,
            CreatedOn = now,
            CreatedBy = ActingUser.Anonymous,
        });
        var profile = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == user.Id, Ct));
        profile.Should().BeEquivalentTo(new { FirstName = "Ada", FamilyName = "Lovelace" });
        (await AuditAsync(user.Id)).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Action = "Registered",
            UserId = ActingUser.Anonymous,
            OccurredOn = now,
            Payload = "{\"Method\":\"Password\"}",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_BeforeConfirmation_Refused403EmailNotConfirmed()
    {
        using var browser = _factory.CreateBrowser();
        var (email, _) = await RegisterAsync(browser, "unconfirmed");

        var response = await browser.LoginAsync(email, TestAccounts.Password, Ct);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "Account.EmailNotConfirmed");
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConfirmEmail_LinkFromMail_ConfirmsAuditsAndAllowsLogin()
    {
        using var browser = _factory.CreateBrowser();
        var (email, userName) = await RegisterAsync(browser, "confirm");
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        var now = _factory.Time.GetUtcNow();

        var confirmed = await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct);

        confirmed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindUserAsync(link.UserId, Ct)).EmailConfirmed.Should().BeTrue();
        (await AuditAsync(link.UserId)).Should().ContainSingle(e => e.Action == "EmailConfirmed")
            .Which.Should().BeEquivalentTo(new { OccurredOn = now, UserId = link.UserId.ToString() }, "the link proved the account (decision 1)");
        (await _factory.FindUserAsync(link.UserId, Ct)).ModifiedBy.Should().Be(link.UserId.ToString());
        (await browser.LoginAsync(email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct);
        me!.Account.Should().BeEquivalentTo(new { Id = link.UserId, UserName = userName, Email = email, Roles = new[] { Roles.User }, HasPassword = true });
        me.Memberships.Should().BeEmpty();
        var frontPage = await _factory.OpenFrontPageRegistrationAsync();
        me.PendingApplications.Should().ContainSingle().Which.Should().BeEquivalentTo(new { CommunityId = frontPage.Id, frontPage.Name, frontPage.Slug });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConfirmEmail_TamperedToken_Returns400AndStaysUnconfirmed()
    {
        using var browser = _factory.CreateBrowser();
        var (email, _) = await RegisterAsync(browser, "tampered");
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));

        var response = await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, Token = link.Token + "x" }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.FindUserAsync(link.UserId, Ct)).EmailConfirmed.Should().BeFalse();
    }

    // Decision 4: a registered address gets exactly the answer a new one gets, in any spelling; its owner is told by
    // mail, and nothing is created.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_KnownAddress_SameAnswerAsNewAddressAndOwnerIsMailed(bool upperCase)
    {
        var owner = await _factory.CreateAccountAsync("taken", Ct);
        using var browser = _factory.CreateBrowser();
        var userName = TestAccounts.NewUserName("taken");

        var known = await PostRegistrationAsync(browser, upperCase ? owner.Email.ToUpperInvariant() : owner.Email, userName);
        var unknown = await PostRegistrationAsync(browser, Mailpit.Recipient("fresh"), TestAccounts.NewUserName("fresh"));

        await AssertSameAnswerAsync(known, unknown);
        known.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var mail = await _factory.ReceivedMailAsync(owner.Email, 1, Ct);
        mail.Subject.Should().Be("Someone tried to register with your address");
        mail.Text.Should().Contain($"Hello {owner.UserName}");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.UserName == userName, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_BannedOwnersAddress_SameAnswerAndNoMail()
    {
        var owner = await _factory.CreateAccountAsync("bannedowner", Ct);
        await _factory.SetStatusAsync(owner.Id, AccountStatus.Banned, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await PostRegistrationAsync(browser, owner.Email, TestAccounts.NewUserName("bannedowner"));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == owner.Email, Ct))).Should().Be(0);
    }

    // The checks before the address is looked at answer the same for both: a weak password is refused either way.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_KnownAddressWeakPassword_SameRefusalAsNewAddress()
    {
        var owner = await _factory.CreateAccountAsync("weakknown", Ct);
        using var browser = _factory.CreateBrowser();

        var known = await PostRegistrationAsync(browser, owner.Email, TestAccounts.NewUserName("weakknown"), "Aa1-short");
        var unknown = await PostRegistrationAsync(browser, Mailpit.Recipient("weakfresh"), TestAccounts.NewUserName("weakfresh"), "Aa1-short");

        await AssertSameAnswerAsync(known, unknown);
        known.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // Finding 13: parallel registrations of one new address never reach the unique index as a 500.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_SameNewAddressInParallel_OneAccountAndTheSameAnswerForAll()
    {
        var email = Mailpit.Recipient("race");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var browser = _factory.CreateBrowser();
            var spelling = i % 2 == 0 ? email : email.ToUpperInvariant();
            return await PostRegistrationAsync(browser, spelling, TestAccounts.NewUserName("race"));
        }));

        responses.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.Accepted);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_SameUserNameInParallel_OneAccountOthersTold409()
    {
        var userName = TestAccounts.NewUserName("namerace");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            using var browser = _factory.CreateBrowser();
            return await PostRegistrationAsync(browser, Mailpit.Recipient("namerace"), userName);
        }));

        responses.Select(r => r.StatusCode).Should().ContainSingle(c => c == HttpStatusCode.Accepted)
            .And.OnlyContain(c => c == HttpStatusCode.Accepted || c == HttpStatusCode.Conflict);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_ShortPassword_Returns400WithTheRule()
    {
        using var browser = _factory.CreateBrowser();

        var response = await browser.PostAsJsonAsync(
            "/api/account/register",
            new { email = Mailpit.Recipient("weak"), password = "Aa1-short", userName = TestAccounts.NewUserName("weak"), firstName = "A", familyName = "B" },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be("Account.WeakPassword");
        problem.Errors["Password"].Should().Contain(e => e.Contains("10", StringComparison.Ordinal));
    }

    // Identity allows any character (imported legacy names keep theirs); a name chosen in iPath still follows the rule.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("with space")]
    [InlineData("Пётр")]
    [InlineData("semi;colon")]
    public async Task Register_UserNameOutsideTheCharacterRule_Returns400(string userName)
    {
        using var browser = _factory.CreateBrowser();

        var response = await PostRegistrationAsync(browser, Mailpit.Recipient("chars"), userName);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.InvalidUserName");
    }

    // A7: sign-in takes an email or a user name, so a new name never contains "@".
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("name@example.test")]
    [InlineData("@lead")]
    [InlineData("trail@")]
    public async Task Register_UserNameWithAt_Returns400UserNameContainsAt(string userName)
    {
        using var browser = _factory.CreateBrowser();

        var response = await PostRegistrationAsync(browser, Mailpit.Recipient("atname"), userName);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.UserNameContainsAt");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Logout_SignedIn_EndsTheSession()
    {
        var (browser, _) = await _factory.SignedInClientAsync("logout", Ct);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await browser.PostAsync("/api/account/logout", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResendConfirmation_Unconfirmed_MailsANewLinkThatConfirms()
    {
        using var browser = _factory.CreateBrowser();
        var (email, _) = await RegisterAsync(browser, "resend");
        await _factory.ReceivedMailAsync(email, 1, Ct);

        var response = await browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { email }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 2, Ct));
        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_ThenResetFromMail_NewPasswordWorksOldFailsChangedMailAndAudit()
    {
        var account = await _factory.CreateAccountAsync("reset", Ct);
        using var browser = _factory.CreateBrowser();

        (await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("Reset your iPath password");
        var link = TestAccounts.LinkIn(mail);
        link.Page.Should().Be("reset-password");

        var reset = await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct);

        reset.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(account.Email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await browser.LoginAsync(account.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.ReceivedMailAsync(account.Email, 2, Ct)).Subject.Should().Be("Your iPath password was changed");
        (await AuditAsync(account.Id)).Should().ContainSingle(e => e.Action == "PasswordChanged")
            .Which.Should().BeEquivalentTo(new { Payload = "{\"Kind\":\"Reset\"}", UserId = account.Id.ToString() }, "the link proved the account");
    }

    // The token carries the security stamp, which the reset itself changes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_LinkUsedTwice_SecondUseRefused()
    {
        var account = await _factory.CreateAccountAsync("reuse", Ct);
        using var browser = _factory.CreateBrowser();
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(account.Email, 1, Ct));
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var second = await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = "Third-password-3" }, Ct);

        await AssertProblemAsync(second, HttpStatusCode.BadRequest, "Account.InvalidToken");
    }

    // Item 7 of the brief: the queuing user on the mail row, the system once the worker has sent it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangePassword_SignedIn_ChangesKeepsSessionMailsAndRecordsTheUser()
    {
        var (browser, account) = await _factory.SignedInClientAsync("change", Ct);
        var now = _factory.Time.GetUtcNow();

        var response = await browser.PostAsJsonAsync(
            "/api/account/password/change",
            new { CurrentPassword = account.Password, NewPassword = TestAccounts.OtherPassword },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("Your iPath password was changed");
        var row = await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().SingleAsync(m => m.Recipient == account.Email, Ct));
        var sent = await _factory.WaitForMailAsync(row.Id, m => m.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(60), Ct);
        sent.Should().BeEquivalentTo(new { CreatedBy = account.Id.ToString(), ModifiedBy = ActingUser.System });
        (await AuditAsync(account.Id)).Should().ContainSingle(e => e.Action == "PasswordChanged")
            .Which.Should().BeEquivalentTo(new { UserId = account.Id.ToString(), OccurredOn = now, Payload = "{\"Kind\":\"Changed\"}" });
        (await _factory.FindUserAsync(account.Id, Ct)).ModifiedBy.Should().Be(account.Id.ToString());

        // The cookie was renewed with the new security stamp, so the session outlives the next validation.
        _factory.Time.Advance(AuthenticationIntervalPlus());
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.CreateBrowser().LoginAsync(account.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangePassword_WrongCurrentPassword_Returns400AndKeepsThePassword()
    {
        var (browser, account) = await _factory.SignedInClientAsync("wrongcurrent", Ct);

        var response = await browser.PostAsJsonAsync(
            "/api/account/password/change",
            new { CurrentPassword = "Not-the-password-9", NewPassword = TestAccounts.OtherPassword },
            Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        (await _factory.CreateBrowser().LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AuditAsync(account.Id)).Should().NotContain(e => e.Action == "PasswordChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_ImportedAccountWithoutPassword_SetPasswordMailAndThePasswordWorks()
    {
        var account = await _factory.CreateAccountAsync("nopassword", Ct, password: null);
        await _factory.SaveAsync(db => db.Entry(db.Users.Single(u => u.Id == account.Id)).Property(u => u.ImportedOn).CurrentValue = _factory.Time.GetUtcNow(), Ct);
        using var browser = _factory.CreateBrowser();

        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("Set a password for your iPath account");
        var link = TestAccounts.LinkIn(mail);
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.Password }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await browser.LoginAsync(account.Email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AuditAsync(account.Id)).Should().ContainSingle(e => e.Action == "PasswordChanged").Which.Payload.Should().Be("{\"Kind\":\"Set\"}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_DisabledAccount_ReactivationMailAndResetReenables()
    {
        var account = await _factory.CreateAccountAsync("disabled", Ct);
        await _factory.SetStatusAsync(account.Id, AccountStatus.Disabled, Ct);
        using var browser = _factory.CreateBrowser();

        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("Reactivate your iPath account");
        mail.Text.Should().Contain("disabled");
        var link = TestAccounts.LinkIn(mail);
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).Status.Should().Be(AccountStatus.Active);
        (await browser.LoginAsync(account.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await AuditAsync(account.Id)).Select(e => e.Action).Should().Contain(["Reactivated", "PasswordChanged"]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AccountStatus.Disabled, "Account.Disabled")]
    [InlineData(AccountStatus.Banned, "Account.Banned")]
    public async Task Login_BlockedAccountWithRightPassword_Refused403(AccountStatus status, string code)
    {
        var account = await _factory.CreateAccountAsync("blocked", Ct);
        await _factory.SetStatusAsync(account.Id, status, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(account.Email, account.Password, Ct);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, code);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // A banned account cannot recover on its own: the request is answered exactly like one for an unknown address, and no
    // mail row is written (it would be in the same transaction as the answer).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_BannedAccount_SameAnswerAsUnknownAddressAndNoMail()
    {
        var banned = await _factory.CreateAccountAsync("banned", Ct);
        await _factory.SetStatusAsync(banned.Id, AccountStatus.Banned, Ct);
        using var browser = _factory.CreateBrowser();

        var forBanned = await browser.PostAsJsonAsync("/api/account/password/forgot", new { banned.Email }, Ct);
        var forUnknown = await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = Mailpit.Recipient("nobody") }, Ct);

        forBanned.StatusCode.Should().Be(HttpStatusCode.Accepted);
        forUnknown.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await forBanned.Content.ReadAsStringAsync(Ct)).Should().Be(await forUnknown.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == banned.Email, Ct))).Should().Be(0);
        (await _factory.Mailpit.MessagesToAsync(banned.Email, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongPassword_Returns401InvalidCredentials()
    {
        var account = await _factory.CreateAccountAsync("wrong", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(account.Email, "Wrong-password-1", Ct);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // A locked account answers like a wrong password; only the database shows the lock.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_FiveWrongPasswords_LockedOutForFifteenMinutes()
    {
        var account = await _factory.CreateAccountAsync("lockout", Ct);
        using var browser = _factory.CreateBrowser();

        for (var i = 0; i < 5; i++)
        {
            await AssertProblemAsync(await browser.LoginAsync(account.Email, "Wrong-password-1", Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        }

        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().Be(_factory.Time.GetUtcNow() + TimeSpan.FromMinutes(15));
        await AssertProblemAsync(await browser.LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        _factory.Time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        await AssertProblemAsync(await browser.LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        _factory.Time.Advance(TimeSpan.FromSeconds(2));
        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Finding 1 (shown by the reviewer: seven 500s and a count of 1): a burst of wrong passwords, in several spellings
    // of the address, is counted one by one up to the lockout.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongPasswordsInParallel_NoServerErrorAndCountedToTheLockout()
    {
        var account = await _factory.CreateAccountAsync("parallel", Ct);
        string[] spellings = [account.Email, account.Email.ToUpperInvariant(), $" {account.Email} "];

        var codes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            using var browser = _factory.CreateBrowser();
            return (await browser.LoginAsync(spellings[i % spellings.Length], "Wrong-password-1", Ct)).StatusCode;
        }));

        codes.Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().NotBeNull("five of the eight failures lock the account");
        using var check = _factory.CreateBrowser();
        await AssertProblemAsync(await check.LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // Finding 7: unknown address, wrong password, locked account and an account without a password give one answer.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_UnknownWrongLockedOrPasswordless_IdenticalAnswers()
    {
        var known = await _factory.CreateAccountAsync("same", Ct);
        var locked = await _factory.CreateAccountAsync("samelocked", Ct);
        var passwordless = await _factory.CreateAccountAsync("samenopassword", Ct, password: null);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync(locked.Email, "Wrong-password-1", Ct);
        }

        var unknown = await browser.LoginAsync(Mailpit.Recipient("nobody"), "Wrong-password-1", Ct);

        foreach (var other in new[]
        {
            await browser.LoginAsync(known.Email, "Wrong-password-1", Ct),
            await browser.LoginAsync(locked.Email, locked.Password, Ct),
            await browser.LoginAsync(passwordless.Email, "Wrong-password-1", Ct),
        })
        {
            await AssertSameAnswerAsync(other, unknown);
        }
    }

    // Finding 10: the current-password check of a signed-in session counts towards the same lockout as the login.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChangePassword_FiveWrongCurrentPasswords_LockTheAccount()
    {
        var (browser, account) = await _factory.SignedInClientAsync("changelock", Ct);
        for (var i = 0; i < 5; i++)
        {
            var wrong = await browser.PostAsJsonAsync(
                "/api/account/password/change",
                new { CurrentPassword = "Wrong-password-1", NewPassword = TestAccounts.OtherPassword },
                Ct);
            await AssertProblemAsync(wrong, HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        }

        var right = await browser.PostAsJsonAsync(
            "/api/account/password/change",
            new { CurrentPassword = account.Password, NewPassword = TestAccounts.OtherPassword },
            Ct);

        await AssertProblemAsync(right, HttpStatusCode.Forbidden, "Account.LockedOut");
        await AssertProblemAsync(await _factory.CreateBrowser().LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // Finding 9 / decision 3 of A2's job rows, for accounts: a change made through a domain method must not silently
    // overwrite a concurrent change of the same account.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_SameAccountChangedConcurrentlyByDomainMethods_SecondSaveFails()
    {
        var account = await _factory.CreateAccountAsync("stamp", Ct, confirmed: false);
        await _factory.SetStatusAsync(account.Id, AccountStatus.Disabled, Ct);
        await using var first = _factory.Services.CreateAsyncScope();
        await using var second = _factory.Services.CreateAsyncScope();
        var firstDb = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<AppDbContext>();
        var firstCopy = await firstDb.Users.SingleAsync(u => u.Id == account.Id, Ct);
        var secondCopy = await secondDb.Users.SingleAsync(u => u.Id == account.Id, Ct);

        firstCopy.Reactivate(_factory.Time.GetUtcNow());
        await firstDb.SaveChangesAsync(Ct);
        secondCopy.ConfirmEmail(_factory.Time.GetUtcNow());
        var save = () => secondDb.SaveChangesAsync(Ct);

        await save.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    // Finding 9: anyone can make the app mail an address; per address at most three account mails an hour, whatever
    // the kind (resend, reset, registration attempt) or the spelling. Over the cap the answer stays the same.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AccountMails_MoreThanThreePerAddressAndHour_SameAnswerButNoMail()
    {
        var account = await _factory.CreateAccountAsync("flood", Ct, confirmed: false);
        using var browser = _factory.CreateBrowser();
        var requests = new Func<Task<HttpResponseMessage>>[]
        {
            () => browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { account.Email }, Ct),
            () => browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = account.Email.ToUpperInvariant() }, Ct),
            () => PostRegistrationAsync(browser, account.Email, TestAccounts.NewUserName("flood")),
            () => browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct),
            () => browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { Email = account.Email.ToUpperInvariant() }, Ct),
            () => PostRegistrationAsync(browser, account.Email.ToUpperInvariant(), TestAccounts.NewUserName("flood")),
        };

        foreach (var request in requests)
        {
            (await request()).StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        (await MailRowsAsync(account.Email)).Should().Be(3);
        _factory.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        (await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await MailRowsAsync(account.Email)).Should().Be(4, "the hour has passed");
    }

    // Finding 11: once sent, the mail row no longer holds the link and its token.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetMail_Sent_StoredTemplateInputsCleared()
    {
        var account = await _factory.CreateAccountAsync("cleared", Ct);
        using var browser = _factory.CreateBrowser();
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(account.Email, 1, Ct));

        var row = await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().SingleAsync(m => m.Recipient == account.Email, Ct));
        var sent = await _factory.WaitForMailAsync(row.Id, m => m.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(60), Ct);

        sent!.Model.Should().BeEmpty();
        sent.Model.Should().NotContain(Uri.EscapeDataString(link.Token));
    }

    // Finding 6: a missing profile is reported empty, never as an error, and saving one creates it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Me_ProfileMissing_ReportedEmptyAndSavingCreatesIt()
    {
        var (browser, account) = await _factory.SignedInClientAsync("noprofile", Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Remove(db.UserProfiles.Single(p => p.Id == account.Id)), Ct);

        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct);

        me!.Profile.Should().BeEquivalentTo(new { FirstName = (string?)null, Completeness = new { Complete = false } });
        me.Profile.Completeness.Missing.Should().Contain(["FirstName", "FamilyName", "Specialisation"]);
        (await browser.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await browser.PutProfileAsync("/api/account/profile", new { FirstName = "New", FamilyName = "Profile" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct))).FirstName.Should().Be("New");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_Get_ReportsTheConfiguredRequiredFieldsThatAreMissing()
    {
        var (browser, _) = await _factory.SignedInClientAsync("incomplete", Ct);

        var profile = await browser.GetFromJsonAsync<ProfileDto>("/api/account/profile", Ct);

        profile!.Completeness.Should().BeEquivalentTo(new { Complete = false, Missing = new[] { "Specialisation" } });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_Update_ChangesTheProfileButNeverUserNameOrEmail()
    {
        var (browser, account) = await _factory.SignedInClientAsync("profile", Ct);

        var response = await browser.PutProfileAsync("/api/account/profile",
            new
            {
                FirstName = "Rosalind",
                FamilyName = "Franklin",
                Specialisation = "Pathology",
                City = "London",
                UserName = "hijacked",
                Email = Mailpit.Recipient("hijacked"),
            },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var profile = await response.Content.ReadFromJsonAsync<ProfileDto>(Ct);
        profile.Should().BeEquivalentTo(new
        {
            FirstName = "Rosalind",
            FamilyName = "Franklin",
            Specialisation = "Pathology",
            City = "London",
            Completeness = new { Complete = true, Missing = Array.Empty<string>() },
        });
        var user = await _factory.FindUserAsync(account.Id, Ct);
        user.Should().BeEquivalentTo(new { account.UserName, account.Email });
        var stored = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct));
        stored.Should().BeEquivalentTo(new { FirstName = "Rosalind", City = "London", ModifiedBy = account.Id.ToString() });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_FieldTooLong_Returns400AndKeepsTheProfile()
    {
        var (browser, account) = await _factory.SignedInClientAsync("toolong", Ct);

        var response = await browser.PutProfileAsync("/api/account/profile", new { FirstName = "Ok", FamilyName = new string('x', 101) }, Ct);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "Profile.TooLong");
        (await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == account.Id, Ct)))
            .FamilyName.Should().Be("Person");
    }

    // Item 6 of the brief, across every flow that handles a secret. The host logs everything down to Verbose (except the
    // categories pinned in Program.cs), so whatever any log level would write is checked.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AccountFlows_LogsCarryNoTokenPasswordAddressNameOrMailBody()
    {
        var logsBefore = _factory.Logs.Events.Count;
        var marker = Guid.NewGuid().ToString("N")[..8];
        var email = Mailpit.Recipient("logs");
        var userName = TestAccounts.NewUserName("logs");
        var (firstName, familyName) = ($"First{marker}", $"Family{marker}");
        var passwords = new[] { $"Secret-{marker}-1", $"Wrong-{marker}-2", $"Renewed-{marker}-3", $"Changed-{marker}-4" };
        using var browser = _factory.CreateBrowser();
        await _factory.OpenFrontPageRegistrationAsync();

        (await browser.PostAsJsonAsync("/api/account/register", new { email, password = passwords[0], userName, firstName, familyName }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await browser.LoginAsync(email, passwords[1], Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await _factory.ReceivedMailAsync(email, 1, Ct);
        await browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { email }, Ct);
        var confirm = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 2, Ct));
        (await browser.PostAsJsonAsync("/api/account/confirm-email", new { confirm.UserId, confirm.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { email }, Ct);
        var reset = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 4, TestAccounts.ResetSubject, Ct));
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { reset.UserId, reset.Token, NewPassword = passwords[2] }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(email, passwords[2], Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.PostAsJsonAsync("/api/account/password/change", new { CurrentPassword = passwords[2], NewPassword = passwords[3] }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var google = _factory.CreateBrowser();
        (await google.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct)).Headers.Location!.OriginalString.Should().Be("/cases");
        var mails = await _factory.ReceivedMailsAsync(email, 7, Ct);

        // The key ring is read from the database once and then cached, maybe by an earlier test; read it here again,
        // because at Debug the database key repository logs every key it reads.
        _factory.Services.GetRequiredService<IKeyManager>().GetAllKeys().Should().NotBeEmpty();
        foreach (var row in await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().Where(m => m.Recipient == email).ToListAsync(Ct)))
        {
            (await _factory.WaitForMailAsync(row.Id, m => m.Status == JobStatus.Succeeded, TimeSpan.FromSeconds(60), Ct))!.Status
                .Should().Be(JobStatus.Succeeded);
        }

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains("succeeded on attempt", StringComparison.Ordinal), "the worker's logs must be in the window");
        var forbidden = passwords
            .Concat([email, userName, firstName, familyName, "masterKey"])
            .Concat(new[] { confirm, reset }.SelectMany(l => new[] { l.Token, Uri.EscapeDataString(l.Token), l.Url }))
            .Concat(mails.SelectMany(m => new[] { m.Text, m.HTML }));
        foreach (var secret in forbidden)
        {
            events.Should().NotContain(text => text.Contains(secret, StringComparison.OrdinalIgnoreCase), "no log may carry '{0}'", secret[..Math.Min(secret.Length, 40)]);
        }
    }

    internal static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be(code);
    }

    internal static async Task AssertSameAnswerAsync(HttpResponseMessage actual, HttpResponseMessage expected)
    {
        actual.StatusCode.Should().Be(expected.StatusCode);
        (await BodyWithoutTraceIdAsync(actual)).Should().Be(await BodyWithoutTraceIdAsync(expected));
    }

    // Every problem carries its own request's trace id; everything else must be identical.
    private static async Task<string> BodyWithoutTraceIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (body.Length == 0)
        {
            return body;
        }

        var json = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        json.Remove("traceId");
        return json.ToJsonString();
    }

    internal static TimeSpan AuthenticationIntervalPlus() => TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private async Task<HttpResponseMessage> PostRegistrationAsync(HttpClient browser, string email, string userName, string password = TestAccounts.Password)
    {
        await _factory.OpenFrontPageRegistrationAsync();
        return await browser.PostAsJsonAsync("/api/account/register", new { email, password, userName, firstName = "A", familyName = "B" }, Ct);
    }

    private Task<int> MailRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient, Ct));

    private async Task<(string Email, string UserName)> RegisterAsync(HttpClient browser, string prefix)
    {
        var email = Mailpit.Recipient(prefix);
        var userName = TestAccounts.NewUserName(prefix);
        await _factory.OpenFrontPageRegistrationAsync();
        var response = await browser.PostAsJsonAsync(
            "/api/account/register",
            new { email, password = TestAccounts.Password, userName, firstName = "Ada", familyName = "Lovelace" },
            Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        return (email, userName);
    }

    private Task<List<AuditLogEntry>> AuditAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.UserObjectType && e.ObjectId == userId.ToString())
            .OrderBy(e => e.OccurredOn)
            .ToListAsync(Ct));
}

public sealed class SqliteAccountTests(SqliteApiFactory factory) : AccountTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAccountTests(PostgresApiFactory factory) : AccountTests(factory), IClassFixture<PostgresApiFactory>;
