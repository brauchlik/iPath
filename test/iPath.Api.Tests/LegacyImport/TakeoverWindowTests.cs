using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;

namespace iPath.Api.Tests.LegacyImport;

// Hosts with a go-live date one day after the test clock starts: the takeover window ends six months after it. Each
// class gets its own host, because the tests move its clock past the window.
public sealed class SqliteGoLiveApiFactory : ApiFactory
{
    public SqliteGoLiveApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        LegacyGoLive = GoLive;

    public static DateTimeOffset GoLive => StartTime.AddDays(1);
}

public sealed class PostgresGoLiveApiFactory : ApiFactory
{
    public PostgresGoLiveApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        LegacyGoLive = SqliteGoLiveApiFactory.GoLive;
}

public static class TakeoverWindow
{
    public static DateTimeOffset End => SqliteGoLiveApiFactory.GoLive.AddMonths(6);

    // Moves the fake clock to the given time; the daily cleanup's timer fires once on the way. Returns when the legacy
    // cleanup has logged its run.
    public static async Task AdvanceToAndAwaitCleanupAsync(this ApiFactory factory, DateTimeOffset to, string expectedLog, CancellationToken ct)
    {
        var before = factory.Logs.Events.Count;
        factory.Time.Advance(to - factory.Time.GetUtcNow());
        var logged = await factory.Logs.WaitForAsync(before, e => e.MessageTemplate.Text.StartsWith(expectedLog, StringComparison.Ordinal), ct);
        logged.Should().NotBeEmpty($"the daily cleanup must have logged '{expectedLog}'");
    }

    public const string WindowOpen = "Legacy takeover cleanup: the takeover window is open";
    public const string Expired = "Legacy takeover cleanup expired";
}

// The daily cleanup and the window: nothing happens while it is open; after it, every imported account nobody took over
// is disabled and loses its wrapped password, a banned one stays banned, and taken-over accounts are not touched. The
// legacy login row stays everywhere.
public abstract class TakeoverWindowTests(ApiFactory factory, LegacyMySql legacy)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DailyCleanup_TakeoverWindow_DisablesOnlyAfterItEndsAndOnlyAccountsNotTakenOver()
    {
        Skip(factory, legacy);
        var untaken = LegacyAccounts.Row("untaken");
        var unconfirmed = LegacyAccounts.Row("unconfirmed") with { Status = 1 };
        var inactive = LegacyAccounts.Row("inactive") with { Status = 2 };
        var banned = LegacyAccounts.Row("banned") with { DenyAccess = true };
        var taken = LegacyAccounts.Row("taken");
        await factory.ImportAsync(legacy, Ct, untaken, unconfirmed, inactive, banned, taken);
        await LegacyImportTests.TakeOverAsync(factory, taken, "legacy password");

        await factory.AdvanceToAndAwaitCleanupAsync(TakeoverWindow.End - TimeSpan.FromHours(1), TakeoverWindow.WindowOpen, Ct);

        (await StateAsync(untaken)).Should().Be((AccountStatus.Active, true));
        (await StateAsync(inactive)).Should().Be((AccountStatus.Disabled, true));

        await factory.AdvanceToAndAwaitCleanupAsync(TakeoverWindow.End + TimeSpan.FromDays(1), TakeoverWindow.Expired, Ct);

        (await StateAsync(untaken)).Should().Be((AccountStatus.Disabled, false));
        (await StateAsync(unconfirmed)).Should().Be((AccountStatus.Disabled, false));
        (await StateAsync(inactive)).Should().Be((AccountStatus.Disabled, false));
        (await StateAsync(banned)).Should().Be((AccountStatus.Banned, false));
        (await StateAsync(taken)).Should().Be((AccountStatus.Active, false));
        foreach (var row in new[] { untaken, unconfirmed, inactive, banned, taken })
        {
            var user = await factory.FindByLegacyIdAsync(row.Id, Ct);
            (await factory.LoginsOfAsync(user!.Id, Ct)).Should().Contain(l => l.LoginProvider == LoginProviders.Legacy && l.ProviderKey == row.Id.ToString());
        }

        var untakenUser = await factory.FindByLegacyIdAsync(untaken.Id, Ct);
        (await factory.AuditOfAsync(untakenUser!.Id, Ct)).Should().ContainSingle(e => e.Action == "TakeoverExpired")
            .Which.Should().BeEquivalentTo(new { Payload = "{\"Disabled\":true}", UserId = Application.Abstractions.ActingUser.System });
        var takenUser = await factory.FindByLegacyIdAsync(taken.Id, Ct);
        (await factory.AuditOfAsync(takenUser!.Id, Ct)).Should().NotContain(e => e.Action == "TakeoverExpired");
        await AccountTests.AssertProblemAsync(
            await factory.CreateBrowser().LoginAsync(untaken.Email, untaken.Password, Ct), HttpStatusCode.Unauthorized, "Account.InvalidCredentials");
    }

    private async Task<(AccountStatus, bool)> StateAsync(LegacyRow row)
    {
        var user = await factory.FindByLegacyIdAsync(row.Id, Ct);
        return (user!.Status, user.LegacyPasswordHash is not null);
    }

    internal static void Skip(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
    }
}

