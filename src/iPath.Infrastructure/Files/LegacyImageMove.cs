using System.Security.Cryptography;
using System.Text;
using iPath.Application.Files;
using iPath.Infrastructure.Files.Drive;
using iPath.Domain.Cases;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// What is moved: the OnShare originals of the old system's share into a store (`move-legacy-images`), or the stored originals of one iPath profile into
// another (`move-blobs`, STORE3). One engine, two sources.
public enum MoveKind
{
    LegacyShare,
    Blobs,
}

// STORE3: TargetProfile (null: the server default, as before), MaxBytesPerDay (a rolling 24 hours; 0: no limit), and for MoveKind.Blobs the source profile, the
// filters and DeleteSource (the source blob goes only after the row points at the target; never for a read-only profile such as the legacy share).
public sealed record LegacyImageMoveRequest(
    bool Estimate = false,
    int? Limit = null,
    int? LegacyGroupId = null,
    long? MaxBytesPerMinute = null,
    int? MaxFilesPerMinute = null,
    int Concurrency = LegacyImageMove.DefaultConcurrency,
    TimeSpan? StopAfter = null,
    string? TargetProfile = null,
    long MaxBytesPerDay = LegacyImageMove.DefaultMaxBytesPerDay,
    MoveKind Kind = MoveKind.LegacyShare,
    string? FromProfile = null,
    Guid? CommunityId = null,
    Guid? GroupId = null,
    Guid? CaseId = null,
    bool DeleteSource = false);

public enum LegacyImageMoveStop
{
    None,
    Cancelled,
    TimeUp,
    ShareLost,
    WriteFailed,
    LockLost,

    // STORE3: the daily byte budget is used up (the normal way to end a day's run), the store refused more (quota or rate limit), or the named profiles cannot be used.
    BudgetReached,
    QuotaReached,
    TargetUnusable,
}

