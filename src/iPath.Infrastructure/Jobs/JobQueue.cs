using System.Threading.Channels;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace iPath.Infrastructure.Jobs;

public interface IJobQueue
{
    Type JobType { get; }

    JobQueueSettings Settings { get; }

    void WakeUp();

    Task<int> DeleteFinishedAsync(AppDbContext db, DateTimeOffset cutoff, CancellationToken ct);
}

// One per job type: its settings and the wake-up signal of its worker loops. ClearInputs is the set-based twin of the
// job's Finished(): what a job row must not keep once it can never run again (a mail's model with its tokens), for the
// worker's path that fails a row past the entity.
public sealed class JobQueue<TJob>(
    JobQueueSettings settings,
    Action<UpdateSettersBuilder<TJob>>? clearInputs = null,
    Func<IServiceProvider, CancellationToken, Task<bool>>? mayRun = null) : IJobQueue
    where TJob : Job
{
    // Asked before every job is claimed (a pause takes effect within a batch); null: always.
    public Func<IServiceProvider, CancellationToken, Task<bool>>? MayRun { get; } = mayRun;

    // At most one pending wake-up: several commits before a worker looks need only one look.
    private readonly Channel<bool> _wakeUps = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public Type JobType => typeof(TJob);

    public JobQueueSettings Settings { get; } = settings;

    public Action<UpdateSettersBuilder<TJob>> ClearInputs { get; } = clearInputs ?? (_ => { });

    public void WakeUp() => _wakeUps.Writer.TryWrite(true);

    public async Task WaitForWakeUpAsync(CancellationToken ct) => await _wakeUps.Reader.ReadAsync(ct);

    public Task<int> DeleteFinishedAsync(AppDbContext db, DateTimeOffset cutoff, CancellationToken ct) =>
        db.Set<TJob>()
            .Where(j => (j.Status == JobStatus.Succeeded || j.Status == JobStatus.Failed) && j.FinishedOn < cutoff)
            .ExecuteDeleteAsync(ct);
}

// Wakes the workers of the job types a commit has queued work for.
public sealed class JobWakeUp(IEnumerable<IJobQueue> queues)
{
    private readonly Dictionary<Type, IJobQueue> _queues = queues.ToDictionary(q => q.JobType);

    public static JobWakeUp None { get; } = new([]);

    public void WakeUp(IEnumerable<Type> jobTypes)
    {
        foreach (var type in jobTypes)
        {
            if (_queues.TryGetValue(type, out var queue))
            {
                queue.WakeUp();
            }
        }
    }
}
