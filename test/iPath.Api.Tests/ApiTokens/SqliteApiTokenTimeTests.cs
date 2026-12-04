using System.Net;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.ApiTokens;

// TOKEN1: what depends on the clock, in a class (and a host) of its own because it moves the fake clock by weeks and fills the address's
// refusal counter. Sqlite only: the lookup, the update and the throttle do not depend on the provider (the other class runs on both).
public sealed class SqliteApiTokenTimeTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Questionnaires = "/api/admin/questionnaires";

    // Usable until the last second, refused from exactly ExpiresOn (with a Refused entry); "last used" is written at most once per granularity.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Expiry_RefusedFromExactlyExpiresOn_LastUsedWrittenOncePerGranularity()
    {
        var (admin, account) = await _factory.SignedInClientAsync("tok-time", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, [.. TestApiTokens.AllScopes], 30);
        (await LastUsedAsync(token.Id)).Should().BeNull("a token that was never used says so");

        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = await LastUsedAsync(token.Id);
        _factory.Time.Advance(MobileSettings.LastUsedGranularity - TimeSpan.FromSeconds(1));
        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var within = await LastUsedAsync(token.Id);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await LastUsedAsync(token.Id);

        first.Should().Be(_factory.Time.GetUtcNow() - MobileSettings.LastUsedGranularity);
        within.Should().Be(first, "two calls within five minutes are one write");
        after.Should().Be(_factory.Time.GetUtcNow());

        _factory.Time.Advance(TimeSpan.FromDays(30) - MobileSettings.LastUsedGranularity - TimeSpan.FromSeconds(1));
        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "one second before the expiry");
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        await AccountTests.AssertProblemAsync(await token.Client.GetAsync(Questionnaires, Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
        (await _factory.ApiTokenAuditAsync(token.Id, "Refused", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("Expired");
        (await (await _factory.SignInAsync(account, Ct)).GetStringAsync("/api/admin/api-tokens", Ct)).Should().Contain("\"state\":\"Expired\"");
    }

    // The "Used" entry is one per token, method, route pattern and status within five minutes (images and files included): repeated reads add none,
    // another route or another status is a new entry, and after five minutes the same call is written again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Used_OnePerTokenRouteAndStatusInFiveMinutes()
    {
        var (admin, _) = await _factory.SignedInClientAsync("tok-used", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);

        for (var i = 0; i < 3; i++)
        {
            (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await token.Client.PostAsync(Questionnaires, null, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _factory.ApiTokenAuditAsync(token.Id, "Used", 2, Ct)).Should().HaveCount(2, "the three reads are one entry, the refused write another");
        await Task.Delay(300, Ct);
        (await _factory.ApiTokenAuditAsync(token.Id, "Used", 3, Ct)).Should().HaveCount(2);

        _factory.Time.Advance(MobileSettings.LastUsedGranularity);
        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.ApiTokenAuditAsync(token.Id, "Used", 3, Ct)).Should().HaveCount(3, "five minutes later the same call is written again");
    }

    // After 20 refused tokens from one address, every "ipt_" request from it gets 429 before the database is asked (a valid token is refused too);
    // when the window has passed it goes on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Throttle_TwentyRefusedTokens_ThenTooManyRequestsEvenForAValidToken_UntilTheWindowPasses()
    {
        var (_, account) = await _factory.SignedInClientAsync("tok-throttle", Ct, Roles.Admin);
        var valid = await _factory.SeedApiTokenAsync(account.Id, TestApiTokens.AllScopes, Ct);
        using var wrong = _factory.CreateTokenClient("ipt_wrong");

        // Its own address: the refusal of the expiry test above counts for the default address, and the order of the tests of a class is not fixed.
        const string peer = "198.51.100.77";
        wrong.DefaultRequestHeaders.Add(TestPeerStartupFilter.Header, peer);
        valid.Client.DefaultRequestHeaders.Add(TestPeerStartupFilter.Header, peer);
        for (var i = 0; i < 20; i++)
        {
            (await wrong.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var blocked = await valid.Client.GetAsync(Questionnaires, Ct);

        await AccountTests.AssertProblemAsync(blocked, HttpStatusCode.TooManyRequests, "ApiToken.Throttled");
        blocked.Headers.RetryAfter.Should().NotBeNull();
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        (await valid.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private Task<DateTimeOffset?> LastUsedAsync(Guid id) =>
        _factory.WithDbContextAsync(async db => (await db.ApiTokens.AsNoTracking().SingleAsync(t => t.Id == id, Ct)).LastUsedOn);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}
