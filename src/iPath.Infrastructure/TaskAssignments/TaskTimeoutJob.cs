using iPath.Application.Accounts;
using iPath.Application.TaskAssignments;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.TaskAssignments;

// TASK1b rule table, part T: the hourly timeout of the automatic assignment. It expires every Proposed task whose deadline has passed (state
// Expired, the bell's TaskExpired to the assigner or the moderators) and, where the group's strategy is AutoAssign, proposes the case to the next
// candidate in the same save. TaskTimeoutHost runs it when the application has started (so a restart never skips a run) and then every hour on the
// injected clock.
//
// Restart safe and idempotent: each task is handled in a DI scope of its own and saved once, so the state change, the bell rows and the next proposal
// stand or fall together; a task that is no longer Proposed (accepted, declined, cancelled, expired by an earlier or a parallel run) is skipped; the
// task's version token and the unique open-task index stop two writers at the save. A task that cannot be handled is logged and left for the next
// run; the others go on. A run takes at most MaxPerRun tasks (the rest wait one hour).
public sealed class TaskTimeoutJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<TaskTimeoutJob> logger)
{
    public const int MaxPerRun = 200;

    // One run: the number of tasks it expired. Also the entry point of the tests (the fake clock decides what is due).
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            due = await AutoAssignment.DueAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), now, MaxPerRun, ct);
        }

        var expired = 0;
        foreach (var id in due)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                var mailer = scope.ServiceProvider.GetRequiredService<TaskMailer>();
                if (await AutoAssignment.ExpireAsync(db, users, mailer, id, now, ct))
                {
                    await db.SaveChangesAsync(ct);
                    expired++;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Another writer got there first (version token, unique index) or the step failed: nothing of it was saved; the next run looks again.
                logger.LogWarning(e, "Task {TaskId} could not be expired in this run; the next run tries again", id);
            }
        }

        if (expired > 0)
        {
            logger.LogInformation("Task timeout expired {Count} proposals", expired);
        }

        return expired;
    }
}

// The hourly timer. A separate type so that the tests, which drive the job by hand on a fake clock, can leave the timer out.
public sealed class TaskTimeoutHost(TaskTimeoutJob job, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<TaskTimeoutHost> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await WaitForStartAsync(stoppingToken))
        {
            return;
        }

        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await job.RunOnceAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "The task timeout run failed");
            }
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
}
