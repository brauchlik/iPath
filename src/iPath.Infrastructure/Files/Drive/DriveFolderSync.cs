using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files.Drive;

// What the folders in Drive still owe the application (STORE1): renames after a community, group or case was renamed, removal of the folder of a case that is
// gone (and of an emptied group or community folder), and files that were uploaded but never got a row. The work is DERIVED from the database every time (the
// stored SourceName against the live name), so it is restart-safe and idempotent: nothing is queued that a restart could lose. Failures are counted and
// retried with a growing pause and show in the profile's status.
internal static class DriveSync
{
    public static readonly TimeSpan OrphanAge = TimeSpan.FromDays(1);

    public static IQueryable<ExternalFolder> Folders(AppDbContext db, string profileId) => db.Set<ExternalFolder>().Where(f => f.ProfileId == profileId);

    public static IQueryable<ExternalFolder> Renames(AppDbContext db, string profileId) =>
        Folders(db, profileId).Where(f =>
            (f.Kind == ExternalFolder.CommunityKind && db.Communities.Any(c => c.Id == f.EntityId && c.Name != f.SourceName))
            || (f.Kind == ExternalFolder.GroupKind && db.Groups.Any(g => g.Id == f.EntityId && g.Name != f.SourceName))
            || (f.Kind == ExternalFolder.CaseKind && db.Cases.Any(c => c.Id == f.EntityId && c.Title != f.SourceName)));

    public static IQueryable<ExternalFolder> GoneCases(AppDbContext db, string profileId) =>
        Folders(db, profileId).Where(f => f.Kind == ExternalFolder.CaseKind && !db.Cases.Any(c => c.Id == f.EntityId));

    public static IQueryable<ExternalFolder> GoneGroups(AppDbContext db, string profileId) =>
        Folders(db, profileId).Where(f => f.Kind == ExternalFolder.GroupKind && !db.Groups.Any(g => g.Id == f.EntityId));

    public static IQueryable<ExternalFolder> GoneCommunities(AppDbContext db, string profileId) =>
        Folders(db, profileId).Where(f => f.Kind == ExternalFolder.CommunityKind && !db.Communities.Any(c => c.Id == f.EntityId));

    public static IQueryable<ExternalBlob> Orphans(AppDbContext db, string profileId, DateTimeOffset cutoff) =>
        db.Set<ExternalBlob>().Where(b => b.ProfileId == profileId && b.CreatedOn < cutoff && b.Name != DriveNames.CaseJsonName && !db.CaseImages.Any(i => i.StorageProfileId == profileId && i.BlobKey == b.BlobKey));

    // STORE3: the cases whose community uses this profile (the cases whose case.json belongs into it).
    public static IQueryable<Guid> ProfileCases(AppDbContext db, string profileId) =>
        from c in db.Cases
        join g in db.Groups on c.GroupId equals g.Id
        join m in db.Communities on g.CommunityId equals m.Id
        where m.Settings.StorageProfile == profileId
        select c.Id;

    // A case whose case.json was never written (a profile assigned, the setting switched on, or the case is new).
    public static IQueryable<Guid> NeverWritten(AppDbContext db, string profileId) =>
        ProfileCases(db, profileId).Where(id => !db.Set<ExternalCaseJson>().Any(x => x.ProfileId == profileId && x.CaseId == id && x.WrittenOn != null)
            && !db.Set<CaseJsonChange>().Any(ch => ch.CaseId == id));

    // Cases with a queued change (the pause that collapses a burst of changes into one write is the caller's).
    public static IQueryable<Guid> Queued(AppDbContext db, string profileId) =>
        ProfileCases(db, profileId).Where(id => db.Set<CaseJsonChange>().Any(ch => ch.CaseId == id));