// Counts only. Rows: looked at this run (an estimate: every OnShare row), Bytes their recorded size. Moved: copied and now in
// the store. Reused: the target blob was already there with the same hash, only the row was updated. SizeMismatch: the bytes
// read were not the recorded size. Unreadable: the file could not be read now, or the row changed meanwhile. Both stay OnShare.
// STORE3: HashMismatch (a blob moved between profiles whose bytes are not the recorded SHA-256: the switch is refused), SourceDeleted, the cases of the rows
// that did not move (ids only), what is left and when to run again.
public sealed record LegacyImageMoveReport(
    bool Estimate,
    int Rows,
    long Bytes,
    int Moved,
    long MovedBytes,
    int Reused,
    int SizeMismatch,
    int Unreadable,
    LegacyImageMoveStop Stop,
    bool LimitReached,
    IReadOnlyDictionary<LegacyImageStatus, int> Totals)
{
    public int HashMismatch { get; init; }

    public int SourceDeleted { get; init; }

    public MoveKind Kind { get; init; }

    public int RowsLeft { get; init; }

    public long BytesLeft { get; init; }

    public IReadOnlyList<Guid> FailedCases { get; init; } = [];

    public DateTimeOffset? RunAgainAfter { get; init; }

    public bool Stopped => Stop is not (LegacyImageMoveStop.None or LegacyImageMoveStop.BudgetReached);

    // Something did not move for a reason that needs a look (not the budget, not a quota).
    public bool Failed => SizeMismatch + Unreadable + HashMismatch > 0 || Stop is LegacyImageMoveStop.WriteFailed or LegacyImageMoveStop.TargetUnusable or LegacyImageMoveStop.ShareLost;

    public string ToText()
    {
        var text = new StringBuilder();
        if (Estimate)
        {
            text.AppendLine("Estimate (nothing written):");
            text.AppendLine($"  {Rows} images would be copied: {Bytes} bytes ({Bytes / (1024.0 * 1024 * 1024):F2} GiB) of free space needed in the target");
        }
        else
        {
            text.AppendLine("This run:");
            text.AppendLine($"  rows {Rows}: moved {Moved} ({MovedBytes} bytes, of which already stored {Reused}), size mismatch {SizeMismatch}, hash mismatch {HashMismatch}, left as they were because unreadable {Unreadable}");
            if (SourceDeleted > 0)
            {
                text.AppendLine($"  source files deleted after the switch: {SourceDeleted}");
            }

            text.AppendLine(Stop switch
            {
                LegacyImageMoveStop.Cancelled => "  stopped by request: run the command again to continue",
                LegacyImageMoveStop.TimeUp => "  stopped, --stop-after reached: run the command again to continue",
                LegacyImageMoveStop.ShareLost => "  the legacy image folder could not be reached any more: the run stopped, nothing was changed because of it",
                LegacyImageMoveStop.WriteFailed => "  a write to the store or the database failed: the run stopped, the row stays where it was; check the disk and run the command again",
                LegacyImageMoveStop.LockLost => "  the import lock was lost (its database connection ended): the run stopped; check that no other import is running, then run the command again",
                LegacyImageMoveStop.BudgetReached => "  stopped, the daily byte budget (--max-bytes-per-day) is used up: this is the normal end of a day's run",
                LegacyImageMoveStop.QuotaReached => "  stopped, the target refused more uploads (quota or rate limit): nothing was hammered; the row stays where it was",
                LegacyImageMoveStop.TargetUnusable => "  refused, nothing done: the target profile is not usable (unknown, read-only, or not ready), or source and target are the same",
                _ => LimitReached ? "  --limit reached" : "  done",
            });
            text.AppendLine($"Progress: {Rows} files looked at this run; left {RowsLeft} files, {BytesLeft} bytes ({BytesLeft / (1024.0 * 1024 * 1024):F2} GiB)");
            if (RowsLeft > 0)
            {
                text.AppendLine(RunAgainAfter is { } when
                    ? $"Next run: run the command again after {when.UtcDateTime:yyyy-MM-dd HH:mm} UTC (it continues where this one stopped)"
                    : "Next run: run the command again (it continues where this one stopped)");
            }
            else if (!Failed && Stop == LegacyImageMoveStop.None)
            {
                text.AppendLine("Nothing is left to move for this selection.");
            }

            if (FailedCases.Count > 0)
            {
                text.AppendLine($"Cases with a row that did not move ({FailedCases.Count}): {string.Join(", ", FailedCases.Take(50))}{(FailedCases.Count > 50 ? ", ..." : string.Empty)}");
            }
        }

        if (Kind == MoveKind.LegacyShare)
        {
            text.AppendLine("Database now:");
            text.Append("  " + string.Join(", ", Enum.GetValues<LegacyImageStatus>().Select(s => $"{s} {Totals.GetValueOrDefault(s)}")) + $", total {Totals.Values.Sum()}");
        }

        return text.ToString().TrimEnd();
    }
}

// MV1: copies the original of every OnShare image from the read-only legacy share into the normal store and marks the row
// Moved. Per row, in this order: read the share file while hashing it, write it under BlobKeyFor(case, image) in the default
// profile, check the byte count against the recorded size, read the written blob back (length and hash), then one short
// transaction sets the row. A failure at any step leaves the row OnShare and removes only the blob this run wrote; nothing is
// ever written, renamed or deleted on the share. Output and logs carry counts and ids, never a name or a path.
public sealed class LegacyImageMove(IServiceScopeFactory scopes, IBlobStorage blobs, FileSettings settings, TimeProvider time, ILogger<LegacyImageMove> logger)
{
    public const int DefaultConcurrency = 1;
    public const int MaxConcurrency = 4;

    // STORE3: bytes per rolling 24 hours (Google Drive allows about 750 GB a day per user; 600 GB leaves room for the live uploads of the users).
    public const long DefaultMaxBytesPerDay = 600L * 1024 * 1024 * 1024;
    private static readonly TimeSpan BudgetWindow = TimeSpan.FromHours(24);
    private const int BatchSize = 100;
    private static readonly TimeSpan TouchAfter = TimeSpan.FromHours(2);

