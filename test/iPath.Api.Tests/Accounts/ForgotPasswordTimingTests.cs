using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace iPath.Api.Tests.Accounts;

// The answer takes at least the floor whatever the address is, so the clock tells no known address from an unknown one, also when the
// handler throws and when a duplicate waits behind a slow first request.
public sealed class ForgotPasswordTimingTests(ForgotPasswordTimingTests.FloorApiFactory factory) : IClassFixture<ForgotPasswordTimingTests.FloorApiFactory>
{
    private static readonly TimeSpan Floor = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_KnownAndUnknownAddress_BothTakeAtLeastTheFloor()
    {
        factory.SkipIfUnavailable();
        ScriptedClock.Mode = ScriptedClock.Behaviour.Accept;
        var account = await factory.CreateAccountAsync("forgottiming", Ct);
        using var browser = factory.CreateBrowser();

        foreach (var email in new[] { account.Email, Mailpit.Recipient("nobody") })
        {
            var (response, elapsed) = await TimedAsync(browser, email);
            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            elapsed.Should().BeGreaterThanOrEqualTo(Floor - Slack);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_HandlerThrows_StillAccepted_AfterAtLeastTheFloor()
    {
        factory.SkipIfUnavailable();
        var account = await factory.CreateAccountAsync("forgotthrows", Ct);
        ScriptedClock.Mode = ScriptedClock.Behaviour.Throw;
        using var browser = factory.CreateBrowser();

        var (response, elapsed) = await TimedAsync(browser, account.Email);
        ScriptedClock.Mode = ScriptedClock.Behaviour.Accept;

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        elapsed.Should().BeGreaterThanOrEqualTo(Floor - Slack);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_DuplicateBehindASlowFirstRequest_GivesUpAtTheFloorWithoutRunningTheHandler()
    {
        factory.SkipIfUnavailable();
        var account = await factory.CreateAccountAsync("forgotwait", Ct);
        ScriptedClock.Mode = ScriptedClock.Behaviour.Block;
        ScriptedClock.Reset();
        using var browser = factory.CreateBrowser();
        try
        {
            var first = browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
            await ScriptedClock.Entered.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            var (second, elapsed) = await TimedAsync(browser, account.Email);

            second.StatusCode.Should().Be(HttpStatusCode.Accepted);
            elapsed.Should().BeGreaterThanOrEqualTo(Floor - Slack).And.BeLessThan(Floor + TimeSpan.FromSeconds(5));
            first.IsCompleted.Should().BeFalse("the first request still holds the gate");
            ScriptedClock.Calls.Should().Be(1, "the duplicate never ran the handler");
            ScriptedClock.Release();
            (await first).StatusCode.Should().Be(HttpStatusCode.Accepted);
        }
        finally
        {
            ScriptedClock.Release();
            ScriptedClock.Mode = ScriptedClock.Behaviour.Accept;
        }

        (await factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email, Ct))).Should().Be(1, "only the first request queued a mail");
    }

    private static async Task<(HttpResponseMessage Response, TimeSpan Elapsed)> TimedAsync(HttpClient browser, string email)
    {
        var started = TimeProvider.System.GetTimestamp();
        var response = await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = email }, Ct);
        return (response, TimeProvider.System.GetElapsedTime(started));
    }

    public sealed class FloorApiFactory : ApiFactory
    {
        public FloorApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ForgotPasswordFloor = Floor;
            ExtraServices = services =>
            {
                services.RemoveAll<IOperationClock>();
                services.AddScoped<IOperationClock, ScriptedClock>();
            };
        }
    }

    // Replaces the operation clock, which the handler reads only for an account it found: accepts, throws, or blocks the first read until
    // released, so the handler's duration is the test's. (The generated handler builds the mail queue itself, so the clock is the seam.)
    public sealed class ScriptedClock(TimeProvider time) : IOperationClock
    {
        public enum Behaviour { Accept, Throw, Block }

        private static readonly SemaphoreSlim Gate = new(0);
        private static int _blocked;

        public static Behaviour Mode { get; set; }

        public static SemaphoreSlim Entered { get; private set; } = new(0);

        public static int Calls => Volatile.Read(ref _blocked);

        public static void Reset()
        {
            Entered = new SemaphoreSlim(0);
            Volatile.Write(ref _blocked, 0);
        }

        public static void Release() => Gate.Release(8);

        public DateTimeOffset UtcNow
        {
            get
            {
                switch (Mode)
                {
                    case Behaviour.Throw:
                        throw new InvalidOperationException("scripted failure");
                    case Behaviour.Block:
                        Interlocked.Increment(ref _blocked);
                        Entered.Release();
                        Gate.Wait();
                        break;
                }

                return time.GetUtcNow();
            }
        }
    }
}
