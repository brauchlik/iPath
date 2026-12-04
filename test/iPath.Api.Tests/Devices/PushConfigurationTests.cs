using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Push;
using iPath.Domain.Communities;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Devices;

// PUSH1: the environment values Push:Fcm:ProjectId and Push:Fcm:ServiceAccountKeyFile (GOOGLE1's rule: what the admin saved wins, what is not saved falls back to the
// configuration). The switch is the one exception: it is never read from the configuration, push is on only when an admin switched it on.
public abstract class PushConfigurationTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task ResetAsync()
    {
        await _factory.SaveAsync(db => db.SystemSettings.SingleOrDefault()?.UpdatePush(new PushValues(false, null), null, true, _factory.Time.GetUtcNow()), Ct);
        _factory.Services.GetRequiredService<IPushStatus>().Invalidate();
    }

    private static async Task<PushSettingsDto> ReadAsync(HttpClient admin) => (await admin.GetFromJsonAsync<PushSettingsDto>("/api/admin/push", JsonOptions, Ct))!;

    private static async Task<HttpResponseMessage> SaveAsync(HttpClient admin, bool enabled, string? projectId, string? key = null) =>
        await admin.PutAsJsonAsync("/api/admin/push", new { version = (await ReadAsync(admin)).Version, enabled, projectId, serviceAccountKey = key, clearKey = false }, Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Configuration_GivesTheValues_NeverTheSwitch_AndWhatIsSavedWins()
    {
        await ResetAsync();
        var (admin, _) = await _factory.SignedInClientAsync("push-config", Ct, Roles.Admin);

        // Nothing saved: the values show where they come from, and push is off.
        (await ReadAsync(admin)).Should().BeEquivalentTo(new { Enabled = false, ProjectId = "config-project-1", ProjectIdSource = PushValueSource.Configuration, KeySet = false, KeySource = PushValueSource.Configuration, State = "Off" });

        // Switched on with nothing else to enter: the configuration supplies project and key.
        var on = await SaveAsync(admin, true, null);
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        (await on.Content.ReadFromJsonAsync<PushSettingsDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { Enabled = true, State = "On", ProjectIdSource = PushValueSource.Configuration, KeySource = PushValueSource.Configuration });

        // A saved project id wins over the configured one; the file stays the key.
        var saved = await SaveAsync(admin, true, "saved-project-2");
        (await saved.Content.ReadFromJsonAsync<PushSettingsDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { ProjectId = "saved-project-2", ProjectIdSource = PushValueSource.Settings, State = "On" });

        // A saved key wins over the file; emptying the saved values goes back to the configuration.
        var withKey = await SaveAsync(admin, true, "saved-project-2", PushTests.NewKeyJson());
        (await withKey.Content.ReadFromJsonAsync<PushSettingsDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { KeySet = true, KeySource = PushValueSource.Settings, State = "On" });
        var back = await admin.PutAsJsonAsync("/api/admin/push", new { version = (await ReadAsync(admin)).Version, enabled = false, projectId = (string?)null, serviceAccountKey = (string?)null, clearKey = true }, Ct);
        (await back.Content.ReadFromJsonAsync<PushSettingsDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { Enabled = false, ProjectIdSource = PushValueSource.Configuration, KeySource = PushValueSource.Configuration, State = "Off" });
    }

    // The token calls have their own budget per device (here 3 a minute): the fourth is 429, another device is not affected.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Token_RateLimitedPerDevice()
    {
        await ResetAsync();
        var (admin, _) = await _factory.SignedInClientAsync("push-limit-admin", Ct, Roles.Admin);
        (await SaveAsync(admin, true, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (browser, _) = await _factory.SignedInClientAsync("push-limit", Ct);
        var one = await _factory.PairAsync(browser, "One", Ct);
        var two = await _factory.PairAsync(browser, "Two", Ct);

        for (var i = 0; i < 3; i++)
        {
            (await one.Client.PutAsJsonAsync("/api/devices/self/push-token", new { token = $"token-{i}-AAAAAAAAAAAAAAAAAAAA" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await one.Client.PutAsJsonAsync("/api/devices/self/push-token", new { token = "token-4-AAAAAAAAAAAAAAAAAAAA" }, Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await one.Client.DeleteAsync("/api/devices/self/push-token", Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await two.Client.PutAsJsonAsync("/api/devices/self/push-token", new { token = "token-5-AAAAAAAAAAAAAAAAAAAA" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // A push that hangs is cut off by the cap (here 1 s) and the loop goes on: a later row to another device is still sent (the cap used to end the whole loop).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_ASenderThatHangsPastTheCap_DoesNotStopLaterPushes()
    {
        await ResetAsync();
        _factory.Push.Reset();
        var (admin, _) = await _factory.SignedInClientAsync("push-cap-admin", Ct, Roles.Admin);
        (await SaveAsync(admin, true, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (browserA, accountA) = await _factory.SignedInClientAsync("push-cap-a", Ct);
        var (browserB, accountB) = await _factory.SignedInClientAsync("push-cap-b", Ct);
        var a = await _factory.PairAsync(browserA, "A", Ct);
        var b = await _factory.PairAsync(browserB, "B", Ct);
        const string tokenA = "token-cap-a-AAAAAAAAAAAAAAAAAAAA";
        const string tokenB = "token-cap-b-BBBBBBBBBBBBBBBBBBBB";
        (await a.Client.PutAsJsonAsync("/api/devices/self/push-token", new { token = tokenA }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await b.Client.PutAsJsonAsync("/api/devices/self/push-token", new { token = tokenB }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var dispatcher = _factory.Services.GetRequiredService<iPath.Infrastructure.Push.PushDispatcher>();

        _factory.Push.Delay = TimeSpan.FromSeconds(30);
        await RowAsync(accountA.Id);
        await dispatcher.IdleAsync();
        _factory.Push.Delay = TimeSpan.Zero;
        await RowAsync(accountB.Id);
        await dispatcher.IdleAsync();

        _factory.Push.Sent.Select(s => s.Token).Should().Equal([tokenA, tokenB], "the first push hung and was cut off; the second one was still sent");
    }

    private async Task RowAsync(Guid owner)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Push cap");
        var group = await _factory.CreateGroupAsync(community.Id, iPath.Domain.Groups.GroupMembershipMode.Inherit, Ct);
        var author = await _factory.CreateAccountAsync("push-cap-author", Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, author.Id, iPath.Domain.Cases.CaseState.Published, Ct);
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db => db.Notifications.Add(iPath.Domain.Notifications.Notification.CaseNew(Guid.CreateVersion7(now), owner, author.Id, @case.Id, now)), Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqlitePushConfigurationTests(SqlitePushConfiguredFactory factory) : PushConfigurationTests(factory), IClassFixture<SqlitePushConfiguredFactory>;

public sealed class PostgresPushConfigurationTests(PostgresPushConfiguredFactory factory) : PushConfigurationTests(factory), IClassFixture<PostgresPushConfiguredFactory>;

// A host whose environment names a Firebase project and a key file (made here, in its own temporary folder, removed with the host).
internal static class PushConfiguredFiles
{
    public static (string Folder, IReadOnlyDictionary<string, string> Settings) Make()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ipath-push-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "key.json");
        File.WriteAllText(file, PushTests.NewKeyJson("config@config-project-1.iam.gserviceaccount.com"));
        return (folder, new Dictionary<string, string> { ["Push:Fcm:ProjectId"] = "config-project-1", ["Push:Fcm:ServiceAccountKeyFile"] = file, ["RateLimiting:PushToken:PermitLimit"] = "3", ["Push:SendCap"] = "00:00:01" });
    }
}

public sealed class SqlitePushConfiguredFactory : ApiFactory
{
    private readonly string _folder;

    public SqlitePushConfiguredFactory()
        : this(PushConfiguredFiles.Make())
    {
    }

    private SqlitePushConfiguredFactory((string Folder, IReadOnlyDictionary<string, string> Settings) made)
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
        _folder = made.Folder;
        ExtraSettings = made.Settings;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }
}

public sealed class PostgresPushConfiguredFactory : ApiFactory
{
    private readonly string _folder;

    public PostgresPushConfiguredFactory()
        : this(PushConfiguredFiles.Make())
    {
    }

    private PostgresPushConfiguredFactory((string Folder, IReadOnlyDictionary<string, string> Settings) made)
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
    {
        _folder = made.Folder;
        ExtraSettings = made.Settings;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }
}
