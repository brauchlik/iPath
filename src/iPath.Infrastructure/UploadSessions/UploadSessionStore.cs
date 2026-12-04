using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using iPath.Application.UploadSessions;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Infrastructure.Files;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.UploadSessions;

// UPRES1: the temp area of the resumable chunked upload (Files:UploadSessionsFolder). One folder per upload, named by the upload id only (no file name, no hash, nothing else in a path or a log), owner-only
// (mode 0700 and 0600 where the platform has modes). In it: manifest.json (written to a temporary name and renamed, so a reader sees the old or the new file) and one file per chunk, "NNNNNNNN.chunk",
// written to a temporary name and renamed once its length and SHA-256 have been checked. The state is the folder: what is received is what is there, so a restart loses nothing and nothing else needs
// to be kept. Declared bytes of a user's open sessions are capped (Files:MaxPendingUploadBytesPerUser), and so is their number; the disk must keep its free space (the spool's MinFreeBytes) for what is
// declared. A temp file that a crash left is swept after an hour (UploadSessionSweep). One process (ADR 0001): the locks are in memory.
public sealed class UploadSessionStore(FileSettings files, UploadSessionSettings settings, TimeProvider time, ILogger<UploadSessionStore> logger) : IUploadSessions
{
    internal const string ManifestName = "manifest.json";
    internal const string ChunkExtension = ".chunk";
    internal const string TemporaryExtension = ".part";
    internal static readonly TimeSpan StaleTemporaryFile = TimeSpan.FromHours(1);

    private const int CopyBufferBytes = 80 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _create = new(1, 1);
    private readonly Lock _locks = new();
    private readonly Dictionary<Guid, LockState> _held = [];

    // Test seam: the free bytes of the disk of the temp area; null: the real disk.
    public Func<long>? FreeBytesOverride { get; set; }

    public string Folder => files.UploadSessionsFolder;

    public async Task<Result<UploadSession, Error>> CreateAsync(UploadSession session, CancellationToken ct)
    {
        await _create.WaitAsync(ct);
        try
        {
            MakeFolder(Folder);
            var now = time.GetUtcNow();
            var open = All().Where(s => s.Session is { } known && known.CompletedOn is null && known.ExpiresOn > now).Select(s => s.Session!).ToList();
            var mine = open.Where(known => known.OwnerId == session.OwnerId).ToList();
            if (mine.Count >= UploadSessionSettings.MaxSessionsPerUser || mine.Sum(s => s.Size) + session.Size > settings.MaxPendingBytesPerUser)
            {
                return UploadSessionErrors.PendingLimit;
            }

            // All users together: the declared bytes of every open upload against the total cap, and the bytes they have declared and not written yet against the free space, so ten users cannot
            // each promise a few gigabytes of a disk that has room for one.
            if (settings.MaxPendingBytesTotal > 0 && open.Sum(s => s.Size) + session.Size > settings.MaxPendingBytesTotal)
            {
                return UploadSessionErrors.StorageFull;
            }

            if (!HasRoomFor(session.Size + open.Sum(s => Math.Max(0, s.Size - WrittenBytes(s)))))
            {
                return UploadSessionErrors.StorageFull;
            }

            var folder = FolderOf(session.Id);
            MakeFolder(folder);
            try
            {
                await WriteManifestAsync(session, ct);
            }
            catch
            {
                DeleteFolder(folder);
                throw;
            }

            return session;
        }
        finally
        {
            _create.Release();
        }
    }

    public async Task<UploadSession?> FindAsync(Guid id, CancellationToken ct)
    {
        var session = await ReadManifestAsync(FolderOf(id), ct);
        return session is not null && session.Id == id && session.ExpiresOn > time.GetUtcNow() ? session : null;
    }

    public IReadOnlyList<int> Received(UploadSession session)
    {
        var folder = FolderOf(session.Id);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var received = new List<int>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*" + ChunkExtension))
        {
            if (int.TryParse(Path.GetFileNameWithoutExtension(file.Name), out var index) && index >= 0 && index < session.ChunkCount && file.Length == session.ChunkLength(index))
            {
                received.Add(index);
            }
        }

        received.Sort();
        return received;
    }

    public IDisposable? TryEnterChunk(Guid id)
    {
        lock (_locks)
        {
            var state = _held.GetValueOrDefault(id) ?? new LockState();
            if (state.Alone)
            {
                return null;
            }

            state.Chunks++;
            _held[id] = state;
            return new Release(this, id, alone: false);
        }
    }

    public IDisposable? TryEnterAlone(Guid id)
    {
        lock (_locks)
        {
            var state = _held.GetValueOrDefault(id) ?? new LockState();
            if (state.Alone || state.Chunks > 0)
            {
                return null;
            }

            state.Alone = true;
            _held[id] = state;
            return new Release(this, id, alone: true);
        }
    }

