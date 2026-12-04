using iPath.Application.Files;
using iPath.Infrastructure.Jobs;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// The whole-file cache in front of a store that cannot read by range (V1a, doc 31 §4): one local folder store per storage
// profile under Files:Cache:Folder, keyed by the blob key. Every read sets the file's last-write time to now, which is the
// "last access" (file-system access times are unreliable); the daily sweep removes entries not read for
// DaysAfterLastAccess days, and a total size cap removes the least recently used first. Partial caching is a later topic.
public sealed class BlobCache(FileSettings settings, TimeProvider time, ILogger<BlobCache> logger)
{
    private const int LockCount = 64;

    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, LockCount).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public LocalFolderBlobStore StoreFor(string profileId) =>
        new(new FileSystemProfile(Path.Combine(settings.Cache.Folder, profileId)));

    // One whole-file fetch per key at a time; a few keys may share a lock, which only delays.
    public SemaphoreSlim LockFor(string profileId, string key) =>
        _locks[(int)((uint)StringComparer.Ordinal.GetHashCode($"{profileId}/{key}") % LockCount)];

    public void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, time.GetUtcNow().UtcDateTime);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Cache entry not refreshed ({Error})", e.GetType().Name);
        }
    }

    public void Result(string profileId, bool hit) =>
        logger.LogInformation("Blob cache {Result} in storage profile {StorageProfileId}", hit ? "hit" : "miss", profileId);

    private static readonly TimeSpan StaleTemporaryFile = TimeSpan.FromHours(1);

    private int _writeFailing;

    // A cache write that failed (disk full, no permission): logged once until a write works again, the request is served
    // from the store without caching.
    public void WriteFailed(string profileId, Exception error)
    {
        if (Interlocked.Exchange(ref _writeFailing, 1) == 0)
        {
            logger.LogWarning("Blob cache write failed in storage profile {StorageProfileId} ({Error}); served from the store without caching", profileId, error.GetType().Name);
        }
    }

    public void WriteWorked() => Interlocked.Exchange(ref _writeFailing, 0);

    // Keeps the total under MaxBytes by removing the least recently used entries, never the one that was just added. A
    // temporary file is a write in progress: it is neither counted nor removed here.
    public void MakeRoom(string keep)
    {
        var files = Entries().ToList();
        var total = files.Sum(f => f.Length);
        foreach (var file in files.Where(f => f.FullName != keep).OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= settings.Cache.MaxBytes)
            {
                return;
            }

            total -= file.Length;
            TryDelete(file);
        }
    }

    public int Sweep()
    {
        var cutoff = (time.GetUtcNow() - TimeSpan.FromDays(settings.Cache.DaysAfterLastAccess)).UtcDateTime;
        var removed = 0;
        foreach (var file in Entries().Where(f => f.LastWriteTimeUtc < cutoff))
        {
            removed += TryDelete(file) ? 1 : 0;
        }

        var staleTemporary = (time.GetUtcNow() - StaleTemporaryFile).UtcDateTime;
        foreach (var file in AllFiles().Where(f => IsTemporary(f) && f.LastWriteTimeUtc < staleTemporary))
        {
            removed += TryDelete(file) ? 1 : 0;
        }

        return removed;
    }

    private static bool IsTemporary(FileInfo file) => file.Name.EndsWith(".tmp", StringComparison.Ordinal);

    private IEnumerable<FileInfo> Entries() => AllFiles().Where(f => !IsTemporary(f));

    private IEnumerable<FileInfo> AllFiles() =>
        Directory.Exists(settings.Cache.Folder)
            ? new DirectoryInfo(settings.Cache.Folder).EnumerateFiles("*", SearchOption.AllDirectories)
            : [];

    private bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Cache entry not deleted ({Error})", e.GetType().Name);
            return false;
        }
    }
}

// The decorator for a store that cannot read by range (an S3 adapter, later). A write keeps the upload's copy in the cache
// before it goes to the store, so a new case opens fast; a read is served from the cache, which takes the whole file from the
// store on the first miss (a seekable stream from the store is served as it is). Delete removes the entry as well.
// STORE4: with a spool, a new upload can be saved there first (WriteDeferredAsync) and is uploaded later (UploadFromSpoolAsync, by the upload job); until then a
// read is served from the spool. Without one (tests, tools) everything is as before.
public sealed class CachingBlobStore(IBlobStore inner, BlobCache cache, string profileId, UploadSpool? spool = null) : IPlacedBlobStore, IStorageSelfCheck
{
    private readonly LocalFolderBlobStore _local = cache.StoreFor(profileId);

    public string ProfileId => profileId;

    // Whether a new upload may be saved in the spool now (there is one, and it has room).
    public bool CanDefer => spool is not null && spool.CanAccept();

    // The upload goes into the spool only; nothing is sent to the store.
    public Task<BlobWritten> WriteDeferredAsync(string key, Stream content, CancellationToken ct) =>
        (spool ?? throw new InvalidOperationException("This store has no upload spool.")).WriteAsync(profileId, key, content, ct);

