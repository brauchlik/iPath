using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Infrastructure.Identity;
using iPath.Infrastructure.LegacyImport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// The first login of an imported account, through HTTP: by the old password (once), by Google, or by a reset link.
public abstract class LegacyTakeoverTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The old password works in any spelling of the address a normal login accepts; afterwards it is the account's
    // Identity password, the wrapped one is gone and the legacy reference stays.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("exact")]
    [InlineData("upper case")]
    [InlineData("surrounding spaces")]
    public async Task Login_StrongLegacyPassword_SignedInAndWrappedHashGone(string spelling)
    {
        var row = LegacyAccounts.Row("strong");
        await _factory.ImportAsync(legacy, Ct, row);
        var email = spelling switch
        {
            "upper case" => row.Email.ToUpperInvariant(),
            "surrounding spaces" => $"  {row.Email} ",
            _ => row.Email,
        };
        using var browser = _factory.CreateBrowser();
        var now = _factory.Time.GetUtcNow();

        var response = await browser.LoginAsync(email, row.Password, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user.Should().BeEquivalentTo(new { LegacyPasswordHash = (string?)null, TakenOverOn = (DateTimeOffset?)now });
        user!.PasswordHash.Should().NotBeNull();
        await AssertLegacyLoginKeptAsync(user.Id, row.Id);
        (await _factory.AuditOfAsync(user.Id, Ct)).Should().ContainSingle(e => e.Action == "TakenOver")
            .Which.Should().BeEquivalentTo(new { Payload = "{\"Method\":\"LegacyPassword\"}", UserId = user.Id.ToString() });
        using var again = _factory.CreateBrowser();
        (await again.LoginAsync(row.Email, row.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "now as the Identity password");
    }

    // Someone who got hold of the legacy table types the MD5 itself: it is not the password.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_TheLegacyMd5ItselfAsPassword_RefusedLikeAWrongPassword()
    {
        var row = LegacyAccounts.Row("md5typed");
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(row.Email, LegacyPassword.Md5Hex(row.Password), Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WeakLegacyPassword_PasswordChangeRequiredWithProofAndNoSession()
    {
        var row = LegacyAccounts.Row("weak", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(row.Email, row.Password, Ct);

        var change = await ChangeRequiredAsync(response);
        change.UserId.Should().Be((await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id);
        change.Proof.Should().NotBeNullOrEmpty();
        change.PasswordRules.Should().Equal("length", "upper", "lower", "digit", "symbol");
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LegacyPasswordHash.Should().NotBeNull("nothing is taken over yet");
    }

    // D1 (the maintainer saw a 401 once by user name where the email gave 403): most migrated users sign in by user name. Every
    // spelling of the name or the address reaches the same step, with the same status and the same body shape. The
    // stored name has mixed case and an umlaut; "decomposed" types it as NFD (as some keyboards and systems send it).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("email")]
    [InlineData("email upper case")]
    [InlineData("email lower case")]
    [InlineData("user name")]
    [InlineData("user name upper case")]
    [InlineData("user name lower case")]
    [InlineData("user name with spaces")]
    [InlineData("user name decomposed")]
    public async Task Login_WeakLegacyPasswordByAnyIdentifier_SamePasswordChangeRequired(string spelling)
    {
        var row = LegacyAccounts.Row("byname", LegacyAccounts.WeakPassword) with { UserName = $"Dr.Müller-{Guid.NewGuid():N}"[..24] };
        await _factory.ImportAsync(legacy, Ct, row);
        var identifier = spelling switch
        {
            "email upper case" => row.Email.ToUpperInvariant(),
            "email lower case" => row.Email.ToLowerInvariant(),
            "user name" => row.UserName,
            "user name upper case" => row.UserName.ToUpperInvariant(),
            "user name lower case" => row.UserName.ToLowerInvariant(),
            "user name with spaces" => $" {row.UserName}  ",
            "user name decomposed" => row.UserName.Normalize(System.Text.NormalizationForm.FormD),
            _ => row.Email,
        };
        using var byEmail = _factory.CreateBrowser();
        using var browser = _factory.CreateBrowser();
        var reference = await byEmail.LoginAsync(row.Email, row.Password, Ct);

        var response = await browser.LoginAsync(identifier, row.Password, Ct);

        var change = await ChangeRequiredAsync(response);
        change.UserId.Should().Be((await _factory.FindByLegacyIdAsync(row.Id, Ct))!.Id);
        using var expected = JsonDocument.Parse(await reference.Content.ReadAsStringAsync(Ct));
        using var actual = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        actual.RootElement.EnumerateObject().Select(p => p.Name).Where(n => n != "traceId")
            .Should().BeEquivalentTo(expected.RootElement.EnumerateObject().Select(p => p.Name).Where(n => n != "traceId"));
        actual.RootElement.GetProperty("reason").GetString().Should().Be("LegacyPassword");
    }

    // The step after PasswordChangeRequired does not assume the flow began with the email.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_FlowBegunByUserName_SignsInAndTheNameWorksAfterwards()
    {
        var row = LegacyAccounts.Row("namedflow", LegacyAccounts.WeakPassword) with { UserName = $"LegacyAdmin-{Guid.NewGuid():N}"[..24] };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.UserName.ToLowerInvariant(), row.Password, Ct));

        var response = await CompleteAsync(browser, change, TestAccounts.Password);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var again = _factory.CreateBrowser();
        (await again.LoginAsync(row.UserName.ToUpperInvariant(), TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // A strong legacy password by user name is taken over at once, as by the email.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_StrongLegacyPasswordByUserName_SignedIn()
    {
        var row = LegacyAccounts.Row("strongname") with { UserName = $"Strong-Name-{Guid.NewGuid():N}"[..24] };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(row.UserName.ToLowerInvariant(), row.Password, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_ValidProofAndPassword_SignsInDeletesHashAndAudits()
    {
        var row = LegacyAccounts.Row("replace", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));

        var response = await CompleteAsync(browser, change, TestAccounts.Password);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.Should()
            .BeEquivalentTo(new { Id = change.UserId, HasPassword = true, ExternalLogins = Array.Empty<string>() });
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user!.LegacyPasswordHash.Should().BeNull();
        await AssertLegacyLoginKeptAsync(user.Id, row.Id);
        (await _factory.AuditOfAsync(user.Id, Ct)).Select(e => (e.Action, e.Payload)).Should().Contain(
            [("TakenOver", "{\"Method\":\"ReplacedLegacyPassword\"}"), ("PasswordChanged", "{\"Kind\":\"ReplacedLegacy\"}")]);
        using var other = _factory.CreateBrowser();
        await AccountTests.AssertProblemAsync(await other.LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        (await other.LoginAsync(row.Email, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var mail = await _factory.ReceivedMailAsync(row.Email, 1, Ct);
        mail.Subject.Should().Be("Your iPath password was changed");
        mail.Text.Should().Contain("You chose a new password for your iPath account");
    }

    // The proof is single-use: a second use (here also with another password) is refused, in sequence and in parallel.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_ProofUsedTwice_SecondRefused()
    {
        var row = LegacyAccounts.Row("reuse", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));
        (await CompleteAsync(browser, change, TestAccounts.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var second = await CompleteAsync(_factory.CreateBrowser(), change, TestAccounts.OtherPassword);

        await AccountTests.AssertProblemAsync(second, HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.CreateBrowser().LoginAsync(row.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_SameProofInParallel_ExactlyOneSucceeds()
    {
        var row = LegacyAccounts.Row("parallelproof", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));

        var codes = await Task.WhenAll(Enumerable.Range(0, 6).Select(async i =>
        {
            using var client = _factory.CreateBrowser();
            return (await CompleteAsync(client, change, $"Parallel-pass-{i}A")).StatusCode;
        }));

        codes.Should().ContainSingle(c => c == HttpStatusCode.NoContent).And.OnlyContain(c => c == HttpStatusCode.NoContent || c == HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_ProofExpired_Refused()
    {
        var row = LegacyAccounts.Row("expired", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));

        _factory.Time.Advance(TimedTokenProvider.Lifespan + TimeSpan.FromSeconds(1));
        var response = await CompleteAsync(browser, change, TestAccounts.Password);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LegacyPasswordHash.Should().NotBeNull();
    }

    // A tampered proof, another account's proof, a missing proof: all refused, nothing changed.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("tampered")]
    [InlineData("other account")]
    [InlineData("missing")]
    public async Task CompleteLegacyPasswordChange_ProofNotForThisAccount_Refused(string kind)
    {
        var row = LegacyAccounts.Row("proofa", LegacyAccounts.WeakPassword);
        var other = LegacyAccounts.Row("proofb", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row, other);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));
        var otherChange = await ChangeRequiredAsync(await browser.LoginAsync(other.Email, other.Password, Ct));
        var attempt = kind switch
        {
            "tampered" => change with { Proof = change.Proof[..^2] + (change.Proof[^2] == 'A' ? "BA" : "AA") },
            "other account" => change with { Proof = otherChange.Proof },
            _ => change with { Proof = string.Empty },
        };

        var response = await CompleteAsync(browser, attempt, TestAccounts.Password);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.InvalidToken");
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LegacyPasswordHash.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CompleteLegacyPasswordChange_NewPasswordStillWeak_RefusedAndProofStillValid()
    {
        var row = LegacyAccounts.Row("stillweak", LegacyAccounts.WeakPassword);
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var change = await ChangeRequiredAsync(await browser.LoginAsync(row.Email, row.Password, Ct));

        var weak = await CompleteAsync(browser, change, "short");

        await AccountTests.AssertProblemAsync(weak, HttpStatusCode.BadRequest, "Account.WeakPassword");
        (await CompleteAsync(browser, change, TestAccounts.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // A wrong old password gets exactly the answer of an unknown address and counts towards the lockout; once locked,
    // even the right old password is refused the same way.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_WrongLegacyPassword_SameAnswerAsUnknownAndLocksAfterFive()
    {
        var row = LegacyAccounts.Row("wronglegacy");
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();
        var unknown = await browser.LoginAsync(Mailpit.Recipient("nobody"), "Wrong-password-1", Ct);

        for (var i = 0; i < 5; i++)
        {
            await AccountTests.AssertSameAnswerAsync(await browser.LoginAsync(row.Email, "Wrong-password-1", Ct), unknown);
        }

        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LockoutEnd.Should().Be(_factory.Time.GetUtcNow() + TimeSpan.FromMinutes(15));
        await AccountTests.AssertSameAnswerAsync(await browser.LoginAsync(row.Email, row.Password, Ct), unknown);
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LegacyPasswordHash.Should().NotBeNull();
    }

    // Parallel wrong attempts in several spellings of the address, on an account whose legacy user name has characters
    // a new name could not have (Identity validates the name on every update): no 500, counted up to the lockout.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("ascii")]
    [InlineData("cyrillic with space")]
    public async Task Login_WrongLegacyPasswordsInParallel_NoServerErrorAndLocked(string userName)
    {
        var row = LegacyAccounts.Row("parallellegacy");
        if (userName != "ascii")
        {
            row = row with { UserName = $"Пётр Иванов {LegacyMySql.NextId()}" };
        }

        await _factory.ImportAsync(legacy, Ct, row);
        string[] spellings = [row.Email, row.Email.ToUpperInvariant(), $" {row.Email} "];

        var codes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            using var browser = _factory.CreateBrowser();
            return (await browser.LoginAsync(spellings[i % spellings.Length], "Wrong-password-1", Ct)).StatusCode;
        }));

        codes.Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
        (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LockoutEnd.Should().NotBeNull("five of the eight failures lock the account");
        using var check = _factory.CreateBrowser();
        await AccountTests.AssertProblemAsync(await check.LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // The same right old password, eight times at once: one takeover, every answer a sign-in, no 500.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_RightLegacyPasswordInParallel_OneTakeoverNoServerError()
    {
        var row = LegacyAccounts.Row("parallelright");
        await _factory.ImportAsync(legacy, Ct, row);

        var codes = await Task.WhenAll(Enumerable.Range(0, 8).Select(async i =>
        {
            using var browser = _factory.CreateBrowser();
            return (await browser.LoginAsync(i % 2 == 0 ? row.Email : row.Email.ToUpperInvariant(), row.Password, Ct)).StatusCode;
        }));

        codes.Should().AllBeEquivalentTo(HttpStatusCode.NoContent);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        (await _factory.AuditOfAsync(user!.Id, Ct)).Count(e => e.Action == "TakenOver").Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Google_ImportedAccountFirst_LinkedAndWrappedHashGone()
    {
        var row = LegacyAccounts.Row("googlefirst");
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.ExternalSignInAsync(FakeExternalIdentity.For(row.Email.ToUpperInvariant()), Ct);

        response.Headers.Location!.OriginalString.Should().Be("/cases");
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user!.LegacyPasswordHash.Should().BeNull();
        user.TakenOverOn.Should().NotBeNull();
        (await _factory.LoginsOfAsync(user.Id, Ct)).Select(l => l.LoginProvider).Should().BeEquivalentTo(LoginProviders.Google, LoginProviders.Legacy);
        (await _factory.AuditOfAsync(user.Id, Ct)).Should().Contain(e => e.Action == "TakenOver" && e.Payload == "{\"Method\":\"Google\"}");
        (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", Ct))!.Account.ExternalLogins.Should().Equal(LoginProviders.Google);
        using var other = _factory.CreateBrowser();
        await AccountTests.AssertProblemAsync(await other.LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ResetPassword_ImportedAccount_TakesOverAndKeepsLegacyLogin()
    {
        var row = LegacyAccounts.Row("resetfirst");
        await _factory.ImportAsync(legacy, Ct, row);

        await LegacyImportTests.TakeOverAsync(_factory, row, "reset");

        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user.Should().BeEquivalentTo(new { LegacyPasswordHash = (string?)null });
        user!.TakenOverOn.Should().NotBeNull();
        await AssertLegacyLoginKeptAsync(user.Id, row.Id);
        await AccountTests.AssertProblemAsync(await _factory.CreateBrowser().LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    // The legacy "inactive" flag imports as Disabled: the right old password says so, and "forgot password" reactivates.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_DisabledImport_RightPasswordToldDisabledAndResetReactivates()
    {
        var row = LegacyAccounts.Row("inactive") with { Status = 2 };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        await AccountTests.AssertProblemAsync(await browser.LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Forbidden, "Account.Disabled");
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { row.Email }, Ct);
        var mail = await _factory.ReceivedMailAsync(row.Email, 1, Ct);
        mail.Subject.Should().Be("Reactivate your iPath account");
        var link = TestAccounts.LinkIn(mail);
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await browser.LoginAsync(row.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeEquivalentTo(new { Status = AccountStatus.Active, LegacyPasswordHash = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_UnconfirmedImport_RightPasswordToldToConfirmAndNothingTakenOver()
    {
        var row = LegacyAccounts.Row("unconfirmed") with { Status = 1 };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(row.Email, row.Password, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Account.EmailNotConfirmed");
        (await _factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeEquivalentTo(new { TakenOverOn = (DateTimeOffset?)null, PasswordHash = (string?)null });
    }

    // Banned from the legacy "deny access" flag: every way in is refused, and no way in changes the account.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("right legacy password")]
    [InlineData("weak legacy password")]
    [InlineData("wrong password")]
    [InlineData("google")]
    [InlineData("forgot password")]
    [InlineData("resend confirmation")]
    public async Task BannedImport_EveryWayIn_Refused(string way)
    {
        var row = LegacyAccounts.Row("banned", way == "weak legacy password" ? LegacyAccounts.WeakPassword : LegacyAccounts.StrongPassword)
            with { DenyAccess = true, DenyReason = "Spam" };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        switch (way)
        {
            case "right legacy password" or "weak legacy password":
                await AccountTests.AssertProblemAsync(await browser.LoginAsync(row.Email, row.Password, Ct), HttpStatusCode.Forbidden, "Account.Banned");
                break;
            case "wrong password":
                await AccountTests.AssertProblemAsync(await browser.LoginAsync(row.Email, "Wrong-password-1", Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
                break;
            case "google":
                (await browser.ExternalSignInAsync(FakeExternalIdentity.For(row.Email), Ct)).Headers.Location!.OriginalString
                    .Should().Be("/login?error=Account.Banned");
                break;
            case "forgot password":
                (await browser.PostAsJsonAsync("/api/account/password/forgot", new { row.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
                break;
            default:
                (await browser.PostAsJsonAsync("/api/account/confirm-email/resend", new { row.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
                break;
        }

        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user.Should().BeEquivalentTo(new { Status = AccountStatus.Banned, TakenOverOn = (DateTimeOffset?)null, PasswordHash = (string?)null });
        (await _factory.LoginsOfAsync(user!.Id, Ct)).Select(l => l.LoginProvider).Should().Equal(LoginProviders.Legacy);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == row.Email, Ct))).Should().Be(0);
    }

    // Item 5 for the legacy flows: no address, user name, name, password, MD5, wrapped hash or proof in any log,
    // including the import's own logs (the duplicate it skipped is logged by legacy id and reason only).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LegacyFlows_LogsCarryNoPersonalDataPasswordDigestOrProof()
    {
        var logsBefore = _factory.Logs.Events.Count;
        var marker = Guid.NewGuid().ToString("N")[..8];
        var strong = LegacyAccounts.Row("logstrong", $"Strong-{marker}-1") with { FirstName = $"First{marker}", FamilyName = $"Family{marker}" };
        var weak = LegacyAccounts.Row("logweak", $"w{marker}");
        var google = LegacyAccounts.Row("loggoogle", $"Google-{marker}-2");
        var duplicate = LegacyAccounts.Row("logdup", $"Dup-{marker}-3") with { Email = strong.Email.ToUpperInvariant() };
        var connection = await legacy.CreateDatabaseAsync(Ct, strong, weak, google, duplicate);
        await _factory.ImportLegacyAsync(connection, Ct, dryRun: true);
        await _factory.ImportLegacyAsync(connection, Ct);
        using var browser = _factory.CreateBrowser();

        (await browser.LoginAsync(strong.Email, $"Wrong-{marker}-9", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await browser.LoginAsync(strong.Email, strong.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var change = await ChangeRequiredAsync(await browser.LoginAsync(weak.Email, weak.Password, Ct));
        var newPassword = $"Replaced-{marker}-4";
        (await CompleteAsync(_factory.CreateBrowser(), change, newPassword)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.CreateBrowser().ExternalSignInAsync(FakeExternalIdentity.For(google.Email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        await _factory.ReceivedMailAsync(google.Email, 1, Ct);
        var wrapped = await _factory.WithDbContextAsync(db => db.Users.Where(u => u.LegacyPasswordHash != null).Select(u => u.LegacyPasswordHash!).ToListAsync(Ct));

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains($"Legacy user {duplicate.Id} skipped", StringComparison.Ordinal), "the skip is logged, by id");
        var forbidden = new[] { strong, weak, google, duplicate }
            .SelectMany(r => new[] { r.Email, r.UserName, r.Password, LegacyPassword.Md5Hex(r.Password) })
            .Concat([strong.FirstName!, strong.FamilyName!, newPassword, change.Proof, $"Wrong-{marker}-9"])
            .Concat(wrapped);
        foreach (var secret in forbidden)
        {
            events.Should().NotContain(text => text.Contains(secret, StringComparison.OrdinalIgnoreCase), "no log may carry '{0}'", secret[..Math.Min(secret.Length, 40)]);
        }
    }

    // Fix 7: every login path pays for exactly one password hash, before the lockout or the empty password is looked at,
    // so the time of the answer tells nothing (A3's lockout oracle included).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unknown address")]
    [InlineData("wrong password")]
    [InlineData("right password")]
    [InlineData("wrong legacy password")]
    [InlineData("right legacy password")]
    [InlineData("weak legacy password")]
    [InlineData("empty password")]
    [InlineData("locked, right password")]
    [InlineData("no password at all")]
    [InlineData("banned, right legacy password")]
    public async Task Login_EveryPath_PaysExactlyOnePasswordHash(string path)
    {
        var legacyRow = LegacyAccounts.Row("timing", path == "weak legacy password" ? LegacyAccounts.WeakPassword : LegacyAccounts.StrongPassword)
            with { DenyAccess = path.StartsWith("banned", StringComparison.Ordinal) };
        await _factory.ImportAsync(legacy, Ct, legacyRow);
        var account = await _factory.CreateAccountAsync("timing", Ct, password: path == "no password at all" ? null : TestAccounts.Password);
        using var browser = _factory.CreateBrowser();
        if (path.StartsWith("locked", StringComparison.Ordinal))
        {
            for (var i = 0; i < 5; i++)
            {
                await browser.LoginAsync(account.Email, "Wrong-password-1", Ct);
            }
        }

        var (email, password) = path switch
        {
            "unknown address" => (Mailpit.Recipient("nobody"), "Wrong-password-1"),
            "wrong password" or "no password at all" => (account.Email, "Wrong-password-1"),
            "right password" or "locked, right password" => (account.Email, TestAccounts.Password),
            "wrong legacy password" => (legacyRow.Email, "Wrong-password-1"),
            "empty password" => (account.Email, string.Empty),
            _ => (legacyRow.Email, legacyRow.Password),
        };
        var before = _factory.Hasher.Verifications;

        await browser.LoginAsync(email, password, Ct);

        (_factory.Hasher.Verifications - before).Should().Be(1);
    }

    // A7, the real path end to end (MySQL row -> user import -> login): by email and by the imported user name, which
    // may contain "@" (legacy names keep it), a weak legacy password asks for a new one and a strong one is taken over.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("email", "weak")]
    [InlineData("email", "strong")]
    [InlineData("user name", "weak")]
    [InlineData("user name", "strong")]
    [InlineData("user name, other case", "weak")]
    public async Task Login_ImportedAccountByEmailOrUserName_WeakAsksForChangeStrongTakesOver(string identifier, string strength)
    {
        var row = LegacyAccounts.Row("chain", strength == "weak" ? "simple1" : LegacyAccounts.StrongPassword) with
        {
            UserName = $"{TestAccounts.NewUserName("chain")}@old-host.example.test",
        };
        await _factory.ImportAsync(legacy, Ct, row);
        var user = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        user!.UserName.Should().Be(row.UserName, "the import keeps a legacy name with \"@\"");
        using var browser = _factory.CreateBrowser();
        var typed = identifier switch
        {
            "email" => row.Email,
            "user name" => row.UserName,
            _ => row.UserName.ToUpperInvariant(),
        };

        var response = await browser.LoginAsync(typed, row.Password, Ct);

        if (strength == "weak")
        {
            (await ChangeRequiredAsync(response)).UserId.Should().Be(user.Id);
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeEquivalentTo(new { LegacyPasswordHash = (string?)null, TakenOverOn = (DateTimeOffset?)_factory.Time.GetUtcNow() });
    }

    // Fix 1 (review): an imported user name equal to another account's email is imported and reported; by that name the
    // email's account is reached, so the account signs in by its own email.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_UserNameEqualToAnotherEmail_ReportedAndSignsInByItsOwnEmail()
    {
        var owner = LegacyAccounts.Row("nameowner");
        var shaped = LegacyAccounts.Row("nameshaped", "Other-legacy-2") with { UserName = owner.Email.ToUpperInvariant() };
        var connection = await legacy.CreateDatabaseAsync(Ct, owner, shaped);

        var report = await _factory.ImportLegacyAsync(connection, Ct);

        report.Problems.Should().ContainSingle(p => p.Kind == LegacyProblemKinds.UserNameIsAnotherEmail)
            .Which.Should().BeEquivalentTo(new { LegacyId = shaped.Id, Field = "username" });
        using var browser = _factory.CreateBrowser();
        await AccountTests.AssertProblemAsync(await browser.LoginAsync(shaped.UserName, shaped.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
        (await browser.LoginAsync(shaped.Email, shaped.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // How the stored digest is read: the hex case does not matter, trailing spaces are dropped (MySQL's PAD SPACE let the
    // PHP login match them), anything else around it is no MD5 and the account gets no legacy password.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("upper-case hex", true)]
    [InlineData("trailing spaces", true)]
    [InlineData("leading space", false)]
    public async Task Login_StoredDigestSpelling_LegacyPasswordWorksOnlyForAnMd5(string spelling, bool works)
    {
        var md5 = LegacyPassword.Md5Hex("simple1");
        var stored = spelling switch
        {
            "upper-case hex" => md5.ToUpperInvariant(),
            "trailing spaces" => $"{md5}  ",
            _ => $" {md5}",
        };
        var row = LegacyAccounts.Row("digest", "simple1") with { StoredPassword = stored };
        await _factory.ImportAsync(legacy, Ct, row);
        using var browser = _factory.CreateBrowser();

        var response = await browser.LoginAsync(row.Email, row.Password, Ct);

        if (works)
        {
            await ChangeRequiredAsync(response);
        }
        else
        {
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
            (await _factory.FindByLegacyIdAsync(row.Id, Ct))!.LegacyPasswordHash.Should().BeNull();
        }
    }

    // The rule for a re-import: the legacy password column is the source for an account not taken over. The wrapped
    // value is written again from that column (re-salted, so the stored text changes, the password does not); a changed
    // column brings its new password; a column that holds no MD5 leaves no legacy password. A taken-over account's
    // password is never touched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_NotTakenOver_LegacyPasswordFollowsThePasswordColumnOnly()
    {
        var row = LegacyAccounts.Row("reimport", "simple1");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        var hasher = _factory.Services.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<User>>();

        (await _factory.ImportLegacyAsync(connection, Ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);
        var unchanged = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET password = '{LegacyPassword.Md5Hex("simple2")}' WHERE id = {row.Id}", Ct);
        (await _factory.ImportLegacyAsync(connection, Ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);
        var changed = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET password = 'not-an-md5' WHERE id = {row.Id}", Ct);
        (await _factory.ImportLegacyAsync(connection, Ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);
        var notMd5 = await _factory.FindByLegacyIdAsync(row.Id, Ct);

        LegacyPassword.Matches(hasher, unchanged!, "simple1").Should().BeTrue();
        LegacyPassword.Matches(hasher, changed!, "simple2").Should().BeTrue();
        LegacyPassword.Matches(hasher, changed!, "simple1").Should().BeFalse();
        foreach (var other in new[] { row.Email, row.UserName, LegacyPassword.Md5Hex("simple2") })
        {
            LegacyPassword.Matches(hasher, changed!, other).Should().BeFalse("only the password column is wrapped");
        }

        notMd5!.LegacyPasswordHash.Should().BeNull();
        new[] { unchanged!.PasswordHash, changed!.PasswordHash, notMd5.PasswordHash }.Should().AllBeEquivalentTo((string?)null);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_TakenOverAccount_PasswordUntouchedEvenWhenTheColumnChanged()
    {
        var row = LegacyAccounts.Row("reimportkept");
        var connection = await _factory.ImportAsync(legacy, Ct, row);
        using (var browser = _factory.CreateBrowser())
        {
            (await browser.LoginAsync(row.Email, row.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var before = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        await LegacyMySql.ExecuteAsync(connection, $"UPDATE person SET password = '{LegacyPassword.Md5Hex("Other-legacy-2")}' WHERE id = {row.Id}", Ct);

        (await _factory.ImportLegacyAsync(connection, Ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);

        var after = await _factory.FindByLegacyIdAsync(row.Id, Ct);
        after.Should().BeEquivalentTo(new { before!.PasswordHash, LegacyPasswordHash = (string?)null, before.TakenOverOn });
        using var again = _factory.CreateBrowser();
        (await again.LoginAsync(row.Email, "Other-legacy-2", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await again.LoginAsync(row.UserName, row.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task AssertLegacyLoginKeptAsync(Guid userId, int legacyId) =>
        (await _factory.LoginsOfAsync(userId, Ct)).Should().ContainSingle(l => l.LoginProvider == LoginProviders.Legacy)
            .Which.ProviderKey.Should().Be(legacyId.ToString());

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient browser, ChangeRequired change, string newPassword) =>
        browser.PostAsJsonAsync("/api/account/password/legacy", new { change.UserId, change.Proof, NewPassword = newPassword }, Ct);

    private static async Task<ChangeRequired> ChangeRequiredAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be("Account.PasswordChangeRequired");
        var rules = (JsonElement)problem!.Extensions["passwordRules"]!;
        return new ChangeRequired(
            Guid.Parse(problem.Extensions["userId"]!.ToString()!),
            problem.Extensions["proof"]!.ToString()!,
            rules.EnumerateArray().Select(r => r.GetProperty("rule").GetString()!).ToList());
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }

    private sealed record ChangeRequired(Guid UserId, string Proof, IReadOnlyList<string> PasswordRules);
}

public sealed class SqliteLegacyTakeoverTests(SqliteApiFactory factory, LegacyMySql legacy)
    : LegacyTakeoverTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLegacyTakeoverTests(PostgresApiFactory factory, LegacyMySql legacy)
    : LegacyTakeoverTests(factory, legacy), IClassFixture<PostgresApiFactory>;
