using iPath.Domain.Common;

namespace iPath.Application.UploadSessions;

// UPRES1: the resumable chunked upload.
// Files:UploadChunkBytes (default 8 MiB, 1 to 64 MiB): the chunk size of every new upload, also what GET /api/upload-limits tells a client; a session keeps the size it was made with (CHUNK1: a client may start a session with a smaller size through the optional hint maxChunkBytes).
// Files:MaxPendingUploadBytesPerUser (default two times Files:MaxUploadBytes): what one user may have declared in sessions that are not complete yet.
// Files:UploadSessionHours (default 48, 1 to 168): how long a session lives; the sweep removes it after that (and earlier when its case, its owner or the owner's right is gone).
// Files:MaxPendingUploadBytesTotal (default five times Files:MaxUploadBytes, 0 = off): what ALL users together may have declared in unfinished uploads; the start of one more is refused (503 Upload.StorageFull) when it
// would pass it. The room check at start also counts the bytes that open uploads have declared and not written yet, so many users cannot together promise the disk away.
// Files:UploadChunkIdleSeconds (UPLOAD2; default 30, 5 to 300): a chunk request that has received no byte for this long is ended (ChunkTooSlow, temp file removed, lock released); the time budget stays the outer limit.
public sealed record UploadSessionSettings(long ChunkBytes, long MaxPendingBytesPerUser, TimeSpan Lifetime, long MaxPendingBytesTotal = 0, TimeSpan? ChunkIdle = null)
{
    public const string ChunkIdleSecondsKey = "Files:UploadChunkIdleSeconds";
    public const int DefaultChunkIdleSeconds = 30;
    public const int MinChunkIdleSeconds = 5;
    public const int MaxChunkIdleSeconds = 300;

    // How long a chunk request may receive nothing before it is ended.
    public TimeSpan ChunkIdleTime => ChunkIdle ?? TimeSpan.FromSeconds(DefaultChunkIdleSeconds);

    // How long complete waits for chunk requests that are still running before it answers Busy (a finished or stalled chunk should not make a polling client fail).
    public static readonly TimeSpan CompleteWaitsForChunks = TimeSpan.FromSeconds(5);

    public const string MaxPendingBytesTotalKey = "Files:MaxPendingUploadBytesTotal";

    public const string ChunkBytesKey = "Files:UploadChunkBytes";
    public const string MaxPendingBytesKey = "Files:MaxPendingUploadBytesPerUser";
    public const string SessionHoursKey = "Files:UploadSessionHours";

    public const long MinChunkBytes = 1024L * 1024;
    public const long MaxChunkBytes = 64L * 1024 * 1024;
    public const long DefaultChunkBytes = 8L * 1024 * 1024;
    public const int DefaultSessionHours = 48;
    public const int MaxSessionHours = 168;

    // At most this many sessions of one user are open at once (a session that holds no byte still takes a folder).
    public const int MaxSessionsPerUser = 50;

    // A chunk has to arrive at this rate or faster (with a floor of a minute): a client that trickles bytes does not keep a request, a slot of its user and a temporary file for hours.
    public const long MinBytesPerSecond = 32 * 1024;
    public static readonly TimeSpan ChunkTimeFloor = TimeSpan.FromMinutes(1);

    // CHUNK1: the chunk size of a new session: the server's size, or the client's hint when that is smaller, never below MinChunkBytes (a smaller hint is raised to it). No hint: the server's size.
    public static long ChunkBytesFor(long serverChunkBytes, long? hint) =>
        hint is { } h ? Math.Max(MinChunkBytes, Math.Min(serverChunkBytes, h)) : serverChunkBytes;

    public static TimeSpan ChunkTimeBudget(long chunkBytes) => TimeSpan.FromSeconds(Math.Max(ChunkTimeFloor.TotalSeconds, (double)chunkBytes / MinBytesPerSecond));
}

// What a client has to know after "start": the id, the chunk size fixed for this upload, how many chunks (the last one may be shorter) and until when the server keeps it.
public sealed record UploadSessionCreatedDto(Guid UploadId, long ChunkSize, int ChunkCount, DateTimeOffset ExpiresOn);

// "Which chunks do you have". Completed: the file is stored (FileId), the chunks are gone and every index counts as received.
public sealed record UploadSessionDto(long Size, long ChunkSize, int ChunkCount, IReadOnlyList<int> Received, DateTimeOffset ExpiresOn, bool Completed, Guid? FileId);

