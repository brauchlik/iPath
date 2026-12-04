using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Accounts;

// R31, the rule table in the R31 report (project archive): the same answer for every address, a mail only for an account that can use it.
public abstract class ForgotPasswordTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Mailed { Reset, Reactivate, SetPassword, Nothing }

    public enum State
    {
        Active, Unconfirmed, LockedOutByLogins, TermsPending, AlertsSuspended, Disabled, ImportedNoPassword,
        Unknown, Banned, LockedByAdmin, GoogleOnly, ImportedBanned,
    }

    public static TheoryData<State, Mailed> Rules => new()
    {
        { State.Active, Mailed.Reset },
        { State.Unconfirmed, Mailed.Reset },
        { State.LockedOutByLogins, Mailed.Reset },
        { State.TermsPending, Mailed.Reset },
        { State.LockedByAdmin, Mailed.Nothing },
        { State.AlertsSuspended, Mailed.Reset },
        { State.Disabled, Mailed.Reactivate },
        { State.ImportedNoPassword, Mailed.SetPassword },
        { State.Unknown, Mailed.Nothing },
        { State.Banned, Mailed.Nothing },
                { State.GoogleOnly, Mailed.Nothing },
        { State.ImportedBanned, Mailed.Nothing },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rules))]
    public async Task Forgot_EveryState_SameAnswerAsAnUnknownAddress_AndMailOnlyWhereTheTableSaysSo(State state, Mailed expected)
    {
        var email = await PrepareAsync(state);
        using var browser = _factory.CreateBrowser();

        var unknown = await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = Mailpit.Recipient("nobody") }, Ct);
        var response = await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = email }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be(await unknown.Content.ReadAsStringAsync(Ct));
        HeadersOf(response).Should().Equal(HeadersOf(unknown));
        var rows = await MailRowsAsync(email);
        rows.Should().HaveCount(expected == Mailed.Nothing ? 0 : 1);
        if (expected == Mailed.Nothing)
        {
            (await _factory.Mailpit.MessagesToAsync(email, Ct)).Should().BeEmpty();
            return;
        }

        var mail = await _factory.ReceivedMailAsync(email, 1, Ct);
        mail.Subject.Should().Be(expected switch
        {
            Mailed.Reactivate => "Reactivate your iPath account",
            Mailed.SetPassword => "Set a password for your iPath account",
            _ => TestAccounts.ResetSubject,
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_AfterThreeRegistrationAttempts_StillQueuesTheResetMail()
    {
        var account = await _factory.CreateAccountAsync("forgotbudget", Ct);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 3; i++)
        {
            await _factory.OpenFrontPageRegistrationAsync();
            (await browser.PostAsJsonAsync("/api/account/register", new { account.Email, password = TestAccounts.Password, userName = TestAccounts.NewUserName("attempt"), firstName = "A", familyName = "B" }, Ct))
                .StatusCode.Should().Be(HttpStatusCode.Accepted);
        }

        (await MailRowsAsync(account.Email)).Should().HaveCount(3, "the shared cap is used up");
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);

        (await MailRowsAsync(account.Email)).Should().HaveCount(4);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_ResetMailsOfOneAddress_AtMostThreeAnHour()
    {
        var account = await _factory.CreateAccountAsync("forgotthree", Ct);
        using var browser = _factory.CreateBrowser();
        for (var i = 0; i < 4; i++)
        {
            await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
            _factory.Time.Advance(TimeSpan.FromMinutes(6));
        }

        (await MailRowsAsync(account.Email)).Should().HaveCount(3);
    }

    // The gate key is the store's own lookup normalisation. NFC and NFD spellings cannot both pass the address check (one of them is
    // refused with 400 whatever the account), so the spellings that can meet are case and surrounding blanks.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_ConcurrentRequestsInOtherSpellings_QueueOneMail()
    {
        var account = await _factory.CreateAccountAsync("forgotspell", Ct);
        string[] spellings = [account.Email, account.Email.ToUpperInvariant(), $" {account.Email} ", account.Email.ToLowerInvariant()];
        using var browser = _factory.CreateBrowser();

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = spellings[i % spellings.Length] }, Ct)));

        answers.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.Accepted);
        (await MailRowsAsync(account.Email)).Should().HaveCount(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_AddressSpelledInOtherCase_IsTheSameAccount()
    {
        var account = await _factory.CreateAccountAsync("forgotcase", Ct);
        using var browser = _factory.CreateBrowser();

        (await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = $" {account.Email.ToUpperInvariant()} " }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        await _factory.ReceivedMailAsync(account.Email, 1, Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_SecondRequestWithinFiveMinutes_SameAnswerNoSecondMail_AndAfterThemTheNext()
    {
        var account = await _factory.CreateAccountAsync("forgotgap", Ct);
        using var browser = _factory.CreateBrowser();

        var first = await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(4));
        var second = await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);

        second.StatusCode.Should().Be(first.StatusCode);
        (await second.Content.ReadAsStringAsync(Ct)).Should().Be(await first.Content.ReadAsStringAsync(Ct));
        (await MailRowsAsync(account.Email)).Should().HaveCount(1);

        _factory.Time.Advance(TimeSpan.FromMinutes(2));
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);

        (await MailRowsAsync(account.Email)).Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_ConcurrentRequestsForOneAddress_QueueOneMail()
    {
        var account = await _factory.CreateAccountAsync("forgotrace", Ct);
        using var browser = _factory.CreateBrowser();

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct)));

        answers.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.Accepted);
        (await MailRowsAsync(account.Email)).Should().HaveCount(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_MalformedAddress_IsAValidationErrorWhateverTheAccount()
    {
        using var browser = _factory.CreateBrowser();

        var response = await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = "not-an-address" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_ForgedHostHeader_LinkStillPointsAtThePublicBaseUrl_AndTheTokenIsNeitherAuditedNorLogged()
    {
        var account = await _factory.CreateAccountAsync("forgothost", Ct);
        var logged = _factory.Logs.Events.Count;
        var audited = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));
        using var browser = _factory.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/password/forgot") { Content = JsonContent.Create(new { account.Email }) };
        request.Headers.Host = "evil.example";
        request.Headers.Add("X-Forwarded-Host", "evil.example");

        (await browser.SendAsync(request, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Text.Should().Contain($"{ApiFactory.PublicBaseUrl}account/reset-password#userId={account.Id}&token=");
        mail.Text.Should().NotContain("evil.example");
        var link = TestAccounts.LinkIn(mail);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().NotContain(p => p != null && p.Contains(link.Token));
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(audited);
        var texts = _factory.Logs.Events.Skip(logged).Select(LogCapture.FullText).ToList();
        texts.Should().NotContain(t => t.Contains(link.Token) || t.Contains(Uri.EscapeDataString(link.Token)));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_UnknownAddress_WritesNoAuditRowAndNoMailRow()
    {
        var audits = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));
        var mails = await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct));
        using var browser = _factory.CreateBrowser();

        await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = Mailpit.Recipient("ghost") }, Ct);

        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(audits);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct))).Should().Be(mails);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_LinkFromTheMail_ResetsOnce_AndAnImportedAccountGetsItsPassword()
    {
        var email = await PrepareAsync(State.ImportedNoPassword);
        using var browser = _factory.CreateBrowser();
        await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = email }, Ct);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));

        var first = await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct);
        var second = await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.Password }, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await browser.LoginAsync(email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forgot_WhileTheMailQueueIsPaused_SameAnswer_RowWaits()
    {
        var (admin, _) = await _factory.SignedInClientAsync("forgotpauser", Ct, Roles.Admin);
        var account = await _factory.CreateAccountAsync("forgotpaused", Ct);
        using var browser = _factory.CreateBrowser();
        try
        {
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

            var response = await browser.PostAsJsonAsync("/api/account/password/forgot", new { account.Email }, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.Accepted);
            (await MailRowsAsync(account.Email)).Should().ContainSingle().Which.Status.Should().Be(JobStatus.Queued);
        }
        finally
        {
            await admin.PostAsync("/api/admin/mail/resume", null, Ct);
        }
    }

    private async Task<string> PrepareAsync(State state)
    {
        if (state == State.Unknown)
        {
            return Mailpit.Recipient("unknown");
        }

        var account = await _factory.CreateAccountAsync(
            "forgot",
            Ct,
            confirmed: state != State.Unconfirmed,
            password: state is State.GoogleOnly or State.ImportedNoPassword or State.ImportedBanned ? null : TestAccounts.Password);
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == account.Id);
            switch (state)
            {
                case State.LockedOutByLogins:
                    db.Entry(user).Property(u => u.LockoutEnd).CurrentValue = now.AddMinutes(10);
                    break;
                case State.TermsPending:
                    db.Entry(user).Property(u => u.MustAcceptTerms).CurrentValue = true;
                    break;
                case State.AlertsSuspended:
                    user.SuspendAlerts("5.1.1", now);
                    break;
                case State.Disabled:
                    db.Entry(user).Property(u => u.Status).CurrentValue = AccountStatus.Disabled;
                    break;
                case State.Banned:
                case State.ImportedBanned:
                    db.Entry(user).Property(u => u.Status).CurrentValue = AccountStatus.Banned;
                    break;
                case State.LockedByAdmin:
                    user.LockByAdmin(now);
                    break;
            }

            if (state is State.ImportedNoPassword or State.ImportedBanned)
            {
                db.Entry(user).Property(u => u.ImportedOn).CurrentValue = now;
            }
        }, Ct);
        return account.Email;
    }

    private Task<List<MailMessage>> MailRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().Where(m => m.Recipient == recipient).ToListAsync(Ct));

    private static List<string> HeadersOf(HttpResponseMessage response) =>
        [.. response.Headers.Concat(response.Content.Headers)
            .Where(h => !string.Equals(h.Key, "Date", StringComparison.OrdinalIgnoreCase))
            .Select(h => $"{h.Key}={string.Join(",", h.Value)}")
            .Order()];

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteForgotPasswordTests(SqliteApiFactory factory) : ForgotPasswordTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresForgotPasswordTests(PostgresApiFactory factory) : ForgotPasswordTests(factory), IClassFixture<PostgresApiFactory>;
