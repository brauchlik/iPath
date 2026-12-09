using iPath.Domain.Cases;

namespace iPath.Application.Files;

// The adapter behind one storage profile (doc 31 §1). Keys are made by the application from ids (CaseImage.BlobKeyFor),
// never taken from a request; an implementation refuses any other shape.
public interface IBlobStore
{
    // Null when there is no blob under the key.
    Task<Stream?> OpenReadAsync(string key, CancellationToken ct);

    Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct);

    // No error when there is no blob under the key.
    Task DeleteAsync(string key, CancellationToken ct);
}

// What was written: the byte count and the SHA-256 of the bytes, as 64 lower-case hex characters (CaseImage.ContentHash).
public sealed record BlobWritten(long Size, string Sha256);

// The configured storage profiles (doc 31 §1). New originals go to the system default; a read goes to the profile stored
// on the row, so a blob stays readable after the default changes.
public interface IBlobStorage
{
    string DefaultProfileId { get; }

    // S1: the ids of the configured profiles (what a community may choose).
    IReadOnlyCollection<string> ProfileIds => [DefaultProfileId];

    // IMG1: a profile that is only ever read (the legacy image share): no write reaches it, a delete is skipped.
    bool IsReadOnly(string profileId) => false;

    Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct);

    // S1: into the named profile; null, or one that is not configured (it was removed from the configuration): the default.
    Task<StoredBlob> WriteAsync(string? profileId, string key, Stream content, CancellationToken ct) => WriteAsync(key, content, ct);

    // STORE1: with the placement of the file (community, group, case, file name), for a profile that keeps files by name (Google Drive). A store that
    // does not need it ignores it. A profile that needs it and gets none is an error (never the case for the default profile).
    Task<StoredBlob> WriteAsync(string? profileId, string key, BlobPlacement? placement, Stream content, CancellationToken ct) => WriteAsync(profileId, key, content, ct);

    // STORE4: for a new upload. A profile whose store is remote (Google Drive) takes the bytes into the local spool and returns at once with Deferred set; the
    // caller records a PendingUpload in the same save as the image row and the upload job writes to the profile later. Any other profile (and a full spool)
    // writes directly, exactly like WriteAsync. Only the upload handler asks for this; every other writer keeps the direct path.
    Task<StoredBlob> WriteDeferredAsync(string? profileId, string key, BlobPlacement? placement, Stream content, CancellationToken ct) => WriteAsync(profileId, key, placement, content, ct);

    // Null when there is no blob under the key, or when the profile is not configured (logged with its id).
    Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct);

    // A profile that is not configured is logged and left alone.
    Task DeleteAsync(string profileId, string key, CancellationToken ct);
}

// Where and what was written: the row stores StorageProfileId next to its key. Deferred (STORE4): the bytes are in the local spool, not in the profile yet.
public sealed record StoredBlob(string StorageProfileId, long Size, string Sha256, bool Deferred = false);

// The fixed thumbnail sizes: the longest edge in pixels. Smaller originals are never enlarged.
public enum ThumbnailSize
{
    Small = 160,
    Medium = 480,
    Large = 1280,
}

public static class ThumbnailSizes
{
    public static readonly IReadOnlyList<ThumbnailSize> All = [ThumbnailSize.Small, ThumbnailSize.Medium, ThumbnailSize.Large];

    // Only the lower-case names that appear in the addresses; never a number.
    public static ThumbnailSize? Parse(string? name) => name switch
    {
        "small" => ThumbnailSize.Small,
        "medium" => ThumbnailSize.Medium,
        "large" => ThumbnailSize.Large,
        _ => null,
    };

    public static string Name(ThumbnailSize size) => size.ToString().ToLowerInvariant();
}

// Thumbnails are made on demand from the original and kept in a disk cache (rebuildable, so no queue).
public interface IThumbnails
{
    public const string ContentType = "image/jpeg";

