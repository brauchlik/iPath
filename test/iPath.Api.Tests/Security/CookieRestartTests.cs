using System.Net;
using iPath.Api.Tests.Infrastructure;
using iPath.Api.Tests.Mail;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Security;

// Two hosts, one after the other, on the same database: a cookie issued by the first is accepted by the second,
// because the Data Protection keys that encrypt it live in the database. The second host must find its key ring there;
// keys in a folder on this machine (the Data Protection default) would let the cookie through for the wrong reason.
public abstract class CookieRestartTests(TestBackend backend)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cookie_HostRestarts_StillAcceptedWithTheKeysFromTheDatabase()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        string cookie;
        await using (var first = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime)))
        {
            await first.InitializeAsync();
            var account = await first.CreateAccountAsync("restart", Ct);
            using var browser = first.CreateBrowser();
            var login = await browser.LoginAsync(account.Email, account.Password, Ct);
            login.StatusCode.Should().Be(HttpStatusCode.NoContent);
            cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-iPath=", StringComparison.Ordinal)).Split(';')[0];
        }

        await using var second = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime));
        await second.InitializeAsync();
        using var client = second.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/account/me");
        request.Headers.Add("Cookie", cookie);

        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await second.WithDbContextAsync(db => db.DataProtectionKeys.AsNoTracking().Select(k => k.FriendlyName).ToListAsync(Ct));
        var used = second.Services.GetRequiredService<IKeyManager>().GetAllKeys().Select(k => $"key-{k.KeyId:D}");
        stored.Should().NotBeEmpty().And.BeEquivalentTo(used);
    }
}

public sealed class SqliteCookieRestartTests(SqliteBackend fixture)
    : CookieRestartTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time) => new SqliteApiFactory(backend) { Time = time };
}

public sealed class PostgresCookieRestartTests(PostgresBackend fixture)
    : CookieRestartTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time) => new PostgresApiFactory(backend) { Time = time };
}
