using iPath.Application.Files;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// STORE4: the local spool of write-behind uploads. A new original of a profile with a remote store (Google Drive) is saved here first, one folder store per profile
// under Files:Spool:Folder (the same LocalFolderBlobStore the cache uses: temporary file, move, hash while writing, key check), and read from here until the
// upload job has stored it in its profile. It is NOT a second cache: a file is never evicted from the spool. It leaves only through Promote (the profile
// confirmed the write; the file moves into the blob cache, where the normal cache rules own it from then on) or Delete (the image is gone).
// Limits: Files:Spool:MaxBytes (what the spool holds) and Files:Spool:MinFreeBytes (what the disk keeps free); a spool that cannot take a file says so before the
// upload starts (CanAccept: the caller writes directly), and an upload that crosses a limit while it streams is refused with StorageException "SpoolFull".
public sealed class UploadSpool(FileSettings settings, BlobCache cache, TimeProvider time, ILogger<UploadSpool> logger)
{
    private static readonly TimeSpan StaleTemporaryFile = TimeSpan.FromHours(1);

    // How often the free space is looked at while a file streams in.
    private const long CheckEveryBytes = 8L * 1024 * 1024;

    // Test seam: the free bytes of the spool's disk; null: the real disk.
    public Func<long>? FreeBytesOverride { get; set; }

    public SpoolSettings Settings => settings.Spool;

    public LocalFolderBlobStore StoreFor(string profileId) => new(new FileSystemProfile(Path.Combine(settings.Spool.Folder, profileId)));

    // Whether a new file may go to the spool now: the folder holds less than the cap and the disk keeps its free space.
    public bool CanAccept()
    {
        try
        {
            return TotalBytes() < settings.Spool.MaxBytes && FreeBytes() >= settings.Spool.MinFreeBytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The upload spool cannot be inspected ({Error}); uploads go the direct way", e.GetType().Name);
            return false;
        }
    }

    public long TotalBytes() => Files().Where(f => !IsTemporary(f)).Sum(f => f.Length);

    // The bytes of one profile's pending files (the tests and the status read it).
    public bool Contains(string profileId, string key) => File.Exists(StoreFor(profileId).PathOf(key));

    public async Task<BlobWritten> WriteAsync(string profileId, string key, Stream content, CancellationToken ct)
    {
        var total = TotalBytes();
        await using var guarded = new GuardedStream(content, received =>
        {
            if (total + received > settings.Spool.MaxBytes)
            {
                throw new StorageException("SpoolFull", "The local upload area is full.");
            }
        }, () =>
        {
            if (FreeBytes() < settings.Spool.MinFreeBytes)
            {
                throw new StorageException("SpoolFull", "The disk of the local upload area is nearly full.");
            }
        }, CheckEveryBytes);
        return await StoreFor(profileId).WriteAsync(key, guarded, ct);
    }

    public Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct) => StoreFor(profileId).OpenReadAsync(key, ct);

    // No error when there is no file (File.Delete throws when even the folder is missing, which is the usual case: most profiles never spool).
    public Task DeleteAsync(string profileId, string key, CancellationToken ct)
    {
        var store = StoreFor(profileId);
        return File.Exists(store.PathOf(key)) ? store.DeleteAsync(key, ct) : Task.CompletedTask;
    }

    // The profile confirmed the write: the file moves into the blob cache (same bytes, a fresh "last read"), so reads go on without a gap and the cache's own rules
    // (days after last read, size cap) decide how long it stays. A cache that cannot take it (disk full, permission) just drops the spool copy: the profile has it.
    public void Promote(string profileId, string key)
    {
        var from = StoreFor(profileId).PathOf(key);
        if (!File.Exists(from))
        {
            return;
        }

        var to = cache.StoreFor(profileId).PathOf(key);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to, overwrite: true);
            cache.Touch(to);
            cache.MakeRoom(to);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("A confirmed upload could not move into the cache ({Error}); the spool copy is removed, the profile has the file", e.GetType().Name);
            File.Delete(from);
        }
    }

    // A write that was cut (crash) leaves a temporary file; it is no pending upload. Called by the upload job.
    public int SweepTemporary()
    {
        var removed = 0;
        var cutoff = (time.GetUtcNow() - StaleTemporaryFile).UtcDateTime;
        foreach (var file in Files().Where(f => IsTemporary(f) && f.LastWriteTimeUtc < cutoff))
        {
            try
            {
                file.Delete();
                removed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("A temporary spool file was not deleted ({Error})", e.GetType().Name);
            }
        }

        return removed;
    }

    private static bool IsTemporary(FileInfo file) => file.Name.EndsWith(".tmp", StringComparison.Ordinal);

    private IEnumerable<FileInfo> Files() =>
        Directory.Exists(settings.Spool.Folder)
            ? new DirectoryInfo(settings.Spool.Folder).EnumerateFiles("*", SearchOption.AllDirectories)
            : [];

    private long FreeBytes()
    {
        if (FreeBytesOverride is { } free)
        {
            return free();
        }

        Directory.CreateDirectory(settings.Spool.Folder);
        return new DriveInfo(Path.GetFullPath(settings.Spool.Folder)).AvailableFreeSpace;
    }

    // Counts what is read; asks the cap on every read and the disk every CheckEveryBytes.
    private sealed class GuardedStream(Stream inner, Action<long> onReceived, Action onCheckDisk, long checkEvery) : Stream
    {
        private long _read;
        private long _nextCheck;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Counted(await inner.ReadAsync(buffer, cancellationToken));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Counted(int read)
        {
            _read += read;
            onReceived(_read);
            if (_read >= _nextCheck)
            {
                _nextCheck = _read + checkEvery;
                onCheckDisk();
            }

            return read;
        }
    }
}
