using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Accounts;

// D1: drafts untouched for Drafts:TrashAfter (no change to the case row: an edit, an upload or an image change all
// change it) move to the trash. Through the entities, so each gets its audit entry and a new version: an edit that
// read the draft before fails its save instead of reviving it, and the sweep reads the page again.
internal sealed class DraftTrashSweep(DraftTrashSettings settings, TimeProvider time, ILogger<DraftTrashSweep> logger) : IDailyCleanup
{
    private const int BatchSize = 200;
    private const int MaxConflictRetries = 3;

    public string Name => "DraftTrash";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var clock = services.GetRequiredService<IOperationClock>();
        var cutoff = time.GetUtcNow() - settings.TrashAfter;
        var trashed = 0;
        var conflicts = 0;
        while (true)
        {
            var batch = await db.Cases
                .Where(c => c.State == CaseState.Draft && c.TrashedOn == null && c.ModifiedOn < cutoff)
                .OrderBy(c => c.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0)
            {
                break;
            }

            var ids = batch.Select(c => c.Id).ToList();
            var images = (await db.CaseImages.AsNoTracking().Where(i => ids.Contains(i.CaseId)).Select(i => i.CaseId).ToListAsync(ct))
                .CountBy(id => id)
                .ToDictionary();
            foreach (var draft in batch)
            {
                draft.MoveToTrash(images.GetValueOrDefault(draft.Id), clock.UtcNow);
            }

            try
            {
                await db.SaveChangesAsync(ct);
                trashed += batch.Count;
            }
            catch (DbUpdateConcurrencyException) when (++conflicts <= MaxConflictRetries)
            {
                // A sender changed one of these drafts meanwhile: it is no longer untouched; read the page again.
            }

            db.ChangeTracker.Clear();
        }

        logger.LogInformation("Draft trash sweep moved {Count} drafts to the trash", trashed);
    }
}

// D1: the failed sign-ins that no longer count (outside the window, and no block running) go.
internal sealed class SignInFailureCleanup(SignInThrottleSettings settings, TimeProvider time, ILogger<SignInFailureCleanup> logger) : IDailyCleanup
{
    public string Name => "SignInFailures";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        var since = now - settings.Window;
        var deleted = await db.SignInFailures
            .Where(f => f.OccurredOn <= since && (f.BlockedUntil == null || f.BlockedUntil <= now))
            .ExecuteDeleteAsync(ct);
        logger.LogInformation("Sign-in failure cleanup deleted {Count} rows", deleted);
    }
}
