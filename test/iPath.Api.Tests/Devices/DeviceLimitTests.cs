using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.Devices;
using Microsoft.Extensions.Configuration;

namespace iPath.Api.Tests.Devices;

// MOB1: the real limits (rate limits per address and per user, the Mobile:* settings) in a host of their own: every other class runs with
// limits that never bite.
public sealed class DeviceLimitTests(DeviceLimitTests.LimitedApiFactory factory) : IClassFixture<DeviceLimitTests.LimitedApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_MoreThanThePermitsFromOneAddress_429_WrongCodesCountToo()
    {
        factory.SkipIfUnavailable();
        using var app = factory.CreateAppClient();
        var answers = new List<HttpStatusCode>();

        for (var i = 0; i < 4; i++)
        {
            answers.Add((await app.PostAsJsonAsync("/api/devices/pair", new { code = "ZZZZZZZZ" }, Ct)).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.TooManyRequests);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_MoreThanThePermitsByOneUser_429_AnotherUserHasABudgetOfItsOwn()
    {
        factory.SkipIfUnavailable();
        var (browser, _) = await factory.SignedInClientAsync("lim-create", Ct);
        var (other, _) = await factory.SignedInClientAsync("lim-other", Ct);
        var answers = new List<HttpStatusCode>();

        for (var i = 0; i < 3; i++)
        {
            answers.Add((await browser.PostAsync("/api/devices/pairing-codes", null, Ct)).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        (await other.PostAsync("/api/devices/pairing-codes", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_Configured_MinimumVersionAndDeviceLimitAreUsed()
    {
        factory.SkipIfUnavailable();
        var (browser, account) = await factory.SignedInClientAsync("lim-settings", Ct);
        await factory.SeedDeviceAsync(account.Id, "One", Ct);
        await factory.SeedDeviceAsync(account.Id, "Two", Ct);
        using var app = factory.CreateAppClient();

        var version = await app.GetFromJsonAsync<Dictionary<string, string>>("/api/version", Ct);
        var refused = await browser.PostAsync("/api/devices/pairing-codes", null, Ct);

        version!["minimumAppVersion"].Should().Be("1.2.0");
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Conflict, "Device.LimitReached");
        (await refused.Content.ReadAsStringAsync(Ct)).Should().Contain("limit of 2");
    }

    // A phone that keeps reconnecting uses up its own opens, not the browser's.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StreamOpens_ADeviceHasItsOwnBudget_TheBrowsersIsLeft()
    {
        factory.SkipIfUnavailable();
        var (browser, account) = await factory.SignedInClientAsync("lim-stream", Ct);
        var device = await factory.SeedDeviceAsync(account.Id, "Phone", Ct);
        var answers = new List<HttpStatusCode>();

        for (var i = 0; i < 3; i++)
        {
            using var response = await device.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/notifications/stream"), HttpCompletionOption.ResponseHeadersRead, Ct);
            answers.Add(response.StatusCode);
        }

        using var browserOpen = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/notifications/stream"), HttpCompletionOption.ResponseHeadersRead, Ct);

        answers.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        browserOpen.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // MOB3: the sync budget is the account's, shared by its devices and its browser.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sync_MoreThanThePermitsOfAnAccount_429_AcrossTwoDevices()
    {
        factory.SkipIfUnavailable();
        var (_, account) = await factory.SignedInClientAsync("lim-sync", Ct);
        var phone = await factory.SeedDeviceAsync(account.Id, "Phone", Ct);
        var tablet = await factory.SeedDeviceAsync(account.Id, "Tablet", Ct);
        var answers = new List<HttpStatusCode>();

        foreach (var client in new[] { phone.Client, tablet.Client, phone.Client, tablet.Client })
        {
            answers.Add((await client.PostAsJsonAsync("/api/sync", new { }, Ct)).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            PairingRedeemPermits = 3;
            PairingCreatePermits = 2;
            StreamOpenPermits = 2;
            ExtraSettings = new Dictionary<string, string>
            {
                ["Mobile:MinimumAppVersion"] = "1.2.0",
                ["Mobile:MaxDevicesPerAccount"] = "2",
                ["RateLimiting:Sync:PermitLimit"] = "3",
            };
        }
    }
}

public sealed class MobileConfigurationTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public void FromConfiguration_Nothing_AgreedDefaults()
    {
        var settings = MobileConfiguration.FromConfiguration(new ConfigurationBuilder().Build());

        settings.TokenUnusedDays.Should().Be(90);
        settings.MaxDevicesPerAccount.Should().Be(5);
        settings.MinimumAppVersion.Should().Be("0");
        settings.AllowedOrigins.Should().Equal("https://localhost");
        settings.SyncOverlapSeconds.Should().Be(300);
        settings.SyncActivityDays.Should().Be(60);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Mobile:TokenUnusedDays", "0")]
    [InlineData("Mobile:MaxDevicesPerAccount", "0")]
    [InlineData("Mobile:SyncOverlapSeconds", "29")]
    [InlineData("Mobile:SyncOverlapSeconds", "3601")]
    [InlineData("Mobile:SyncActivityDays", "0")]
    [InlineData("Mobile:SyncActivityDays", "366")]
    [InlineData("Mobile:MinimumAppVersion", " ")]
    [InlineData("Mobile:AllowedOrigins:0", "*")]
    [InlineData("Mobile:AllowedOrigins:0", "https://*.example.com")]
    [InlineData("Mobile:AllowedOrigins:0", "https://localhost/app")]
    [InlineData("Mobile:AllowedOrigins:0", "localhost")]
    public void FromConfiguration_OutOfRangeOrWildcard_StopsTheHost(string key, string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = value }).Build();

        var act = () => MobileConfiguration.FromConfiguration(configuration);

        act.Should().Throw<InvalidOperationException>().WithMessage("*Mobile:*");
    }
}
