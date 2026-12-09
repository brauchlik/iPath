using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// E1, rules D1 to D5 of the E1 report (project archive). Break checks: count every notification kind (the "only comments and new cases" row turns red);
// skip the suspension check (the suspended row); ignore the pause (the paused test); never lower the nudged count (the "read some, then new ones" test).
public abstract class UnreadDigestTests(ApiFactory factory)
{
    private const string TextMarker = "DIGEST-TEXT-MARKER-MUST-NOT-APPEAR";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task RunDigestAsync()
    {
        var digest = _factory.Services.GetServices<IDailyCleanup>().Single(c => c.Name == "UnreadDigest");
        await using var scope = _factory.Services.CreateAsyncScope();
        await digest.RunAsync(scope.ServiceProvider, Ct);
    }

    // NOTIF3: the digest is opt-in ("E-mail me when I have unread messages"), so the accounts of these tests switch it on (optIn: false for the default).
    private async Task<TestAccount> AccountWithUnreadMessagesAsync(string prefix, int count, string? text = null, bool optIn = true)
    {
        var account = await _factory.CreateAccountAsync(prefix, Ct);
        if (optIn)
        {
            await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).SetEmailUnreadMessages(true), Ct);
        }

        await AddMessagesAsync(account.Id, count, text);
        return account;
    }

    private Task AddMessagesAsync(Guid ownerId, int count, string? text = null) => _factory.SaveAsync(
        db =>
        {
            for (var i = 0; i < count; i++)
            {
                db.Notifications.Add(Notification.Message(Guid.CreateVersion7(), ownerId, Guid.CreateVersion7(), text ?? TextMarker, null, _factory.Time.GetUtcNow()));
            }
        },
        Ct);

    private async Task<Guid> RealCaseAsync(Guid ownerId)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Digest");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        return (await _factory.CreateCaseAsync(group.Id, ownerId, CaseState.Published, Ct)).Id;
    }

    private Task<List<(Guid Id, JobStatus Status)>> DigestMailsAsync(string address) => _factory.WithDbContextAsync(async db =>
        (await db.MailMessages.AsNoTracking().Where(m => m.Recipient == address && m.TemplateName == "UnreadDigest").Select(m => new { m.Id, m.Status }).ToListAsync(Ct))
        .Select(m => (m.Id, m.Status)).ToList());

    private async Task<int> WaitForDeliveryAsync(string address, int expected)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var arrived = (await _factory.Mailpit.MessagesToAsync(address, Ct)).Count;
            if (arrived >= expected)
            {
                return arrived;
            }

            await Task.Delay(100, Ct);
        }

        return (await _factory.Mailpit.MessagesToAsync(address, Ct)).Count;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_UnreadMessages_OneMailWithTheCountOnly_AndTheTwoColumnsWritten()
    {
        var account = await AccountWithUnreadMessagesAsync("digestcount", 3);
        var before = await _factory.FindUserAsync(account.Id, Ct);

        await RunDigestAsync();

        (await WaitForDeliveryAsync(account.Email, 1)).Should().Be(1);
        var arrived = (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Single();
        arrived.Subject.Should().Be("You have 3 unread messages in iPath");
        var message = await _factory.Mailpit.MessageAsync(arrived.ID, Ct);
        (message.HTML + message.Text + message.Subject).Should().NotContain(TextMarker, "count only: no message text").And.NotContain("case");
        message.Text.Should().Contain("3 unread messages").And.Contain(ApiFactory.PublicBaseUrl);
        var after = await _factory.FindUserAsync(account.Id, Ct);
        after.Should().BeEquivalentTo(new { DigestNudgedCount = (int?)3, DigestSentOn = (DateTimeOffset?)_factory.Time.GetUtcNow() });
        after.ConcurrencyStamp.Should().Be(before.ConcurrencyStamp, "the job writes its two columns only");
        after.ModifiedOn.Should().Be(before.ModifiedOn);
    }

    // NOTIF3: nobody gets the digest unless they switched it on; the two columns of the job stay untouched, so switching it on later still nudges for what is unread.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_NotOptedIn_NoMail_AndAfterOptInTheUnreadAreNudged()
    {
        var account = await AccountWithUnreadMessagesAsync("digestoptout", 2, optIn: false);

        await RunDigestAsync();

        (await DigestMailsAsync(account.Email)).Should().BeEmpty("opt-in: off by default");
        (await _factory.FindUserAsync(account.Id, Ct)).DigestSentOn.Should().BeNull();

        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).SetEmailUnreadMessages(true), Ct);
        await RunDigestAsync();

        await WaitForDeliveryAsync(account.Email, 1);
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Single().Subject.Should().Be("You have 2 unread messages in iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_OneMessage_SaysMessageInTheSingular()
    {
        var account = await AccountWithUnreadMessagesAsync("digestone", 1);

        await RunDigestAsync();

        await WaitForDeliveryAsync(account.Email, 1);
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Single().Subject.Should().Be("You have 1 unread message in iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_SecondRunWithoutNewMessages_SendsNothing_AndNewOnesNudgeAfterTheGap()
    {
        var account = await AccountWithUnreadMessagesAsync("digestagain", 2);
        await RunDigestAsync();
        await WaitForDeliveryAsync(account.Email, 1);

        await RunDigestAsync();
        _factory.Time.Advance(TimeSpan.FromHours(25));
        await RunDigestAsync();
        (await DigestMailsAsync(account.Email)).Should().ContainSingle("nothing new since the last nudge");

        await AddMessagesAsync(account.Id, 1);
        _factory.Time.Advance(TimeSpan.FromHours(1));
        await RunDigestAsync();
        await WaitForDeliveryAsync(account.Email, 2);

        (await DigestMailsAsync(account.Email)).Should().HaveCount(2);
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Select(m => m.Subject).Should().Contain("You have 3 unread messages in iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_MoreMessagesInsideTheGap_WaitForTheNextPeriod()
    {
        var account = await AccountWithUnreadMessagesAsync("digestgap", 1);
        await RunDigestAsync();
        await AddMessagesAsync(account.Id, 2);
        _factory.Time.Advance(TimeSpan.FromHours(2));

        await RunDigestAsync();

        (await DigestMailsAsync(account.Email)).Should().ContainSingle("at most once per period");
        _factory.Time.Advance(TimeSpan.FromHours(19));
        await RunDigestAsync();
        (await DigestMailsAsync(account.Email)).Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_TheyReadSomeOrAll_TheNudgedCountFollowsThemDown_SoNewMessagesNudgeAgain()
    {
        var account = await AccountWithUnreadMessagesAsync("digestread", 3);
        await RunDigestAsync();
        await _factory.WithDbContextAsync(db => db.Notifications.Where(n => n.OwnerId == account.Id).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadOn, _factory.Time.GetUtcNow()), Ct));
        _factory.Time.Advance(TimeSpan.FromHours(21));

        await RunDigestAsync();

        (await _factory.FindUserAsync(account.Id, Ct)).DigestNudgedCount.Should().BeNull("nothing unread: back to never nudged");

        await AddMessagesAsync(account.Id, 1);
        await RunDigestAsync();

        (await DigestMailsAsync(account.Email)).Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_OnlyCommentsAndNewCases_NothingIsSent()
    {
        var account = await _factory.CreateAccountAsync("digestkinds", Ct);
        var caseId = await RealCaseAsync(account.Id);
        await _factory.SaveAsync(
            db =>
            {
                db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), account.Id, Guid.CreateVersion7(), caseId, _factory.Time.GetUtcNow()));
                db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), account.Id, Guid.CreateVersion7(), caseId, _factory.Time.GetUtcNow()));
                db.Notifications.Add(Notification.CaseNew(Guid.CreateVersion7(), account.Id, Guid.CreateVersion7(), caseId, _factory.Time.GetUtcNow()));
            },
            Ct);

        await RunDigestAsync();

        (await DigestMailsAsync(account.Email)).Should().BeEmpty("only Message notifications are counted");
        (await _factory.FindUserAsync(account.Id, Ct)).DigestSentOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_MessagesNextToComments_CountsTheMessagesOnly()
    {
        var account = await AccountWithUnreadMessagesAsync("digestmixed", 2);
        var caseId = await RealCaseAsync(account.Id);
        await _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), account.Id, Guid.CreateVersion7(), caseId, _factory.Time.GetUtcNow())), Ct);

        await RunDigestAsync();

        await WaitForDeliveryAsync(account.Email, 1);
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Single().Subject.Should().Be("You have 2 unread messages in iPath");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("none")]
    [InlineData("suspended")]
    [InlineData("unconfirmed")]
    [InlineData("banned")]
    [InlineData("disabled")]
    [InlineData("locked")]
    [InlineData("awaiting takeover")]
    public async Task Digest_AccountThatCannotBeMailed_GetsNothing(string state)
    {
        var account = await AccountWithUnreadMessagesAsync($"digest{state.Replace(" ", string.Empty)}", 2);
        switch (state)
        {
            case "suspended":
                await _factory.SaveAsync(db => db.Users.Single(u => u.Id == account.Id).SuspendAlerts("5.1.1", _factory.Time.GetUtcNow()), Ct);
                break;
            case "unconfirmed":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Unconfirmed);
                break;
            case "banned":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Banned);
                break;
            case "disabled":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Disabled);
                break;
            case "locked":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);
                break;
            case "awaiting takeover":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.AwaitingTakeover);
                break;
        }

        await RunDigestAsync();

        var mails = await DigestMailsAsync(account.Email);
        if (state == "none")
        {
            mails.Should().ContainSingle("the control: an ordinary account does get one");
        }
        else
        {
            mails.Should().BeEmpty();
            (await _factory.FindUserAsync(account.Id, Ct)).DigestSentOn.Should().BeNull();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_WhileSendingIsPaused_NothingIsQueuedOrSent_AndAfterTheResumeItIs()
    {
        var account = await AccountWithUnreadMessagesAsync("digestpaused", 2);
        await SetPausedAsync(true);
        try
        {
            await RunDigestAsync();

            (await DigestMailsAsync(account.Email)).Should().BeEmpty();
            (await _factory.FindUserAsync(account.Id, Ct)).DigestSentOn.Should().BeNull();
            (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Should().BeEmpty();
        }
        finally
        {
            await SetPausedAsync(false);
        }

        await RunDigestAsync();

        (await WaitForDeliveryAsync(account.Email, 1)).Should().Be(1);
    }

    private Task SetPausedAsync(bool paused) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            var isNew = settings is null;
            settings ??= SystemSettings.CreateDefaults();
            if (paused)
            {
                settings.PauseSending(Guid.CreateVersion7(), _factory.Time.GetUtcNow());
            }
            else
            {
                settings.ResumeSending(_factory.Time.GetUtcNow());
            }

            if (isNew)
            {
                db.SystemSettings.Add(settings);
            }
        },
        Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Digest_NothingToDo_ReturnsAtOnceWithoutTouchingAnything()
    {
        var started = TimeProvider.System.GetTimestamp();

        await RunDigestAsync();

        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteUnreadDigestTests(SqliteApiFactory factory) : UnreadDigestTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresUnreadDigestTests(PostgresApiFactory factory) : UnreadDigestTests(factory), IClassFixture<PostgresApiFactory>;
