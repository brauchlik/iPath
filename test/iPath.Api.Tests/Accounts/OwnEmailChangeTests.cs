using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace iPath.Api.Tests.Accounts;

// EMAIL3: a person changes their own address. The old address stays the sign-in address until the link to the new one is used; nothing is stored as
// pending (the link carries the new address and an Identity change-email token); a newer request, a password change and the switch itself end older links.
public abstract class OwnEmailChangeTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pending_DoesNotChangeTheSignIn_ConfirmingSwitchesIt_TheOldAddressGetsTheNotice()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-a", Ct);
        var newEmail = Mailpit.Recipient("own-a-new");

        (await RequestAsync(session, newEmail, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        // The old address hears of the request at once: no new address, no link, nothing changed yet.
        var requested = await _factory.ReceivedMailAsync(account.Email, 1, RequestedSubject, Ct);
        (requested.Text + requested.HTML).Should().NotContain(newEmail).And.NotContain("#userId=");
        var confirm = await _factory.ReceivedMailAsync(newEmail, 1, Ct);
        confirm.Subject.Should().Be("Confirm the new email address of your iPath account");
        var link = TestAccounts.LinkIn(confirm);
        link.Should().BeEquivalentTo(new { Page = "confirm-email", UserId = account.Id, Email = newEmail });

        // Nothing changed: the old address still signs in, the new one does not; this browser keeps its session (its cookie was renewed).
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var browser = _factory.CreateBrowser();
        (await browser.LoginAsync(newEmail, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var other = _factory.CreateBrowser();
        (await other.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The link works from a browser that is not signed in, and signs nobody in.
        using var phone = _factory.CreateBrowser();
        (await ConfirmAsync(phone, link)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await phone.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var stored = await _factory.FindUserAsync(account.Id, Ct);
        stored.Email.Should().Be(newEmail);
        stored.EmailConfirmed.Should().BeTrue();
        var notice = await _factory.ReceivedMailAsync(account.Email, 2, "Your iPath email address was changed", Ct);
        notice.Text.Should().NotContain(newEmail, "the notice does not name the new address");
        (await browser.LoginAsync(newEmail, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // The switch renewed the security stamp: the older sessions end, and the link works once.
        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await AccountTests.AssertProblemAsync(await ConfirmAsync(phone, link), HttpStatusCode.BadRequest, "Account.InvalidToken");

        // The audit names the request without any address (the requested one may be somebody else's); the switch is the event the admin change writes.
        var audit = await _factory.AuditOfAsync(account.Id, Ct);
        audit.Should().ContainSingle(e => e.Action == "EmailChangeRequested").Which.Payload.Should().Be("{}");
        audit.Should().ContainSingle(e => e.Action == "EmailChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WrongPassword_IsRefusedAndCountsTowardsTheLockout_NoMailGoes()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-w", Ct);
        var newEmail = Mailpit.Recipient("own-w-new");

        await AccountTests.AssertProblemAsync(await RequestAsync(session, newEmail, "Wrong-password-1!"), HttpStatusCode.BadRequest, "Account.PasswordMismatch");
        (await _factory.FindUserAsync(account.Id, Ct)).AccessFailedCount.Should().Be(1);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            _ = await RequestAsync(session, newEmail, "Wrong-password-1!");
        }

        // Locked out like a sign-in: even the right password is refused for now.
        await AccountTests.AssertProblemAsync(await RequestAsync(session, newEmail, account.Password), HttpStatusCode.Forbidden, "Account.LockedOut");
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == newEmail, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AccountWithoutAPassword_GetsTheSetAPasswordMessage_WithoutCountingAFailure()
    {
        var googleOnly = await _factory.CreateAccountAsync("own-g", Ct, password: null);
        using var browser = _factory.CreateBrowser();
        _ = await browser.ExternalSignInAsync(FakeExternalIdentity.For(googleOnly.Email), Ct);

        await AccountTests.AssertProblemAsync(await RequestAsync(browser, Mailpit.Recipient("own-g-new"), "anything-1A!"), HttpStatusCode.Conflict, "Account.NoPassword");
        (await _factory.FindUserAsync(googleOnly.Id, Ct)).AccessFailedCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TakenAddress_GetsTheSameAnswerAsAFreeOne_NoMailGoesAndNothingChanges_InvalidAndUnusableAddressesAreRefused()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-t", Ct);
        var owner = await _factory.CreateAccountAsync("own-t-owner", Ct);
        var named = await _factory.CreateAccountAsync("own-t-named", Ct);

        // An imported legacy user name may have the shape of an address (new ones may not).
        const string legacyName = "legacy.name@example.org";
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Users.Single(u => u.Id == named.Id);
                row.UserName = legacyName;
                row.NormalizedUserName = legacyName.ToUpperInvariant();
            },
            Ct);

        // Taken: indistinguishable from success (any spelling); no mail to the owner, no link to anybody.
        (await RequestAsync(session, owner.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await RequestAsync(session, owner.Email.ToUpperInvariant(), account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == owner.Email && m.TemplateName == "EmailChangedConfirm", Ct))).Should().Be(0);

        // The requester's old address got the same notice for both (so the notice tells nothing about the address asked for).
        _ = await _factory.ReceivedMailAsync(account.Email, 2, RequestedSubject, Ct);
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);

        await AccountTests.AssertProblemAsync(await RequestAsync(session, "not an address", account.Password), HttpStatusCode.BadRequest, "Account.InvalidEmail");
        await AccountTests.AssertProblemAsync(await RequestAsync(session, null, account.Password), HttpStatusCode.BadRequest, "Account.InvalidEmail");
        await AccountTests.AssertProblemAsync(await RequestAsync(session, account.Email.ToUpperInvariant(), account.Password), HttpStatusCode.BadRequest, "Account.EmailUnchanged");
        await AccountTests.AssertProblemAsync(await RequestAsync(session, legacyName, account.Password), HttpStatusCode.Conflict, "Account.EmailIsUserName");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ANewerRequest_ReplacesThePendingOne_AndAPasswordChangeEndsTheLink()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-r", Ct);
        var first = Mailpit.Recipient("own-r-first");
        var second = Mailpit.Recipient("own-r-second");
        using var anonymous = _factory.CreateBrowser();

        (await RequestAsync(session, first, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var firstLink = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(first, 1, Ct));
        (await RequestAsync(session, second, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var secondLink = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(second, 1, Ct));

        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, firstLink), HttpStatusCode.BadRequest, "Account.InvalidToken");

        // A password change ends the second link, too.
        (await session.PostAsJsonAsync("/api/account/password/change", new { CurrentPassword = account.Password, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, secondLink), HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);

        // A fresh request after that works.
        (await RequestAsync(session, second, TestAccounts.OtherPassword)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var third = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(second, 2, Ct));
        (await ConfirmAsync(anonymous, third)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(second);
    }

    // Opening the link in a browser that is signed in as somebody else changes only the account the link names, and signs nobody in or out of the other one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConfirmingWhileSignedInAsAnotherAccount_ChangesOnlyTheAccountInTheLink()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-s", Ct);
        var (bystander, other) = await _factory.SignedInClientAsync("own-s-other", Ct);
        var newEmail = Mailpit.Recipient("own-s-new");
        (await RequestAsync(session, newEmail, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(newEmail, 1, Ct));

        (await ConfirmAsync(bystander, link)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(newEmail);
        (await _factory.FindUserAsync(other.Id, Ct)).Email.Should().Be(other.Email);
        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        var me = await bystander.GetAsync("/api/account/me", Ct);
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        (await me.Content.ReadAsStringAsync(Ct)).Should().Contain(other.Email).And.NotContain(newEmail);
    }

    // Asking renews the security stamp: the account's other browsers end within the revalidation interval, the one that asked stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Request_EndsTheOtherSessionsOfTheAccount_ButNotTheOneThatAsked()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-o", Ct);
        using var other = _factory.CreateBrowser();
        (await other.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RequestAsync(session, Mailpit.Recipient("own-o-new"), account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await other.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The per-address mail cap treats spellings of one address as one address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TheMailCap_CountsSpellingsOfOneAddressTogether()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-c", Ct);
        var target = Mailpit.Recipient("own-c-new");

        foreach (var spelling in new[] { target, target.ToUpperInvariant(), $" {target}", target.ToUpperInvariant() })
        {
            (await RequestAsync(session, spelling, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient.ToUpper() == target.ToUpper() && m.TemplateName == "EmailChangedConfirm", Ct)))
            .Should().Be(3, "the fourth try within the hour is over the cap of three");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForeignOrDamagedLinks_AreRefusedWithOneAnswer_AndChangeNothing()
    {
        var (session, account) = await _factory.SignedInClientAsync("own-f", Ct);
        var (_, stranger) = await _factory.SignedInClientAsync("own-f-other", Ct);
        var newEmail = Mailpit.Recipient("own-f-new");
        using var anonymous = _factory.CreateBrowser();
        (await RequestAsync(session, newEmail, account.Password)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(newEmail, 1, Ct));

        // Another address with this token, another account with it, a damaged token, no token, no address, the ordinary confirm route.
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link with { Email = Mailpit.Recipient("own-f-other-address") }), HttpStatusCode.BadRequest, "Account.InvalidToken");
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link with { UserId = stranger.Id }), HttpStatusCode.BadRequest, "Account.InvalidToken");
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link with { Token = link.Token[..^4] + "AAAA" }), HttpStatusCode.BadRequest, "Account.InvalidToken");
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link with { Token = "" }), HttpStatusCode.BadRequest, "Account.InvalidToken");
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link with { Email = null }), HttpStatusCode.BadRequest, "Account.InvalidToken");
        await AccountTests.AssertProblemAsync(
            await anonymous.PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct),
            HttpStatusCode.BadRequest,
            "Account.InvalidToken");
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);

        // The address was taken meanwhile: the same answer, nothing changes.
        var thief = await _factory.CreateAccountAsync("own-f-thief", Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Users.Single(u => u.Id == thief.Id);
                row.Email = newEmail;
                row.NormalizedEmail = newEmail.ToUpperInvariant();
            },
            Ct);
        await AccountTests.AssertProblemAsync(await ConfirmAsync(anonymous, link), HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.FindUserAsync(account.Id, Ct)).Email.Should().Be(account.Email);
    }

    // Identity's tokens run on the real clock, so the expiry itself cannot be shown with the test clock. What this pins: the change-email link is made by the same
    // provider as the confirm and reset links, so it has their lifetime (and it changes when theirs does).
    [Fact(Timeout = TestTimeouts.Flow)]
    public void TheLinkHasTheLifetimeOfTheOtherAccountLinks()
    {
        var tokens = _factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value.Tokens;

        tokens.ChangeEmailTokenProvider.Should().Be(tokens.EmailConfirmationTokenProvider).And.Be(tokens.PasswordResetTokenProvider);
    }

    private const string RequestedSubject = "Someone asked to change the email address of your iPath account";

    private Task<HttpResponseMessage> RequestAsync(HttpClient client, string? newEmail, string? currentPassword) =>
        client.PostAsJsonAsync("/api/account/email/change", new { newEmail, currentPassword }, Ct);

    private Task<HttpResponseMessage> ConfirmAsync(HttpClient client, MailLink link) =>
        client.PostAsJsonAsync("/api/account/email/confirm", new { link.UserId, link.Email, link.Token }, Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteOwnEmailChangeTests(SqliteApiFactory factory) : OwnEmailChangeTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresOwnEmailChangeTests(PostgresApiFactory factory) : OwnEmailChangeTests(factory), IClassFixture<PostgresApiFactory>;
