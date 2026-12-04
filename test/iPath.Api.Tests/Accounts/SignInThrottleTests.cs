using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Jobs;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// D1, sign-in throttling: failures from one network address are counted in a window, then slowed, then blocked for a
// while; the account lockout (5 failures, 15 minutes) stays as second line, and a password reset by mail lifts it. A
// blocked address gets the same answer whatever it names. Each test signs in from its own address (X-Test-Peer).
public abstract class SignInThrottleTests(ApiFactory factory)
{
    public const int SlowAfter = 3;
    public const int BlockAfter = 5;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SignInThrottleSettings Defaults => SignInThrottleSettings.Defaults;

    // Break check: deciding the block after the account lookup (for existing accounts only) turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_BlockedAddress_SameAnswerForAnExistingAndAnUnknownAccount()
    {
        var peer = NewPeer();
        var account = await _factory.CreateAccountAsync("blocked", Ct);
        await FailAsync(peer, BlockAfter);
        var failedBefore = (await _factory.FindUserAsync(account.Id, Ct)).AccessFailedCount;

        var existingRight = await LoginAsync(peer, account.Email, account.Password);
        var existingWrong = await LoginAsync(peer, account.UserName, "Wrong-password-9");
        var unknown = await LoginAsync(peer, Mailpit.Recipient("nobody"), "Wrong-password-9");

        var answers = new[] { existingRight, existingWrong, unknown };
        foreach (var answer in answers)
        {
            answer.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }

        var bodies = await Task.WhenAll(answers.Select(ProblemAsync));
        bodies.Should().AllBeEquivalentTo(bodies[0]);
        bodies[0].Code.Should().Be(AccountErrors.AddressBlocked.Code);
        (await _factory.FindUserAsync(account.Id, Ct)).AccessFailedCount.Should().Be(failedBefore, "a blocked request never reaches the account");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_BlockedAddress_FreeAgainAfterTheBlockDuration()
    {
        var peer = NewPeer();
        var account = await _factory.CreateAccountAsync("unblocked", Ct);
        await FailAsync(peer, BlockAfter);
        (await LoginAsync(peer, account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        _factory.Time.Advance(Defaults.BlockDuration);

        (await LoginAsync(peer, account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_AnotherAddressBlocked_ThisOneUnaffected()
    {
        var account = await _factory.CreateAccountAsync("elsewhere", Ct);
        await FailAsync(NewPeer(), BlockAfter);

        (await LoginAsync(NewPeer(), account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // From SlowAfter failures on, a sign-in from the address waits on the clock before it is decided.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_SlowedAddress_WaitsForTheDelay()
    {
        var peer = NewPeer();
        var account = await _factory.CreateAccountAsync("slowed", Ct);
        await FailAsync(peer, SlowAfter);

        var login = SendLoginAsync(peer, account.Email, account.Password);
        var early = await Task.WhenAny(login, Task.Delay(TimeSpan.FromMilliseconds(500), Ct));

        early.Should().NotBeSameAs(login, "the sign-in waits for the delay");
        for (var i = 0; i < 50 && !login.IsCompleted; i++)
        {
            _factory.Time.Advance(Defaults.Delay);
            await Task.WhenAny(login, Task.Delay(TimeSpan.FromMilliseconds(100), Ct));
        }

        (await login).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Below the slow limit nothing waits (the clock is not advanced here).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_FewFailures_NoDelay()
    {
        var peer = NewPeer();
        var account = await _factory.CreateAccountAsync("quick", Ct);
        await FailAsync(peer, SlowAfter - 1);

        (await LoginAsync(peer, account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // The account lockout stays: five wrong passwords from five addresses (no address limit reached) lock the account,
    // and the right password then gets the uniform 401.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_FiveFailuresFromFiveAddresses_AccountLockedOutSecondLine()
    {
        // Fresh addresses are never slowed: the clock stays still here (the advancing helper would move it on a slow
        // machine and shift the lockout end).
        var account = await _factory.CreateAccountAsync("lockedout", Ct);
        for (var i = 0; i < 5; i++)
        {
            (await SendLoginAsync(NewPeer(), account.Email, "Wrong-password-9")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var lockedAt = _factory.Time.GetUtcNow();
        var right = await SendLoginAsync(NewPeer(), account.Email, account.Password);

        right.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ProblemAsync(right)).Code.Should().Be(AccountErrors.InvalidCredentials.Code);
        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().Be(lockedAt + TimeSpan.FromMinutes(15));
    }

    // Break check: a reset that no longer lifts the lockout turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_LockedOutAccount_LockoutLiftedAndFailureCountReset()
    {
        var account = await _factory.CreateAccountAsync("selfunlock", Ct);
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(NewPeer(), account.Email, "Wrong-password-9");
        }

        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().NotBeNull();
        string token;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            token = await users.GeneratePasswordResetTokenAsync((await users.FindByIdAsync(account.Id.ToString()))!);
        }

        using var browser = _factory.CreateBrowser();
        var reset = await browser.PostAsJsonAsync("/api/account/password/reset", new { userId = account.Id, token, newPassword = TestAccounts.OtherPassword }, Ct);

        reset.StatusCode.Should().Be(HttpStatusCode.NoContent, await reset.Content.ReadAsStringAsync(Ct));
        var user = await _factory.FindUserAsync(account.Id, Ct);
        (user.LockoutEnd, user.AccessFailedCount).Should().Be((null, 0));
        (await LoginAsync(NewPeer(), account.Email, TestAccounts.OtherPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // The failures are counted for unknown and existing accounts alike, and the right password is never one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_FailuresAndSuccesses_OnlyFailuresAreStored()
    {
        var peer = NewPeer();
        var account = await _factory.CreateAccountAsync("counted", Ct);

        await LoginAsync(peer, Mailpit.Recipient("unknown"), "Wrong-password-9");
        await LoginAsync(peer, account.Email, "Wrong-password-9");
        await LoginAsync(peer, account.Email, account.Password);

        (await _factory.WithDbContextAsync(db => db.SignInFailures.CountAsync(f => f.Address == peer, Ct))).Should().Be(2);
    }

    // Fix round R1: one subscriber holds a whole IPv6 /64, so its addresses share one budget; an IPv4 address keeps its
    // budget when it arrives IPv4-mapped.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("2001:db8:{0}::1", "2001:db8:{0}::ffff:2")]
    [InlineData("10.200.{0}.9", "::ffff:10.200.{0}.9")]
    public async Task Login_SameNetworkKey_BlockedTogether(string first, string second)
    {
        var n = Interlocked.Increment(ref _peers) & 255;
        var a = string.Format(System.Globalization.CultureInfo.InvariantCulture, first, n);
        var b = string.Format(System.Globalization.CultureInfo.InvariantCulture, second, n);
        var account = await _factory.CreateAccountAsync("samekey", Ct);
        await FailAsync(a, BlockAfter);

        (await LoginAsync(b, account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_AnotherIPv6Prefix_NotBlocked()
    {
        var n = Interlocked.Increment(ref _peers) & 255;
        var account = await _factory.CreateAccountAsync("otherprefix", Ct);
        await FailAsync($"2001:db8:{n}:1::1", BlockAfter);

        (await LoginAsync($"2001:db8:{n}:2::1", account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Fix round R2: without a remote address nothing is counted by address; such requests never share one bucket.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_NoRemoteAddress_NeitherCountedNorBlocked()
    {
        var account = await _factory.CreateAccountAsync("noaddress", Ct);
        var before = await _factory.WithDbContextAsync(db => db.SignInFailures.CountAsync(Ct));
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < BlockAfter + 1; i++)
        {
            (await browser.LoginAsync(Mailpit.Recipient("unknown"), "Wrong-password-9", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.WithDbContextAsync(db => db.SignInFailures.CountAsync(Ct))).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DailyCleanup_OldFailures_DeletedRunningBlocksKept()
    {
        var (old, blocking) = (NewPeer(), NewPeer());
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(
            db =>
            {
                db.SignInFailures.Add(new SignInFailure(Guid.CreateVersion7(), old, now - Defaults.Window - TimeSpan.FromMinutes(1), null));
                db.SignInFailures.Add(new SignInFailure(Guid.CreateVersion7(), blocking, now - Defaults.Window - TimeSpan.FromMinutes(1), now + TimeSpan.FromMinutes(5)));
            },
            Ct);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var cleanup = scope.ServiceProvider.GetServices<IDailyCleanup>().Single(c => c.Name == "SignInFailures");
            await cleanup.RunAsync(scope.ServiceProvider, Ct);
        }

        var left = await _factory.WithDbContextAsync(db => db.SignInFailures.Where(f => f.Address == old || f.Address == blocking).Select(f => f.Address).ToListAsync(Ct));
        left.Should().BeEquivalentTo([blocking]);
    }

    private static int _peers;

    // A fresh address per call, never one an earlier test slowed or blocked.
    public static string NewPeer()
    {
        var n = Interlocked.Increment(ref _peers);
        return $"10.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}";
    }

    private async Task FailAsync(string peer, int count)
    {
        for (var i = 0; i < count; i++)
        {
            (await LoginAsync(peer, Mailpit.Recipient("unknown"), "Wrong-password-9")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    // A slowed sign-in waits on the fake clock: this one moves the clock on until the answer is there, so a test can
    // fail an address up to its block without hanging.
    private async Task<HttpResponseMessage> LoginAsync(string peer, string identifier, string? password)
    {
        var login = SendLoginAsync(peer, identifier, password);
        for (var i = 0; i < 100 && !login.IsCompleted; i++)
        {
            await Task.WhenAny(login, Task.Delay(TimeSpan.FromMilliseconds(100), Ct));
            if (!login.IsCompleted)
            {
                _factory.Time.Advance(Defaults.Delay);
            }
        }

        return await login;
    }

    private async Task<HttpResponseMessage> SendLoginAsync(string peer, string identifier, string? password)
    {
        using var browser = _factory.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login")
        {
            Content = JsonContent.Create(new { identifier, password }),
        };
        request.Headers.Add(TestPeerStartupFilter.Header, peer);
        var response = await browser.SendAsync(request, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }

    private static async Task<Problem> ProblemAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = json.RootElement;
        return new Problem((int)response.StatusCode, root.GetProperty("title").GetString(), root.GetProperty("detail").GetString(), root.GetProperty("code").GetString());
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private sealed record Problem(int Status, string? Title, string? Detail, string? Code);
}

public sealed class SqliteSignInThrottleTests(SqliteSignInThrottleTests.Factory factory) : SignInThrottleTests(factory), IClassFixture<SqliteSignInThrottleTests.Factory>
{
    public sealed class Factory : ApiFactory
    {
        public Factory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            SignInSlowAfter = SlowAfter;
            SignInBlockAfter = BlockAfter;
        }
    }
}

public sealed class PostgresSignInThrottleTests(PostgresSignInThrottleTests.Factory factory) : SignInThrottleTests(factory), IClassFixture<PostgresSignInThrottleTests.Factory>
{
    public sealed class Factory : ApiFactory
    {
        public Factory()
            : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true)
        {
            SignInSlowAfter = SlowAfter;
            SignInBlockAfter = BlockAfter;
        }
    }
}
