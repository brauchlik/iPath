using System.Net;
using System.Net.Http.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Security;

// The cookie rules of Q29: status codes instead of redirects, CSRF, revalidation.
public abstract class CookieTests(ApiFactory factory)
{
    private const string ForeignOrigin = "https://evil.example";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Api_Anonymous_Returns401ProblemNotARedirect()
    {
        using var browser = _factory.CreateBrowser();

        var response = await browser.GetAsync("/api/account/me", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Location.Should().BeNull();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    // The role is checked by the handler's authorizer (A5); the endpoint only requires a login.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Roles.Developer, HttpStatusCode.OK)]
    [InlineData(Roles.Admin, HttpStatusCode.Forbidden)]
    [InlineData(Roles.User, HttpStatusCode.Forbidden)]
    public async Task MailQueue_ByRole_OnlyDeveloperAllowedAndNoRedirect(string role, HttpStatusCode expected)
    {
        var (browser, _) = await _factory.SignedInClientAsync("queue", Ct, role == Roles.User ? [] : [role]);

        var response = await browser.GetAsync("/api/mail/queue", Ct);

        response.StatusCode.Should().Be(expected);
        response.Headers.Location.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_Succeeds_CookieIsHostPrefixedSecureHttpOnlyAndLax()
    {
        var account = await _factory.CreateAccountAsync("cookie", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(account.Email, account.Password, Ct);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthenticationSetup.CookieName + "=", StringComparison.Ordinal));
        cookie.Should().ContainAll("secure", "httponly", "samesite=lax", "path=/");
        cookie.Should().NotContain("domain=", "a __Host- cookie has no domain");
    }

    // Behind nginx the app may see plain http; the cookie is Secure regardless.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_OverPlainHttp_CookieIsStillSecure()
    {
        var account = await _factory.CreateAccountAsync("plainhttp", Ct);
        using var browser = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://localhost"),
            AllowAutoRedirect = false,
        });

        var response = await browser.LoginAsync(account.Email, account.Password, Ct);

        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthenticationSetup.CookieName + "=", StringComparison.Ordinal))
            .Should().Contain("secure");
    }

    // The plain-http test above passes on the public scheme too; this pins the policy itself, for a public base URL
    // that is http (development) or a proxy that forgets X-Forwarded-Proto.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Identity.Application")]
    [InlineData("Identity.External")]
    public void Cookies_SecurePolicy_IsAlways(string scheme)
    {
        var options = _factory.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>()
            .Get(scheme);

        options.Cookie.SecurePolicy.Should().Be(Microsoft.AspNetCore.Http.CookieSecurePolicy.Always);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Login_RememberMe_DecidesWhetherTheCookieIsPersistent(bool rememberMe, bool persistent)
    {
        var account = await _factory.CreateAccountAsync("rememberlogin", Ct);
        using var browser = _factory.CreateBrowser();

        var response = await browser.PostAsJsonAsync("/api/account/login", new { identifier = account.Email, account.Password, rememberMe }, Ct);

        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AuthenticationSetup.CookieName + "=", StringComparison.Ordinal))
            .Contains("expires=", StringComparison.OrdinalIgnoreCase).Should().Be(persistent);
    }

    // Only App:PublicBaseUrl's origin counts: not the request's own host (a client chooses it), not the same host over
    // http, not a look-alike host, not the "null" origin of sandboxed frames.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(ForeignOrigin)]
    [InlineData("https://localhost")]
    [InlineData("http://ipath.example.test")]
    [InlineData("https://ipath.example.test.evil.example")]
    [InlineData("https://ipath.example.test:8443")]
    [InlineData("null")]
    public async Task CrossOriginPut_SignedIn_Refused403AndNothingChanged(string origin)
    {
        var (browser, account) = await _factory.SignedInClientAsync("csrf", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/account/profile")
        {
            Content = JsonContent.Create(new { FirstName = "Forged", FamilyName = "Forged" }),
        };
        request.Headers.Add("Origin", origin);

        var response = await browser.SendAsync(request, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Request.CrossOrigin");
        (await ProfileAsync(account.Id)).FirstName.Should().Be("Test");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CrossOriginLogin_Refused403WithoutCookie()
    {
        var account = await _factory.CreateAccountAsync("logincsrf", Ct);
        using var browser = _factory.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new { identifier = account.Email, account.Password }),
        };
        request.Headers.Add("Origin", ForeignOrigin);

        var response = await browser.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://ipath.example.test")]
    [InlineData("HTTPS://IPATH.EXAMPLE.TEST")]
    public async Task SameOriginPut_FromThePublicOrigin_Allowed(string origin)
    {
        var (browser, account) = await _factory.SignedInClientAsync("sameorigin", Ct);
        var version = (await browser.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/account/profile", Ct))!["version"]!.GetValue<string>();
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/account/profile")
        {
            Content = JsonContent.Create(new { FirstName = "Mine", FamilyName = "Mine", version }),
        };
        request.Headers.Add("Origin", origin);

        var response = await browser.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ProfileAsync(account.Id)).FirstName.Should().Be("Mine");
    }

    // A new security stamp (role change, password change elsewhere) ends the old session: at once for a call that asks the authorizer
    // (FX1: it compares the cookie's stamp with the account's), at the latest at the next validation interval (2 minutes) for the rest.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SecurityStampChanged_OldCookieRejectedAtOnceByTheAuthorizer_AndAfterTheInterval()
    {
        var (browser, account) = await _factory.SignedInClientAsync("stamp", Ct);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            (await users.UpdateSecurityStampAsync((await users.FindByIdAsync(account.Id.ToString()))!)).Succeeded.Should().BeTrue();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(Ct);
        }

        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the authorizer does not wait for the validation interval");
        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());

        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // A ban (A5) or the legacy cleanup (A4) ends a running session at the next check even without a new stamp.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(AccountStatus.Banned)]
    [InlineData(AccountStatus.Disabled)]
    public async Task AccountBlocked_SessionEndsOnceTheIntervalHasPassed(AccountStatus status)
    {
        var (browser, account) = await _factory.SignedInClientAsync("blockedsession", Ct);
        await _factory.SetStatusAsync(account.Id, status, Ct);

        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());

        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private Task<UserProfile> ProfileAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().SingleAsync(p => p.Id == id, Ct));
}

public sealed class SqliteCookieTests(SqliteApiFactory factory) : CookieTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCookieTests(PostgresApiFactory factory) : CookieTests(factory), IClassFixture<PostgresApiFactory>;
