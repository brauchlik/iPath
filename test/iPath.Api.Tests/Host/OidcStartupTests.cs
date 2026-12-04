using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;

namespace iPath.Api.Tests.Host;

// Authentication:Oidc:Authority over plain http with the default RequireHttpsMetadata = true: the OpenID Connect
// handler would refuse its options on every request (the sign-in, but also /health and the password login). The host
// must not start instead. Sqlite; the setup under test does not depend on the provider.
public sealed class OidcStartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_HttpAuthorityWithDefaultHttpsMetadata_FailsNamingTheSettings()
    {
        await using var factory = new OidcApiFactory("http://idp.example.org", requireHttpsMetadata: true);
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();

        var start = () => factory.Services;

        var failure = start.Should().Throw<Exception>().Which;
        Messages(failure).Should().Contain(m => m.Contains("'Authentication:Oidc:Authority' must be an https:// address", StringComparison.Ordinal)
            && m.Contains("Authentication:Oidc:RequireHttpsMetadata", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_HttpAuthorityWithRequireHttpsMetadataFalse_StartsAndServes()
    {
        await using var factory = new OidcApiFactory("http://idp.example.org", requireHttpsMetadata: false);
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        using var browser = factory.CreateBrowser();

        (await browser.GetAsync("/health", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var providers = await browser.GetFromJsonAsync<List<ProviderDto>>("/api/account/external-providers", Ct);
        providers.Should().Contain(p => p.Id == "oidc");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_HttpsAuthorityWithDefaultHttpsMetadata_StartsAndServes()
    {
        await using var factory = new OidcApiFactory("https://idp.example.org", requireHttpsMetadata: true);
        await factory.InitializeAsync();
        factory.SkipIfUnavailable();
        using var browser = factory.CreateBrowser();

        (await browser.GetAsync("/health", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static IEnumerable<string> Messages(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            yield return e.Message;
        }
    }

    private sealed record ProviderDto(string Id, string DisplayName);

    private sealed class OidcApiFactory : ApiFactory
    {
        public OidcApiFactory(string authority, bool requireHttpsMetadata)
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            OidcAuthority = authority;
            OidcRequireHttpsMetadata = requireHttpsMetadata;
        }
    }
}