    // The upload job: sends the spooled file to the store, checks that the store kept exactly those bytes (never sends again what the store already holds with the
    // same hash) and only then moves the spool copy into the cache. Returns false when there is no spool file and the store does not hold the file either.
    public async Task<bool> UploadFromSpoolAsync(string key, BlobPlacement? placement, string expectedSha256, CancellationToken ct)
    {
        if (spool is null)
        {
            return false;
        }

        if (inner is IBlobPresence presence && await presence.FindAsync(key, ct) is { } held && held.Sha256 == expectedSha256)
        {
            spool.Promote(profileId, key);
            return true;
        }

        await using var copy = await spool.OpenReadAsync(profileId, key, ct);
        if (copy is null)
        {
            return false;
        }

        var stored = inner is IPlacedBlobStore placed && placement is not null
            ? await placed.WriteAsync(key, placement, copy, ct)
            : await inner.WriteAsync(key, copy, ct);
        if (stored.Sha256 != expectedSha256)
        {
            await inner.DeleteAsync(key, CancellationToken.None);
            throw new StorageException("HashMismatch", "The store did not keep the bytes it was given.");
        }

        spool.Promote(profileId, key);
        return true;
    }

    // The store behind the cache (Google Drive's maintenance reaches its adapter through it).
    public IBlobStore Inner => inner;

    // The check of the store behind it, or the plain write-read-delete on it.
    public Task<StorageCheckResult> CheckAsync(CancellationToken ct) => StorageCheck.RunAsync(inner, ct);

    // A miss is counted once per whole-file fetch; the requests that waited for that fetch are hits.
    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        if (await OpenCachedAsync(key, ct) is { } hit)
        {
            cache.Result(profileId, hit: true);
            return hit;
        }

        // STORE4: an upload the store does not have yet is read from the spool (no store read, no cache entry: the file is not evictable there).
        if (spool is not null && await spool.OpenReadAsync(profileId, key, ct) is { } pending)
        {
            return pending;
        }

        var gate = cache.LockFor(profileId, key);
        await gate.WaitAsync(ct);
        try
        {
            if (await OpenCachedAsync(key, ct) is { } fetchedMeanwhile)
            {
                cache.Result(profileId, hit: true);
                return fetchedMeanwhile;
            }

            cache.Result(profileId, hit: false);
            var remote = await inner.OpenReadAsync(key, ct);
            if (remote is null || remote.CanSeek)
            {
                return remote;
            }

            try
            {
                await using (remote)
                {
                    await _local.WriteAsync(key, remote, ct);
                }
            }
            catch (Exception e) when (e is (IOException or UnauthorizedAccessException) and not StorageException)
            {
                cache.WriteFailed(profileId, e);
                return await inner.OpenReadAsync(key, ct);
            }

            cache.WriteWorked();
            cache.Touch(_local.PathOf(key));
            cache.MakeRoom(_local.PathOf(key));
            return await OpenCachedAsync(key, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct) => WriteAsync(key, null, content, ct);

    // A store with a readable layout gets the placement; the others ignore it.
    public async Task<BlobWritten> WriteAsync(string key, BlobPlacement? placement, Stream content, CancellationToken ct)
    {
        var written = await _local.WriteAsync(key, content, ct);
        try
        {
            await using var copy = await _local.OpenReadAsync(key, ct) ?? throw new IOException("The cache copy of the upload is gone.");
            var stored = inner is IPlacedBlobStore placed && placement is not null
                ? await placed.WriteAsync(key, placement, copy, ct)
                : await inner.WriteAsync(key, copy, ct);
            if (stored.Sha256 != written.Sha256)
            {
                await inner.DeleteAsync(key, ct);
                throw new IOException("The store did not keep the bytes it was given.");
            }
        }
        catch
        {
            await _local.DeleteAsync(key, CancellationToken.None);
            throw;
        }

        cache.Touch(_local.PathOf(key));
        cache.MakeRoom(_local.PathOf(key));
        return written;
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        await _local.DeleteAsync(key, ct);
        if (spool is not null)
        {
            await spool.DeleteAsync(profileId, key, ct);
        }

        await inner.DeleteAsync(key, ct);
    }

    private async Task<Stream?> OpenCachedAsync(string key, CancellationToken ct)
    {
        var stream = await _local.OpenReadAsync(key, ct);
        if (stream is not null)
        {
            cache.Touch(_local.PathOf(key));
        }

        return stream;
    }
}

internal sealed class BlobCacheSweep(BlobCache cache, ILogger<BlobCacheSweep> logger) : IDailyCleanup
{
    public string Name => "BlobCache";

    public Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        logger.LogInformation("Blob cache sweep removed {Count} entries", cache.Sweep());
        return Task.CompletedTask;
    }
}
