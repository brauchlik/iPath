using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// The generic OpenIdConnect sign-in through the real endpoints, with the fake "Oidc" scheme standing in for the
// round trip to the provider. The identity carries the claims the provider's handler gives (sub as the name
// identifier, the standard types for email and the names, email_verified under its own name).
public abstract class OidcSignInTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_VerifiedEmailMatchesAccount_LinksSignsInAndMails()
    {
        var account = await _factory.CreateAccountAsync("oidclink", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be("/cases");
        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct);
        me!.Account.Should().BeEquivalentTo(new { account.Id, ExternalLogins = new[] { LoginProviders.Oidc }, HasPassword = true });
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        // The mail names the provider as the person knows it (the configured display name), not the scheme.
        mail.Subject.Should().Be("A SSO login was linked to your iPath account");
    }

    // No account has the address: nothing is created until the person has chosen a user name, then complete signs in.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_NoMatch_RegisterPageAndCompletionSignsIn()
    {
        await _factory.OpenFrontPageRegistrationAsync();
        var email = Mailpit.Recipient("newoidc");
        var userName = TestAccounts.NewUserName("newoidc");
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(email, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc, returnUrl: "/welcome");

        callback.Headers.Location!.OriginalString.Should().Be("/account/register/oidc?returnUrl=%2Fwelcome");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
        var completed = await browser.PostAsJsonAsync("/api/account/oidc/complete", new { userName, firstName = "Grace", familyName = "Hopper" }, Ct);
        completed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var me = (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account;
        me.Should().BeEquivalentTo(new
        {
            UserName = userName,
            Email = email,
            HasPassword = false,
            ExternalLogins = new[] { LoginProviders.Oidc },
            Roles = new[] { Roles.User },
        });
        var user = await _factory.FindUserAsync(me.Id, Ct);
        user.Should().BeEquivalentTo(new { EmailConfirmed = true, CreatedBy = me.Id.ToString() });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_UnverifiedEmailMatchesAccount_RefusedAndNotLinked()
    {
        var account = await _factory.CreateAccountAsync("oidcunverified", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, verified: false, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc);

        response.Headers.Location!.OriginalString.Should().Be("/login?error=Account.EmailNotVerified");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginsAsync(account.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_BannedAccountByEmail_RefusedAndNotLinked()
    {
        var account = await _factory.CreateAccountAsync("oidcbanned", Ct);
        await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc);

        response.Headers.Location!.OriginalString.Should().Be("/login?error=Account.Banned");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LoginsAsync(account.Id)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("/\t/evil.example/")]
    [InlineData("/\r\n/evil.example/")]
    public async Task Oidc_ReturnUrlOffSite_RedirectsToTheRootInstead(string returnUrl)
    {
        var account = await _factory.CreateAccountAsync("oidcredirect", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(account.Email, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc, returnUrl);

        response.Headers.Location!.OriginalString.Should().Be("/");
    }

    // An external identity that another provider's handler wrote (a Google person at the Oidc routes) is no identity here:
    // it would otherwise create or link an account under the Google login with the Oidc registration page.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_ExternalCookieOfAnotherProvider_CompleteAnswers401AndCallbackRedirectsToTheSignInPage()
    {
        var email = Mailpit.Recipient("othercookie");
        using var browser = _factory.CreateBrowser();
        using var challenge = new HttpRequestMessage(HttpMethod.Get, "/api/account/google?returnUrl=%2Fcases");
        challenge.Headers.Add(FakeExternalIdentity.Header, FakeExternalIdentity.For(email).ToHeader());
        (await browser.SendAsync(challenge, Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);

        var complete = await browser.PostAsJsonAsync("/api/account/oidc/complete", new { userName = TestAccounts.NewUserName("othercookie") }, Ct);
        await AccountTests.AssertProblemAsync(complete, HttpStatusCode.Unauthorized, "Account.ExternalLoginMissing");
        var callback = await browser.GetAsync("/api/account/oidc/callback?returnUrl=%2Fcases", Ct);
        callback.Headers.Location!.OriginalString.Should().Be("/login?error=Account.ExternalLoginMissing");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // No log line, at any level, carries the address or the provider's key of the person signing in.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_SignInAndCompletion_NoLogEventCarriesTheEmailOrTheProviderKey()
    {
        await _factory.OpenFrontPageRegistrationAsync();
        var email = Mailpit.Recipient("oidclogs");
        var person = FakeExternalIdentity.For(email, provider: LoginProviders.Oidc);
        var logStart = _factory.Logs.Events.Count;
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(person, Ct, provider: LoginProviders.Oidc);
        callback.Headers.Location!.OriginalString.Should().StartWith("/account/register/oidc");
        (await browser.PostAsJsonAsync("/api/account/oidc/complete", new { userName = TestAccounts.NewUserName("oidclogs"), firstName = "Grace", familyName = "Hopper" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var events = _factory.Logs.Events.Skip(logStart).Select(LogCapture.FullText).ToList();
        events.Should().NotBeEmpty("the request logs were in the window, at Verbose");
        events.Should().NotContain(t => t.Contains(email, StringComparison.OrdinalIgnoreCase) || t.Contains(person.Subject, StringComparison.Ordinal));
    }

    // The provider not configured: the start answers 404 without naming the provider, and the providers list omits it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_NotConfigured_StartAnswers404AndTheProvidersListOmitsIt()
    {
        await using var plain = await UnconfiguredHostAsync();
        using var browser = plain.CreateBrowser();

        var response = await browser.GetAsync("/api/account/oidc", Ct);
        await AccountTests.AssertProblemAsync(response, HttpStatusCode.NotFound, "Account.ExternalProviderUnavailable");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("This sign-in is not configured.");

        var list = await browser.GetFromJsonAsync<List<ExternalProviderDto>>("/api/account/external-providers", Ct);
        list.Should().BeEquivalentTo(new[] { new ExternalProviderDto("google", "Google") });
    }

    // The sign-in page lists exactly the providers the host offers, with the display name from the configuration
    // (SSO when none is set).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProvidersList_ListsExactlyTheConfiguredProviders()
    {
        using var browser = _factory.CreateBrowser();

        var list = await browser.GetFromJsonAsync<List<ExternalProviderDto>>("/api/account/external-providers", Ct);

        list.Should().BeEquivalentTo(new[]
        {
            new ExternalProviderDto("google", "Google"),
            new ExternalProviderDto("oidc", "SSO"),
        });
    }

    public sealed record ExternalProviderDto(string Id, string DisplayName);

    protected abstract ApiFactory CreateUnconfiguredHost();

    private async Task<ApiFactory> UnconfiguredHostAsync()
    {
        var host = CreateUnconfiguredHost();
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        return host;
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
}

public sealed class SqliteOidcSignInTests(SqliteApiFactory factory) : OidcSignInTests(factory), IClassFixture<SqliteApiFactory>
{
    protected override ApiFactory CreateUnconfiguredHost() => new SqliteApiFactory { OidcScheme = false };
}

public sealed class PostgresOidcSignInTests(PostgresApiFactory factory) : OidcSignInTests(factory), IClassFixture<PostgresApiFactory>
{
    protected override ApiFactory CreateUnconfiguredHost() => new PostgresApiFactory { OidcScheme = false };
}