    private enum Outcome
    {
        Moved,
        Reused,
        SizeMismatch,
        HashMismatch,
        Unreadable,
        WriteFailed,
        Cancelled,
        QuotaReached,
    }

    private sealed record Candidate(Guid Id, Guid CaseId, long Size, string StorageProfileId, string BlobKey, string FileName, string? ContentHash);

    // What one run moves: where from, where to, how.
    private sealed record Plan(MoveKind Kind, string Source, string? TargetRequested, bool DeleteSource);

    private sealed record Scan(Outcome? Failure, long Bytes, string Hash, StoredBlob? Stored);

    public async Task<LegacyImageMoveReport> RunAsync(LegacyImageMoveRequest request, Action<string> progress, CancellationToken ct, IImportLockHandle? held = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var plan = new Plan(request.Kind, request.Kind == MoveKind.Blobs ? request.FromProfile ?? string.Empty : FileSettings.LegacyImagesProfile, request.TargetProfile, request.DeleteSource && request.Kind == MoveKind.Blobs);
        var target = request.TargetProfile ?? blobs.DefaultProfileId;
        if (!TargetUsable(plan, target))
        {
            return new LegacyImageMoveReport(request.Estimate, 0, 0, 0, 0, 0, 0, 0, LegacyImageMoveStop.TargetUnusable, false, await TotalsAsync(db, ct)) { Kind = request.Kind };
        }

        if (request.Estimate)
        {
            var sizes = await Candidates(db, request, plan).Select(i => i.Size).ToListAsync(ct);
            return new LegacyImageMoveReport(true, sizes.Count, sizes.Sum(), 0, 0, 0, 0, 0, LegacyImageMoveStop.None, false, await TotalsAsync(db, ct)) { Kind = request.Kind };
        }

        var root = plan.Kind == MoveKind.LegacyShare ? settings.LegacyImagesFolder ?? throw new InvalidOperationException("The legacy image folder is not configured.") : null;
        var concurrency = Math.Clamp(request.Concurrency, 1, MaxConcurrency);
        var files = request.MaxFilesPerMinute is > 0 ? new TokenBucket(request.MaxFilesPerMinute.Value / 60.0, 1, time) : null;
        var bytes = request.MaxBytesPerMinute is > 0 ? new TokenBucket(request.MaxBytesPerMinute.Value / 60.0, request.MaxBytesPerMinute.Value / 60.0, time) : null;
        var budgetUsed = request.MaxBytesPerDay > 0 ? await UploadedInWindowAsync(db, target, ct) : 0;
        var reserved = 0L;
        var failedCases = new HashSet<Guid>();
        var hashMismatch = 0;
        var deletedSources = 0;
        var started = time.GetTimestamp();
        var gate = new SemaphoreSlim(1, 1);
        var sync = new Lock();
        var stop = LegacyImageMoveStop.None;
        var rows = 0;
        var moved = 0;
        var movedBytes = 0L;
        var reused = 0;
        var mismatch = 0;
        var unreadable = 0;
        var stayed = 0;
        var limitReached = false;

        bool ShouldStop()
        {
            lock (sync)
            {
                if (stop == LegacyImageMoveStop.None)
                {
                    if (held is { IsHeld: false })
                    {
                        stop = LegacyImageMoveStop.LockLost;
                    }
                    else if (ct.IsCancellationRequested)
                    {
                        stop = LegacyImageMoveStop.Cancelled;
                    }
                    else if (request.StopAfter is { } limit && time.GetElapsedTime(started) >= limit)
                    {
                        stop = LegacyImageMoveStop.TimeUp;
                    }
                }

                return stop != LegacyImageMoveStop.None;
            }
        }

        void Stop(LegacyImageMoveStop reason)
        {
            lock (sync)
            {
                if (stop == LegacyImageMoveStop.None)
                {
                    stop = reason;
                }
            }
        }

        if (root is not null && !Directory.Exists(root))
        {
            Stop(LegacyImageMoveStop.ShareLost);
        }

        while (!ShouldStop())
        {
            var take = request.Limit is { } cap ? Math.Min(BatchSize, cap - rows) : BatchSize;
            if (take <= 0)
            {
                limitReached = true;
                break;
            }

            // Moved rows leave the OnShare set; the rows that stayed are the first ones in id order, so they are skipped.
            var batch = await Candidates(db, request, plan).OrderBy(i => i.Id).Skip(stayed).Take(take)
                .Select(i => new Candidate(i.Id, i.CaseId, i.Size, i.StorageProfileId, i.BlobKey, i.OriginalFileName, i.ContentHash)).ToListAsync(CancellationToken.None);
            if (batch.Count == 0)
            {
                break;
            }

            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = concurrency }, async (row, _) =>
            {
                if (ShouldStop())
                {
                    return;
                }

                if (files is not null)
                {
                    try
                    {
                        await files.TakeAsync(1, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        Stop(LegacyImageMoveStop.Cancelled);
                        return;
                    }

                    if (ShouldStop())
                    {
                        return;
                    }
                }

                // The daily budget: this file's bytes are reserved before it is copied (concurrent copies share it); the first file of an empty window always goes.
                lock (sync)
                {
                    if (request.MaxBytesPerDay > 0 && budgetUsed + reserved > 0 && budgetUsed + reserved + row.Size > request.MaxBytesPerDay)
                    {
                        stop = stop == LegacyImageMoveStop.None ? LegacyImageMoveStop.BudgetReached : stop;
                        return;
                    }

                    reserved += row.Size;
                }

                var outcome = await MoveOneAsync(row, plan, target, request.MaxBytesPerDay > 0, bytes, gate, ct);
                if (outcome.Result is not (Outcome.Moved or Outcome.Reused))
                {
                    lock (sync)
                    {
                        reserved -= row.Size;
                    }
                }

                if (outcome.SourceDeleted)
                {
                    Interlocked.Increment(ref deletedSources);
                }

                if (outcome.Result == Outcome.Unreadable && root is not null && !Directory.Exists(root))
                {
                    Stop(LegacyImageMoveStop.ShareLost);
                }

                if (outcome.Result == Outcome.QuotaReached)
                {
                    Stop(LegacyImageMoveStop.QuotaReached);
                }

                if (outcome.Result == Outcome.Cancelled)
                {
                    Stop(LegacyImageMoveStop.Cancelled);
                }

                if (outcome.Result == Outcome.WriteFailed)
                {
                    Stop(LegacyImageMoveStop.WriteFailed);
                }

                lock (sync)
                {
                    rows++;
                    if (outcome.Result is Outcome.SizeMismatch or Outcome.HashMismatch or Outcome.Unreadable or Outcome.WriteFailed)
                    {
                        failedCases.Add(row.CaseId);
                    }

                    switch (outcome.Result)
                    {
                        case Outcome.Moved:
                            moved++;
                            movedBytes += row.Size;
                            break;
                        case Outcome.Reused:
                            reused++;
                            movedBytes += row.Size;
                            break;
                        case Outcome.SizeMismatch:
                            mismatch++;
                            stayed++;
                            break;
                        case Outcome.HashMismatch:
                            hashMismatch++;
                            stayed++;
                            break;
                        default:
                            unreadable += outcome.Result == Outcome.Unreadable ? 1 : 0;
                            stayed++;
                            break;
                    }
                }
            });

            progress($"{rows} looked at, {moved + reused} moved");
        }