// The state of one session: the manifest in its folder. FileName is kept only in the temp area (never in a log, never in a table). ImageId: the id the stored file got or will get (claimed when the
// complete call starts, so a retry after a crash finds the file instead of storing a second copy); CompletedOn: the file is stored and committed.
public sealed record UploadSession(
    Guid Id,
    Guid OwnerId,
    Guid CaseId,
    Guid? ParentId,
    string FileName,
    long Size,
    string Sha256,
    long ChunkSize,
    int ChunkCount,
    DateTimeOffset CreatedOn,
    DateTimeOffset ExpiresOn,
    Guid? ImageId = null,
    DateTimeOffset? CompletedOn = null)
{
    // The file name and the hash are never printed (a logged or traced value shows neither).
    private bool PrintMembers(System.Text.StringBuilder builder) => false;

    // The length the chunk at this index must have.
    public long ChunkLength(int index) => index == ChunkCount - 1 ? Size - ((ChunkCount - 1) * ChunkSize) : ChunkSize;

    public static int ChunksFor(long size, long chunkSize) => (int)((size + chunkSize - 1) / chunkSize);
}

// The temp area of the sessions (Infrastructure). One folder per upload, named by the id only, with a manifest and the chunk files; the state is the folder, so a restart loses nothing.
// A lock per upload: chunks may arrive side by side (and the same index twice, the last rename wins), but complete and abort take the upload alone and a chunk or a second complete that
// meets them is refused as busy. The lock is in memory (one process, ADR 0001).
public interface IUploadSessions
{
    // The pending-bytes and room checks, then the folder and manifest. Nothing is kept when it refuses.
    Task<Result<UploadSession, Error>> CreateAsync(UploadSession session, CancellationToken ct);

    // The session of this id, or null when there is none, the manifest cannot be read, or it has expired (an expired one is as good as gone).
    Task<UploadSession?> FindAsync(Guid id, CancellationToken ct);

    // The indexes of the chunks that are on disk with the right length.
    IReadOnlyList<int> Received(UploadSession session);

    // A chunk comes in / the upload is taken alone: null when the upload is busy with the other kind. Dispose to let go.
    IDisposable? TryEnterChunk(Guid id);

    IDisposable? TryEnterAlone(Guid id);

    // As TryEnterAlone, but when only chunk requests hold the upload, wait up to this long for them to end (UPLOAD2). Another complete/abort holding it alone is Busy at once. Null: still busy.
    Task<IDisposable?> TryEnterAloneAsync(Guid id, TimeSpan wait, CancellationToken ct);

    // Streams the body into a temporary file, checks length and SHA-256, and only then renames it into place (atomic; it replaces an earlier chunk of that index). Nothing is kept on a refusal.
    // A body that takes longer than the budget, or that has no byte for the idle time (UploadSessionSettings.ChunkIdle), ends with ChunkTooSlow and its temp file is removed.
    Task<Result<Unit, Error>> WriteChunkAsync(UploadSession session, int index, string sha256, Stream body, TimeSpan budget, CancellationToken ct);

    // The first bytes of the first chunk (the sniff of the slide-only rule).
    Task<byte[]> ReadHeadAsync(UploadSession session, int length, CancellationToken ct);

    // The chunks in order as one stream, for the normal upload path.
    Stream OpenAssembled(UploadSession session);

    // The upload will store its file under this id (written before the file is stored).
    Task<UploadSession> ClaimAsync(UploadSession session, Guid imageId, CancellationToken ct);

    // The file is stored and committed: the chunks go, the manifest stays (so a repeated complete finds the file) until the session expires. The caller holds the upload alone (the completion gate). Never throws.
    Task CompleteAsync(Guid id, Guid imageId, DateTimeOffset now);

    // Whether the disk of the temp area has room for the file to be stored once more beside its chunks (complete), keeping the free space that must stay.
    bool HasRoomToStore(UploadSession session);

    // The folder goes (abort, a refused upload, a lost right). Whoever calls it has checked the right; a folder in use is left to the sweep. True: it is gone.
    bool TryDrop(Guid id);
}

// The upload is held alone from the moment complete has checked the owner until the commit AND the marking are done (UPRES1 review): the handler takes the lock into the gate, the endpoint disposes
// the gate when everything is over. A second complete (a retry after 409 Upload.Busy) therefore never meets a file that is stored but not committed. A refusal the client cannot cure by trying
// again asks for the upload to be dropped, which happens after the lock is let go.
public sealed class UploadCompletionGate(IUploadSessions sessions) : IDisposable
{
    private IDisposable? _held;
    private Guid _id;
    private bool _drop;

    public void Hold(Guid id, IDisposable held)
    {
        _id = id;
        _held = held;
    }

    public void DropWhenReleased() => _drop = true;

    public void Dispose()
    {
        _held?.Dispose();
        _held = null;
        if (_drop)
        {
            _drop = false;
            sessions.TryDrop(_id);
        }
    }
}
