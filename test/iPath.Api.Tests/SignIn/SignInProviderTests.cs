using System.Net;
using System.Net.Http.Json;
using System.Security.Authentication;
using System.Text.Json;
using iPath.Api.Security;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Application.SignIn;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.SignIn;

// GOOGLE1: the Google and OpenID Connect sign-in providers configured in the admin area. The host registers the real handlers and has NO Authentication:*
// configuration (RealExternalProviders), so a provider exists only as far as the saved settings say; the OpenID Connect metadata is a fixed one (no network)
// and the "Check configuration" request is scripted (ScriptedSignInHttp). Who may call what is the matrix rows sign-in.*; the step-up guard is the sensitive
// route table of AdminTwoFactorTests. Break checks: return the secret in a read (the secret test turns red); leave the catalog's invalidation out of the save
// endpoints (the runtime test turns red); let a disabled provider fall back to the configuration (the precedence test turns red).
public abstract class SignInProviderTests(ApiFactory factory)
{
    private const string Secret = "Fake-Provider-Secret-3Kq8!";
    private const string GoogleId = "123456-fake.apps.example.org";
    private const string Authority = "https://idp.example.org/realms/ipath";
    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("signin", Ct, Roles.Admin)).Client;

    private static async Task<SignInProvidersDto> ReadAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<SignInProvidersDto>("/api/admin/sign-in-providers", JsonOptions, Ct))!;

    private async Task<HttpResponseMessage> SaveGoogleAsync(HttpClient admin, bool enabled, string? clientId, string? secret = null, bool clear = false, string? version = null) =>
        await admin.PutAsJsonAsync("/api/admin/sign-in-providers/google", new { version = version ?? (await ReadAsync(admin)).Version, enabled, clientId, clientSecret = secret, clearSecret = clear }, Ct);

    private async Task<HttpResponseMessage> SaveOidcAsync(
        HttpClient admin, bool enabled, string? authority, string? clientId, string? secret = null, bool clear = false, string? displayName = null, string? version = null) =>
        await admin.PutAsJsonAsync(
            "/api/admin/sign-in-providers/oidc",
            new { version = version ?? (await ReadAsync(admin)).Version, enabled, authority, clientId, displayName, clientSecret = secret, clearSecret = clear },
            Ct);

    // Every test starts from "nothing saved" and a catalog that has read it.
    private async Task ResetAsync()
    {
        await _factory.SaveAsync(db =>
        {
            var row = db.SystemSettings.SingleOrDefault();
            row?.UpdateGoogle(new GoogleSignInValues(false, null), null, true, _factory.Time.GetUtcNow());
            row?.UpdateOidc(new OidcSignInValues(false, null, null, null), null, true, _factory.Time.GetUtcNow());
        }, Ct);
        _factory.Services.GetRequiredService<SignInProviderCatalog>().Invalidate();
        _factory.SignInChecks.Reset();
    }

    private async Task<List<ProviderDto>> ListedAsync()
    {
        using var browser = _factory.CreateBrowser();
        return (await browser.GetFromJsonAsync<List<ProviderDto>>("/api/account/external-providers", Ct))!;
    }

    private async Task<HttpResponseMessage> StartAsync(string provider)
    {
        using var browser = _factory.CreateBrowser();
        return await browser.GetAsync($"/api/account/{provider}?returnUrl=%2Fcases", Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_NothingSaved_NoProviderAndTheRedirectAddressesToRegister()
    {
        await ResetAsync();
        var admin = await AdminAsync();

        var read = await ReadAsync(admin);

        read.Google.Should().BeEquivalentTo(new { Id = "google", Enabled = false, SecretSet = false, SecretUnreadable = false, Source = SignInSource.None, Active = false });
        read.Oidc.Should().BeEquivalentTo(new { Id = "oidc", Enabled = false, SecretSet = false, Source = SignInSource.None, Active = false });
        read.Google.RedirectUri.Should().EndWith(AuthenticationSetup.GoogleCallbackPath).And.StartWith("http");
        read.Oidc.RedirectUri.Should().EndWith(AuthenticationSetup.OidcCallbackPath);
        read.Version.Should().NotBeNullOrEmpty();
        (await ListedAsync()).Should().BeEmpty();
    }

    // The point of the sprint: save, and the sign-in follows at once; switch off and it is gone; a changed client id is the one the next sign-in sends.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_SaveSwitchOnChangeIdSwitchOff_TakesEffectWithoutARestart()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await StartAsync("google")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var on = await SaveGoogleAsync(admin, true, GoogleId, Secret);
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        (await on.Content.ReadFromJsonAsync<SignInProvidersDto>(JsonOptions, Ct))!.Google.Should().BeEquivalentTo(new { Enabled = true, ClientId = GoogleId, SecretSet = true, Source = SignInSource.Settings, Active = true });
        (await ListedAsync()).Should().BeEquivalentTo([new ProviderDto("google", "Google")]);
        var start = await StartAsync("google");
        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        start.Headers.Location!.Host.Should().Be("accounts.google.com");
        start.Headers.Location.Query.Should().Contain($"client_id={Uri.EscapeDataString(GoogleId)}");

        (await SaveGoogleAsync(admin, true, "654321-other.apps.example.org", Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StartAsync("google")).Headers.Location!.Query.Should().Contain("client_id=654321-other.apps.example.org", "the handler's options were rebuilt from the new settings");

        (await SaveGoogleAsync(admin, false, "654321-other.apps.example.org")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListedAsync()).Should().BeEmpty();
        (await StartAsync("google")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var browser = _factory.CreateBrowser();
        (await browser.GetAsync("/api/account/google/signin?error=access_denied&state=x", Ct)).StatusCode.Should().NotBe(HttpStatusCode.Redirect, "the callback is not handled while the provider is off");
        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { Enabled = false, SecretSet = true, Active = false }, "switching off keeps the saved values");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Oidc_SaveSwitchOnRenameSwitchOff_TakesEffectWithoutARestart()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await StartAsync("oidc")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var on = await SaveOidcAsync(admin, true, Authority, "ipath-client", Secret, displayName: "Hospital login");
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        (await ListedAsync()).Should().BeEquivalentTo([new ProviderDto("oidc", "Hospital login")]);
        var start = await StartAsync("oidc");
        start.StatusCode.Should().Be(HttpStatusCode.Redirect);
        start.Headers.Location!.Query.Should().Contain("client_id=ipath-client");

        (await SaveOidcAsync(admin, true, Authority, "ipath-client", displayName: null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListedAsync()).Should().BeEquivalentTo([new ProviderDto("oidc", "SSO")], "no name saved: the default");

        (await SaveOidcAsync(admin, false, Authority, "ipath-client")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListedAsync()).Should().BeEmpty();
        (await StartAsync("oidc")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Secret_SavedClearedAndRefused_NeverInAResponseAuditEntryLogLineOrColumn_StoredEncrypted()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var logStart = _factory.Logs.Events.Count;
        var bodies = new List<string>();

        var saved = await SaveGoogleAsync(admin, true, GoogleId, Secret);
        bodies.Add(await saved.Content.ReadAsStringAsync(Ct));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
        bodies.Add(await (await SaveGoogleAsync(admin, true, GoogleId, Secret, version: "0")).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SaveGoogleAsync(admin, true, "bad id", Secret)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SaveGoogleAsync(admin, true, GoogleId, Secret, clear: true)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SaveOidcAsync(admin, true, "http://idp.example.org", "client", Secret)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await admin.GetStringAsync("/api/admin/sign-in-providers", Ct));
        bodies.Add(await (await admin.PostAsync("/api/admin/sign-in-providers/google/check", null, Ct)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await admin.GetStringAsync("/api/admin/settings", Ct));

        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { SecretSet = true, SecretUnreadable = false, ClientId = GoogleId });
        bodies.Should().NotContain(b => b.Contains(Secret, StringComparison.Ordinal), "no response carries the secret");
        bodies.Should().NotContain(b => b.Contains("Protected", StringComparison.OrdinalIgnoreCase), "nor the stored value");
        var stored = (await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).Settings.GoogleClientSecretProtected;
        stored.Should().NotBeNullOrEmpty().And.NotBe(Secret).And.NotContain(Secret);
        bodies.Should().NotContain(b => b.Contains(stored!, StringComparison.Ordinal), "nor the encrypted value");

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "SignInProviderChanged").Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().Contain(p => p.Contains("\"google\"", StringComparison.Ordinal) && p.Contains("\"Secret\"", StringComparison.Ordinal) && p.Contains("\"ClientId\"", StringComparison.Ordinal), "the fields are named, never their values");
        audit.Should().OnlyContain(p => !p.Contains(Secret, StringComparison.Ordinal) && !p.Contains(GoogleId, StringComparison.Ordinal) && !p.Contains(stored!, StringComparison.Ordinal));
        (await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct))).Should().NotContain(p => p.Contains(Secret, StringComparison.Ordinal) || p.Contains(stored!, StringComparison.Ordinal));
        _factory.Logs.Events.Skip(logStart).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(Secret, StringComparison.Ordinal) || t.Contains(stored!, StringComparison.Ordinal));

        (await SaveGoogleAsync(admin, false, GoogleId, clear: true)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { SecretSet = false, SecretSetOn = (DateTimeOffset?)null });
        (await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).Settings.GoogleClientSecretProtected.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Secret_InTheCommandsAndTheRequests_IsNotPrintedByToString()
    {
        new SaveGoogleSignIn("v", new GoogleSignInValues(true, GoogleId), Secret, false).ToString().Should().NotContain(Secret);
        new SaveOidcSignIn("v", new OidcSignInValues(true, Authority, "c", null), Secret, false).ToString().Should().NotContain(Secret);
        new Api.SignIn.GoogleSignInRequest { Version = "v", ClientId = GoogleId, ClientSecret = Secret }.ToString().Should().NotContain(Secret);
        new Api.SignIn.OidcSignInRequest { Version = "v", Authority = Authority, ClientId = "c", ClientSecret = Secret }.ToString().Should().NotContain(Secret);
        new ConfiguredProvider("id", Secret, null, null).ToString().Should().NotContain(Secret);
        new EffectiveProvider("google", SignInSource.Settings, true, false, "id", Secret, null, "Google", true).ToString().Should().NotContain(Secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_StaleMissingVersion_ConflictAndNothingSaved()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var first = await ReadAsync(admin);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);

        await AccountTests.AssertProblemAsync(await SaveGoogleAsync(admin, false, "other-id", version: first.Version), HttpStatusCode.Conflict, "Conflict.Concurrency");
        await AccountTests.AssertProblemAsync(
            await admin.PutAsJsonAsync("/api/admin/sign-in-providers/google", new { enabled = false, clientId = (string?)null }, Ct), HttpStatusCode.BadRequest, "Settings.VersionRequired");

        (await ReadAsync(admin)).Google.ClientId.Should().Be(GoogleId);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("google", "clientId", "has blank", "Auth.ProviderClientId")]
    [InlineData("google", "clientId", "ünïcode-id", "Auth.ProviderClientId")]
    [InlineData("google", "clientSecret", "has blank", "Auth.ProviderClientSecret")]
    [InlineData("google", "clientSecret", "tab\there", "Auth.ProviderClientSecret")]
    [InlineData("oidc", "authority", "http://idp.example.org/realms/x", "Auth.ProviderAuthority")]
    [InlineData("oidc", "authority", "not a url", "Auth.ProviderAuthority")]
    [InlineData("oidc", "authority", "https://idp.example.org/realms/x?a=b", "Auth.ProviderAuthority")]
    [InlineData("oidc", "authority", "https://user:pw@idp.example.org/realms/x", "Auth.ProviderAuthority")]
    [InlineData("oidc", "displayName", "0123456789012345678901234567890123456789012345678901", "Auth.ProviderDisplayName")]
    public async Task Save_InvalidValue_IsRefusedWithItsCode_NothingSaved(string provider, string field, string value, string code)
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var version = (await ReadAsync(admin)).Version;
        var body = new Dictionary<string, object?> { ["version"] = version, ["enabled"] = false, ["clientId"] = "client", ["authority"] = provider == "oidc" ? Authority : null, [field] = value };
        if (field == "clientSecret")
        {
            body["clientSecret"] = value;
        }

        var response = await admin.PutAsJsonAsync($"/api/admin/sign-in-providers/{provider}", body, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
        (await ReadAsync(admin)).Version.Should().Be(version);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(value is "has blank" or "tab\there" ? value : "\u0001");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_SwitchedOnIncomplete_SecretAndIdChangesAndBoth_AreRefused()
    {
        await ResetAsync();
        var admin = await AdminAsync();

        await AccountTests.AssertProblemAsync(await SaveGoogleAsync(admin, true, GoogleId), HttpStatusCode.BadRequest, "Auth.ProviderIncomplete");
        await AccountTests.AssertProblemAsync(await SaveOidcAsync(admin, true, null, "c", Secret), HttpStatusCode.BadRequest, "Auth.ProviderIncomplete");
        await AccountTests.AssertProblemAsync(await SaveGoogleAsync(admin, false, GoogleId, Secret, clear: true), HttpStatusCode.BadRequest, "Auth.ProviderSecretBoth");

        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await SaveGoogleAsync(admin, true, "654321-moved.apps.example.org"), HttpStatusCode.BadRequest, "Auth.ProviderSecretRequired");
        await AccountTests.AssertProblemAsync(await SaveGoogleAsync(admin, true, GoogleId, clear: true), HttpStatusCode.BadRequest, "Auth.ProviderIncomplete");

        (await SaveOidcAsync(admin, true, Authority, "c", Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await SaveOidcAsync(admin, true, "https://other.example.org/realms/x", "c"), HttpStatusCode.BadRequest, "Auth.ProviderSecretRequired");
        (await SaveOidcAsync(admin, true, "https://other.example.org/realms/x", "c", "New-Secret-9z")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The same rule as the SMTP password: a secret the key ring can no longer read is "not active", never a sign-in with a wrong secret; entering it again fixes it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Secret_UnreadableAfterAKeyRingLoss_ProviderOffAndFlagged_EnteringItAgainFixesIt()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.SaveAsync(db => db.SystemSettings.Single().UpdateGoogle(new GoogleSignInValues(true, GoogleId), "not-a-protected-value", false, _factory.Time.GetUtcNow()), Ct);
        _factory.Services.GetRequiredService<SignInProviderCatalog>().Invalidate();

        var read = await ReadAsync(admin);

        read.Google.Should().BeEquivalentTo(new { SecretSet = true, SecretUnreadable = true, Source = SignInSource.None, Active = false });
        (await ListedAsync()).Should().BeEmpty();
        (await StartAsync("google")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(admin)).Google.Should().BeEquivalentTo(new { SecretUnreadable = false, Source = SignInSource.Settings, Active = true });
        (await ListedAsync()).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_GoogleAndOidc_OkAndTheReasonWhenNot()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        await AccountTests.AssertProblemAsync(await admin.PostAsync("/api/admin/sign-in-providers/google/check", null, Ct), HttpStatusCode.Conflict, "Auth.ProviderNotConfigured");
        await AccountTests.AssertProblemAsync(await admin.PostAsync("/api/admin/sign-in-providers/saml/check", null, Ct), HttpStatusCode.NotFound, "Auth.ProviderUnknown");
        (await SaveGoogleAsync(admin, false, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SaveOidcAsync(admin, false, Authority + "/", "c", Secret)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await CheckAsync(admin, "google")).Should().BeEquivalentTo(new SignInCheckResultDto(true, "Ok"), o => o.Including(r => r.Ok).Including(r => r.Code), "a provider can be checked before it is switched on");
        _factory.SignInChecks.Requests.Should().Contain(new Uri(SignInProviderCheck.GoogleDiscovery));
        (await CheckAsync(admin, "oidc")).Ok.Should().BeTrue();
        _factory.SignInChecks.Requests.Should().Contain(new Uri(Authority + "/.well-known/openid-configuration"));

        await ExpectFailureAsync(admin, _ => ScriptedSignInHttp.Json("{}", HttpStatusCode.NotFound), "HttpStatus", "404");
        await ExpectFailureAsync(admin, _ => ScriptedSignInHttp.Json("<html>login</html>"), "MetadataInvalid", "JSON");
        await ExpectFailureAsync(admin, _ => ScriptedSignInHttp.Json("""{"issuer":"x"}"""), "MetadataInvalid", "authorization_endpoint");
        await ExpectFailureAsync(admin, _ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "ssl", new AuthenticationException("The remote certificate is invalid")), "CertificateNotTrusted", "does not trust the certificate of the provider: mount the CA");
        await ExpectFailureAsync(admin, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"), "Unreachable", "could not be reached");
        await ExpectFailureAsync(admin, _ => throw new TaskCanceledException("timeout"), "Timeout", "in time");
    }

    // The secret and the client id are not sent to the provider by the check, and the message of a failure names no secret.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_SendsOneGetWithoutClientIdOrSecret()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await SaveOidcAsync(admin, false, Authority, "client-for-check", Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        var before = _factory.SignInChecks.Requests.Count;

        await CheckAsync(admin, "oidc");

        var sent = _factory.SignInChecks.Requests.Skip(before).ToList();
        sent.Should().ContainSingle().Which.ToString().Should().NotContain("client-for-check").And.NotContain(Secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ServerPage_ShowsTheSourceAndWhetherASecretIsSaved_NeverTheValue()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (developer, _) = await _factory.SignedInClientAsync("signin-dev", Ct, Roles.Developer);

        var text = await developer.GetStringAsync("/api/admin/server", Ct);
        var info = JsonSerializer.Deserialize<ServerInfoDto>(text, JsonOptions)!;

        text.Should().NotContain(Secret).And.NotContain(GoogleId);
        info.Config.Single(c => c.Key == "SignIn:Google:Source").Value.Should().Be("Settings");
        info.Config.Single(c => c.Key == "SignIn:Google:SettingsSecret").Should().BeEquivalentTo(new { Secret = true, IsSet = true });
        info.Config.Single(c => c.Key == "SignIn:Oidc:Source").Value.Should().Be("None");
        info.Config.Single(c => c.Key == "SignIn:Oidc:SettingsSecret").Should().BeEquivalentTo(new { Secret = true, IsSet = false, Value = (string?)null });
    }

    // Accounts that signed in with Google keep their link when the provider goes away, and can use "forgot password" (the link is a row of the account, not of the provider).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ProviderSwitchedOff_AnAccountWithItsLink_KeepsTheLink()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await SaveGoogleAsync(admin, true, GoogleId, Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        var account = await _factory.CreateAccountAsync("linked", Ct);
        await _factory.SaveAsync(db => db.UserLogins.Add(new Microsoft.AspNetCore.Identity.IdentityUserLogin<Guid> { LoginProvider = LoginProviders.Google, ProviderKey = "subject-1", ProviderDisplayName = "Google", UserId = account.Id }), Ct);

        (await SaveGoogleAsync(admin, false, GoogleId)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _factory.WithDbContextAsync(db => db.UserLogins.CountAsync(l => l.UserId == account.Id && l.LoginProvider == LoginProviders.Google, Ct))).Should().Be(1);
    }

    private async Task<SignInCheckResultDto> CheckAsync(HttpClient admin, string provider)
    {
        var response = await admin.PostAsync($"/api/admin/sign-in-providers/{provider}/check", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SignInCheckResultDto>(JsonOptions, Ct))!;
    }

    // The check route has a budget of its own (one per ten seconds in the app, unlimited in the test host).
    private async Task ExpectFailureAsync(HttpClient admin, Func<HttpRequestMessage, HttpResponseMessage> script, string code, string messagePart)
    {
        _factory.SignInChecks.Respond = script;
        var result = await CheckAsync(admin, "oidc");
        result.Ok.Should().BeFalse();
        result.Code.Should().Be(code);
        result.Message.Should().Contain(messagePart).And.NotContain(Secret);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private sealed record ProviderDto(string Id, string DisplayName);

    private sealed record SignInCheckResultDto(bool Ok, string Code, string Message = "");
}

public sealed class SqliteSignInProviderTests(SqliteSignInFactory factory) : SignInProviderTests(factory), IClassFixture<SqliteSignInFactory>;

public sealed class PostgresSignInProviderTests(PostgresSignInFactory factory) : SignInProviderTests(factory), IClassFixture<PostgresSignInFactory>;

// The real handlers and no configuration: a provider exists as far as the saved settings say. The check route's budget (one per ten seconds in the app,
// shared with the test mail) is lifted: the tests check in a row.
public sealed class SqliteSignInFactory : ApiFactory
{
    public SqliteSignInFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
        RealExternalProviders = true;
        ExtraSettings = new Dictionary<string, string> { ["RateLimiting:MailAdmin:PermitLimit"] = "100000" };
    }
}

public sealed class PostgresSignInFactory : ApiFactory
{
    public PostgresSignInFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
    {
        RealExternalProviders = true;
        ExtraSettings = new Dictionary<string, string> { ["RateLimiting:MailAdmin:PermitLimit"] = "100000" };
    }
}
