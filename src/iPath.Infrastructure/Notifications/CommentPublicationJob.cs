using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.Notifications;
using iPath.Application.TaskAssignments;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Notifications;

// CGRACE1: a comment is a draft during its grace time (only its author sees it, ContentAccess.NotDrafts) and is published at the end of it. Visibility follows the
// clock by itself; this job, every minute, does what happens once at publication: it finds the comments whose grace time (EditableUntil) has passed, that
// are not removed and not marked yet, and for each makes the bell rows (CaseNotifications.OnCommentAsync), completes the author's task, raises the live signal
// and marks the comment, all in one save (CommentPublication; the rules are there). Comments from before the change and imported ones carry the marker already
// (the migration, the import) and are never found.
//
// Restart safe and idempotent: each comment is handled in a DI scope of its own and saved once, so the rows and the marker stand or fall together; a
// comment that is marked already (an earlier or a parallel run, the author's lock) is not found; the marker is a concurrency token, so two writers
// cannot both save. A comment that cannot be handled is logged and left for the next run; the others go on. A run takes at most MaxPerRun comments
// (the rest wait one minute).
public sealed class CommentPublicationJob(IServiceScopeFactory scopes, TimeProvider time, ILogger<CommentPublicationJob> logger)
{
    public const int MaxPerRun = 200;

    // One run: the number of comments it published. Also the entry point of the tests (the fake clock decides what is due).
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            due = await CommentPublication.DueAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), now, MaxPerRun, ct);
        }

        var notified = 0;
        foreach (var id in due)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                if (await CommentPublication.RunAsync(db, users, scope.ServiceProvider.GetRequiredService<TaskMailer>(), scope.ServiceProvider.GetRequiredService<CommentMailer>(), id, now, ct))
                {
                    await db.SaveChangesAsync(ct);
                    notified++;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Another writer got there first (the marker) or the step failed: nothing of it was saved; the next run looks again.
                logger.LogWarning(e, "Comment {CommentId} could not be published in this run; the next run tries again", id);
            }
        }

        if (notified > 0)
        {
            logger.LogInformation("Comment publication: {Count} comments published", notified);
        }

        return notified;
    }
}

// The minute timer. A separate type so that the tests, which drive the job by hand on a fake clock, can leave the timer out.
public sealed class CommentPublicationHost(CommentPublicationJob job, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<CommentPublicationHost> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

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
                logger.LogError(e, "The comment publication run failed");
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
