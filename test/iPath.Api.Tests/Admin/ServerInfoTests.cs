using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Mail;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Admin;

// S1, rules P1 to P3 of the S1 report (project archive): the Server page shows a fixed allow-list of configuration keys, secrets masked, and
// never a dump. The host is started with FAKE secrets in listed secret keys, in a key that is not listed, and the connection string;
// none of them may appear in the answer. Who may read it is the matrix row server.info. Break checks: add a key to the list without
// the secret mark; return the whole configuration (the unlisted-key test turns red).
public abstract class ServerInfoTests(TestBackend backend) : IAsyncLifetime
{
    private const string MailPassword = "fake-mail-password-5c1f";
    private const string MailUser = "fake-mail-user-5c1f";
    private const string GoogleSecret = "fake-google-secret-5c1f";
    private const string UnlistedToken = "fake-unlisted-token-5c1f";
    private const string UnlistedKey = "Secrets:Other:Token";

    // GOOGLE1: what the sign-in providers saved in the admin area add (the source of each, and whether a secret is saved).
    private static readonly string[] SignInEntries = ["SignIn:Google:Source", "SignIn:Google:SettingsSecret", "SignIn:Oidc:Source", "SignIn:Oidc:SettingsSecret"];

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private ApiFactory _host = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings);

    public async ValueTask InitializeAsync()
    {
        if (backend.SkipReason is not null)
        {
            return;
        }

        _host = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), new Dictionary<string, string>
        {
            ["Mail:Password"] = MailPassword,
            ["Mail:Host"] = "smtp.example.test",
            ["Authentication:Google:ClientSecret"] = GoogleSecret,
            [UnlistedKey] = UnlistedToken,
        });
        await _host.InitializeAsync();
        _ = _host.Services;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Server_ADeveloper_SeesTheAllowListWithSecretsMaskedAndNoFakeSecretAnywhere()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var (developer, _) = await _host.SignedInClientAsync("srvdev", Ct, Roles.Developer);

        var response = await developer.GetAsync("/api/admin/server", Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        text.Should().NotContain(MailPassword).And.NotContain(MailUser).And.NotContain(GoogleSecret).And.NotContain(UnlistedToken)
            .And.NotContain("Data Source").And.NotContain("Password=").And.NotContain(UnlistedKey);
        var info = (await response.Content.ReadFromJsonAsync<ServerInfoDto>(JsonOptions, Ct))!;
        info.Config.Select(c => c.Key).Should().BeEquivalentTo(
            ServerInfoSource.AllowedKeys.Select(k => k.Key).Concat(SignInEntries), "a fixed list, never a dump");
        info.Config.Where(c => c.Secret).Select(c => c.Key).Should().BeEquivalentTo(
            "Mail:Password", "Mail:Username", "Authentication:Google:ClientSecret", "Authentication:Oidc:ClientSecret", "SignIn:Google:SettingsSecret", "SignIn:Oidc:SettingsSecret");
        info.Config.Single(c => c.Key == "Mail:Password").Should().BeEquivalentTo(new { Value = ServerInfoSource.Mask, IsSet = true, Secret = true });
        info.Config.Single(c => c.Key == "Authentication:Google:ClientSecret").Value.Should().Be(ServerInfoSource.Mask);
        info.Config.Single(c => c.Key == "Mail:Host").Value.Should().Be("smtp.example.test");
        info.Version.Should().NotBeNullOrEmpty();
        info.Paths.Select(p => p.Name).Should().Contain(["Temp", "Files"]);
        info.StorageProfiles.Should().Contain(info.DefaultStorageProfile);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Server_ASecretThatIsNotSet_ShowsNothingToMask()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var (developer, _) = await _host.SignedInClientAsync("srvdev2", Ct, Roles.Developer);

        var info = (await developer.GetFromJsonAsync<ServerInfoDto>("/api/admin/server", JsonOptions, Ct))!;

        info.Config.Single(c => c.Key == "Authentication:Google:ClientId").IsSet.Should().BeFalse();
        info.Config.Single(c => c.Key == "Authentication:Google:ClientId").Value.Should().BeNullOrEmpty();
    }

    // S1 review m7: an unset SECRET key: no value, not set, still marked secret.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Server_AnUnsetSecretKey_ShowsNoValueAndIsNotSet()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var (developer, _) = await _host.SignedInClientAsync("srvdev3", Ct, Roles.Developer);

        var info = (await developer.GetFromJsonAsync<ServerInfoDto>("/api/admin/server", JsonOptions, Ct))!;

        var unset = info.Config.Where(c => c.Secret && !c.IsSet).ToList();
        unset.Should().NotBeEmpty();
        unset.Should().OnlyContain(c => c.Value == null);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("admin")]
    [InlineData("user")]
    [InlineData("anonymous")]
    public async Task Server_EveryoneButADeveloper_IsRefused_AndLearnsNothing(string who)
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        using var anonymous = _host.CreateBrowser();
        var client = who == "anonymous" ? anonymous : (await _host.SignedInClientAsync($"srv{who}", Ct, who == "admin" ? [Roles.Admin] : [])).Client;

        var response = await client.GetAsync("/api/admin/server", Ct);

        response.StatusCode.Should().Be(who == "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(MailPassword).And.NotContain("smtp.example.test");
    }
}

public sealed class SqliteServerInfoTests(SqliteBackend fixture) : ServerInfoTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new SqliteApiFactory(backend) { Time = time, ExtraSettings = settings, RealExternalProviders = true };
}

public sealed class PostgresServerInfoTests(PostgresBackend fixture) : ServerInfoTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory(backend) { Time = time, ExtraSettings = settings, RealExternalProviders = true };
}
