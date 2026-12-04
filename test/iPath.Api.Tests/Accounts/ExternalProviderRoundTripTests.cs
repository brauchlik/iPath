using System.Net;
using System.Web;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;

namespace iPath.Api.Tests.Accounts;

// The real handlers of the two external providers (Google's OAuth handler and the OpenID Connect one), not the fake:
// the start is real, the provider is not (the OpenID Connect metadata is a fixed one, so no network is used). What the
// callback does when the round trip is cancelled or broken, and what the handlers write to the logs.
public abstract class ExternalProviderRoundTripTests(ApiFactory factory)
{
    private const string FailedRedirect = "/login?error=Account.ExternalLoginMissing";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Providers => new() { "oidc", "google" };

    // The person says no at the provider: error=access_denied with the state the start gave.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Providers))]
    public async Task Callback_ProviderAnswersAccessDenied_RedirectsToTheSignInPageWithTheCode(string provider)
    {
        using var browser = _factory.CreateBrowser();
        var state = await StartAsync(browser, provider);

        var response = await browser.GetAsync($"/api/account/{provider}/signin?error=access_denied&state={Uri.EscapeDataString(state)}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be(FailedRedirect);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Providers))]
    public async Task Callback_TamperedState_RedirectsToTheSignInPage(string provider)
    {
        using var browser = _factory.CreateBrowser();
        var state = await StartAsync(browser, provider);

        var response = await browser.GetAsync($"/api/account/{provider}/signin?code=anything&state={Uri.EscapeDataString(state[..^4] + "AAAA")}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be(FailedRedirect);
    }

    // A callback in a browser that never started the sign-in has no correlation cookie.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Providers))]
    public async Task Callback_NoCorrelationCookie_RedirectsToTheSignInPage(string provider)
    {
        string state;
        using (var starter = _factory.CreateBrowser())
        {
            state = await StartAsync(starter, provider);
        }

        using var stranger = _factory.CreateBrowser();
        var response = await stranger.GetAsync($"/api/account/{provider}/signin?error=access_denied&state={Uri.EscapeDataString(state)}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be(FailedRedirect);
    }

    // The handlers' verbose logs carry the callback's message: the one-time code must not reach any sink, whatever the
    // configured level (Program pins the two namespaces at Information).
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Providers))]
    public async Task Callback_AtVerboseLevel_NoLogEventCarriesTheCodeOrState(string provider)
    {
        const string code = "one-time-code-4f9c2a7e";
        var logStart = _factory.Logs.Events.Count;
        using var browser = _factory.CreateBrowser();
        var state = await StartAsync(browser, provider);

        var response = await browser.GetAsync($"/api/account/{provider}/signin?code={code}&state={Uri.EscapeDataString(state)}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var events = _factory.Logs.Events.Skip(logStart).ToList();
        events.Should().NotBeEmpty("the request logs were in the window, at Verbose");
        events.Select(LogCapture.FullText).Should().NotContain(t => t.Contains(code, StringComparison.Ordinal) || t.Contains(state, StringComparison.Ordinal));
    }

    // The start: a redirect to the provider, with the state; the correlation cookie stays in the browser.
    private async Task<string> StartAsync(HttpClient browser, string provider)
    {
        var start = await browser.GetAsync($"/api/account/{provider}?returnUrl=%2Fcases", Ct);
        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = start.Headers.Location!;
        location.Host.Should().Be(provider == "oidc" ? "idp.example.org" : "accounts.google.com");
        var state = HttpUtility.ParseQueryString(location.Query)["state"];
        state.Should().NotBeNullOrEmpty();
        return state!;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteExternalProviderRoundTripTests(SqliteExternalProviderRoundTripTests.Factory factory)
    : ExternalProviderRoundTripTests(factory), IClassFixture<SqliteExternalProviderRoundTripTests.Factory>
{
    public sealed class Factory : ApiFactory
    {
        public Factory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            GoogleClientId = "test-client-id";
            OidcAuthority = "https://idp.example.org";
        }
    }
}

public sealed class PostgresExternalProviderRoundTripTests(PostgresExternalProviderRoundTripTests.Factory factory)
    : ExternalProviderRoundTripTests(factory), IClassFixture<PostgresExternalProviderRoundTripTests.Factory>
{
    public sealed class Factory : ApiFactory
    {
        public Factory()
            : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
        {
            GoogleClientId = "test-client-id";
            OidcAuthority = "https://idp.example.org";
        }
    }
}
