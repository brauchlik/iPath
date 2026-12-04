using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Mail;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Mail;

// The same tests run once per database provider, each against its own Mailpit; see the derived classes below.
// The job workers run on the factory's fake clock: retries and polls happen only when a test advances it.
public abstract class MailTests(ApiFactory factory)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendTestMail_Succeeds_ArrivesOnceWithRecipientSubjectHtmlAndText()
    {
        var recipient = Mailpit.Recipient("success");
        var marker = Guid.NewGuid().ToString("N");
        var now = _factory.Time.GetUtcNow();

        var id = await _factory.SendTestMailAsync(recipient, $"Marker {marker}", Ct);

        var mail = await WaitUntilFinishedAsync(id);
        mail.Should().BeEquivalentTo(new
        {
            Status = JobStatus.Succeeded,
            Attempts = 1,
            LastError = (string?)null,
            Subject = "iPath test mail",
            CreatedOn = now,
            FinishedOn = (DateTimeOffset?)now,
        });
        var arrived = await _factory.Mailpit.MessagesToAsync(recipient, Ct);
        arrived.Should().ContainSingle();
        var message = await _factory.Mailpit.MessageAsync(arrived[0].ID, Ct);
        message.To.Should().ContainSingle().Which.Address.Should().Be(recipient);
        message.From.Address.Should().Be(ApiFactory.SenderAddress);
        message.Subject.Should().Be("iPath test mail");
        message.HTML.Should().Contain("<h1>Hello Test Recipient</h1>").And.Contain($"<p>Marker {marker}</p>");
        message.Text.ReplaceLineEndings("\n").Should().Be($"Hello Test Recipient\n\nMarker {marker}\n\nThis is a test mail from iPath.");
    }

    // No use case writes a business row, an audit entry and a mail yet, so this drives the host's own AppDbContext:
    // the convention under test lives in its SaveChanges.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveChanges_ChangeWithAuditAndMail_AllThreeWrittenAndMailSentOnce()
    {
        var name = $"Mailing {Guid.NewGuid():N}";
        var recipient = Mailpit.Recipient("together");

        var mailId = await SaveCommunityWithMailAsync(name, recipient);

        var community = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Name == name, Ct));
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectId == community.Id.ToString(), Ct))).Should().Be(1);
        (await WaitUntilFinishedAsync(mailId)).Status.Should().Be(JobStatus.Succeeded);
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SaveChanges_CommitFails_NoBusinessRowNoAuditNoMailRowNothingSent()
    {
        var name = $"Unmailed {Guid.NewGuid():N}";
        var recipient = Mailpit.Recipient("rolledback");
        _factory.Faults.Arm(name, Fault.FailCommit);

        var save = () => SaveCommunityWithMailAsync(name, recipient);

        await save.Should().ThrowAsync<InvalidOperationException>().WithMessage("Simulated commit failure");
        (await _factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.Name == name, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains(name), Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient, Ct))).Should().Be(0);
        await RunWorkersAsync();
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendTestMail_InvalidRecipient_ReturnsValidationErrorAndQueuesNothing()
    {
        var result = await _factory.InvokeAsync<Result<Guid, Error>>(new SendTestMail("not an address", "x", "y"), Ct);

        result.Error.Code.Should().Be("Mail.InvalidRecipient");
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == "not an address", Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendMail_SmtpRefusesTemporarily_RetriedAfterDelayAndArrives()
    {
        var recipient = Mailpit.Recipient("transient");
        var failedAt = _factory.Time.GetUtcNow();
        await _factory.Mailpit.SetRecipientChaosAsync(451, 100, Ct);
        Guid id;
        try
        {
            id = await _factory.SendTestMailAsync(recipient, "retried", Ct);
            var failedOnce = await _factory.WaitForMailAsync(id, m => m.Attempts >= 1 && m.Status != JobStatus.Processing, Timeout, Ct);
            failedOnce.Should().BeEquivalentTo(new
            {
                Status = JobStatus.Queued,
                Attempts = 1,
                LastError = "MailDeliveryException: SMTP server refused the mail temporarily: 451 (RecipientNotAccepted).",
                NextAttemptOn = failedAt + ApiFactory.RetryDelays[0],
            });
        }
        finally
        {
            await _factory.Mailpit.SetRecipientChaosAsync(451, 0, Ct);
        }

        _factory.Time.Advance(ApiFactory.RetryDelays[0]);

        var mail = await WaitUntilFinishedAsync(id);
        mail.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 2 });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendMail_SmtpRejectsPermanently_FailedWithoutFurtherAttempts()
    {
        var recipient = Mailpit.RejectedRecipient("rejected");

        var id = await _factory.SendTestMailAsync(recipient, "rejected", Ct);

        var failed = await _factory.WaitForMailAsync(id, m => m.Status == JobStatus.Failed, Timeout, Ct);
        failed.Should().BeEquivalentTo(new
        {
            Status = JobStatus.Failed,
            Attempts = 1,
            LastError = "MailRejectedException: SMTP server rejected the mail permanently: 550 (RecipientNotAccepted).",
            Model = string.Empty,
        });

        // Past every retry delay: a retry, had one been scheduled, would now be due and run with the next look.
        _factory.Time.Advance(ApiFactory.RetryDelays.Aggregate(TimeSpan.Zero, (sum, d) => sum + d));
        await RunWorkersAsync();
        (await _factory.FindMailAsync(id, Ct)).Should().BeEquivalentTo(new { Status = JobStatus.Failed, Attempts = 1 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendMail_TwoWorkersClaimTheSameMail_SentExactlyOnce()
    {
        var recipient = Mailpit.Recipient("race");
        var race = _factory.Faults.ArmClaimRace(recipient);
        var logsBefore = _factory.Logs.Events.Count;

        // The commit wakes one loop; it reads the mail and holds its claim until the other loop, woken by the poll,
        // has read the mail too. Then both claims reach the database together.
        var id = await _factory.SendTestMailAsync(recipient, "race", Ct);
        await WaitAsync(() => race.Arrivals >= 1);
        _factory.Time.Advance(ApiFactory.PollInterval);
        await WaitAsync(() => race.Arrivals >= 2);

        var outcomes = await _factory.Logs.WaitForAsync(
            logsBefore,
            e => e.Properties.TryGetValue("JobId", out var jobId) && jobId.ToString() == id.ToString()
                && (e.MessageTemplate.Text.Contains("succeeded on attempt", StringComparison.Ordinal)
                    || e.MessageTemplate.Text.Contains("claimed by another worker", StringComparison.Ordinal)),
            Ct,
            expected: 2);
        outcomes.Select(e => e.MessageTemplate.Text).Should().ContainSingle(t => t.Contains("succeeded on attempt", StringComparison.Ordinal))
            .And.ContainSingle(t => t.Contains("claimed by another worker", StringComparison.Ordinal));
        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendMail_SuccessAndFailures_NoRecipientOrContentInLogs()
    {
        var recipients = new[] { Mailpit.Recipient("logged"), Mailpit.RejectedRecipient("logged") };
        var marker = $"Body-{Guid.NewGuid():N}";
        var logsBefore = _factory.Logs.Events.Count;

        var ids = new List<Guid>();
        foreach (var recipient in recipients)
        {
            ids.Add(await _factory.SendTestMailAsync(recipient, marker, Ct));
        }

        foreach (var id in ids)
        {
            await WaitUntilFinishedAsync(id);
        }

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains(ids[0].ToString()), "the mail id is what the logs carry");
        events.Should().Contain(text => text.Contains(nameof(MailRejectedException)), "the test must exercise the failure path");
        foreach (var forbidden in recipients.Append(marker).Append("Test Recipient"))
        {
            events.Should().NotContain(text => text.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task JobCleanup_RunsDaily_DeletesOldFinishedKeepsUnfinishedAndRecent()
    {
        var retention = MailSettings.QueueDefaults.Retention;
        var oldSucceeded = await SaveJobAsync(m => m.Succeed(_factory.Time.GetUtcNow()));
        var oldFailed = await SaveJobAsync(m => m.Fail("rejected", _factory.Time.GetUtcNow()));
        var oldQueued = await SaveJobAsync(m => m.Retry("later", _factory.Time.GetUtcNow() + TimeSpan.FromDays(30)));
        var oldProcessing = await SaveJobAsync(_ => { }, lease: TimeSpan.FromDays(30));
        _factory.Time.Advance(TimeSpan.FromDays(3));
        var recentSucceeded = await SaveJobAsync(m => m.Succeed(_factory.Time.GetUtcNow()));

        // Crosses a 24 h tick of the cleanup service, which then runs at old + retention + 1 min.
        _factory.Time.Advance(retention - TimeSpan.FromDays(3) + TimeSpan.FromMinutes(1));

        await WaitAsync(async () => await _factory.FindMailAsync(oldSucceeded, Ct) is null && await _factory.FindMailAsync(oldFailed, Ct) is null);
        foreach (var kept in new[] { oldQueued, oldProcessing, recentSucceeded })
        {
            (await _factory.FindMailAsync(kept, Ct)).Should().NotBeNull();
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    // Milliseconds, not microseconds: SQLite stores DateTimeOffset with 0.1 ms precision (EF's binary converter).
    public async Task DeleteFinished_JobAtCutoff_DeletesOnlyStrictlyOlder(int finishedMillisecondsFromCutoff, bool deleted)
    {
        var finishedOn = _factory.Time.GetUtcNow();
        var id = await SaveJobAsync(m => m.Succeed(finishedOn));
        var queue = _factory.Services.GetRequiredService<JobQueue<MailMessage>>();

        await _factory.WithDbContextAsync(db =>
            queue.DeleteFinishedAsync(db, finishedOn.AddMilliseconds(-finishedMillisecondsFromCutoff), Ct));

        (await _factory.FindMailAsync(id, Ct) is null).Should().Be(deleted);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MailStatus_SenderAddressSet_ReportsConfigured()
    {
        var (developer, _) = await _factory.SignedInClientAsync("developer", Ct, Roles.Developer);

        var response = await developer.GetAsync("/api/mail/status", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<MailStatusInfo>(AdminUserTests.JsonOptions, Ct)).Should().Be(new MailStatusInfo(true));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetMailQueue_Paged_NewestFirstWithTotal()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            ids.Add(await SaveJobAsync(m => m.Fail("rejected", _factory.Time.GetUtcNow())));
        }

        var first = await GetQueueAsync(new GetMailQueue(Page: 1, PageSize: 2));
        var second = await GetQueueAsync(new GetMailQueue(Page: 2, PageSize: 2));

        first.Items.Select(i => i.Id).Should().Equal(ids[2], ids[1]);
        second.Items[0].Id.Should().Be(ids[0]);
        first.TotalCount.Should().BeGreaterThanOrEqualTo(3).And.Be(second.TotalCount);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetMailQueue_FilterByStatus_ReturnsOnlyThatStatus()
    {
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var failed = await SaveJobAsync(m => m.Fail("rejected", _factory.Time.GetUtcNow()));

        var page = await GetQueueAsync(new GetMailQueue(Status: JobStatus.Failed));

        page.Items.Should().OnlyContain(i => i.Status == JobStatus.Failed);
        page.Items[0].Should().BeEquivalentTo(new { Id = failed, Status = JobStatus.Failed, Attempts = 1, LastError = "rejected" });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public async Task GetMailQueue_InvalidPaging_ReturnsValidationError(int page, int pageSize)
    {
        var (developer, _) = await _factory.SignedInClientAsync("developer", Ct, Roles.Developer);

        var response = await developer.GetAsync($"/api/mail/queue?page={page}&pageSize={pageSize}", Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Mail.InvalidPage");
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private async Task<Guid> SaveCommunityWithMailAsync(string name, string recipient)
    {
        var now = _factory.Time.GetUtcNow();
        var mail = ApiFactory.NewMail(recipient, now);
        await _factory.SaveAsync(
            db =>
            {
                db.Communities.Add(Community.Create(Guid.CreateVersion7(), TestCommunities.Values(name), now).Value);
                db.Add(mail);
            },
            Ct);
        return mail.Id;
    }

    // A mail row in a chosen state, written as the worker would leave it; the recipient is never contacted.
    private async Task<Guid> SaveJobAsync(Action<MailMessage> settle, TimeSpan? lease = null)
    {
        var now = _factory.Time.GetUtcNow();
        var mail = ApiFactory.NewMail(Mailpit.RejectedRecipient("stored"), now);
        mail.Start(now, lease ?? ApiFactory.Lease);
        settle(mail);
        await _factory.SaveAsync(db => db.Add(mail), Ct);
        return mail.Id;
    }

    private async Task<MailMessage> WaitUntilFinishedAsync(Guid id) =>
        (await _factory.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, Timeout, Ct))!;

    // A probe mail is sent once a worker has looked at the queue after this point: every job that was due by then has
    // been run (or claimed) in that same look.
    private async Task RunWorkersAsync()
    {
        var probe = Mailpit.Recipient("probe");
        var id = await _factory.SendTestMailAsync(probe, "probe", Ct);
        (await WaitUntilFinishedAsync(id)).Status.Should().Be(JobStatus.Succeeded);
    }

    // Through the endpoint, as a Developer: since A5 the handler asks the authorizer for the signed-in caller's role.
    private async Task<PagedResult<MailQueueItem>> GetQueueAsync(GetMailQueue query)
    {
        var (developer, _) = await _factory.SignedInClientAsync("developer", Ct, Roles.Developer);
        var status = query.Status is { } s ? $"&status={s}" : string.Empty;
        var response = await developer.GetAsync($"/api/mail/queue?page={query.Page}&pageSize={query.PageSize}{status}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PagedResult<MailQueueItem>>(AdminUserTests.JsonOptions, Ct))!;
    }

    private static Task WaitAsync(Func<bool> condition) => WaitAsync(() => Task.FromResult(condition()));

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow() + Timeout;
        while (!await condition())
        {
            if (TimeProvider.System.GetUtcNow() > deadline)
            {
                throw new TimeoutException("The condition did not hold within the timeout.");
            }

            await Task.Delay(50, Ct);
        }
    }
}

public sealed class SqliteMailTests(SqliteChaosMailApiFactory factory) : MailTests(factory), IClassFixture<SqliteChaosMailApiFactory>;

public sealed class PostgresMailTests(PostgresChaosMailApiFactory factory) : MailTests(factory), IClassFixture<PostgresChaosMailApiFactory>;