        logger.LogInformation(
            "Image move ({Kind}): {Rows} rows, {Moved} moved, {Reused} already stored, {SizeMismatch} size mismatch, {HashMismatch} hash mismatch, {Unreadable} unreadable, stop {Stop}",
            plan.Kind, rows, moved, reused, mismatch, hashMismatch, unreadable, stop);
        var left = await Candidates(db, request, plan).Select(i => i.Size).ToListAsync(CancellationToken.None);
        return new LegacyImageMoveReport(false, rows, 0, moved + reused, movedBytes, reused, mismatch, unreadable, stop, limitReached, await TotalsAsync(db, CancellationToken.None))
        {
            Kind = request.Kind,
            HashMismatch = hashMismatch,
            SourceDeleted = deletedSources,
            RowsLeft = left.Count,
            BytesLeft = left.Sum(),
            FailedCases = [.. failedCases.Order()],
            RunAgainAfter = stop is LegacyImageMoveStop.BudgetReached or LegacyImageMoveStop.QuotaReached ? await RunAgainAfterAsync(db, target, stop) : null,
        };
    }

    private bool TargetUsable(Plan plan, string target)
    {
        if (blobs.IsReadOnly(target) || !blobs.ProfileIds.Contains(target))
        {
            return false;
        }

        return plan.Kind == MoveKind.LegacyShare || (plan.Source.Length > 0 && plan.Source != target && !blobs.IsReadOnly(plan.Source) && blobs.ProfileIds.Contains(plan.Source));
    }

    // Uploads to the profile in the last 24 hours (a Drive profile keeps the date of each upload, the live ones of the users included); other stores count the run only.
    private async Task<long> UploadedInWindowAsync(AppDbContext db, string target, CancellationToken ct)
    {
        var since = time.GetUtcNow() - BudgetWindow;
        return await db.Set<ExternalBlob>().AsNoTracking().Where(b => b.ProfileId == target && b.CreatedOn >= since).SumAsync(b => (long?)b.Size, ct) ?? 0;
    }

    // The budget frees up when the oldest upload of the window is 24 hours old; a quota refusal is tried again after a day.
    private async Task<DateTimeOffset?> RunAgainAfterAsync(AppDbContext db, string target, LegacyImageMoveStop stop)
    {
        var now = time.GetUtcNow();
        if (stop == LegacyImageMoveStop.QuotaReached)
        {
            return now + BudgetWindow;
        }

        var since = now - BudgetWindow;
        var oldest = await db.Set<ExternalBlob>().AsNoTracking().Where(b => b.ProfileId == target && b.CreatedOn >= since).OrderBy(b => b.CreatedOn).Select(b => (DateTimeOffset?)b.CreatedOn).FirstOrDefaultAsync(CancellationToken.None);
        return (oldest ?? now) + BudgetWindow;
    }

    private static IQueryable<CaseImage> Candidates(AppDbContext db, LegacyImageMoveRequest request, Plan plan)
    {
        if (plan.Kind == MoveKind.Blobs)
        {
            // Stored originals of one profile (a row with a hash; an OnShare or missing row has none), narrowed by community, group or case.
            var stored = db.CaseImages.AsNoTracking().Where(i => i.StorageProfileId == plan.Source && i.ContentHash != null);
            if (request.CaseId is { } caseId)
            {
                stored = stored.Where(i => i.CaseId == caseId);
            }

            if (request.GroupId is { } groupId)
            {
                stored = stored.Where(i => db.Cases.Any(c => c.Id == i.CaseId && c.GroupId == groupId));
            }

            if (request.CommunityId is { } communityId)
            {
                stored = stored.Where(i => db.Cases.Any(c => c.Id == i.CaseId && db.Groups.Any(g => g.Id == c.GroupId && g.CommunityId == communityId)));
            }

            return stored;
        }

        var images = db.CaseImages.AsNoTracking().Where(i => i.ImportStatus == LegacyImageStatus.OnShare && i.StorageProfileId == FileSettings.LegacyImagesProfile);
        return request.LegacyGroupId is { } group
            ? images.Where(i => db.Cases.Any(c => c.Id == i.CaseId && db.Groups.Any(g => g.Id == c.GroupId && g.LegacyId == group)))
            : images;
    }

    private static async Task<IReadOnlyDictionary<LegacyImageStatus, int>> TotalsAsync(AppDbContext db, CancellationToken ct) =>
        (await db.CaseImages.AsNoTracking().Where(i => i.ImportStatus != null)
            .GroupBy(i => i.ImportStatus!.Value).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct))
        .ToDictionary(x => x.Status, x => x.Count);

    private sealed record MoveResult(Outcome Result, bool SourceDeleted = false)
    {
        public static implicit operator MoveResult(Outcome result) => new(result);
    }

    private async Task<MoveResult> MoveOneAsync(Candidate row, Plan plan, string target, bool budgeted, TokenBucket? bytes, SemaphoreSlim gate, CancellationToken ct)
    {
        _ = budgeted;
        var key = CaseImage.BlobKeyFor(row.CaseId, row.Id);
        var profile = target;
        var wrote = false;
        try
        {
            // STORE3: the placement is computed now, from the live case (its title, group and community as they are at this moment), not at import.
            BlobPlacement? placement = null;
            if (plan.TargetRequested is not null)
            {
                placement = await PlacementAsync(row);
                if (placement is null)
                {
                    return Outcome.Unreadable;
                }
            }

            // The orphan sweep runs in the web app and is not held off by the import lock: the blob is made young before the long
            // probe of the share file, and checked again after it. A blob that is gone or touched in no way is written again below.
            if (await StoredAsync(profile, key) is { } existing && TouchBlob(profile, key))
            {
                var probe = await PumpAsync(row, key, null, null, write: false, bytes, ct);
                if (probe.Failure is { } failure)
                {
                    return failure;
                }

                if (probe.Bytes != row.Size)
                {
                    return Outcome.SizeMismatch;
                }

                if (row.ContentHash is not null && probe.Hash != row.ContentHash)
                {
                    return Outcome.HashMismatch;
                }

                if (probe.Hash == existing.Hash && existing.Size == probe.Bytes && await StoredAsync(profile, key) is { } again && again == existing && TouchBlob(profile, key, always: true))
                {
                    return await CommitAsync(row, plan, profile, probe.Bytes, probe.Hash, gate, ct) is { } refused ? refused : await AfterSwitchAsync(row, plan, Outcome.Reused);
                }
            }

            wrote = true;
            var copy = await PumpAsync(row, key, plan.TargetRequested is null ? null : profile, placement, write: true, bytes, ct);
            if (copy.Failure is { } copyFailure)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, profile, key, row.Id);
                return copyFailure;
            }

            if (copy.Bytes != row.Size)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, profile, key, row.Id);
                return Outcome.SizeMismatch;
            }

            // Between profiles the bytes must be the ones recorded: a source that changed or rotted is never switched to.
            if (row.ContentHash is not null && copy.Hash != row.ContentHash)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, copy.Stored!.StorageProfileId, key, row.Id);
                return Outcome.HashMismatch;
            }

            var stored = copy.Stored!;
            var readBack = await StoredAsync(stored.StorageProfileId, key);
            if (stored.Size != copy.Bytes || stored.Sha256 != copy.Hash || readBack is not { } back || back.Size != copy.Bytes || back.Hash != copy.Hash)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, stored.StorageProfileId, key, row.Id);
                logger.LogError("Image {ImageId}: the blob written to the store did not verify", row.Id);
                return Outcome.WriteFailed;
            }

            var committed = await CommitAsync(row, plan, stored.StorageProfileId, copy.Bytes, copy.Hash, gate, ct);
            if (committed is Outcome.Unreadable)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, stored.StorageProfileId, key, row.Id);
                return committed.Value;
            }

            if (committed is not null)
            {
                return committed.Value;
            }

            return await AfterSwitchAsync(row, plan, Outcome.Moved);
        }
        catch (StorageException e) when (e.Reason is "QuotaExceeded" or "RateLimited")
        {
            // The store refused for a reason that does not pass by retrying now: the run stops cleanly and nothing is hammered.
            if (wrote)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, profile, key, row.Id);
            }

            logger.LogWarning("Image {ImageId}: the target refused the upload ({Reason}); the run stops", row.Id, e.Reason);
            return Outcome.QuotaReached;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing that reaches here has attempted the row save (CommitAsync answers a failed save itself).
            if (wrote)
            {
                await DeleteOwnUnlessSwitchedAsync(plan, profile, key, row.Id);
            }

            logger.LogError("Image {ImageId}: writing to the store failed ({ExceptionType})", row.Id, e.GetType().Name);
            return Outcome.WriteFailed;
        }
    }

    // After the row points at the target: the source blob goes only on request, only for an iPath profile that is writable, and a failure to delete it
    // leaves a duplicate (the next run's candidates no longer include the row), never a loss.
    private async Task<MoveResult> AfterSwitchAsync(Candidate row, Plan plan, Outcome result)
    {
        if (!plan.DeleteSource || blobs.IsReadOnly(plan.Source))
        {
            return result;
        }

        try
        {
            await blobs.DeleteAsync(plan.Source, row.BlobKey, CancellationToken.None);
            return new MoveResult(result, SourceDeleted: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Image {ImageId}: the source file could not be deleted after the switch ({ExceptionType}); it stays as a duplicate", row.Id, e.GetType().Name);
            return result;
        }
    }

    private async Task<BlobPlacement?> PlacementAsync(Candidate row)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await BlobPlacements.ForCaseAsync(db, row.CaseId, row.FileName, CancellationToken.None))?.Placement;
    }

    // Null: the row now names the target. Otherwise why it was not (a row that changed meanwhile stays as it is; a failed save stops the run).
    private async Task<Outcome?> CommitAsync(Candidate row, Plan plan, string profile, long size, string hash, SemaphoreSlim gate, CancellationToken ct)
    {
        _ = ct;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var image = await db.CaseImages.SingleOrDefaultAsync(i => i.Id == row.Id, CancellationToken.None);
        if (image is null || (plan.Kind == MoveKind.Blobs ? image.SwitchProfile(plan.Source, profile, size, hash) : image.MarkMoved(size, profile, hash)).IsFailure)
        {
            return Outcome.Unreadable;
        }

        await gate.WaitAsync(CancellationToken.None);
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The commit may still land (a slow or dropped connection): the blob is never deleted after a save was attempted.
            logger.LogError("Image {ImageId}: saving the row failed ({ExceptionType}); its blob was left in place", row.Id, e.GetType().Name);
            return Outcome.WriteFailed;
        }
        finally
        {
            gate.Release();
        }

        return null;
    }

    // The source file as the store reads it, hashed and counted, and (write) written into the target: the default profile as before, or the named one with the placement.
    private async Task<Scan> PumpAsync(Candidate row, string key, string? targetProfile, BlobPlacement? placement, bool write, TokenBucket? bytes, CancellationToken ct)
    {
        Stream? raw;
        try
        {
            raw = await blobs.OpenReadAsync(row.StorageProfileId, row.BlobKey, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Scan(Outcome.Unreadable, 0, "", null);
        }

        if (raw is null)
        {
            return new Scan(Outcome.Unreadable, 0, "", null);
        }

        await using var source = new SourceStream(raw, bytes, row.Size, ct);
        try
        {
            StoredBlob? stored = null;
            if (write)
            {
                stored = targetProfile is null ? await blobs.WriteAsync(key, source, ct) : await blobs.WriteAsync(targetProfile, key, placement, source, ct);
            }
            else
            {
                await source.CopyToAsync(Stream.Null, ct);
            }

            return new Scan(null, source.BytesRead, source.Hash(), stored);
        }
        catch (SourceReadException)
        {
            return new Scan(Outcome.Unreadable, 0, "", null);
        }
        catch (SourceTooLargeException)
        {
            return new Scan(Outcome.SizeMismatch, 0, "", null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new Scan(Outcome.Cancelled, 0, "", null);
        }
    }

    private async Task<(long Size, string Hash)?> StoredAsync(string profile, string key)
    {
        await using var stream = await blobs.OpenReadAsync(profile, key, CancellationToken.None);
        if (stream is null)
        {
            return null;
        }

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        var size = 0L;
        int read;
        while ((read = await stream.ReadAsync(buffer, CancellationToken.None)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            size += read;
        }

        return (size, Convert.ToHexStringLower(sha.GetHashAndReset()));
    }

    // After a failed or refused commit: the save may still have reached the database (a lost acknowledgement), and a row that already names the target
    // must keep its blob. Deleted only when the row is seen, in a fresh scope, to be still at the source; when that cannot be told the blob
    // stays and the orphan sweep deals with it.
    private async Task DeleteOwnUnlessSwitchedAsync(Plan plan, string profile, string key, Guid imageId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.CaseImages.AsNoTracking().Where(i => i.Id == imageId).Select(i => new { i.ImportStatus, i.StorageProfileId }).SingleOrDefaultAsync(CancellationToken.None);
            var atSource = plan.Kind == MoveKind.LegacyShare ? row?.ImportStatus is LegacyImageStatus.OnShare : row?.StorageProfileId == plan.Source;
            if (atSource)
            {
                await DeleteOwnAsync(profile, key);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning("Image {ImageId}: the row could not be checked, its blob was left in place ({ExceptionType})", imageId, e.GetType().Name);
        }
    }

    // A blob left by a crashed run can be older than the orphan sweep's minimum age (BlobCleanup), and the sweep deletes an old file
    // that no row names yet. A reused blob is made young again before anything slow happens. False: the blob is gone (or cannot be
    // refreshed), so it must not be reused.
    private bool TouchBlob(string profile, string key, bool always = false)
    {
        if (!settings.Profiles.TryGetValue(profile, out var folder))
        {
            return false;
        }

        try
        {
            var path = new LocalFolderBlobStore(folder).PathOf(key);
            var now = time.GetUtcNow().UtcDateTime;
            if (always || now - File.GetLastWriteTimeUtc(path) > TouchAfter)
            {
                File.SetLastWriteTimeUtc(path, now);
            }

            return File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The age of a reused blob could not be refreshed ({ExceptionType}); it is written again", e.GetType().Name);
            return false;
        }
    }

    private async Task DeleteOwnAsync(string profile, string key)
    {
        try
        {
            await blobs.DeleteAsync(profile, key, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("A partly written blob could not be removed ({ExceptionType})", e.GetType().Name);
        }
    }

    private sealed class SourceReadException(Exception inner) : IOException("The legacy file could not be read.", inner);

    private sealed class SourceTooLargeException() : Exception("The legacy file is larger than recorded.");

    // The share file as the store reads it: hashed and counted as it passes, a read error told apart from a write error, and
    // the byte rate limit paid for each chunk.
    private sealed class SourceStream(Stream inner, TokenBucket? bytes, long limit, CancellationToken ct) : Stream
    {
        private readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public long BytesRead { get; private set; }

        public string Hash() => Convert.ToHexStringLower(_sha.GetHashAndReset());

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            try
            {
                read = await inner.ReadAsync(buffer, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new SourceReadException(e);
            }

            if (read > 0)
            {
                _sha.AppendData(buffer.Span[..read]);
                BytesRead += read;
                if (BytesRead > limit)
                {
                    throw new SourceTooLargeException();
                }

                if (bytes is not null)
                {
                    await bytes.TakeAsync(read, ct);
                }
            }

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                _sha.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
