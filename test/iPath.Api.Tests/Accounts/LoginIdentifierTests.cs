using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;

namespace iPath.Api.Tests.Accounts;

// A7: sign in with the email or the user name, one uniform refusal, one lockout per account.
public abstract class LoginIdentifierTests(ApiFactory factory)
{
    private const string WrongPassword = "Wrong-password-1";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("email")]
    [InlineData("user name")]
    [InlineData("user name, upper case")]
    [InlineData("user name, lower case")]
    [InlineData("user name, surrounding spaces")]
    public async Task Login_EmailOrUserNameInAnySpelling_SignsInAsTheAccount(string identifier)
    {
        var account = await _factory.CreateAccountAsync("ident", Ct, userName: TestAccounts.NewUserName("MixedCase"));
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(Spell(account, identifier), account.Password, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Id.Should().Be(account.Id);
    }

    // The collision rule: an email match always wins. The account whose (imported) user name has the shape of another
    // account's address cannot sign in with that name; it signs in with its own address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_UserNameEqualsAnotherAccountsEmail_TheEmailWins()
    {
        var owner = await _factory.CreateAccountAsync("owner", Ct);
        var shaped = await _factory.CreateAccountAsync("shaped", Ct, password: TestAccounts.OtherPassword, userName: owner.Email.ToUpperInvariant());
        using var asOwner = _factory.CreateBrowser();
        using var asShaped = _factory.CreateBrowser();
        using var byOwnEmail = _factory.CreateBrowser();

        var shapedByName = await asShaped.LoginAsync(shaped.UserName, shaped.Password, Ct);
        var countedOnOwner = (await _factory.FindUserAsync(owner.Id, Ct)).AccessFailedCount;
        var ownerByEmail = await asOwner.LoginAsync(owner.Email, owner.Password, Ct);
        var shapedByEmail = await byOwnEmail.LoginAsync(shaped.Email, shaped.Password, Ct);

        await AccountTests.AssertProblemAsync(shapedByName, HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        ownerByEmail.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await asOwner.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Id.Should().Be(owner.Id);
        shapedByEmail.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await byOwnEmail.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Id.Should().Be(shaped.Id);
        countedOnOwner.Should().Be(1, "the name attempt was a wrong password for the owner's account");
        (await _factory.FindUserAsync(shaped.Id, Ct)).AccessFailedCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongPasswordByUserName_SameAnswerAsByEmailAndAsUnknown()
    {
        var account = await _factory.CreateAccountAsync("sameident", Ct);
        using var browser = _factory.CreateBrowser();

        var unknown = await browser.LoginAsync(TestAccounts.NewUserName("nobody"), WrongPassword, Ct);
        var byName = await browser.LoginAsync(account.UserName, WrongPassword, Ct);
        var byEmail = await browser.LoginAsync(account.Email, WrongPassword, Ct);
        var unknownEmail = await browser.LoginAsync(Mailpit.Recipient("nobody"), WrongPassword, Ct);

        await AccountTests.AssertProblemAsync(unknown, HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        await AccountTests.AssertSameAnswerAsync(byName, unknown);
        await AccountTests.AssertSameAnswerAsync(byEmail, unknown);
        await AccountTests.AssertSameAnswerAsync(unknownEmail, unknown);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongPasswordsByEmailAndUserNameAlternately_OneLockout()
    {
        var account = await _factory.CreateAccountAsync("lockident", Ct);
        using var browser = _factory.CreateBrowser();

        for (var i = 0; i < 5; i++)
        {
            await browser.LoginAsync(i % 2 == 0 ? account.Email : account.UserName, WrongPassword, Ct);
        }

        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().Be(_factory.Time.GetUtcNow() + TimeSpan.FromMinutes(15));
        await AccountTests.AssertProblemAsync(await browser.LoginAsync(account.UserName, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        await AccountTests.AssertProblemAsync(await browser.LoginAsync(account.Email, account.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // Both ways into one account take that account's turn, so a parallel burst mixing them is counted one by one: the
    // first five lock the account, the rest meet the lock. Without the shared turn the two ways race on the account's
    // concurrency stamp.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongPasswordsInParallelByEmailAndUserName_NoServerErrorAndLockedOnce()
    {
        var account = await _factory.CreateAccountAsync("parident", Ct);
        string[] identifiers = [account.Email, account.UserName, account.UserName.ToUpperInvariant(), $" {account.Email.ToUpperInvariant()} "];
        var conflictsBefore = ConcurrencyConflicts();

        var codes = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
        {
            using var browser = _factory.CreateBrowser();
            return (await browser.LoginAsync(identifiers[i % identifiers.Length], WrongPassword, Ct)).StatusCode;
        }));

        codes.Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
        (await _factory.FindUserAsync(account.Id, Ct)).LockoutEnd.Should().Be(_factory.Time.GetUtcNow() + TimeSpan.FromMinutes(15));
        (ConcurrencyConflicts() - conflictsBefore).Should().Be(0, "every attempt waited for the account's turn");
    }

    private int ConcurrencyConflicts() =>
        _factory.Logs.Events.Count(e => e.Exception is Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException);

    // Fix 1 (review): a new or changed email may not equal an existing user name, on every path that sets one, or the
    // email-first lookup would take the legacy user's way in by name.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("register")]
    [InlineData("google")]
    [InlineData("admin email change")]
    [InlineData("admin reactivation")]
    public async Task NewEmail_EqualToALegacyUserName_RefusedAndTheNameStillSignsIn(string path)
    {
        var legacyName = $"{TestAccounts.NewUserName("old")}@old-host.example.test";
        var legacy = await _factory.CreateAccountAsync("legacyname", Ct, userName: legacyName);
        var typed = legacyName.ToUpperInvariant();
        using var browser = _factory.CreateBrowser();

        var response = path switch
        {
            "register" => await RegisterAsync(browser, typed),
            "google" => await GoogleCompleteAsync(browser, typed),
            _ => await AdminSetEmailAsync(path == "admin reactivation", typed),
        };

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Account.EmailIsUserName");
        using var asLegacy = _factory.CreateBrowser();
        (await asLegacy.LoginAsync(legacyName, legacy.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await asLegacy.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Id.Should().Be(legacy.Id);
    }

    private async Task<HttpResponseMessage> RegisterAsync(HttpClient browser, string email)
    {
        await _factory.OpenFrontPageRegistrationAsync();
        return await browser.PostAsJsonAsync(
            "/api/account/register",
            new { email, password = TestAccounts.Password, userName = TestAccounts.NewUserName("new"), firstName = "A", familyName = "B" },
            Ct);
    }

    private async Task<HttpResponseMessage> GoogleCompleteAsync(HttpClient browser, string email)
    {
        await _factory.OpenFrontPageRegistrationAsync();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct, returnUrl: "/welcome");
        return await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("newgoogle"), firstName = "Grace", familyName = "Hopper" }, Ct);
    }

    private async Task<HttpResponseMessage> AdminSetEmailAsync(bool reactivate, string email)
    {
        var (admin, _) = await _factory.SignedInClientAsync("emailadmin", Ct, Roles.Admin);
        var target = await _factory.CreateAccountAsync("emailtarget", Ct);
        if (reactivate)
        {
            await _factory.SetStatusAsync(target.Id, AccountStatus.Disabled, Ct);
            return await admin.PostAsJsonAsync($"/api/admin/users/{target.Id}/reactivate", new { email }, Ct);
        }

        return await admin.PutAsJsonAsync($"/api/admin/users/{target.Id}/email", new { email }, Ct);
    }

    // The timing rule, checked in code: whichever way the identifier matched, or none, exactly one hash is verified.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("email, right password")]
    [InlineData("email, wrong password")]
    [InlineData("user name, right password")]
    [InlineData("user name, wrong password")]
    [InlineData("user name equal to another account's email")]
    [InlineData("unknown user name")]
    [InlineData("unknown email")]
    public async Task Login_EveryIdentifierPath_PaysExactlyOnePasswordHash(string path)
    {
        var account = await _factory.CreateAccountAsync("hashident", Ct);
        var shaped = await _factory.CreateAccountAsync("hashshaped", Ct, password: TestAccounts.OtherPassword, userName: account.Email.ToUpperInvariant());
        using var browser = _factory.CreateBrowser();
        var (identifier, password) = path switch
        {
            "email, right password" => (account.Email, account.Password),
            "email, wrong password" => (account.Email, WrongPassword),
            "user name, right password" => (account.UserName, account.Password),
            "user name, wrong password" => (account.UserName, WrongPassword),
            "user name equal to another account's email" => (shaped.UserName, shaped.Password),
            "unknown user name" => (TestAccounts.NewUserName("nobody"), WrongPassword),
            _ => (Mailpit.Recipient("nobody"), WrongPassword),
        };
        var before = _factory.Hasher.Verifications;

        await browser.LoginAsync(identifier, password, Ct);

        (_factory.Hasher.Verifications - before).Should().Be(1);
    }

    private static string Spell(TestAccount account, string identifier) => identifier switch
    {
        "email" => account.Email,
        "user name" => account.UserName,
        "user name, upper case" => account.UserName.ToUpperInvariant(),
        "user name, lower case" => account.UserName.ToLowerInvariant(),
        _ => $"  {account.UserName} ",
    };

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLoginIdentifierTests(SqliteApiFactory factory) : LoginIdentifierTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLoginIdentifierTests(PostgresApiFactory factory) : LoginIdentifierTests(factory), IClassFixture<PostgresApiFactory>;
