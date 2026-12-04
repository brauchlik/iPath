using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// The file of an Image document (same id as its CaseDocument, which holds its place and order in the tree). The original lives under BlobKey in the storage profile StorageProfileId, the profile it was
// written to; reads always go there, never to whatever the default is today. ContentType is the type it is served with,
// so it is one of the allowed image types, never a type guessed from the file name. ContentHash: SHA-256 of the original's
// bytes, set when the original is written; it does not depend on where or how the blob is stored. An imported image
// whose original was not found yet has no hash and size 0 (the endpoints serve the placeholder); a later re-import
// attaches the original once. An original is never replaced under the same id (thumbnails and ETags rely on it).
public sealed partial class CaseImage : AuditableEntity
{
    public const int OriginalFileNameMaxLength = 255;
    public const int ContentTypeMaxLength = 50;
    public const int BlobKeyMaxLength = 200;
    public const int ContentHashLength = 64;
    public const int StorageProfileIdMaxLength = 50;

    public static readonly IReadOnlySet<string> AllowedContentTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "image/jpeg",
        "image/png",
        "image/gif",
        "image/bmp",
        "image/tiff",
        "image/webp",
    };

    private CaseImage(
        Guid id,
        Guid caseId,
        string originalFileName,
        string contentType,
        long size,
        string storageProfileId,
        string blobKey,
        string? contentHash)
        : base(id)
    {
        CaseId = caseId;
        OriginalFileName = originalFileName;
        ContentType = contentType;
        Size = size;
        StorageProfileId = storageProfileId;
        BlobKey = blobKey;
        ContentHash = contentHash;
    }

    public Guid CaseId { get; private set; }

    public string OriginalFileName { get; private set; }

    public string ContentType { get; private set; }

    public long Size { get; private set; }

    public string StorageProfileId { get; private set; }

    public string BlobKey { get; private set; }

    // 64 lower-case hex characters; null while the original is missing (imported images only).
    public string? ContentHash { get; private set; }

    public bool HasOriginal => ContentHash is not null;

    // IMG1: where the original of an imported image stands; null when the image never came from the import (LegacyImageStatus).
    public LegacyImageStatus? ImportStatus { get; private set; }

    // What the image endpoints may serve: an original in the store, or one served from the legacy share. Everything else shows the placeholder.
    public bool HasServableOriginal => HasOriginal || ImportStatus is LegacyImageStatus.OnShare or LegacyImageStatus.Moved;

    // The types a File or Wsi document may carry (F1): a short fixed list from the sniffer, never from the client or the name.
    public static readonly IReadOnlySet<string> FileContentTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "application/octet-stream",
        "application/zip",
        "application/gzip",
        "application/pdf",
        "image/tiff",
    };

    // The only types a download is sent with (F1); everything else, PDF included, goes out as application/octet-stream.
    public static readonly IReadOnlySet<string> DownloadContentTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "application/zip",
        "application/gzip",
        "image/tiff",
    };

    public const string NeutralContentType = "application/octet-stream";

    public static Result<CaseImage, Error> Create(
        Guid id,
        Guid caseId,
        string? originalFileName,
        string? contentType,
        long size,
        string? storageProfileId,
        string? blobKey,
        string? contentHash) =>
        Build(id, caseId, originalFileName, contentType, size, storageProfileId, blobKey, contentHash, AllowedContentTypes);

    // The file of a Wsi or File document (F1).
    public static Result<CaseImage, Error> CreateFile(
        Guid id,
        Guid caseId,
        string? originalFileName,
        string? contentType,
        long size,
        string? storageProfileId,
        string? blobKey,
        string? contentHash) =>
        Build(id, caseId, originalFileName, contentType, size, storageProfileId, blobKey, contentHash, FileContentTypes);

    private static Result<CaseImage, Error> Build(
        Guid id,
        Guid caseId,
        string? originalFileName,
        string? contentType,
        long size,
        string? storageProfileId,
        string? blobKey,
        string? contentHash,
        IReadOnlySet<string> allowed)
    {
        var name = originalFileName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > OriginalFileNameMaxLength)
        {
            return CaseErrors.FileNameInvalid;
        }

        var type = contentType?.Trim().ToLowerInvariant();
        if (type is null || !allowed.Contains(type))
        {
            return CaseErrors.UnsupportedImageType;
        }

        if (size < 0 || !IsValidBlobKey(blobKey) || !IsValidStorageProfileId(storageProfileId))
        {
            return CaseErrors.ImageInvalid;
        }

        if (!IsValidContentHash(contentHash))
        {
            return CaseErrors.ContentHashInvalid;
        }

        return new CaseImage(id, caseId, name, type, size, storageProfileId!, blobKey!, contentHash!);
    }

    // An imported image whose original is not available (yet): the row, with its key, waits for the file.
    public static Result<CaseImage, Error> CreateWithoutOriginal(
        Guid id,
        Guid caseId,
        string? originalFileName,
        string? contentType,
        string? storageProfileId,
        string? blobKey)
    {
        var created = Create(id, caseId, originalFileName, contentType, 0, storageProfileId, blobKey, new string('0', ContentHashLength));
        if (created.IsSuccess)
        {
            created.Value.ContentHash = null;
            created.Value.ImportStatus = LegacyImageStatus.NotChecked;
        }

        return created;
    }

    // FILES1: a legacy File document's row. Its type is the legacy declared one (any well-formed type that fits the column);
    // it is only metadata, a File is never sent with it (downloads use DownloadContentTypes or the neutral type).
    public static Result<CaseImage, Error> CreateFileWithoutOriginal(
        Guid id,
        Guid caseId,
        string? originalFileName,
        string? contentType,
        string? storageProfileId,
        string? blobKey)
    {
        var type = contentType?.Trim().ToLowerInvariant();
        if (!IsValidFileContentType(type))
        {
            return CaseErrors.UnsupportedImageType;
        }

        var created = Build(id, caseId, originalFileName, NeutralContentType, 0, storageProfileId, blobKey, new string('0', ContentHashLength), FileContentTypes);
        if (created.IsSuccess)
        {
            created.Value.ContentType = type!;
            created.Value.ContentHash = null;
            created.Value.ImportStatus = LegacyImageStatus.NotChecked;
        }

        return created;
    }

    public static bool IsValidFileContentType(string? type) =>
        type is { Length: > 0 and <= ContentTypeMaxLength } && FileContentTypePattern().IsMatch(type);

    // IMG1, the check pass: the original of this imported placeholder is on the legacy share, under the key made from the legacy id.
    public Result<Unit, Error> PlaceOnShare(int legacyId, long size, string storageProfileId)
    {
        if (HasOriginal || ImportStatus is null || legacyId <= 0 || size < 0 || !IsValidStorageProfileId(storageProfileId))
        {
            return CaseErrors.ImageInvalid;
        }

        (Size, StorageProfileId, BlobKey, ImportStatus) = (size, storageProfileId, LegacyImageKeys.KeyOf(legacyId), LegacyImageStatus.OnShare);
        return Unit.Value;
    }

    // The check pass found no file on the share, or one the viewer cannot show. The row keeps its place in the normal store,
    // so nothing is read from the share. A row that was OnShare gets its normal-store key back: an original attached later is
    // written under that key, and a row still naming the share's key would lose it to the orphan sweep.
    public Result<Unit, Error> MarkImportStatus(LegacyImageStatus status)
    {
        if (HasOriginal || ImportStatus is null || status is LegacyImageStatus.OnShare or LegacyImageStatus.Moved)
        {
            return CaseErrors.ImageInvalid;
        }

        if (ImportStatus is LegacyImageStatus.OnShare)
        {
            (Size, BlobKey) = (0, BlobKeyFor(CaseId, Id));
        }

        ImportStatus = status;
        return Unit.Value;
    }

    // MV1, the move job: the original of an OnShare image was copied into the store under the normal key; from now on it is
    // owned (hash set) and read from there, never from the share. Anything but an OnShare row is refused.
    public Result<Unit, Error> MarkMoved(long size, string storageProfileId, string contentHash)
    {
        if (ImportStatus is not LegacyImageStatus.OnShare || HasOriginal)
        {
            return CaseErrors.ImageInvalid;
        }

        if (size < 0 || !IsValidStorageProfileId(storageProfileId))
        {
            return CaseErrors.ImageInvalid;
        }

        if (!IsValidContentHash(contentHash))
        {
            return CaseErrors.ContentHashInvalid;
        }

        (Size, StorageProfileId, BlobKey, ContentHash, ImportStatus) = (size, storageProfileId, BlobKeyFor(CaseId, Id), contentHash, LegacyImageStatus.Moved);
        return Unit.Value;
    }

    // STORE3, `move-blobs`: the original was copied from one iPath profile into another under the same key; the row now names the target. Refused unless the
    // row is still at the source and the bytes that arrived are the recorded ones (same size and SHA-256): a source that changed is never switched to.
    public Result<Unit, Error> SwitchProfile(string fromProfileId, string toProfileId, long size, string contentHash)
    {
        if (!HasOriginal || StorageProfileId != fromProfileId || size != Size || !string.Equals(contentHash, ContentHash, StringComparison.Ordinal) || !IsValidStorageProfileId(toProfileId))
        {
            return CaseErrors.ImageInvalid;
        }

        StorageProfileId = toProfileId;
        return Unit.Value;
    }

    // The check pass with --sniff: the type read from the file's first bytes, one of the allowed image types.
    public Result<Unit, Error> CorrectContentType(string contentType)
    {
        if (!AllowedContentTypes.Contains(contentType))
        {
            return CaseErrors.UnsupportedImageType;
        }

        ContentType = contentType;
        return Unit.Value;
    }

    // FILES1, the check pass with --sniff on a legacy File: only signatures that are unambiguous. A zip may be an Office file,
    // and the BMP ("BM") and TIFF signatures are short enough to start a text file, so none of them replaces the declared
    // type; null leaves the declared type alone.
    public static string? SniffLegacyFileContentType(ReadOnlySpan<byte> header) => header switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0x47, 0x49, 0x46, 0x38, 0x37 or 0x39, 0x61, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        [0x25, 0x50, 0x44, 0x46, 0x2D, ..] => "application/pdf",
        [0x1F, 0x8B, ..] => "application/gzip",
        _ => null,
    };

    public Result<Unit, Error> CorrectFileContentType(string contentType)
    {
        if (!IsValidFileContentType(contentType))
        {
            return CaseErrors.UnsupportedImageType;
        }

        ContentType = contentType;
        return Unit.Value;
    }

    // Only while the original is missing.
    public Result<Unit, Error> AttachOriginal(long size, string storageProfileId, string contentHash)
    {
        if (HasOriginal || ImportStatus is LegacyImageStatus.OnShare or LegacyImageStatus.Moved)
        {
            return CaseErrors.OriginalAlreadyStored;
        }

        if (size < 0 || !IsValidStorageProfileId(storageProfileId))
        {
            return CaseErrors.ImageInvalid;
        }

        if (!IsValidContentHash(contentHash))
        {
            return CaseErrors.ContentHashInvalid;
        }

        (Size, StorageProfileId, ContentHash) = (size, storageProfileId, contentHash);
        return Unit.Value;
    }

    // The client's file name as it is stored and shown (CE1 fix round, item 3): the last path segment ('/' and '\'),
    // cleaned as DisplayText.Clean does. Null: nothing is left, or the name holds a NUL.
    public static string? CleanFileNameText(string? name)
    {
        if (name is null || name.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var cleaned = DisplayText.Clean(name[(name.LastIndexOfAny(['/', '\\']) + 1)..]);
        return string.IsNullOrEmpty(cleaned) ? null : cleaned;
    }

    public static string? CleanFileName(string? name)
    {
        var cleaned = CleanFileNameText(name);
        return cleaned is { Length: > OriginalFileNameMaxLength } ? null : cleaned;
    }

    // The bytes the sniffer needs to decide the type.
    public const int SniffLength = 12;

    // The type from the file's first bytes (CE1 uploads): the only source of an uploaded image's content type, never
    // the file name or the type the client declares. Null: not one of the allowed types.
    public static string? SniffContentType(ReadOnlySpan<byte> header) => header switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
        [0x47, 0x49, 0x46, 0x38, 0x37 or 0x39, 0x61, ..] => "image/gif",
        [0x42, 0x4D, ..] => "image/bmp",
        [0x49, 0x49, 0x2A, 0x00, ..] or [0x4D, 0x4D, 0x00, 0x2A, ..] or [0x49, 0x49, 0x2B, 0x00, ..] or [0x4D, 0x4D, 0x00, 0x2B, ..] => "image/tiff",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };

    // The stored type of a file that is not an image (F1), from its first bytes; anything unknown is the neutral type.
    public static string SniffFileContentType(ReadOnlySpan<byte> header) => header switch
    {
        [0x50, 0x4B, 0x03, 0x04, ..] or [0x50, 0x4B, 0x05, 0x06, ..] => "application/zip",
        [0x1F, 0x8B, ..] => "application/gzip",
        [0x25, 0x50, 0x44, 0x46, 0x2D, ..] => "application/pdf",
        _ => NeutralContentType,
    };

    // Made from ids, never from a file name or a request.
    public static string BlobKeyFor(Guid caseId, Guid imageId) => $"cases/{caseId:N}/{imageId:N}";

    // STORE3: the key of a case's backup file (case.json): the key of an image whose id is the case's own id. A case id is never an image id (both are
    // version-7 ids made once), so it cannot clash with a file; it keeps the one key shape every store and the cache accept.
    public static string CaseJsonKeyFor(Guid caseId) => BlobKeyFor(caseId, caseId);

    // Lower-case letters, digits, '-' and '_', in segments separated by single '/'; so no '..', no drive, no root.
    public static bool IsValidBlobKey(string? key) => key is { Length: > 0 and <= BlobKeyMaxLength } && BlobKeyPattern().IsMatch(key);

    // A configured profile's name: lower-case letters, digits and '-', starting with a letter or digit.
    public static bool IsValidStorageProfileId(string? id) =>
        id is { Length: > 0 and <= StorageProfileIdMaxLength } && StorageProfileIdPattern().IsMatch(id);

    public static bool IsValidContentHash(string? hash) => hash is { Length: ContentHashLength } && ContentHashPattern().IsMatch(hash);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex StorageProfileIdPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9!#$&^_.+-]*/[a-z0-9][a-z0-9!#$&^_.+-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileContentTypePattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContentHashPattern();

    [GeneratedRegex(@"^[a-z0-9_-]+(/[a-z0-9_-]+)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex BlobKeyPattern();
}
