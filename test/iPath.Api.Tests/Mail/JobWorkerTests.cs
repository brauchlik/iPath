using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Domain.Mail;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Mail;

// The failure modes of the generic job worker, driven through the mail job. A scripted send blocks or fails for one
// recipient; the fake clock decides when heartbeats, polls and timeouts happen.
public abstract class JobWorkerTests(ApiFactory factory)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Two leases long, in heartbeat steps: the heartbeat must renew the claim each time, so no other loop takes the
    // job over and sends it a second time while the first send is still running.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_RunsLongerThanTheLease_HeartbeatKeepsItTheOnlyAttempt()
    {
        var recipient = Mailpit.Recipient("long");
        var gate = _factory.Sends.Block(recipient);
        var id = await _factory.SendTestMailAsync(recipient, "long", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);

        for (var step = 0; step < 6; step++)
        {
            _factory.Time.Advance(ApiFactory.Heartbeat);
            var renewedUntil = _factory.Time.GetUtcNow() + ApiFactory.Lease;
            await WaitAsync(async () => (await _factory.FindMailAsync(id, Ct))!.LockedUntil == renewedUntil);
        }

        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().BeEmpty("only the blocked attempt may send");
        gate.Release();
        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // The reviewer's experiment: the clock jumps past the whole lease in one step while the send is blocked. The
    // heartbeat and another loop's release now race; either the claim is renewed, or the release wins and the blocked
    // attempt is cancelled. Either way exactly one mail goes out.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_ClockJumpsPastTheLease_StillSentExactlyOnce()
    {
        var recipient = Mailpit.Recipient("jump");
        var gate = _factory.Sends.Block(recipient);
        var id = await _factory.SendTestMailAsync(recipient, "jump", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);
        var claimedVersion = (await _factory.FindMailAsync(id, Ct))!.Version;

        _factory.Time.Advance(ApiFactory.Lease + TimeSpan.FromSeconds(1));
        var renewedUntil = _factory.Time.GetUtcNow() + ApiFactory.Lease;

        // The blocked attempt's own renewal (same claim, so same Version), not a second worker's new claim of the
        // released job, which sets the same LockedUntil.
        await WaitAsync(async () => gate.Ended.IsCompleted
            || (await _factory.FindMailAsync(id, Ct)) is { } mail && mail.LockedUntil == renewedUntil && mail.Version == claimedVersion);
        gate.Release();

        (await WaitUntilFinishedAsync(id)).Status.Should().Be(JobStatus.Succeeded);
        await gate.Ended.WaitAsync(Timeout, Ct);

        // A second send, if the blocked attempt went on after losing its claim, follows its release within moments.
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // The outcome is stamped when it is saved, not when the job was claimed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_ClockMovesDuringAttempt_OutcomeCarriesTheFinishTime()
    {
        var recipient = Mailpit.Recipient("fresh");
        var gate = _factory.Sends.Block(recipient);
        var claimedAt = _factory.Time.GetUtcNow();
        var id = await _factory.SendTestMailAsync(recipient, "fresh", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);

        _factory.Time.Advance(ApiFactory.Heartbeat);
        var finishedAt = _factory.Time.GetUtcNow();
        await WaitAsync(async () => (await _factory.FindMailAsync(id, Ct))!.LockedUntil == finishedAt + ApiFactory.Lease);
        gate.Release();

        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new
        {
            Status = JobStatus.Succeeded,
            CreatedOn = claimedAt,
            FinishedOn = (DateTimeOffset?)finishedAt,
            ModifiedOn = finishedAt,
        });
    }

    // Another worker released the job (here: the test, as a worker would after the lease expired). The next heartbeat
    // finds the job changed and cancels the attempt; the new owner sends the mail once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_LosesItsClaim_CancelledAndSentOnceByTheNewOwner()
    {
        var recipient = Mailpit.Recipient("lost");
        var gate = _factory.Sends.Block(recipient);
        var logsBefore = _factory.Logs.Events.Count;
        var id = await _factory.SendTestMailAsync(recipient, "lost", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);

        await _factory.UpdateMailAsync(id, m => m.Interrupt(_factory.Time.GetUtcNow()), Ct);
        _factory.Time.Advance(ApiFactory.Heartbeat);

        (await gate.Ended.WaitAsync(Timeout, Ct)).Should().BeTrue("the attempt that lost its claim must be cancelled");
        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 });
        (await _factory.Logs.WaitForAsync(logsBefore, e => e.MessageTemplate.Text.Contains("lost its claim", StringComparison.Ordinal), Ct))
            .Should().NotBeEmpty();
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_ExceedsItsTimeout_CancelledAndRetried()
    {
        var recipient = Mailpit.Recipient("slow");
        var gate = _factory.Sends.Block(recipient);
        var startedAt = _factory.Time.GetUtcNow();
        var id = await _factory.SendTestMailAsync(recipient, "slow", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);

        // In heartbeat steps, so the lease never runs out on the way to the timeout.
        while (!gate.Ended.IsCompleted && _factory.Time.GetUtcNow() < startedAt + ApiFactory.AttemptTimeout + ApiFactory.Lease)
        {
            _factory.Time.Advance(ApiFactory.Heartbeat);
            var renewedUntil = _factory.Time.GetUtcNow() + ApiFactory.Lease;
            await WaitAsync(async () => gate.Ended.IsCompleted || (await _factory.FindMailAsync(id, Ct))!.LockedUntil == renewedUntil);
        }

        (await gate.Ended.WaitAsync(Timeout, Ct)).Should().BeTrue("the attempt must be cancelled at its timeout");
        var mail = await _factory.WaitForMailAsync(id, m => m.Status == JobStatus.Queued, Timeout, Ct);
        mail.Should().BeEquivalentTo(new
        {
            Status = JobStatus.Queued,
            Attempts = 1,
            LastError = $"The attempt timed out after {ApiFactory.AttemptTimeout}.",
        });
    }

    // The handler renders (sets the subject) and the scripted send adds a row to the attempt's unit of work, then
    // throws. The failed attempt is recorded; nothing the handler changed is committed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_HandlerChangesThenFails_ChangesDiscarded()
    {
        var recipient = Mailpit.Recipient("partial");
        var name = $"Partial {Guid.NewGuid():N}";
        _factory.Sends.Arm(recipient, db =>
        {
            db.Communities.Add(Community.Create(Guid.CreateVersion7(), TestCommunities.Values(name), _factory.Time.GetUtcNow()).Value);
            throw new InvalidOperationException("Simulated send failure");
        });

        var id = await _factory.SendTestMailAsync(recipient, "partial", Ct);

        var mail = await _factory.WaitForMailAsync(id, m => m.Attempts == 1 && m.Status == JobStatus.Queued, Timeout, Ct);
        mail.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 1, Subject = (string?)null });
        (await _factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.Name == name, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_FailsWithAddressInTheMessage_LastErrorKeepsTheTypeOnly()
    {
        var recipient = Mailpit.Recipient("unsafe");
        _factory.Sends.Arm(recipient, _ => throw new InvalidOperationException($"Cannot deliver to {recipient}"));

        var id = await _factory.SendTestMailAsync(recipient, "unsafe", Ct);

        var mail = await _factory.WaitForMailAsync(id, m => m.Attempts == 1 && m.Status == JobStatus.Queued, Timeout, Ct);
        mail!.LastError.Should().Be(nameof(InvalidOperationException));
    }

    // A row whose claim always throws must not block the jobs behind it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Queue_RowThatCannotBeClaimed_FailedAndLaterJobsStillSent()
    {
        var poison = Mailpit.Recipient("poison");
        var healthy = Mailpit.Recipient("healthy");
        _factory.Faults.ArmFailingClaim(poison);

        var poisonId = await _factory.SendTestMailAsync(poison, "poison", Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var healthyId = await _factory.SendTestMailAsync(healthy, "healthy", Ct);

        (await WaitUntilFinishedAsync(healthyId)).Status.Should().Be(JobStatus.Succeeded);
        (await WaitUntilFinishedAsync(poisonId)).Should().BeEquivalentTo(new
        {
            Status = JobStatus.Failed,
            LastError = "The job could not be run: InvalidOperationException",
        });
    }

    // A3 carry-over: failed past the entity, the row still loses its template inputs (links and tokens), as Finished() does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Queue_RowThatCannotBeClaimed_StoredModelCleared()
    {
        var poison = Mailpit.Recipient("poisonmodel");
        _factory.Faults.ArmFailingClaim(poison);

        var id = await _factory.SendTestMailAsync(poison, "token-like secret", Ct);

        (await WaitUntilFinishedAsync(id)).Should().BeEquivalentTo(new { Status = JobStatus.Failed, Model = string.Empty });
    }

    // Fix 4: the owner checks its own lease. While its renewals fail it keeps going until the last confirmed LockedUntil;
    // then another worker may release the job, so the attempt is cancelled. The job is still sent exactly once.
    // After the lease runs out the clock stands exactly at LockedUntil, so a poll then finds nothing. The test waits until
    // both workers have polled and parked their next poll wait, which the clock hook holds back until after the test's
    // first poll step: the race of one A6 run (both waits armed only after that step), made deterministic.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Attempt_RenewalsFailUntilTheLeaseRunsOut_AttemptCancelledAndJobSentOnce()
    {
        var clock = (HookedTimeProvider)_factory.Time;
        var recipient = Mailpit.Recipient("renewfail");
        var gate = _factory.Sends.Block(recipient);
        var id = await _factory.SendTestMailAsync(recipient, "renewfail", Ct);
        await gate.Entered.WaitAsync(Timeout, Ct);
        _factory.Faults.FailLeaseRenewals = true;
        try
        {
            _factory.Time.Advance(ApiFactory.Heartbeat);
            _factory.Time.Advance(ApiFactory.Heartbeat);
            (await Task.WhenAny(gate.Ended, Task.Delay(TimeSpan.FromSeconds(2), Ct))).Should().NotBe(gate.Ended, "the lease is still valid");

            clock.DeferTimers(ApiFactory.PollInterval);
            _factory.Time.Advance(ApiFactory.Lease - (2 * ApiFactory.Heartbeat));

            (await gate.Ended.WaitAsync(Timeout, Ct)).Should().BeTrue("the attempt must stop once its lease has run out");
            await WaitAsync(() => Task.FromResult(clock.DeferredCount >= ApiFactory.Workers));
        }
        finally
        {
            _factory.Faults.FailLeaseRenewals = false;
        }

        (await PollUntilFinishedAsync(id, afterFirstStep: clock.ReleaseDeferredTimers)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 1 }, "the cancelled attempt does not count");
        (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
    }

    // The cancelled worker may still be winding down when the clock moves, and starts its poll wait only afterwards (A6:
    // one Postgres run stayed Processing for the whole timeout). So the clock moves one poll interval at a time until a
    // worker has taken the released job again, within the same overall timeout.
    private async Task<MailMessage> PollUntilFinishedAsync(Guid id, Action afterFirstStep)
    {
        var deadline = TimeProvider.System.GetUtcNow() + Timeout;
        for (var step = 0; ; step++)
        {
            _factory.Time.Advance(ApiFactory.PollInterval);
            if (step == 0)
            {
                afterFirstStep();
            }

            var mail = await _factory.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, TimeSpan.FromSeconds(2), Ct);
            mail.Should().NotBeNull("the mail row {0} must exist", id);
            if (mail!.Status is JobStatus.Succeeded or JobStatus.Failed || TimeProvider.System.GetUtcNow() > deadline)
            {
                return mail;
            }
        }
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private async Task<MailMessage> WaitUntilFinishedAsync(Guid id) =>
        (await _factory.WaitForMailAsync(id, m => m.Status is JobStatus.Succeeded or JobStatus.Failed, Timeout, Ct))!;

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

public sealed class SqliteJobWorkerTests(SqliteApiFactory factory) : JobWorkerTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresJobWorkerTests(PostgresApiFactory factory) : JobWorkerTests(factory), IClassFixture<PostgresApiFactory>;
