using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// Google sign-in through the real endpoints, with the fake "Google" scheme standing in for the round trip to Google.
public abstract class GoogleSignInTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_VerifiedEmailMatchesAccount_LinksSignsInMailsAndAudits()
    {
        var account = await _factory.CreateAccountAsync("link", Ct);
        using var browser = _factory.CreateBrowser();
        var now = _factory.Time.GetUtcNow();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email.ToUpperInvariant()), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be("/cases");
        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct);
        me!.Account.Should().BeEquivalentTo(new { account.Id, ExternalLogins = new[] { LoginProviders.Google }, HasPassword = true });
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("A Google login was linked to your iPath account");
        (await AuditAsync(account.Id)).Should().ContainSingle(e => e.Action == "ExternalLoginLinked")
            .Which.Should().BeEquivalentTo(new { OccurredOn = now, Payload = "{\"Provider\":\"Google\"}", UserId = account.Id.ToString() });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_LinkedLogin_SignsInAgainWithoutLinkingAgain()
    {
        var account = await _factory.CreateAccountAsync("relink", Ct);
        var person = FakeExternalIdentity.For(account.Email);
        using (var first = _factory.CreateBrowser())
        {
            await first.ExternalSignInAsync(person, Ct);
        }

        await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(person with { Email = Mailpit.Recipient("changed") }, Ct);

        response.Headers.Location!.OriginalString.Should().Be("/cases");
        (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Id.Should().Be(account.Id);
        (await AuditAsync(account.Id)).Count(e => e.Action == "ExternalLoginLinked").Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_UnverifiedEmailMatchesAccount_RefusedAndNotLinked()
    {
        var account = await _factory.CreateAccountAsync("unverified", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, verified: false), Ct);

        response.Headers.Location!.OriginalString.Should().Be("/login?error=Account.EmailNotVerified");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginsAsync(account.Id)).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(0);
    }

    // No account has the address: nothing is created until the person has chosen a user name.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_NoMatch_CompletionCreatesConfirmedAccountWithoutPassword()
    {
        await _factory.OpenFrontPageRegistrationAsync();
        var email = Mailpit.Recipient("newgoogle");
        var userName = TestAccounts.NewUserName("newgoogle");
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct, returnUrl: "/welcome");

        callback.Headers.Location!.OriginalString.Should().Be("/account/register/google?returnUrl=%2Fwelcome");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
        var completed = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName, firstName = "Grace", familyName = "Hopper" }, Ct);
        completed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var me = (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account;
        me.Should().BeEquivalentTo(new
        {
            UserName = userName,
            Email = email,
            HasPassword = false,
            ExternalLogins = new[] { LoginProviders.Google },
            Roles = new[] { Roles.User },
        });
        (await _factory.FindUserAsync(me.Id, Ct)).Should().BeEquivalentTo(new { EmailConfirmed = true, CreatedBy = me.Id.ToString() });
        (await browser.GetFromJsonAsync<ProfileDto>("/api/account/profile", Ct))
            .Should().BeEquivalentTo(new { FirstName = "Grace", FamilyName = "Hopper" });
        (await AuditAsync(me.Id)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { Payload = "{\"Method\":\"Google\"}", UserId = me.Id.ToString() }, "Google proved the account");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_CompleteWithUserNameWithAt_Returns400AndCreatesNothing()
    {
        await _factory.OpenFrontPageRegistrationAsync();
        var email = Mailpit.Recipient("atgoogle");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct, returnUrl: "/welcome");

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = email }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.UserNameContainsAt");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_CompleteWithoutGoogleSignIn_Returns401()
    {
        using var browser = _factory.CreateBrowser();

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("nogoogle") }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Account.ExternalLoginMissing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_BannedAccountByEmail_RefusedAndNotLinked()
    {
        var account = await _factory.CreateAccountAsync("bannedgoogle", Ct);
        await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct);

        response.Headers.Location!.OriginalString.Should().Be("/login?error=Account.Banned");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginsAsync(account.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_BannedAccountAlreadyLinked_Refused()
    {
        var account = await _factory.CreateAccountAsync("bannedlinked", Ct);
        var person = FakeExternalIdentity.For(account.Email);
        using (var first = _factory.CreateBrowser())
        {
            await first.ExternalSignInAsync(person, Ct);
        }

        await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(person, Ct);

        response.Headers.Location!.OriginalString.Should().Be("/login?error=Account.Banned");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Someone registered the owner's address without confirming it. Google proves who owns it: the account is linked and
    // confirmed, and the unproven password is gone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_UnconfirmedAccountMatches_LinkedConfirmedAndItsPasswordRemoved()
    {
        var account = await _factory.CreateAccountAsync("squatted", Ct, confirmed: false);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct);

        response.Headers.Location!.OriginalString.Should().Be("/cases");
        var user = await _factory.FindUserAsync(account.Id, Ct);
        user.Should().BeEquivalentTo(new { EmailConfirmed = true, PasswordHash = (string?)null });
        (await _factory.CreateBrowser().LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await AuditAsync(account.Id)).Select(e => e.Action).Should().Contain(["EmailConfirmed", "ExternalLoginLinked"]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("/\t/evil.example/")]
    [InlineData("/\t\\evil.example/")]
    [InlineData("/\r\n/evil.example/")]
    [InlineData("\t//evil.example/")]
    public async Task Google_ReturnUrlOffSite_RedirectsToTheRootInstead(string returnUrl)
    {
        var account = await _factory.CreateAccountAsync("redirect", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email), Ct, returnUrl: returnUrl);

        response.Headers.Location!.OriginalString.Should().Be("/");
    }

    // The same persistence rule as the password login: "remember me" makes the cookie outlive the browser session.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Google_RememberMe_DecidesWhetherTheCookieIsPersistent(bool rememberMe, bool persistent)
    {
        var account = await _factory.CreateAccountAsync("remember", Ct);
        using var browser = _factory.CreateBrowser();
        using var challenge = new HttpRequestMessage(HttpMethod.Get, $"/api/account/google?returnUrl=%2F&rememberMe={rememberMe}");
        challenge.Headers.Add(FakeExternalIdentity.Header, FakeExternalIdentity.For(account.Email).ToHeader());
        var toCallback = await browser.SendAsync(challenge, Ct);

        var callback = await browser.GetAsync(toCallback.Headers.Location, Ct);

        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-iPath=", StringComparison.Ordinal));
        cookie.Contains("expires=", StringComparison.OrdinalIgnoreCase).Should().Be(persistent);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private async Task<IList<UserLoginInfo>> LoginsAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return await users.GetLoginsAsync((await users.FindByIdAsync(userId.ToString()))!);
    }

    private Task<List<Domain.Audit.AuditLogEntry>> AuditAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.UserObjectType && e.ObjectId == userId.ToString())
            .OrderBy(e => e.OccurredOn)
            .ToListAsync(Ct));
}

public sealed class SqliteGoogleSignInTests(SqliteApiFactory factory) : GoogleSignInTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGoogleSignInTests(PostgresApiFactory factory) : GoogleSignInTests(factory), IClassFixture<PostgresApiFactory>;

// Google's real handler, configured as the host configures it: the email_verified flag of Google's user info (a JSON
// boolean) must arrive as the claim the callback reads, or every Google sign-in would count as unverified.
public sealed class GoogleOptionsTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void ConfigureGoogle_UserInfoEmailVerified_BecomesTheClaimTheCallbackReads(bool emailVerified, bool expected)
    {
        var options = new GoogleOptions();
        AuthenticationSetup.ConfigureGoogle(options, "client", "secret");
        using var userInfo = JsonDocument.Parse(JsonSerializer.Serialize(new { sub = "1", email = "a@example.test", email_verified = emailVerified }));
        var identity = new ClaimsIdentity();

        foreach (var action in options.ClaimActions)
        {
            action.Run(userInfo.RootElement, identity, "Google");
        }

        (bool.TryParse(identity.FindFirst(ExternalClaims.EmailVerified)?.Value, out var verified) && verified).Should().Be(expected);
        options.SignInScheme.Should().Be(IdentityConstants.ExternalScheme);
    }
}
