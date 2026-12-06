using System.Net;
using System.Net.Http.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Host;

// DEP1: the host as it runs on a server (ASPNETCORE_ENVIRONMENT=Production, a built UI in wwwroot): the production
// hardening points and the single-page-app hosting. Sqlite; the setup under test does not depend on the provider.
public sealed class ProductionApiFactory() : ApiFactory(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
{
    public const string IndexHtml = "<!doctype html><html><head><title>iPath</title></head><body><div id=\"app\"></div></body></html>";
    public const string AssetPath = "/assets/index-abc123.js";
    public const string AssetBody = "console.log('built asset');";
    public const string BuildId = "abc1234-xyz";
    public const string NoticesPath = "/third-party-notices.txt";
    public const string NoticesBody = "Third-party notices\n\u00a9 Example authors \u2013 MIT licence";

    private readonly string _webRoot = CreateWebRoot();

    protected override string EnvironmentName => "Production";

    protected override string? WebRoot => _webRoot;

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Directory.Delete(_webRoot, recursive: true);
    }

    private static string CreateWebRoot()
    {
        var root = Directory.CreateTempSubdirectory("ipath-wwwroot-").FullName;
        File.WriteAllText(Path.Combine(root, "index.html"), IndexHtml);
        Directory.CreateDirectory(Path.Combine(root, "assets"));
        File.WriteAllText(Path.Combine(root, "assets", "index-abc123.js"), AssetBody);
        File.WriteAllText(Path.Combine(root, "assets", "index-abc123.js.map"), "secret-content");
        File.WriteAllText(Path.Combine(root, NoticesPath.TrimStart('/')), NoticesBody);
        File.WriteAllText(Path.Combine(root, "build-id.txt"), BuildId + "\n");
        File.WriteAllText(Path.Combine(root, "data.xyz"), "secret-content");
        File.WriteAllText(Path.Combine(root, ".env"), "secret-content");
        return root;
    }
}

// Real rate limits; a host of its own, so no other test spends its budget.
public sealed class ProductionRateLimitApiFactory : ApiFactory
{
    public ProductionRateLimitApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) => RateLimitPermits = 3;

    protected override string EnvironmentName => "Production";
}

// The developer tools switched on (Hosting:EnableDevTools).
public sealed class ProductionTunedApiFactory : ApiFactory
{
    public ProductionTunedApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
        ExtraSettings = new Dictionary<string, string> { ["Hosting:EnableDevTools"] = "true" };
    }

    protected override string EnvironmentName => "Production";
}

