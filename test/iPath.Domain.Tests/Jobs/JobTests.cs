using iPath.Domain.Jobs;
using iPath.Domain.Mail;

namespace iPath.Domain.Tests.Jobs;

public sealed class JobTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    [Fact(Timeout = 60_000)]
    public void Start_Due_IsProcessingWithLeaseCountsAttemptAndBumpsVersion()
    {
        var job = NewJob();

        job.Start(Now, Lease);

        job.Should().BeEquivalentTo(new { Status = JobStatus.Processing, Attempts = 1, LockedUntil = (DateTimeOffset?)(Now + Lease), Version = 1 });
    }

    [Fact(Timeout = 60_000)]
    public void Start_NotYetDue_Throws()
    {
        var job = NewJob();
        job.Start(Now, Lease);
        job.Retry("timeout", Now.AddMinutes(1));

        var act = () => job.Start(Now, Lease);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = 60_000)]
    public void Start_AlreadyProcessing_Throws()
    {
        var job = NewJob();
        job.Start(Now, Lease);

        var act = () => job.Start(Now, Lease);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = 60_000)]
    public void Retry_Processing_QueuedAgainAtGivenTimeWithError()
    {
        var job = NewJob();
        job.Start(Now, Lease);

        job.Retry("timeout", Now.AddMinutes(1));

        job.Should().BeEquivalentTo(new
        {
            Status = JobStatus.Queued,
            Attempts = 1,
            LockedUntil = (DateTimeOffset?)null,
            LastError = "timeout",
            NextAttemptOn = Now.AddMinutes(1),
            Version = 2,
        });
        job.IsDue(Now).Should().BeFalse();
        job.IsDue(Now.AddMinutes(1)).Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Succeed_AfterFailedAttempt_FinishedWithBothAttemptsCounted()
    {
        var job = NewJob();
        job.Start(Now, Lease);
        job.Retry("timeout", Now);
        job.Start(Now, Lease);

        job.Succeed(Now.AddSeconds(1));

        job.Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 2, FinishedOn = (DateTimeOffset?)Now.AddSeconds(1), LockedUntil = (DateTimeOffset?)null });
    }

    [Fact(Timeout = 60_000)]
    public void Fail_Processing_FinishedWithError()
    {
        var job = NewJob();
        job.Start(Now, Lease);

        job.Fail("rejected", Now);

        job.Should().BeEquivalentTo(new { Status = JobStatus.Failed, Attempts = 1, LastError = "rejected", FinishedOn = (DateTimeOffset?)Now });
    }

    [Fact(Timeout = 60_000)]
    public void Interrupt_Processing_QueuedNowWithoutCountingTheAttempt()
    {
        var job = NewJob();
        job.Start(Now, Lease);

        job.Interrupt(Now.AddMinutes(1));

        job.Should().BeEquivalentTo(new
        {
            Status = JobStatus.Queued,
            Attempts = 0,
            LockedUntil = (DateTimeOffset?)null,
            NextAttemptOn = Now.AddMinutes(1),
            Version = 2,
        });
    }

    [Fact(Timeout = 60_000)]
    public void Retry_Queued_Throws()
    {
        var job = NewJob();

        var act = () => job.Retry("again", Now);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = 60_000)]
    public void Retry_LongError_TruncatesToColumnLength()
    {
        var job = NewJob();
        job.Start(Now, Lease);

        job.Retry(new string('e', Job.LastErrorMaxLength + 1), Now);

        job.LastError.Should().HaveLength(Job.LastErrorMaxLength);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void IsAbandoned_Processing_OnlyAfterLeaseExpired(int secondsAfterLease, bool abandoned)
    {
        var job = NewJob();
        job.Start(Now, Lease);

        job.IsAbandoned(Now + Lease + TimeSpan.FromSeconds(secondsAfterLease)).Should().Be(abandoned);
    }

    private static MailMessage NewJob() => MailMessage.Queue(Guid.CreateVersion7(), "TestMail", "en", "ann@example.test", "{}", Now).Value;
}