public sealed class SqliteTakeoverWindowTests(SqliteGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverWindowTests(factory, legacy), IClassFixture<SqliteGoLiveApiFactory>;

public sealed class PostgresTakeoverWindowTests(PostgresGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverWindowTests(factory, legacy), IClassFixture<PostgresGoLiveApiFactory>;

// After the window: an account the cleanup disabled comes back through "forgot password" (the reactivation mail).
public abstract class TakeoverReactivationTests(ApiFactory factory, LegacyMySql legacy)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ForgotPassword_DisabledByTheCleanup_ReactivationMailBringsTheAccountBack()
    {
        TakeoverWindowTests.Skip(factory, legacy);
        var row = LegacyAccounts.Row("comeback");
        await factory.ImportAsync(legacy, Ct, row);
        await factory.AdvanceToAndAwaitCleanupAsync(TakeoverWindow.End + TimeSpan.FromDays(1), TakeoverWindow.Expired, Ct);
        (await factory.FindByLegacyIdAsync(row.Id, Ct))!.Status.Should().Be(AccountStatus.Disabled);
        using var browser = factory.CreateBrowser();

        (await browser.PostAsJsonAsync("/api/account/password/forgot", new { Email = row.Email.ToUpperInvariant() }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var mail = await factory.ReceivedMailAsync(row.Email, 1, Ct);
        mail.Subject.Should().Be("Reactivate your iPath account");
        var link = TestAccounts.LinkIn(mail);
        (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await browser.LoginAsync(row.Email, TestAccounts.OtherPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var user = await factory.FindByLegacyIdAsync(row.Id, Ct);
        user.Should().BeEquivalentTo(new { Status = AccountStatus.Active, LegacyPasswordHash = (string?)null });
        user!.TakenOverOn.Should().NotBeNull("reactivated counts as taken over: a re-run keeps it");
        (await factory.LoginsOfAsync(user.Id, Ct)).Should().Contain(l => l.LoginProvider == LoginProviders.Legacy);
        (await factory.AuditOfAsync(user.Id, Ct)).Select(e => e.Action).Should().Contain(["TakeoverExpired", "Reactivated", "TakenOver"]);
    }
}

public sealed class SqliteTakeoverReactivationTests(SqliteGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverReactivationTests(factory, legacy), IClassFixture<SqliteGoLiveApiFactory>;

public sealed class PostgresTakeoverReactivationTests(PostgresGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverReactivationTests(factory, legacy), IClassFixture<PostgresGoLiveApiFactory>;

// A go-live date half a day off the daily cleanup's rhythm: the window ends between two cleanup runs, so a test can act
// after the end and before the cleanup has expired anything.
public sealed class SqliteMidDayGoLiveApiFactory : ApiFactory
{
    public SqliteMidDayGoLiveApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        LegacyGoLive = GoLive;

    public static DateTimeOffset GoLive => StartTime.AddDays(1.5);

    public static DateTimeOffset WindowEnd => GoLive.AddMonths(6);
}

public sealed class PostgresMidDayGoLiveApiFactory : ApiFactory
{
    public PostgresMidDayGoLiveApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        LegacyGoLive = SqliteMidDayGoLiveApiFactory.GoLive;
}

// Fix 5: the window holds at login and in a re-run, not only in the daily cleanup. After it ends (and before the cleanup
// has run), the legacy password and an earlier proof no longer work, and a re-run writes the accounts expired.
public abstract class TakeoverWindowEndTests(ApiFactory factory, LegacyMySql legacy)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WindowEnded_BeforeTheCleanup_LegacyPasswordAndProofRefusedAndReRunWritesExpired()
    {
        TakeoverWindowTests.Skip(factory, legacy);
        var strong = LegacyAccounts.Row("windowstrong");
        var weak = LegacyAccounts.Row("windowweak", LegacyAccounts.WeakPassword);
        var connection = await factory.ImportAsync(legacy, Ct, strong, weak);
        using var browser = factory.CreateBrowser();

        // The cleanup's last run before the end (it reads the clock when it runs, so the clock stops before the end);
        // a proof shortly before the end, still within its own lifetime just after the end; no cleanup run in between.
        await factory.AdvanceToAndAwaitCleanupAsync(SqliteMidDayGoLiveApiFactory.WindowEnd - TimeSpan.FromHours(1), TakeoverWindow.WindowOpen, Ct);
        factory.Time.Advance(TimeSpan.FromMinutes(55));
        var proofResponse = await browser.LoginAsync(weak.Email, weak.Password, Ct);
        proofResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await proofResponse.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>(Ct);
        factory.Time.Advance(TimeSpan.FromMinutes(6));
        factory.Time.GetUtcNow().Should().BeAfter(SqliteMidDayGoLiveApiFactory.WindowEnd);
        (await factory.FindByLegacyIdAsync(strong.Id, Ct))!.LegacyPasswordHash.Should().NotBeNull("the cleanup has not run since the end");
        var unknown = await browser.LoginAsync(Mailpit.Recipient("nobody"), strong.Password, Ct);

        await AccountTests.AssertSameAnswerAsync(await browser.LoginAsync(strong.Email, strong.Password, Ct), unknown);
        var complete = await browser.PostAsJsonAsync(
            "/api/account/password/legacy",
            new { UserId = Guid.Parse(problem!.Extensions["userId"]!.ToString()!), Proof = problem.Extensions["proof"]!.ToString(), NewPassword = TestAccounts.Password },
            Ct);
        await AccountTests.AssertProblemAsync(complete, HttpStatusCode.BadRequest, "Account.InvalidToken");

        var added = LegacyAccounts.Row("windowadded");
        await LegacyMySql.InsertAsync(connection, Ct, added);
        var report = await factory.ImportLegacyAsync(connection, Ct);

        foreach (var row in new[] { strong, weak, added })
        {
            (await factory.FindByLegacyIdAsync(row.Id, Ct)).Should().BeEquivalentTo(new { Status = AccountStatus.Disabled, LegacyPasswordHash = (string?)null });
        }

        report.Mapping.Should().Contain(l => l.Target.EndsWith("-> Disabled (takeover window ended)", StringComparison.Ordinal));
    }
}

public sealed class SqliteTakeoverWindowEndTests(SqliteMidDayGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverWindowEndTests(factory, legacy), IClassFixture<SqliteMidDayGoLiveApiFactory>;

public sealed class PostgresTakeoverWindowEndTests(PostgresMidDayGoLiveApiFactory factory, LegacyMySql legacy)
    : TakeoverWindowEndTests(factory, legacy), IClassFixture<PostgresMidDayGoLiveApiFactory>;
