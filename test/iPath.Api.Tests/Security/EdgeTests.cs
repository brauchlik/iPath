using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;

namespace iPath.Api.Tests.Security;

// The edge of the app, on one SQLite host with a real limit: the rate limiter, the trusted proxy and Google's real
// handler. The provider makes no difference to any of them.
public sealed class EdgeTests(EdgeTests.EdgeApiFactory factory) : IClassFixture<EdgeTests.EdgeApiFactory>
{
    private const int Permits = 3;
    private const string Proxy = "10.0.0.1";

    private static int _nextClient;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/api/account/login")]
    [InlineData("/api/account/register")]
    [InlineData("/api/account/password/forgot")]
    [InlineData("/api/account/password/reset")]
    [InlineData("/api/account/password/change")]
    [InlineData("/api/account/confirm-email/resend")]
    public async Task AccountEndpoint_MoreRequestsThanTheLimit_Returns429Problem(string path)
    {
        factory.SkipIfUnavailable();
        var client = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            (await PostAsync(path, client)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        var response = await PostAsync(path, client);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    // R31: "forgot password" has its own budget per client address, apart from the account endpoints' (lesson S1 m5 / CT1 m1): using up either
    // leaves the other open.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_OwnBudget_NotSharedWithTheOtherAccountEndpoints()
    {
        factory.SkipIfUnavailable();
        var client = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            (await PostAsync("/api/account/password/forgot", client)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        (await PostAsync("/api/account/password/forgot", client)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await PostAsync("/api/account/password/reset", client)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        (await PostAsync("/api/account/confirm-email/resend", client)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);

        var other = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/confirm-email/resend", other);
        }

        (await PostAsync("/api/account/password/forgot", other)).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
    }

    // Finding 2 (shown by the reviewer): the budget belongs to the endpoint, not to one spelling of its path.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/api/account/LOGIN")]
    [InlineData("/api/account/login/")]
    [InlineData("/API/Account/Login/")]
    public async Task Login_LimitUsedUp_OtherSpellingOfThePathAlsoRefused(string variant)
    {
        factory.SkipIfUnavailable();
        var client = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/login", client);
        }

        (await PostAsync(variant, client)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    // A6: applying to join is limited like the other account actions: per client and endpoint, in every spelling of the
    // path and the community id.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_MoreRequestsThanTheLimit_Returns429InEverySpelling()
    {
        factory.SkipIfUnavailable();
        var community = await factory.CreateCommunityAsync(Ct, "Edge", acceptsRegistrations: true);
        var account = await factory.CreateAccountAsync("edgeapply", Ct);
        var (peer, other) = (NextClient(), NextClient());
        using var browser = factory.CreateBrowser();
        using (var login = Request(HttpMethod.Post, "/api/account/login", peer, new { identifier = account.Email, account.Password }))
        {
            (await browser.SendAsync(login, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            using var apply = Request(HttpMethod.Post, $"/api/communities/{community.Id}/applications", peer, new { });
            answers.Add((await browser.SendAsync(apply, Ct)).StatusCode);
        }

        using var variant = Request(HttpMethod.Post, $"/API/Communities/{community.Id.ToString().ToUpperInvariant()}/Applications/", peer, new { });
        using var fromOther = Request(HttpMethod.Post, $"/api/communities/{community.Id}/applications", other, new { });

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.OK, Permits), HttpStatusCode.TooManyRequests]);
        (await browser.SendAsync(variant, Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await browser.SendAsync(fromOther, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "another client has a budget of its own");
    }

    // A7: the limit is per client and endpoint, never per identifier, so attempts by user name spend the budget that
    // a sign-in by email then lacks. (That is what it proves: the limiter never looks at the identifier.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_AttemptsByUserName_SpendTheClientsBudgetForEveryIdentifier()
    {
        factory.SkipIfUnavailable();
        var account = await factory.CreateAccountAsync("edgename", Ct);
        var client = NextClient();
        using var browser = factory.CreateBrowser();
        for (var i = 0; i < Permits; i++)
        {
            using var byName = Request(HttpMethod.Post, "/api/account/login", client, new { identifier = account.UserName, password = "Wrong-password-1" });
            (await browser.SendAsync(byName, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using var byEmail = Request(HttpMethod.Post, "/api/account/login", client, new { identifier = account.Email, account.Password });
        (await browser.SendAsync(byEmail, Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_LimitUsedUpByOneClient_AnotherClientStillAnswered()
    {
        factory.SkipIfUnavailable();
        var (first, second) = (NextClient(), NextClient());
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/login", first);
        }

        (await PostAsync("/api/account/login", first)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await PostAsync("/api/account/login", second)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OneEndpointLimitUsedUp_OtherAccountEndpointsStillAnswer()
    {
        factory.SkipIfUnavailable();
        var client = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/google/complete", client);
        }

        (await PostAsync("/api/account/google/complete", client)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        using var request = Request(HttpMethod.Post, "/api/account/confirm-email", client, new { UserId = Guid.NewGuid(), Token = "x" });
        await AccountTests.AssertProblemAsync(await SendAsync(request), HttpStatusCode.BadRequest, "Account.InvalidToken");
    }

    // Through the trusted proxy each client is the address the proxy names, so two clients behind it have two budgets.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_ThroughTrustedProxy_EachForwardedClientHasItsOwnBudget()
    {
        factory.SkipIfUnavailable();
        var (first, second) = (NextClient(), NextClient());
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/login", Proxy, forwardedFor: first);
        }

        (await PostAsync("/api/account/login", Proxy, forwardedFor: first)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await PostAsync("/api/account/login", Proxy, forwardedFor: second)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // From anyone else X-Forwarded-For is ignored: a client cannot buy a new budget by naming a new address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_UntrustedPeerForgingForwardedFor_StillOneBudget()
    {
        factory.SkipIfUnavailable();
        var peer = NextClient();
        for (var i = 0; i < Permits; i++)
        {
            await PostAsync("/api/account/login", peer, forwardedFor: NextClient());
        }

        (await PostAsync("/api/account/login", peer, forwardedFor: NextClient())).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    // Google's real handler builds its callback from the request; it must be the public https address whatever host
    // or scheme the request (or a proxy) claims.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Proxy)]
    [InlineData("192.0.2.77")]
    [InlineData(null)]
    public async Task GoogleChallenge_AnyRequestHostOrScheme_CallbackIsThePublicHttpsAddress(string? peer)
    {
        factory.SkipIfUnavailable();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/google?returnUrl=%2F");
        if (peer is not null)
        {
            request.Headers.Add(TestPeerStartupFilter.Header, peer);
            request.Headers.Add("X-Forwarded-Proto", "http");
            request.Headers.Add("X-Forwarded-Host", "evil.example");
            request.Headers.Host = "evil.example";
        }

        var response = await SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = response.Headers.Location!.ToString();
        location.Should().StartWith("https://accounts.google.com/");
        Uri.UnescapeDataString(location).Should().Contain("redirect_uri=https://ipath.example.test/api/account/google/signin&");
    }

    private static string NextClient() => $"198.51.100.{Interlocked.Increment(ref _nextClient)}";

    private static HttpRequestMessage Request(HttpMethod method, string path, string peer, object body)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(TestPeerStartupFilter.Header, peer);
        return request;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, string peer, string? forwardedFor = null)
    {
        using var request = Request(HttpMethod.Post, path, peer, new { });
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        using var browser = factory.CreateBrowser();
        return await browser.SendAsync(request, Ct);
    }

    public sealed class EdgeApiFactory : ApiFactory
    {
        public EdgeApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            RateLimitPermits = Permits;
            PasswordForgotPermits = Permits;
            TrustedProxy = Proxy;
            GoogleClientId = "test-client-id";
        }
    }
}
