using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Jobs;

// One piece of the daily cleanup; it runs in a DI scope of its own.
public interface IDailyCleanup
{
    string Name { get; }

    Task RunAsync(IServiceProvider services, CancellationToken ct);
}

// Runs every IDailyCleanup once when the application has started (so a restart never skips a run), then every 24 hours
// on the injected clock. A failing cleanup is logged and does not stop the others.
internal sealed class DailyCleanupService(
    IEnumerable<IDailyCleanup> cleanups,
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<DailyCleanupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartAsync(stoppingToken))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            await CleanUpAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource();
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task CleanUpAsync(CancellationToken ct)
    {
        foreach (var cleanup in cleanups)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await cleanup.RunAsync(scope.ServiceProvider, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Daily cleanup {Cleanup} failed", cleanup.Name);
            }
        }
    }
}

// Deletes finished jobs (succeeded or failed) that finished before their type's retention. Queued and processing jobs
// are never deleted, however old.
internal sealed class JobRetentionCleanup(IEnumerable<IJobQueue> queues, TimeProvider time, ILogger<JobRetentionCleanup> logger) : IDailyCleanup
{
    public string Name => "JobRetention";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<Persistence.AppDbContext>();
        foreach (var queue in queues)
        {
            var deleted = await queue.DeleteFinishedAsync(db, time.GetUtcNow() - queue.Settings.Retention, ct);
            logger.LogInformation("Job cleanup deleted {Count} finished {JobType} jobs", deleted, queue.Settings.Name);
        }
    }
}