    // The pause before a failed rename or removal is tried again: a minute, doubling, at most an hour.
    public static bool DueAgainJson(ExternalCaseJson state, DateTimeOffset now) =>
        state.SyncFailedOn is not { } failed || now - failed >= TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Min(state.SyncAttempts, 6) - 1)));

    public static bool DueAgain(ExternalFolder folder, DateTimeOffset now) =>
        folder.SyncFailedOn is not { } failed || now - failed >= TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, Math.Min(folder.SyncAttempts, 6) - 1)));
}

// The status of a Drive profile for the admin: how many renames and removals wait, how many failed, the last failure's code.
public sealed class DriveSyncStatus(IServiceScopeFactory scopes, IServiceProvider services) : IStorageProfileStatus
{
    public string Type => GoogleDriveStorageType.TypeName;

    public async Task<StorageSyncStatus> StatusAsync(string profileId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pending = await DriveSync.Renames(db, profileId).CountAsync(ct)
            + await DriveSync.GoneCases(db, profileId).CountAsync(ct)
            + await DriveSync.GoneGroups(db, profileId).CountAsync(ct)
            + await DriveSync.GoneCommunities(db, profileId).CountAsync(ct);
        var failed = DriveSync.Folders(db, profileId).Where(f => f.SyncError != null);
        var last = await failed.OrderByDescending(f => f.SyncFailedOn).Select(f => new { f.SyncError, f.SyncFailedOn }).FirstOrDefaultAsync(ct);
        var failedCount = await failed.CountAsync(ct);

        // STORE3: case.json writes waiting (changed cases and cases never written) and those that failed; counted only while the profile keeps case.json.
        if (services.GetRequiredService<StorageProfileCatalog>().Current.CaseJson.Contains(profileId))
        {
            pending += await DriveSync.Queued(db, profileId).CountAsync(ct) + await DriveSync.NeverWritten(db, profileId).CountAsync(ct);
            var jsonFailed = db.Set<ExternalCaseJson>().Where(x => x.ProfileId == profileId && x.SyncError != null);
            failedCount += await jsonFailed.CountAsync(ct);
            var jsonLast = await jsonFailed.OrderByDescending(x => x.SyncFailedOn).Select(x => new { x.SyncError, x.SyncFailedOn }).FirstOrDefaultAsync(ct);
            if (jsonLast is not null && (last is null || jsonLast.SyncFailedOn > last.SyncFailedOn))
            {
                last = jsonLast;
            }
        }

        return new StorageSyncStatus(pending, failedCount, last?.SyncError);
    }
}

