using System.Security.Cryptography;
using System.Text;
using iPath.Domain.ErrorLog;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: turns a batch of items into rows, and keeps an error storm from filling the database:
//  - the same error (level, message and stack trace) within a minute of the row that stored it is not stored again: that row's Count
//    is raised (the dedupe window starts at the row, so a storm that goes on makes one row a minute per distinct error);
//  - at most MaxRowsPerMinute new rows per clock minute (of the entry's time); the rest are dropped and counted in one summary row of
//    that minute, together with what the full queue refused.
// One writer uses it; a gate makes a second caller (a test) wait.
public sealed class ErrorLogRecorder(ErrorLogOptions options, TimeProvider time)
{
    public const string CapMessage = "The error log row cap for this minute was reached: further errors in this minute were counted here and not stored.";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, (Guid Id, DateTimeOffset At)> _recent = [];
    private long _bucket = long.MinValue;
    private long _trimmedBucket = long.MinValue;
    private int _storedInBucket;
    private Guid? _summaryId;
    private int _summaryCount;

    public async Task RecordAsync(AppDbContext db, IReadOnlyList<ErrorLogItem> items, long refusedByQueue, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var group in items.GroupBy(i => BucketOf(i.OccurredOn)).OrderBy(g => g.Key))
            {
                await RecordBucketAsync(db, group.Key, [.. group], 0, ct);
            }

            if (refusedByQueue > 0)
            {
                var now = items.Count > 0 ? items[^1].OccurredOn : time.GetUtcNow();
                await RecordBucketAsync(db, BucketOf(now), [], refusedByQueue, ct);
            }

            // Once a minute at most: the oldest rows beyond the row cap go (the daily cleanup does the same, this keeps a storm from outrunning it).
            if (_bucket != _trimmedBucket)
            {
                _trimmedBucket = _bucket;
                await TrimAsync(db, options.MaxRows, ct);
            }
        }
        catch
        {
            // The rows a count would have been raised on may not exist: forget them, so the next errors are stored again.
            _recent.Clear();
            _summaryId = null;
            _summaryCount = 0;
            throw;
        }
        finally
        {
            db.ChangeTracker.Clear();
            _gate.Release();
        }
    }

    private async Task RecordBucketAsync(AppDbContext db, long bucket, List<ErrorLogItem> items, long refused, CancellationToken ct)
    {
        if (bucket != _bucket)
        {
            _bucket = bucket;
            _storedInBucket = 0;
            _summaryId = null;
            _summaryCount = 0;
        }

        if (items.Count > 0)
        {
            var last = items[^1].OccurredOn;
            foreach (var key in _recent.Where(r => last - r.Value.At >= ErrorLogOptions.DedupeWindow).Select(r => r.Key).ToList())
            {
                _recent.Remove(key);
            }
        }

        List<ErrorLogEntry> added = [];
        Dictionary<Guid, int> raised = [];
        var dropped = (int)Math.Min(refused, int.MaxValue / 2);
        foreach (var item in items)
        {
            var key = KeyOf(item);
            if (_recent.TryGetValue(key, out var seen) && item.OccurredOn >= seen.At && item.OccurredOn - seen.At < ErrorLogOptions.DedupeWindow)
            {
                raised[seen.Id] = raised.GetValueOrDefault(seen.Id) + 1;
            }
            else if (_storedInBucket >= options.MaxRowsPerMinute)
            {
                dropped++;
            }
            else
            {
                _storedInBucket++;
                var id = Guid.CreateVersion7();
                _recent[key] = (id, item.OccurredOn);
                added.Add(new ErrorLogEntry(id, item.OccurredOn.ToUniversalTime(), item.Level, item.Message, item.ExceptionType, item.StackTrace, item.RequestMethod, item.RequestPath, item.TraceId, item.UserId, item.AppVersion, 1));
            }
        }

        // The minute's one summary row: made the first time something is dropped, its Count raised after that.
        Guid? summaryToUpdate = null;
        if (dropped > 0)
        {
            _summaryCount += dropped;
            if (_summaryId is null)
            {
                _summaryId = Guid.CreateVersion7();
                added.Add(new ErrorLogEntry(_summaryId.Value, (items.Count > 0 ? items[^1].OccurredOn : time.GetUtcNow()).ToUniversalTime(), ErrorLogEntry.ErrorLevel, CapMessage, null, null, null, null, null, null, items.Count > 0 ? items[^1].AppVersion : null, _summaryCount));
            }
            else
            {
                summaryToUpdate = _summaryId;
            }
        }

        if (added.Count > 0)
        {
            db.ErrorLogEntries.AddRange(added);
            await db.SaveChangesAsync(ct);
        }

        foreach (var (id, by) in raised)
        {
            await db.ErrorLogEntries.Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.Count, e => e.Count + by), ct);
        }

        if (summaryToUpdate is { } summary)
        {
            var count = _summaryCount;
            await db.ErrorLogEntries.Where(e => e.Id == summary).ExecuteUpdateAsync(s => s.SetProperty(e => e.Count, count), ct);
        }
    }

    // Deletes the rows older than the MaxRows-th newest one. Ties at the edge go too (a few rows more, never fewer than the cap allows).
    public static async Task<int> TrimAsync(AppDbContext db, int maxRows, CancellationToken ct)
    {
        var edge = await db.ErrorLogEntries.AsNoTracking().OrderByDescending(e => e.OccurredOn).Skip(maxRows).Select(e => (DateTimeOffset?)e.OccurredOn).FirstOrDefaultAsync(ct);
        return edge is { } newestToDelete ? await db.ErrorLogEntries.Where(e => e.OccurredOn <= newestToDelete).ExecuteDeleteAsync(ct) : 0;
    }

    private static long BucketOf(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerMinute;

    private static string KeyOf(ErrorLogItem item) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{item.Level}\n{item.Message}\n{item.StackTrace}")));
}
