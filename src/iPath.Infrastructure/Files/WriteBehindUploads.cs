using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files.Drive;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// STORE4: the background upload of the originals that were saved in the spool first. A pass takes the rows of PendingUpload that are due (oldest first, a few per
// pass), sends each file from the spool to its profile and, only when the profile confirmed it, clears the row and lets the spool copy move into the cache.
//   - Restart-safe: the work is the table and the spool folder, nothing else; a restart runs the same pass. A crash after the profile confirmed and before the row
//     was cleared is detected by asking the store whether it holds the key with the same hash (IBlobPresence), so the second run never uploads twice.
//   - One failure never blocks another: each row has its own try, its own scope and its own back-off (a minute, doubling, at most 30 minutes). After MaxTries
//     failed tries the row is flagged (FailedOn: "failed" in the admin area) and then tried only every 6 hours, because a repaired profile should heal it; its file
//     stays in the spool the whole time.
//   - The row is dropped (and its spool file with it) when the image row is gone or names another profile or key (deleted, or moved by `move-blobs`).
//   - Shutdown: no new row is taken, the running upload may finish until the host's shutdown time is over; a cut upload leaves its row, the next start resumes it.
// One process (ADR 0001): a semaphore keeps the timer's pass and one called by hand apart.
public sealed class WriteBehindUploads(StorageProfileCatalog catalog, UploadSpool spool, IServiceScopeFactory scopes, TimeProvider time, ILogger<WriteBehindUploads> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    // Per pass; the next pass takes the next ones, so a long upload never starves the rest for more than one pass.
    public const int PerPass = 20;

    private readonly SemaphoreSlim _pass = new(1, 1);
    private readonly CancellationTokenSource _hardStop = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();
            await GuardedPassAsync(stoppingToken);
            using var timer = new PeriodicTimer(Interval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await GuardedPassAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    // The host's shutdown time: the pass in flight may finish its upload until it runs out, then the upload is cut and resumed at the next start.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await using var registration = cancellationToken.Register(_hardStop.Cancel);
        await base.StopAsync(cancellationToken);
    }

    private async Task GuardedPassAsync(CancellationToken stopNew)
    {
        try
        {
            await RunOnceAsync(stopNew, _hardStop.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("The upload pass failed ({Error})", e.GetType().Name);
        }
    }

    public Task RunOnceAsync(CancellationToken ct) => RunOnceAsync(ct, ct);

    public async Task RunOnceAsync(CancellationToken stopNew, CancellationToken hardStop)
    {
        await _pass.WaitAsync(stopNew);
        try
        {
            // Without a store behind the cache nothing can be pending (no database call on a timer tick then).
            if (!catalog.Current.Stores.Values.Any(store => store is CachingBlobStore))
            {
                return;
            }

            spool.SweepTemporary();
            List<Guid> due;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = time.GetUtcNow();
                due = await db.PendingUploads.AsNoTracking()
                    .Where(p => p.NextAttemptOn == null || p.NextAttemptOn <= now)
                    .OrderBy(p => p.CreatedOn).ThenBy(p => p.ImageId)
                    .Select(p => p.ImageId)
                    .Take(PerPass)
                    .ToListAsync(stopNew);
            }

            foreach (var imageId in due)
            {
                if (stopNew.IsCancellationRequested)
                {
                    return;
                }

                await ProcessAsync(imageId, hardStop);
            }
        }
        finally
        {
            _pass.Release();
        }
    }

    private async Task ProcessAsync(Guid imageId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.PendingUploads.SingleOrDefaultAsync(p => p.ImageId == imageId, ct);
        if (row is null)
        {
            return;
        }

        var image = await db.CaseImages.AsNoTracking().Where(i => i.Id == imageId)
            .Select(i => new { i.CaseId, i.StorageProfileId, i.BlobKey, i.OriginalFileName })
            .SingleOrDefaultAsync(ct);
        if (image is null || image.StorageProfileId != row.StorageProfileId || image.BlobKey != row.BlobKey)
        {
            await DropAsync(db, row, ct);
            return;
        }

        if (catalog.Current.Stores.GetValueOrDefault(row.StorageProfileId) is not CachingBlobStore store)
        {
            await FailAsync(db, row, "ProfileUnavailable", flagNow: false, ct);
            return;
        }

        if (await BlobPlacements.ForCaseAsync(db, image.CaseId, image.OriginalFileName, ct) is not { } placed)
        {
            await DropAsync(db, row, ct);
            return;
        }

        try
        {
            if (!await store.UploadFromSpoolAsync(row.BlobKey, placed.Placement, row.Sha256, ct))
            {
                // Neither the spool nor the store has the bytes: nothing a retry can fix. Flagged at once, the row stays.
                await FailAsync(db, row, "SpoolFileMissing", flagNow: true, ct);
                return;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            await FailAsync(db, row, e is StorageException storage ? storage.Reason : e.GetType().Name, flagNow: false, ct);
            return;
        }

        // The profile has the file. The image may have been deleted while it was sent: then the file in the profile goes again.
        if (!await db.CaseImages.AnyAsync(i => i.Id == imageId && i.StorageProfileId == row.StorageProfileId && i.BlobKey == row.BlobKey, ct))
        {
            await store.DeleteAsync(row.BlobKey, CancellationToken.None);
            await DropAsync(db, row, ct);
            return;
        }

        db.PendingUploads.Remove(row);

        // STORE3: the case.json lists the file with its name in Drive; that name exists now.
        if (catalog.Current.CaseJson.Contains(row.StorageProfileId))
        {
            db.Set<CaseJsonChange>().Add(new CaseJsonChange { Id = Guid.CreateVersion7(), CaseId = row.CaseId, ChangedOn = time.GetUtcNow() });
        }

        await db.SaveChangesAsync(ct);
    }

    // The image is gone or elsewhere: there is nothing to upload, and its spool file is no one's.
    private async Task DropAsync(AppDbContext db, PendingUpload row, CancellationToken ct)
    {
        await spool.DeleteAsync(row.StorageProfileId, row.BlobKey, ct);
        db.PendingUploads.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    private async Task FailAsync(AppDbContext db, PendingUpload row, string code, bool flagNow, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        row.Attempts = flagNow ? Math.Max(row.Attempts + 1, PendingUpload.MaxTries) : row.Attempts + 1;
        row.LastError = code.Length > PendingUpload.ErrorMaxLength ? code[..PendingUpload.ErrorMaxLength] : code;
        row.NextAttemptOn = now + PendingUpload.PauseAfter(row.Attempts);
        var newlyFlagged = row.Attempts >= PendingUpload.MaxTries && row.FailedOn is null;
        if (newlyFlagged)
        {
            row.FailedOn = now;
        }

        await db.SaveChangesAsync(ct);
        if (newlyFlagged)
        {
            logger.LogError("An upload to storage profile {StorageProfileId} failed {Attempts} times ({Reason}); it is flagged in the admin area and its file stays in the spool", row.StorageProfileId, row.Attempts, code);
        }
        else
        {
            logger.LogWarning("An upload to storage profile {StorageProfileId} failed ({Reason}); it is retried", row.StorageProfileId, code);
        }
    }
}