public sealed class ProductionHostTests(ProductionApiFactory factory) : IClassFixture<ProductionApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Anonymous() => factory.CreateBrowser();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Health_Production_ReturnsHealthyAndNothingElse()
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync("/health", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(Ct))!;
        answer.Keys.Should().BeEquivalentTo("status", "version");
        answer["status"].Should().Be("Healthy");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/")]
    [InlineData("/health")]
    [InlineData("/api/account/password-rules")]
    public async Task Responses_Production_CarrySecurityHeaders(string path)
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync(path, Ct);

        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
        response.Headers.GetValues("Referrer-Policy").Should().Equal("strict-origin-when-cross-origin");
        response.Headers.GetValues("Permissions-Policy").Single().Should().Be("camera=(), microphone=(self), geolocation=(), payment=()");
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        csp.Should().Contain("default-src 'self'").And.Contain("frame-ancestors 'none'").And.Contain("object-src 'none'");
        csp.Should().NotContain("unsafe-eval").And.NotContain("script-src 'self' 'unsafe-inline'");
        response.Headers.GetValues("Strict-Transport-Security").Single().Should().Contain("max-age=");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenApi_Production_NotServedEvenToAnAdmin()
    {
        factory.SkipIfUnavailable();
        var (client, _) = await factory.SignedInClientAsync("prod-openapi", Ct, Roles.Admin);

        var response = await client.GetAsync("/openapi/v1.json", Ct);

        response.Content.Headers.ContentType?.MediaType.Should().NotBe("application/json");
        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeveloperTools_Production_NotMapped()
    {
        factory.SkipIfUnavailable();
        var (client, _) = await factory.SignedInClientAsync("prod-dev", Ct, Roles.Admin, Roles.Developer);

        var response = await client.GetAsync("/api/dev/legacy-import/groups", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SessionCookie_Production_IsSecureHttpOnlyAndLax()
    {
        factory.SkipIfUnavailable();
        var account = await factory.CreateAccountAsync("prod-cookie", Ct);

        var response = await Anonymous().LoginAsync(account.Email, account.Password, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-", StringComparison.Ordinal));
        cookie.ToLowerInvariant().Should().Contain("secure").And.Contain("httponly").And.Contain("samesite=lax").And.Contain("path=/");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cors_ForeignOrigin_GetsNoAllowOriginHeaderAndNoPreflightAnswer()
    {
        factory.SkipIfUnavailable();
        var client = Anonymous();

        var simple = new HttpRequestMessage(HttpMethod.Get, "/api/account/password-rules");
        simple.Headers.Add("Origin", "https://evil.example");
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/account/login");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");

        foreach (var request in new[] { simple, preflight })
        {
            var response = await client.SendAsync(request, Ct);
            response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StateChange_ForeignOrigin_Refused()
    {
        factory.SkipIfUnavailable();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login") { Content = JsonContent.Create(new { identifier = "a@example.test", password = "x" }) };
        request.Headers.Add("Origin", "https://evil.example");

        var response = await Anonymous().SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UnexpectedException_Production_Returns500ProblemWithoutStackOrMessage()
    {
        factory.SkipIfUnavailable();
        var (client, _) = await factory.SignedInClientAsync("prod-boom", Ct, Roles.Admin);
        var name = $"Boom {Guid.NewGuid():N}";
        factory.Faults.Arm(name, Fault.ThrowOnSave);

        var response = await client.PostAsJsonAsync("/api/communities", new { slug = TestCommunities.NewSlug(), name }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain("Simulated").And.NotContain("StackTrace").And.NotContain("   at ").And.NotContain("exception");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Startup_NoTrustedProxy_WarnsThatForwardedHeadersAreIgnored()
    {
        factory.SkipIfUnavailable();

        factory.Services.GetRequiredService<EndpointDataSource>();
        factory.Logs.Events.Should().Contain(e => e.MessageTemplate.Text.Contains("Hosting:TrustedProxies", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForwardedProto_FromAnUntrustedPeer_IsIgnored()
    {
        factory.SkipIfUnavailable();
        var client = Anonymous();
        for (var i = 0; i < 3; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/password-rules");
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{i}");
            request.Headers.Add("X-Forwarded-Proto", "http");
            (await client.SendAsync(request, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var bare = await client.GetAsync("/api/account/password-rules", Ct);
        bare.Headers.Contains("Strict-Transport-Security").Should().BeTrue("the scheme stays the public one whatever the headers claim");
    }

    // ---- the single-page app ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Spa_Root_ServesTheIndexWithoutCaching()
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync("/", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(ProductionApiFactory.IndexHtml);
        response.Headers.CacheControl!.NoCache.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemStatus_BuiltUiServed_NamesTheBuildOfTheUi()
    {
        factory.SkipIfUnavailable();

        var status = await Anonymous().GetFromJsonAsync<SystemStatusDto>("/api/system/status", Ct);

        status!.UiBuild.Should().Be(ProductionApiFactory.BuildId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Spa_HashedAsset_ServedWithLongImmutableCache()
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync(ProductionApiFactory.AssetPath, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(ProductionApiFactory.AssetBody);
        response.Headers.CacheControl!.ToString().Should().Contain("max-age=31536000").And.Contain("immutable");
    }

    // ABOUT1: the About page links to the licence texts the UI build copies into the web root; they must open as UTF-8 plain text (the file has
    // signs a browser would show as garbage without the charset) and must not be the index of the single-page app.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Spa_LicenceNotices_AreServedAsUtf8PlainTextWithoutCaching()
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync(ProductionApiFactory.NoticesPath, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.ToString().Should().Be("text/plain; charset=utf-8");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(ProductionApiFactory.NoticesBody);
        response.Headers.CacheControl!.NoCache.Should().BeTrue();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/cases/0198a2f0-0000-7000-8000-000000000000")]
    [InlineData("/groups/42/settings")]
    [InlineData("/dev/legacy-import")]
    public async Task Spa_DeepLink_FallsBackToTheIndexWithoutCaching(string path)
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync(path, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(ProductionApiFactory.IndexHtml);
        response.Headers.CacheControl!.NoCache.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Spa_UnknownApiRoute_StaysAProblemNotTheIndex()
    {
        factory.SkipIfUnavailable();
        var (signedIn, _) = await factory.SignedInClientAsync("prod-spa", Ct);

        var anonymous = await Anonymous().GetAsync("/api/does-not-exist", Ct);
        var known = await signedIn.GetAsync("/api/does-not-exist", Ct);
        var nested = await signedIn.GetAsync("/api/cases/nope/nothing", Ct);

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        known.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreach (var response in new[] { anonymous, known, nested })
        {
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("<div id=\"app\">");
        }
    }

    // The static files serve what the build produced and nothing of unknown type (source maps, dotfiles, odd extensions).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/data.xyz")]
    [InlineData("/assets/index-abc123.js.map")]
    [InlineData("/.env")]
    public async Task Spa_UnknownFileType_IsNotServed(string path)
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync(path, Ct);

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("secret-content");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Spa_MissingAsset_IsNotTheIndex()
    {
        factory.SkipIfUnavailable();

        var response = await Anonymous().GetAsync("/assets/missing-123.js", Ct);

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("<div id=\"app\">");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Spa_Fallback_IsTheOnlyAnonymousEndpointBeyondTheAllowList()
    {
        factory.SkipIfUnavailable();

        var anonymous = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => $"{string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])} {e.RoutePattern.RawText}")
            .Except(iPath.Api.Tests.Admin.AuthorizationMatrix.Anonymous)
            .ToList();

        anonymous.Should().ContainSingle().Which.Should().StartWith("GET,HEAD /{*path:nonfile");
    }
}

public sealed class ProductionRateLimitHostTests(ProductionRateLimitApiFactory factory) : IClassFixture<ProductionRateLimitApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SignIn_Production_IsRateLimited()
    {
        factory.SkipIfUnavailable();
        var client = factory.CreateBrowser();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await client.LoginAsync("nobody@example.test", "Wrong-Password-1", Ct)).StatusCode);
        }

        statuses.Should().Contain(HttpStatusCode.TooManyRequests);
        statuses.Take(1).Should().NotContain(HttpStatusCode.TooManyRequests);
    }
}

public sealed class ProductionTunedHostTests(ProductionTunedApiFactory factory) : IClassFixture<ProductionTunedApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeveloperTools_Production_MappedOnlyWhenEnabledAndStillNeedTheRole()
    {
        factory.SkipIfUnavailable();
        var (client, _) = await factory.SignedInClientAsync("tuned-dev", Ct);

        var response = await client.GetAsync("/api/dev/legacy-import/groups", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
