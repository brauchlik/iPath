using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.UploadLinks;
using iPath.Application.UploadSessions;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.UploadSessions;

// UPRES1: removes the folders of the resumable uploads that must not stay: at start and then every hour. A folder goes when
//  - its session has expired (Files:UploadSessionHours, 48 by default), or it has no readable manifest, is older than an hour (a crash between the folder and its manifest) and holds nothing but the files this store writes;
//  - its case does not exist, was removed or is a trashed draft (no foreign keys: this is where a missing case is noticed), its owner does not exist or can no longer act (User.ActRefusal), or the owner
//    may no longer add files to the case (the same check the upload makes);
// and in a live session a temporary file older than an hour goes, and the chunks of an upload whose file is stored are cleared. A folder in use (a chunk is arriving, complete is running) is left to the next
// run. The calls of a client are refused for the same reasons at once and drop the folder themselves when they can; this job is the safety net behind them (a client that never comes back).
// An upload link that died does not matter here: a session belongs to its creator and its case, not to a link.
public sealed class UploadSessionSweep(UploadSessionStore store, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<UploadSessionSweep> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private static readonly TimeSpan NoManifestGrace = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _pass = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var started = new TaskCompletionSource();
            await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
            await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
            await started.Task;
            using var timer = new PeriodicTimer(Interval, time);
            do
            {
                await GuardedAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    private async Task GuardedAsync(CancellationToken ct)
    {
        try
        {
            await RunOnceAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("The upload session sweep failed ({Error})", e.GetType().Name);
        }
    }

    // The number of folders removed.
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        await _pass.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            var removed = 0;
            await using var scope = scopes.CreateAsyncScope();
            foreach (var (id, session, lastWrite) in store.All().ToList())
            {
                if (session is null)
                {
                    if (lastWrite < (now - NoManifestGrace).UtcDateTime && UploadSessionStore.HoldsOnlyOurFiles(id, store.Folder) && store.Drop(id))
                    {
                        removed++;
                    }

                    continue;
                }

                if (session.ExpiresOn <= now)
                {
                    removed += store.Drop(id) ? 1 : 0;
                    continue;
                }

                store.SweepTemporary(id);
                if (session.CompletedOn is not null)
                {
                    continue;
                }

                if (await GoneAsync(scope.ServiceProvider, session, ct))
                {
                    removed += store.Drop(id) ? 1 : 0;
                }
                else if (session.ImageId is not null
                    && await scope.ServiceProvider.GetRequiredService<AppDbContext>().CaseImages.AsNoTracking().AnyAsync(i => i.Id == session.ImageId, ct))
                {
                    await store.ClearChunksAsync(session);
                }
            }

            logger.LogInformation("Upload session sweep removed {Count} folders", removed);
            return removed;
        }
        finally
        {
            _pass.Release();
        }
    }

    private static async Task<bool> GoneAsync(IServiceProvider services, UploadSession session, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        if (!await db.Cases.AsNoTracking().AnyAsync(c => c.Id == session.CaseId && c.State != CaseState.Removed && c.TrashedOn == null, ct))
        {
            return true;
        }

        var users = services.GetRequiredService<UserManager<User>>();
        if (await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == session.OwnerId, ct) is not { } owner || owner.ActRefusal() is not null)
        {
            return true;
        }

        var roles = await users.GetRolesAsync(owner);
        var actor = new Actor(owner.Id, roles.Contains(Roles.Admin), roles.Contains(Roles.Developer), null);
        return (await UploadLinkAccess.CheckAsync(db, actor, session.CaseId, ct)).IsFailure;
    }
}
