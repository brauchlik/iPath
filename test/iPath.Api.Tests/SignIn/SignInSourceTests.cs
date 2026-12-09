using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.SignIn;
using iPath.Domain.Communities;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.SignIn;

// GOOGLE1: where the values come from. The host has the Authentication:Google and Authentication:Oidc configuration (an install made before the sprint):
// it keeps working untouched, the saved settings win once they hold anything for a provider (also a switched-off one), and emptied settings fall back.
public abstract class SignInSourceTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task ResetAsync()
    {
        await _factory.SaveAsync(db =>
        {
            var row = db.SystemSettings.SingleOrDefault();
            row?.UpdateGoogle(new GoogleSignInValues(false, null), null, true, _factory.Time.GetUtcNow());
            row?.UpdateOidc(new OidcSignInValues(false, null, null, null), null, true, _factory.Time.GetUtcNow());
        }, Ct);
        _factory.Services.GetRequiredService<SignInProviderCatalog>().Invalidate();
    }

    private static async Task<SignInProvidersDto> ReadAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<SignInProvidersDto>("/api/admin/sign-in-providers", JsonOptions, Ct))!;

    private async Task<string[]> ListedAsync()
    {
        using var browser = _factory.CreateBrowser();
        return (await browser.GetFromJsonAsync<List<Provider>>("/api/account/external-providers", Ct))!.Select(p => p.Id).ToArray();
    }

    private async Task<HttpResponseMessage> StartAsync(string provider)
    {
        using var browser = _factory.CreateBrowser();
        return await browser.GetAsync($"/api/account/{provider}?returnUrl=%2Fcases", Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Configuration_NothingSaved_IsUsedAsBefore()
    {
        await ResetAsync();
        var (admin, _) = await _factory.SignedInClientAsync("source1", Ct, Roles.Admin);

        var read = await ReadAsync(admin);

        read.Google.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, Active = true, Enabled = false, SecretSet = false, ClientId = (string?)null });
        read.Oidc.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, Active = true });
        (await ListedAsync()).Should().Equal("google", "oidc");
        (await StartAsync("google")).Headers.Location!.Query.Should().Contain("client_id=cfg-google-client");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_Win_AlsoWhenSwitchedOff_AndEmptiedSettingsFallBackToTheConfiguration()
    {
        await ResetAsync();
        var (admin, _) = await _factory.SignedInClientAsync("source2", Ct, Roles.Admin);

        // Own values and on: the settings' client id is the one sent.
        (await Put(admin, "google", new { enabled = true, clientId = "settings-google-client", clientSecret = "Settings-Secret-1x" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StartAsync("google")).Headers.Location!.Query.Should().Contain("client_id=settings-google-client").And.NotContain("cfg-google-client");

        // Switched off: the configuration does NOT take over.
        (await Put(admin, "google", new { enabled = false, clientId = "settings-google-client" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { Source = SignInSource.Settings, Active = false });
        (await ListedAsync()).Should().Equal("oidc");
        (await StartAsync("google")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Emptied (no id, no secret, off): the configuration is the source again.
        (await Put(admin, "google", new { enabled = false, clientId = (string?)null, clearSecret = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, Active = true });
        (await ListedAsync()).Should().Equal("google", "oidc");
        (await StartAsync("google")).Headers.Location!.Query.Should().Contain("client_id=cfg-google-client");
    }

    // SETSRC1: the "in use" values come from the live resolver and never carry a secret (not the configured one, not a saved one).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Effective_ConfigurationThenSettingsThenConfiguration_ShowsTheSourceAndNeverASecret()
    {
        const string PageSecret = "Fake-Page-Secret-3J6w!";
        const string OidcPageSecret = "Fake-Oidc-Page-Secret-5N8v!";
        await ResetAsync();
        var (admin, _) = await _factory.SignedInClientAsync("source3", Ct, Roles.Admin);
        var bodies = new List<string> { await admin.GetStringAsync("/api/admin/sign-in-providers", Ct) };

        (await ReadAsync(admin)).Oidc.Effective.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, Active = true, ClientId = "test-client-id", Authority = "https://idp.example.org", SecretSet = true });

        var saved = await Put(admin, "google", new { enabled = true, clientId = "page-google-client", clientSecret = PageSecret });
        bodies.Add(await saved.Content.ReadAsStringAsync(Ct));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
        bodies.Add(await admin.GetStringAsync("/api/admin/sign-in-providers", Ct));
        (await ReadAsync(admin)).Google.Effective.Should().BeEquivalentTo(new { Source = SignInSource.Settings, Active = true, ClientId = "page-google-client", SecretSet = true });

        (await Put(admin, "google", new { enabled = false, clientId = (string?)null, clearSecret = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        bodies.Add(await admin.GetStringAsync("/api/admin/sign-in-providers", Ct));
        (await ReadAsync(admin)).Google.Effective.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, ClientId = "cfg-google-client", SecretSet = true });

        // The OpenID Connect page values: authority and name from the page, the secret only as "set".
        var oidc = await Put(admin, "oidc", new { enabled = true, clientId = "page-oidc-client", authority = "https://page-idp.example.org", displayName = "Page SSO", clientSecret = OidcPageSecret });
        bodies.Add(await oidc.Content.ReadAsStringAsync(Ct));
        oidc.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
        bodies.Add(await admin.GetStringAsync("/api/admin/sign-in-providers", Ct));
        (await ReadAsync(admin)).Oidc.Effective.Should().BeEquivalentTo(new { Source = SignInSource.Settings, Active = true, ClientId = "page-oidc-client", Authority = "https://page-idp.example.org", DisplayName = "Page SSO", SecretSet = true });

        (await Put(admin, "oidc", new { enabled = false, clientId = (string?)null, authority = (string?)null, displayName = (string?)null, clearSecret = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        bodies.Add(await admin.GetStringAsync("/api/admin/sign-in-providers", Ct));
        (await ReadAsync(admin)).Oidc.Effective.Should().BeEquivalentTo(new { Source = SignInSource.Configuration, ClientId = "test-client-id", SecretSet = true });

        bodies.Should().NotContain(b => b.Contains(PageSecret, StringComparison.Ordinal) || b.Contains(OidcPageSecret, StringComparison.Ordinal) || b.Contains("test-secret", StringComparison.Ordinal));
    }

    private async Task<HttpResponseMessage> Put(HttpClient admin, string provider, object fields)
    {
        var body = JsonSerializer.SerializeToNode(fields)!.AsObject();
        body["version"] = (await ReadAsync(admin)).Version;
        return await admin.PutAsJsonAsync($"/api/admin/sign-in-providers/{provider}", body, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private sealed record Provider(string Id, string DisplayName);
}

public sealed class SqliteSignInSourceTests(SqliteSignInConfiguredFactory factory) : SignInSourceTests(factory), IClassFixture<SqliteSignInConfiguredFactory>;

public sealed class PostgresSignInSourceTests(PostgresSignInConfiguredFactory factory) : SignInSourceTests(factory), IClassFixture<PostgresSignInConfiguredFactory>;

public sealed class SqliteSignInConfiguredFactory : ApiFactory
{
    public SqliteSignInConfiguredFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
        GoogleClientId = "cfg-google-client";
        OidcAuthority = "https://idp.example.org";
    }
}

public sealed class PostgresSignInConfiguredFactory : ApiFactory
{
    public PostgresSignInConfiguredFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
    {
        GoogleClientId = "cfg-google-client";
        OidcAuthority = "https://idp.example.org";
    }
}