// The worker: a pass every minute over the Drive profiles in force. A pass can also be run by hand (tests, a later CLI). Own scope per pass; one failing
// folder never stops the others.
public sealed class DriveFolderSync(StorageProfileCatalog catalog, IServiceScopeFactory scopes, CaseJsonBuilder caseJson, TimeProvider time, ILogger<DriveFolderSync> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    // STORE3: a change waits this long before its case.json is written, so a burst of changes is one write; per pass at most this many cases are written (changed first).
    public static readonly TimeSpan CaseJsonDelay = TimeSpan.FromMinutes(1);
    public const int CaseJsonPerPass = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning("The Drive folder pass failed ({Error})", e.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    // One pass at a time in this process (the timer's and one called by hand never overlap).
    private readonly SemaphoreSlim _pass = new(1, 1);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        await _pass.WaitAsync(ct);
        try
        {
            var stores = catalog.Current.Stores.Values.ToList();

            // Without a Drive profile the pass touches no table at all (a database call on a timer tick would be a needless write).
            if (stores.Any(store => store is CachingBlobStore { Inner: GoogleDriveBlobStore }))
            {
                await DropStaleCaseJsonChangesAsync(ct);
            }

            foreach (var store in stores)
            {
                if (store is CachingBlobStore { Inner: GoogleDriveBlobStore drive } caching)
                {
                    await SyncAsync(caching, drive, ct);
                }
            }
        }
        finally
        {
            _pass.Release();
        }
    }

    private async Task SyncAsync(CachingBlobStore caching, GoogleDriveBlobStore drive, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var profile = drive.ProfileId;
        var now = time.GetUtcNow();

        // Renames, parents before children does not matter: a name is unique among the siblings of one parent only.
        foreach (var folder in await DriveSync.Renames(db, profile).ToListAsync(ct))
        {
            if (!DriveSync.DueAgain(folder, now))
            {
                continue;
            }

            await RenameAsync(drive, db, folder, ct);
        }

        // Folders of things that are gone: the case folder with its files for good; a group or community folder only when nothing is left under it.
        foreach (var folder in await DriveSync.GoneCases(db, profile).ToListAsync(ct))
        {
            await RemoveAsync(caching, drive, db, folder, ct);
        }

        foreach (var folder in await DriveSync.GoneGroups(db, profile).ToListAsync(ct))
        {
            await RemoveIfEmptyAsync(caching, drive, db, folder, ct);
        }

        foreach (var folder in await DriveSync.GoneCommunities(db, profile).ToListAsync(ct))
        {
            await RemoveIfEmptyAsync(caching, drive, db, folder, ct);
        }

        await SyncCaseJsonAsync(drive, ct);

        foreach (var orphan in await DriveSync.Orphans(db, profile, now - DriveSync.OrphanAge).ToListAsync(ct))
        {
            try
            {
                await drive.DeleteFileAsync(orphan.FileId, ct);
                await drive.Index.RemoveBlobAsync(profile, orphan.BlobKey, ct);
            }
            catch (StorageException e)
            {
                logger.LogWarning("An orphan file in storage profile {StorageProfileId} could not be deleted ({Reason})", profile, e.Reason);
            }
        }
    }

    // The queue rows of cases no profile keeps a case.json for (the community is on another kind of profile, or the setting is off, or the case is gone) are not work.
    private async Task DropStaleCaseJsonChangesAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var enabled = catalog.Current.CaseJson.ToList();
        if (!await db.Set<CaseJsonChange>().AnyAsync(ct))
        {
            return;
        }

        var wanted = from c in db.Cases
                     join g in db.Groups on c.GroupId equals g.Id
                     join m in db.Communities on g.CommunityId equals m.Id
                     where m.Settings.StorageProfile != null && enabled.Contains(m.Settings.StorageProfile)
                     select c.Id;
        await db.Set<CaseJsonChange>().Where(ch => !wanted.Contains(ch.CaseId)).ExecuteDeleteAsync(ct);
    }

    // The case.json files of this profile: cases changed since the last write (after the collapse pause), then cases never written. Each case has its own scope; a failure
    // is counted on the case's row, retried with the growing pause, and never stops the others.
    private async Task SyncCaseJsonAsync(GoogleDriveBlobStore drive, CancellationToken ct)
    {
        var profile = drive.ProfileId;
        if (!catalog.Current.CaseJson.Contains(profile))
        {
            return;
        }

        List<Guid> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cutoff = time.GetUtcNow() - CaseJsonDelay;
            var changed = DriveSync.ProfileCases(db, profile).Where(id => db.Set<CaseJsonChange>().Any(ch => ch.CaseId == id && ch.ChangedOn <= cutoff));
            due = await changed.OrderBy(id => id).Take(CaseJsonPerPass).ToListAsync(ct);
            if (due.Count < CaseJsonPerPass)
            {
                due.AddRange(await DriveSync.NeverWritten(db, profile).OrderBy(id => id).Take(CaseJsonPerPass - due.Count).ToListAsync(ct));
            }
        }

        foreach (var caseId in due)
        {
            ct.ThrowIfCancellationRequested();
            await WriteCaseJsonAsync(drive, caseId, ct);
        }
    }

    private async Task WriteCaseJsonAsync(GoogleDriveBlobStore drive, Guid caseId, CancellationToken ct)
    {
        var profile = drive.ProfileId;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        var state = await db.Set<ExternalCaseJson>().SingleOrDefaultAsync(x => x.ProfileId == profile && x.CaseId == caseId, ct);
        if (state is not null && !DriveSync.DueAgainJson(state, now))
        {
            return;
        }

        // Exactly the queue rows seen now are deleted after the write: a change that commits while this runs stays queued.
        var seen = await db.Set<CaseJsonChange>().Where(ch => ch.CaseId == caseId).Select(ch => ch.Id).ToListAsync(ct);
        try
        {
            var document = await caseJson.BuildAsync(db, caseId, profile, ct);
            var placement = document is null ? null : await BlobPlacements.ForCaseAsync(db, caseId, DriveNames.CaseJsonName, ct);
            if (document is null || placement is null)
            {
                // The case is gone: nothing to write (its folder is removed by the pass above), nothing to keep.
                await db.Set<CaseJsonChange>().Where(ch => seen.Contains(ch.Id)).ExecuteDeleteAsync(ct);
                await db.Set<ExternalCaseJson>().Where(x => x.ProfileId == profile && x.CaseId == caseId).ExecuteDeleteAsync(ct);
                return;
            }

            var bytes = CaseJson.Serialize(document);
            var sha = CaseJson.Sha256(bytes);
            var key = CaseImage.CaseJsonKeyFor(caseId);
            var unchanged = state is { WrittenOn: not null } && state.Sha256 == sha && await drive.Index.FindBlobAsync(profile, key, ct) is not null;
            if (!unchanged)
            {
                await drive.WriteAsync(key, placement.Value.Placement, new MemoryStream(bytes), ct);
            }

            if (state is null)
            {
                state = new ExternalCaseJson { ProfileId = profile, CaseId = caseId };
                db.Set<ExternalCaseJson>().Add(state);
            }

            (state.WrittenOn, state.Sha256, state.SyncAttempts, state.SyncFailedOn, state.SyncError) = (now, sha, 0, null, null);
            await db.SaveChangesAsync(ct);
            await db.Set<CaseJsonChange>().Where(ch => seen.Contains(ch.Id)).ExecuteDeleteAsync(ct);
        }
        catch (StorageException e)
        {
            db.ChangeTracker.Clear();
            var failed = await db.Set<ExternalCaseJson>().SingleOrDefaultAsync(x => x.ProfileId == profile && x.CaseId == caseId, ct);
            if (failed is null)
            {
                failed = new ExternalCaseJson { ProfileId = profile, CaseId = caseId };
                db.Set<ExternalCaseJson>().Add(failed);
            }

            (failed.SyncAttempts, failed.SyncFailedOn, failed.SyncError) = (failed.SyncAttempts + 1, now, e.Reason);
            await db.SaveChangesAsync(ct);
            logger.LogWarning("A case.json could not be written in storage profile {StorageProfileId} ({Reason}); it is retried", profile, e.Reason);
        }
    }

    private async Task RenameAsync(GoogleDriveBlobStore drive, AppDbContext db, ExternalFolder folder, CancellationToken ct)
    {
        var wanted = await WantedNameAsync(db, folder, ct);
        if (wanted is null)
        {
            return;
        }

        var (sourceName, desired) = wanted.Value;
        var siblings = DriveNames.Set(await drive.Index.FolderNamesAsync(folder.ProfileId, folder.ParentFolderId, folder.EntityId, ct));
        var name = DriveNames.Unique(desired, folder.EntityId, isFile: false, siblings);
        try
        {
            if (!string.Equals(name, folder.Name, StringComparison.Ordinal))
            {
                await drive.RenameFolderAsync(folder.FolderId, name, ct);
            }

            await drive.Index.SaveFolderAsync(Updated(folder, name, sourceName, attempts: 0, failedOn: null, error: null), ct);
        }
        catch (StorageException e)
        {
            await drive.Index.SaveFolderAsync(Updated(folder, folder.Name, folder.SourceName, folder.SyncAttempts + 1, time.GetUtcNow(), e.Reason), ct);
            logger.LogWarning("A Drive folder rename failed in storage profile {StorageProfileId} ({Reason}); it is retried", folder.ProfileId, e.Reason);
        }
    }

    private async Task RemoveAsync(CachingBlobStore caching, GoogleDriveBlobStore drive, AppDbContext db, ExternalFolder folder, CancellationToken ct)
    {
        if (!DriveSync.DueAgain(folder, time.GetUtcNow()))
        {
            return;
        }

        try
        {
            if (folder.Kind == ExternalFolder.CaseKind)
            {
                // ERASURE: the case.json goes through the store in front of Drive, so its copy in the local cache goes with it (the folder delete below takes the rest).
                await caching.DeleteAsync(CaseImage.CaseJsonKeyFor(folder.EntityId), ct);
            }

            await drive.DeleteFolderAsync(folder.FolderId, ct);
            await db.Set<ExternalBlob>().Where(b => b.ProfileId == folder.ProfileId && b.FolderId == folder.FolderId).ExecuteDeleteAsync(ct);
            if (folder.Kind == ExternalFolder.CaseKind)
            {
                // The case is gone: its case.json state and any queued change go with it.
                await db.Set<ExternalCaseJson>().Where(x => x.ProfileId == folder.ProfileId && x.CaseId == folder.EntityId).ExecuteDeleteAsync(ct);
                await db.Set<CaseJsonChange>().Where(ch => ch.CaseId == folder.EntityId).ExecuteDeleteAsync(ct);
            }

            await drive.Index.RemoveFolderAsync(folder.ProfileId, folder.Kind, folder.EntityId, ct);
        }
        catch (StorageException e)
        {
            await drive.Index.SaveFolderAsync(Updated(folder, folder.Name, folder.SourceName, folder.SyncAttempts + 1, time.GetUtcNow(), e.Reason), ct);
            logger.LogWarning("A Drive folder could not be removed in storage profile {StorageProfileId} ({Reason}); it is retried", folder.ProfileId, e.Reason);
        }
    }

    private async Task RemoveIfEmptyAsync(CachingBlobStore caching, GoogleDriveBlobStore drive, AppDbContext db, ExternalFolder folder, CancellationToken ct)
    {
        if (await DriveSync.Folders(db, folder.ProfileId).AnyAsync(child => child.ParentFolderId == folder.FolderId, ct))
        {
            return;
        }

        await RemoveAsync(caching, drive, db, folder, ct);
    }

    private static async Task<(string Source, string Desired)?> WantedNameAsync(AppDbContext db, ExternalFolder folder, CancellationToken ct)
    {
        switch (folder.Kind)
        {
            case ExternalFolder.CommunityKind:
                var community = await db.Communities.AsNoTracking().Where(c => c.Id == folder.EntityId).Select(c => c.Name).SingleOrDefaultAsync(ct);
                return community is null ? null : (community, DriveNames.Safe(community, DriveNames.ShortId(folder.EntityId)));
            case ExternalFolder.GroupKind:
                var group = await db.Groups.AsNoTracking().Where(g => g.Id == folder.EntityId).Select(g => g.Name).SingleOrDefaultAsync(ct);
                return group is null ? null : (group, DriveNames.Safe(group, DriveNames.ShortId(folder.EntityId)));
            default:
                var @case = await db.Cases.AsNoTracking().Where(c => c.Id == folder.EntityId).Select(c => new { c.Title, c.EnteredOn }).SingleOrDefaultAsync(ct);
                return @case is null ? null : (@case.Title, DriveNames.CaseFolder(@case.EnteredOn, @case.Title, folder.EntityId));
        }
    }

    private static ExternalFolder Updated(ExternalFolder f, string name, string source, int attempts, DateTimeOffset? failedOn, string? error) => new()
    {
        ProfileId = f.ProfileId,
        Kind = f.Kind,
        EntityId = f.EntityId,
        FolderId = f.FolderId,
        ParentFolderId = f.ParentFolderId,
        Name = name,
        SourceName = source,
        CreatedOn = f.CreatedOn,
        SyncAttempts = attempts,
        SyncFailedOn = failedOn,
        SyncError = error,
    };
}