    // A JPEG thumbnail; null when the original is missing or cannot be read as the stored content type. A Wsi document
    // gets its thumbnail from its smallest pyramid level (a TIFF page or a .dzi.zip level), never from the whole file.
    // Cached by image id and size only: image ids are unique across profiles.
    Task<Stream?> OpenAsync(Guid imageId, CaseDocumentKind kind, string storageProfileId, string blobKey, string contentType, ThumbnailSize size, CancellationToken ct);

    // Drops the cached thumbnails of a deleted image.
    void Delete(Guid imageId);
}

// What is served in place of an image whose original is missing (or unreadable): one fixed PNG.
public interface IImagePlaceholder
{
    public const string ContentType = "image/png";

    ReadOnlyMemory<byte> Png { get; }
}

// LegacyHtml descriptions are served only through this: an allow-list of harmless tags and attributes.
public interface ILegacyHtmlSanitizer
{
    string Sanitize(string html);

    // NOTIF4: the plain text of a legacy description (the allow-list first, then the text only; blocks and line breaks become line breaks, a link keeps its address),
    // for places that cannot show HTML (the new-case mail). The same reading as the case page's legacyHtmlToText.
    string ToText(string html);
}

public enum ImageInspection
{
    Ok,
    Unreadable,
    TooManyPixels,
}

// The P1a image limits for an uploaded original (CE1): read from the header only, with the decoder of the sniffed type.
public interface IImageInspector
{
    Task<ImageInspection> InspectAsync(string storageProfileId, string blobKey, string contentType, CancellationToken ct);
}

// VIEW1: the picture a comment carries of its view. Takes the client's base64 and returns the base64 of the re-encoded picture
// (a JPEG that fits 150 x 150 px, metadata stripped), or null when it is not base64, over 24 KB, not a JPEG or over 200 x 200 px.
public interface IViewThumbnails
{
    Task<string?> NormalizeAsync(string base64, CancellationToken ct);
}

// What an upload turned out to be (F1): the document kind and the type it is stored with, or why it is refused.
public sealed record UploadClassification(CaseDocumentKind Kind, string ContentType, ImageInspection Inspection);

// Decides the kind of a stored upload from its content, never from its name: a known image type stays an Image
// (inspected as before), a pyramid TIFF or SVS and a .dzi.zip become Wsi, anything else a File. imageType is the
// sniffed image type or null; fileType the sniffed type of a non-image (CaseImage.SniffFileContentType).
public interface IUploadClassifier
{
    Task<UploadClassification> ClassifyAsync(string storageProfileId, string blobKey, string? imageType, string fileType, CancellationToken ct);

    // WSI2b: a stored zip that holds the data of an MRXS or VSI scan (entry names only, see SlideScanFiles); it is not a slide to the app, only to the Slide Scan switch.
    Task<bool> HoldsSlideScanDataAsync(string storageProfileId, string blobKey, CancellationToken ct);
}

// "Files:MaxUploadBytes": the size cap of one uploaded file of any kind (4 GB by default), checked while the upload
// streams; the endpoint's request body limit follows it, every other endpoint keeps the small host limit.
// "Files:MaxImagesPerCase": how many files (images, slides and others) one case may hold (CE1 fix round).
// "Files:MaxConcurrentUploadsPerUser": uploads one user may have running at once (default 3); the next gets 429.
// "Files:MaxStoredBytesPerUser": the originals (every kind) a user may have stored in all; "Files:MaxBytesPerUserPerDay": bytes a user may
// upload per UTC day (kept in memory, so a restart starts the day afresh). 0 or empty: unlimited, the default. Both are checked
// while the upload streams.
public sealed record UploadLimits(
    long MaxBytes,
    int MaxImagesPerCase,
    int MaxConcurrentPerUser = UploadLimits.DefaultMaxConcurrentPerUser,
    long MaxStoredBytesPerUser = 0,
    long MaxBytesPerUserPerDay = 0,
    long MaxUncompressedBytes = 0)
{
    public const string MaxStoredBytesPerUserKey = "Files:MaxStoredBytesPerUser";
    public const string MaxBytesPerUserPerDayKey = "Files:MaxBytesPerUserPerDay";
    public const string MaxConcurrentPerUserKey = "Files:MaxConcurrentUploadsPerUser";
    public const int DefaultMaxConcurrentPerUser = 3;
    public const string MaxBytesKey = "Files:MaxUploadBytes";
    public const string MaxImagesPerCaseKey = "Files:MaxImagesPerCase";
    public const long DefaultMaxBytes = 4L * 1024 * 1024 * 1024;
    public const int DefaultMaxImagesPerCase = 500;

    // "Files:MaxUncompressedBytes" (H1 X9): what a .dzi.zip may unpack to, the one limit of its classification, its tile index and its
    // thumbnail. Empty or 0: 4 times the upload limit; never more than 64 GiB. dzsave stores its JPEG or WebP tiles as they are, so a real
    // slide unpacks to about its own size; the factor leaves room for deflated tiles, the ceiling bounds what one directory may claim.
    public const string MaxUncompressedBytesKey = "Files:MaxUncompressedBytes";
    public const int DefaultUncompressedFactor = 4;
    public const long UncompressedCeiling = 64L * 1024 * 1024 * 1024;

    public long UncompressedLimit => Math.Min(MaxUncompressedBytes > 0 ? MaxUncompressedBytes : MaxBytes * DefaultUncompressedFactor, UncompressedCeiling);
}

