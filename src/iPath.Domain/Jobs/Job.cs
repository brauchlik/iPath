using iPath.Domain.Common;

namespace iPath.Domain.Jobs;

public enum JobStatus
{
    Queued,
    Processing,
    Succeeded,
    Failed,
}

// Work that must not be lost. The row is saved in the transaction of the change that asks for it; a worker claims it,
// runs it and records the outcome. Every state change increments Version, which is the row's concurrency token:
// two workers that read the same row can never both save a change to it.
public abstract class Job : AuditableEntity
{
    public const int LastErrorMaxLength = 2000;

    protected Job(Guid id, DateTimeOffset nextAttemptOn) : base(id)
    {
        Status = JobStatus.Queued;
        NextAttemptOn = nextAttemptOn;
    }

    public JobStatus Status { get; private set; }

    public int Attempts { get; private set; }

    // While queued: the earliest time of the next attempt.
    public DateTimeOffset NextAttemptOn { get; private set; }

    // While processing: when the claim expires. A worker that died leaves the job processing; once the lease has
    // expired, any worker may release it.
    public DateTimeOffset? LockedUntil { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset? FinishedOn { get; private set; }

    public int Version { get; private set; }

    public bool IsDue(DateTimeOffset now) => Status == JobStatus.Queued && NextAttemptOn <= now;

    public bool IsAbandoned(DateTimeOffset now) => Status == JobStatus.Processing && LockedUntil < now;

    public void Start(DateTimeOffset now, TimeSpan lease)
    {
        if (!IsDue(now))
        {
            throw new InvalidOperationException($"Job {Id} is {Status} and due {NextAttemptOn:O}; it cannot start at {now:O}.");
        }

        Status = JobStatus.Processing;
        Attempts++;
        LockedUntil = now + lease;
        Version++;
    }

    public void Succeed(DateTimeOffset now)
    {
        EnsureProcessing();
        Status = JobStatus.Succeeded;
        LockedUntil = null;
        FinishedOn = now;
        Version++;
        Finished();
    }

    public void Retry(string error, DateTimeOffset nextAttemptOn)
    {
        EnsureProcessing();
        Status = JobStatus.Queued;
        LockedUntil = null;
        LastError = Truncate(error);
        NextAttemptOn = nextAttemptOn;
        Version++;
    }

    // The attempt was cut off from outside (shutdown, expired claim, a dead process found at startup): it is queued
    // again at once and does not count, so a deploy can never use up a job's last attempt.
    public void Interrupt(DateTimeOffset now)
    {
        EnsureProcessing();
        Status = JobStatus.Queued;
        Attempts--;
        LockedUntil = null;
        NextAttemptOn = now;
        Version++;
    }

    public void Fail(string error, DateTimeOffset now)
    {
        EnsureProcessing();
        Status = JobStatus.Failed;
        LockedUntil = null;
        LastError = Truncate(error);
        FinishedOn = now;
        Version++;
        Finished();
    }

    // The job will never run again: a subtype drops inputs that must not be kept until the cleanup.
    protected virtual void Finished()
    {
    }

    private void EnsureProcessing()
    {
        if (Status != JobStatus.Processing)
        {
            throw new InvalidOperationException($"Job {Id} is {Status}, not {JobStatus.Processing}.");
        }
    }

    private static string Truncate(string value) => value.Length <= LastErrorMaxLength ? value : value[..LastErrorMaxLength];
}
