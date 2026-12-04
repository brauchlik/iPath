using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Devices;

namespace iPath.Api.Tests.Devices;

// MOB1: what depends on the clock, in a class of its own because it moves the fake clock by months: a device unused for Mobile:TokenUnusedDays
// is refused and shown as expired, and "last used on" is written at most every few minutes.
public abstract class DeviceTimeTests(ApiFactory factory)
{
    private static readonly TimeSpan Unused = TimeSpan.FromDays(90);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Never used, so nothing but the paired-on time counts: usable until the last second, refused at exactly the unused-for time.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Expiry_NeverUsedDevice_RefusedAtExactlyTheUnusedDays_AndShownExpired_NotCounted()
    {
        var account = await _factory.CreateAccountAsync("expiry", Ct);
        var start = _factory.Time.GetUtcNow();
        var justBefore = await _factory.SeedDeviceAsync(account.Id, "Just before", Ct);
        var atBoundary = await _factory.SeedDeviceAsync(account.Id, "At boundary", Ct);

        _factory.Time.Advance(Unused - TimeSpan.FromSeconds(1));
        (await justBefore.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));

        await AccountTests.AssertProblemAsync(await atBoundary.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Unauthorized, "Device.Expired");
        (await justBefore.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "its own use a second ago moved the window");
        var browser = await _factory.SignInAsync(account, Ct);
        var list = await browser.GetFromJsonAsync<List<DeviceDto>>("/api/devices", Ct);
        list!.Single(d => d.Name == "At boundary").Should().BeEquivalentTo(new { Expired = true, PairedOn = start });
        list!.Single(d => d.Name == "Just before").Expired.Should().BeFalse();
        for (var i = 0; i < 4; i++)
        {
            await _factory.SeedDeviceAsync(account.Id, $"New {i}", Ct);
        }

        (await browser.PostAsync("/api/devices/pairing-codes", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Conflict, "five active: the expired one does not count, the other five do");
        (await browser.DeleteAsync($"/api/devices/{atBoundary.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "an expired device can still be removed");
    }

    // The unused time runs from the last use, not from pairing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Expiry_UsedDevice_CountsFromTheLastUse()
    {
        var account = await _factory.CreateAccountAsync("expiry-used", Ct);
        var device = await _factory.SeedDeviceAsync(account.Id, "Used", Ct);
        _factory.Time.Advance(TimeSpan.FromDays(60));
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        _factory.Time.Advance(TimeSpan.FromDays(60));
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(Unused);

        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // The write on the request path: the first use, then no more often than the granularity, one set-based update.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LastUsedOn_WrittenOnFirstUse_ThenAtMostEveryFiveMinutes()
    {
        var account = await _factory.CreateAccountAsync("lastused", Ct);
        var device = await _factory.SeedDeviceAsync(account.Id, "Used", Ct);
        var first = _factory.Time.GetUtcNow();
        (await _factory.FindDeviceAsync(device.Id, Ct)).LastUsedOn.Should().BeNull();

        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindDeviceAsync(device.Id, Ct)).LastUsedOn.Should().Be(first);
        _factory.Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindDeviceAsync(device.Id, Ct)).LastUsedOn.Should().Be(first, "inside the granularity nothing is written");
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _factory.FindDeviceAsync(device.Id, Ct)).LastUsedOn.Should().Be(first + TimeSpan.FromMinutes(5));
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDeviceTimeTests(SqliteApiFactory factory) : DeviceTimeTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDeviceTimeTests(PostgresApiFactory factory) : DeviceTimeTests(factory), IClassFixture<PostgresApiFactory>;