    public async Task<IDisposable?> TryEnterAloneAsync(Guid id, TimeSpan wait, CancellationToken ct)
    {
        var until = Environment.TickCount64 + (long)wait.TotalMilliseconds;
        while (true)
        {
            lock (_locks)
            {
                var state = _held.GetValueOrDefault(id) ?? new LockState();
                if (state.Alone)
                {
                    return null;
                }

                if (state.Chunks == 0)
                {
                    state.Alone = true;
                    _held[id] = state;
                    return new Release(this, id, alone: true);
                }
            }

            if (Environment.TickCount64 >= until)
            {
                return null;
            }

            await Task.Delay(50, ct);
        }
    }

    public async Task<Result<Unit, Error>> WriteChunkAsync(UploadSession session, int index, string sha256, Stream body, TimeSpan budget, CancellationToken ct)
    {
        var folder = FolderOf(session.Id);
        if (!Directory.Exists(folder))
        {
            return UploadSessionErrors.NotFound;
        }

        var length = session.ChunkLength(index);
        if (!HasRoomFor(length))
        {
            return UploadSessionErrors.StorageFull;
        }

        var temporary = Path.Combine(folder, $"{index:D8}.{Guid.NewGuid():N}{TemporaryExtension}");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(budget);
        // The idle timer is restarted before every read: a body that sends nothing for ChunkIdleTime is ended, one that keeps sending (however slowly, within the budget) is not.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var idleTime = settings.ChunkIdleTime;
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferBytes);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            await using (var target = new FileStream(temporary, OwnerOnlyFile(FileOptions.Asynchronous | FileOptions.SequentialScan)))
            {
                int read;
                while (true)
                {
                    idle.CancelAfter(idleTime);
                    read = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - total + 1)), idle.Token);

                    // The idle time is about the sender: it stops counting once bytes are in, so a slow disk write after a long read is not mistaken for a stalled client (the total budget still covers it).
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read <= 0)
                    {
                        break;
                    }

                    total += read;
                    if (total > length)
                    {
                        break;
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), deadline.Token);
                }
            }

            if (total != length)
            {
                File.Delete(temporary);
                return UploadSessionErrors.ChunkLengthInvalid;
            }

            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256, StringComparison.Ordinal))
            {
                File.Delete(temporary);
                return UploadSessionErrors.ChunkHashMismatch;
            }

            // The rename is atomic: a second request for this index (a retry while the first still runs) replaces the file whole, a reader never sees half a chunk.
            File.Move(temporary, ChunkPath(folder, index), overwrite: true);
            return Unit.Value;
        }
        catch (OperationCanceledException) when ((idle.IsCancellationRequested || deadline.IsCancellationRequested) && !ct.IsCancellationRequested)
        {
            TryDelete(temporary);
            return UploadSessionErrors.ChunkTooSlow;
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public async Task<byte[]> ReadHeadAsync(UploadSession session, int length, CancellationToken ct)
    {
        await using var chunk = new FileStream(ChunkPath(FolderOf(session.Id), 0), FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var head = new byte[length];
        var read = await chunk.ReadAtLeastAsync(head, length, throwOnEndOfStream: false, ct);
        return head.AsSpan(0, read).ToArray();
    }

    public Stream OpenAssembled(UploadSession session) => new ChunkedStream(FolderOf(session.Id), session.ChunkCount);

    public async Task<UploadSession> ClaimAsync(UploadSession session, Guid imageId, CancellationToken ct)
    {
        var claimed = session with { ImageId = imageId };
        if (session.ImageId != imageId)
        {
            await WriteManifestAsync(claimed, ct);
        }

        return claimed;
    }

    public async Task CompleteAsync(Guid id, Guid imageId, DateTimeOffset now)
    {
        try
        {
            var folder = FolderOf(id);
            if (await ReadManifestAsync(folder, CancellationToken.None) is not { } session || (session.ImageId is not null && session.ImageId != imageId))
            {
                return;
            }

            await WriteManifestAsync(session with { ImageId = imageId, CompletedOn = now }, CancellationToken.None);
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles().Where(f => f.Name != ManifestName).ToList())
            {
                TryDelete(file.FullName);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("An upload session could not be marked complete ({Error}); the sweep removes its chunks", e.GetType().Name);
        }
    }

    public bool HasRoomToStore(UploadSession session) => HasRoomFor(session.Size);

    public bool TryDrop(Guid id)
    {
        using var alone = TryEnterAlone(id);
        if (alone is null)
        {
            return false;
        }

        return DeleteFolder(FolderOf(id));
    }

    // The sweep (UploadSessionSweep): every folder of the area with its session, or null where the manifest is missing or unreadable, and when the folder was last written.
    internal IEnumerable<(Guid Id, UploadSession? Session, DateTime LastWriteUtc)> All()
    {
        if (!Directory.Exists(Folder))
        {
            yield break;
        }

        foreach (var directory in new DirectoryInfo(Folder).EnumerateDirectories())
        {
            if (!Guid.TryParseExact(directory.Name, "N", out var id))
            {
                continue;
            }

            UploadSession? session = null;
            try
            {
                session = ReadManifestAsync(directory.FullName, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning("An upload session manifest could not be read ({Error})", e.GetType().Name);
            }

            yield return (id, session, directory.LastWriteTimeUtc);
        }
    }

    // Folder-level removal for the sweep: a folder in use is left for the next run. True: gone.
    internal bool Drop(Guid id) => TryDrop(id);

    // A temp file that a crash or a cut connection left, older than an hour, inside a live session.
    internal int SweepTemporary(Guid id)
    {
        var folder = FolderOf(id);
        if (!Directory.Exists(folder))
        {
            return 0;
        }

        var cutoff = (time.GetUtcNow() - StaleTemporaryFile).UtcDateTime;
        var removed = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*" + TemporaryExtension).Where(f => f.LastWriteTimeUtc < cutoff).ToList())
        {
            if (TryDelete(file.FullName))
            {
                removed++;
            }
        }

        return removed;
    }

    internal async Task ClearChunksAsync(UploadSession session)
    {
        if (session.ImageId is { } imageId)
        {
            using var alone = TryEnterAlone(session.Id);
            if (alone is not null)
            {
                await CompleteAsync(session.Id, imageId, time.GetUtcNow());
            }
        }
    }

    // The bytes of the chunks that are on disk now.
    private long WrittenBytes(UploadSession session)
    {
        var folder = FolderOf(session.Id);
        return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*" + ChunkExtension).Sum(f => f.Length) : 0;
    }

    // A folder without a manifest is only ever removed when it holds nothing but what this store writes (manifest, chunk and temporary files): a GUID-named folder that somebody else put there is not ours.
    internal static bool HoldsOnlyOurFiles(Guid id, string root)
    {
        var folder = new DirectoryInfo(Path.Combine(root, id.ToString("N")));
        return folder.Exists
            && !folder.EnumerateDirectories().Any()
            && folder.EnumerateFiles().All(f => f.Name.EndsWith(ChunkExtension, StringComparison.Ordinal) || f.Name.EndsWith(TemporaryExtension, StringComparison.Ordinal) || f.Name == ManifestName);
    }

    public string FolderOf(Guid id) => Path.Combine(Folder, id.ToString("N"));

    private static string ChunkPath(string folder, int index) => Path.Combine(folder, $"{index:D8}{ChunkExtension}");

    private bool HasRoomFor(long bytes)
    {
        try
        {
            return FreeBytes() - bytes >= files.Spool.MinFreeBytes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The upload area cannot be inspected ({Error}); no new upload is accepted", e.GetType().Name);
            return false;
        }
    }

    private long FreeBytes()
    {
        if (FreeBytesOverride is { } free)
        {
            return free();
        }

        MakeFolder(Folder);
        return new DriveInfo(Path.GetFullPath(Folder)).AvailableFreeSpace;
    }

    private async Task WriteManifestAsync(UploadSession session, CancellationToken ct)
    {
        var folder = FolderOf(session.Id);
        var temporary = Path.Combine(folder, $"{ManifestName}.{Guid.NewGuid():N}{TemporaryExtension}");
        try
        {
            await using (var target = new FileStream(temporary, OwnerOnlyFile(FileOptions.Asynchronous)))
            {
                await JsonSerializer.SerializeAsync(target, session, Json, ct);
            }

            File.Move(temporary, Path.Combine(folder, ManifestName), overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static async Task<UploadSession?> ReadManifestAsync(string folder, CancellationToken ct)
    {
        var path = Path.Combine(folder, ManifestName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync<UploadSession>(source, Json, ct);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    // Owner-only where the platform has modes (the folder of an upload is nobody else's business); elsewhere the folder's own rights apply.
    private static void MakeFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static FileStreamOptions OwnerOnlyFile(FileOptions options)
    {
        var created = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = options };
        if (!OperatingSystem.IsWindows())
        {
            created.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return created;
    }

    private static bool DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Exit(Guid id, bool alone)
    {
        lock (_locks)
        {
            if (!_held.TryGetValue(id, out var state))
            {
                return;
            }

            if (alone)
            {
                state.Alone = false;
            }
            else
            {
                state.Chunks--;
            }

            if (!state.Alone && state.Chunks <= 0)
            {
                _held.Remove(id);
            }
        }
    }

    private sealed class LockState
    {
        public bool Alone { get; set; }

        public int Chunks { get; set; }
    }

    private sealed class Release(UploadSessionStore store, Guid id, bool alone) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                store.Exit(id, alone);
            }
        }
    }
}
