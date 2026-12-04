using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// D1, break glass behind the host command (BreakGlass), on both providers: what a reset means at the next sign-in, the
// end of running sessions, and that the password reaches no log.
public abstract class BreakGlassTests(ApiFactory factory)
{
    private const string CliPassword = "Operator-Set-55!";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_NextSignIn_MustChooseANewPasswordThenSignedIn()
    {
        var account = await _factory.CreateAccountAsync("glassflow", Ct);
        var logsBefore = _factory.Logs.Events.Count;
        (await RunAsync(g => g.ResetPasswordAsync(account.UserName, CliPassword, "ops", Ct))).Outcome.Should().Be(BreakGlassOutcome.Done);
        using var browser = _factory.CreateBrowser();

        var old = await browser.LoginAsync(account.Email, account.Password, Ct);
        var login = await browser.LoginAsync(account.Email, CliPassword, Ct);

        old.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        login.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var problem = JsonDocument.Parse(await login.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("code").GetString().Should().Be("Account.PasswordChangeRequired");
        problem.RootElement.GetProperty("reason").GetString().Should().Be("PasswordReset");
        var proof = problem.RootElement.GetProperty("proof").GetString();
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the proof is no session");

        var same = await browser.PostAsJsonAsync("/api/account/password/legacy", new { userId = account.Id, proof, newPassword = CliPassword }, Ct);
        var chosen = await browser.PostAsJsonAsync("/api/account/password/legacy", new { userId = account.Id, proof, newPassword = TestAccounts.OtherPassword }, Ct);

        same.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await same.ProblemCodeAsync(Ct)).Should().Be("Account.PasswordUnchanged");
        chosen.StatusCode.Should().Be(HttpStatusCode.NoContent, await chosen.Content.ReadAsStringAsync(Ct));
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindUserAsync(account.Id, Ct)).MustChangePassword.Should().BeFalse();
        _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).Should().NotContain(t => t.Contains(CliPassword, StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_LiveSession_EndsAtTheNextRevalidation()
    {
        var (session, account) = await _factory.SignedInClientAsync("glasssession", Ct);

        await RunAsync(g => g.ResetPasswordAsync(account.Email, CliPassword, "ops", Ct));
        _factory.Time.Advance(TimeSpan.FromMinutes(3));

        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unlock_LockedOutAccount_SignsInAgain()
    {
        var account = await _factory.CreateAccountAsync("glassunlock", Ct);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync(account.Email, "Wrong-password-9", Ct);
        }

        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await RunAsync(g => g.UnlockAsync(account.Email, "ops", Ct))).Outcome.Should().Be(BreakGlassOutcome.Done);

        (await browser.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.WithDbContextAsync(db => db.SignInFailures.CountAsync(Ct))).Should().Be(0);
    }

    // Fix round R4: the reset lifts the lockout and the failure count, as a reset by mail does; a ban stays.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetPassword_LockedOutAccount_LockoutAndCountClearedBanKept(bool banned)
    {
        var account = await _factory.CreateAccountAsync("glasslocked", Ct);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync(account.Email, "Wrong-password-9", Ct);
        }

        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == account.Id).AccessFailedCount = 2, Ct);
        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().NotBeNull();
        if (banned)
        {
            await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);
        }

        (await RunAsync(g => g.ResetPasswordAsync(account.Email, CliPassword, "ops", Ct))).Outcome.Should().Be(BreakGlassOutcome.Done);

        var user = await _factory.FindUserAsync(account.Id, Ct);
        (user.LockoutEnd, user.AccessFailedCount, user.Status).Should().Be((null, 0, banned ? AccountStatus.Banned : AccountStatus.Active));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_WeakPassword_RefusedWithTheRules()
    {
        var account = await _factory.CreateAccountAsync("glassweak", Ct);

        var result = await RunAsync(g => g.ResetPasswordAsync(account.Email, "weak", "ops", Ct));

        result.Outcome.Should().Be(BreakGlassOutcome.WeakPassword);
        result.Broken.Should().NotBeEmpty();
        (await _factory.FindUserAsync(account.Id, Ct)).MustChangePassword.Should().BeFalse();
    }

    private async Task<BreakGlassResult> RunAsync(Func<BreakGlass, Task<BreakGlassResult>> run)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<BreakGlass>());
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteBreakGlassTests(SqliteApiFactory factory) : BreakGlassTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresBreakGlassTests(PostgresApiFactory factory) : BreakGlassTests(factory), IClassFixture<PostgresApiFactory>;
