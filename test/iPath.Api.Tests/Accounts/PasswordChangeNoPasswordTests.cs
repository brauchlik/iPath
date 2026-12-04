using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;

namespace iPath.Api.Tests.Accounts;

// ACCT1: an account without a local password (it signs in with Google) has nothing to compare a "current password" with. The change is refused as such and never
// counted as a failed attempt, so the form cannot lock the person out of their own account.
public abstract class PasswordChangeNoPasswordTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Change_AccountWithoutAPassword_IsRefusedEveryTime_WithoutCountingAFailure()
    {
        var googleOnly = await _factory.CreateAccountAsync("pw-none", Ct, password: null);
        using var browser = _factory.CreateBrowser();
        _ = await browser.ExternalSignInAsync(FakeExternalIdentity.For(googleOnly.Email), Ct);

        for (var attempt = 0; attempt < 7; attempt++)
        {
            var response = await browser.PostAsJsonAsync("/api/account/password/change", new { currentPassword = "anything-1A!", newPassword = TestAccounts.Password }, Ct);
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.NoPassword");
        }

        var stored = await _factory.FindUserAsync(googleOnly.Id, Ct);
        stored.AccessFailedCount.Should().Be(0);
        stored.LockoutEnd.Should().BeNull();
        stored.PasswordHash.Should().BeNull();
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqlitePasswordChangeNoPasswordTests(SqliteApiFactory factory) : PasswordChangeNoPasswordTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresPasswordChangeNoPasswordTests(PostgresApiFactory factory) : PasswordChangeNoPasswordTests(factory), IClassFixture<PostgresApiFactory>;