// Blobs written by the current unit of work that have no committed row yet (CE1 fix round): AppDbContext forgets them
// after a committed save and deletes them when the save fails; a handler deletes them itself on a refusal.
public interface IPendingBlobs
{
    void Add(string storageProfileId, string blobKey);

    Task DeleteAllAsync();
}

public sealed class UploadTooLargeException() : IOException("The upload is larger than the configured cap.");

public enum UploadQuotaKind
{
    Stored,
    Daily,
}

public sealed class UploadQuotaExceededException(UploadQuotaKind kind) : IOException("The upload would cross a quota.")
{
    public UploadQuotaKind Kind => kind;
}

// Bytes received per user on the current UTC day (TimeProvider), for the daily quota. In memory: this is one process, and a
// restart only gives a user a fresh day. Counts every byte that arrives, also of an upload refused for another reason.
public sealed class UploadLedger(TimeProvider time)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, (DateOnly Day, long Bytes)> _days = [];

    // UPLINK1: the bytes of an upload that was refused are given back (never below nothing), so a refused file does not use up the day's quota.
    public void Refund(Guid user, long bytes)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        lock (_gate)
        {
            if (_days.TryGetValue(user, out var known) && known.Day == today)
            {
                _days[user] = (today, Math.Max(0, known.Bytes - bytes));
            }
        }
    }

    // What the user has sent today (UPLINK1: the limits answer).
    public long Today(Guid user)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        lock (_gate)
        {
            return _days.TryGetValue(user, out var known) && known.Day == today ? known.Bytes : 0;
        }
    }

    // The user's total of today after adding bytes.
    public long Add(Guid user, long bytes)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        lock (_gate)
        {
            var current = _days.TryGetValue(user, out var known) && known.Day == today ? known.Bytes : 0;
            current += bytes;
            _days[user] = (today, current);
            return current;
        }
    }
}

// The upload as the blob store reads it: the sniffed header bytes first, then the rest of the request, at most maxBytes
// in all; one byte more throws UploadTooLargeException, so the store never keeps a file over the cap.
public sealed class UploadStream(ReadOnlyMemory<byte> header, Stream rest, long maxBytes, Action<int>? received = null) : Stream
{
    private int _headerRead;
    private long _read;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) =>
        Counted(_headerRead < header.Length ? FromHeader(buffer) : rest.Read(buffer));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Counted(_headerRead < header.Length ? FromHeader(buffer.Span) : await rest.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int FromHeader(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, header.Length - _headerRead);
        header.Span.Slice(_headerRead, count).CopyTo(buffer);
        _headerRead += count;
        return count;
    }

    private int Counted(int read)
    {
        _read += read;
        if (read > 0)
        {
            received?.Invoke(read);
        }

        return _read > maxBytes ? throw new UploadTooLargeException() : read;
    }
}
