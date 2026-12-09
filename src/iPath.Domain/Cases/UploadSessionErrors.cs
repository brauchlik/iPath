using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// UPRES1: the errors of the resumable chunked upload. The limits and the rest of the refusals are the normal upload's (CaseErrors).
public static class UploadSessionErrors
{
    // Also the answer for another user's upload id, for an id of another case's link, for an expired or completed-and-gone one: nothing says which.
    public static readonly Error NotFound = Error.NotFound("Upload.NotFound", "The upload was not found. It may have expired or been removed; start it again.");

    public static readonly Error SizeInvalid = Error.Validation("Upload.SizeInvalid", "size", "The size of the file must be at least one byte.");

    public static readonly Error ChunkHintInvalid = Error.Validation("Upload.ChunkHintInvalid", "maxChunkBytes", "maxChunkBytes, when given, must be a positive whole number of bytes.");

    public static readonly Error HashInvalid = Error.Validation("Upload.HashInvalid", "sha256", "The SHA-256 of the file must be 64 hexadecimal characters.");

    public static readonly Error ChunkHashInvalid = Error.Validation("Upload.ChunkHashInvalid", "X-Chunk-Sha256", "The header X-Chunk-Sha256 must be the SHA-256 of the chunk in 64 hexadecimal characters.");

    public static readonly Error ChunkHashMismatch = Error.Conflict("Upload.ChunkHashMismatch", "The chunk does not match its X-Chunk-Sha256. It was not kept; send it again.");

    public static readonly Error ChunkIndexInvalid = Error.Validation("Upload.ChunkIndexInvalid", "index", "This chunk number is outside the upload.");

    public static readonly Error ChunkLengthInvalid = Error.Validation("Upload.ChunkLengthInvalid", "Content-Length", "A chunk needs a Content-Length equal to its size: the chunk size, or less for the last chunk.");

    public static readonly Error ChunkTooSlow = Error.RequestTimeout("Upload.ChunkTooSlow", "The chunk arrived too slowly and was not kept; send it again.");

    // The whole file does not match the SHA-256 declared at the start: nothing was stored and the upload is over.
    public static readonly Error HashMismatch = Error.Conflict("Upload.HashMismatch", "The file does not match the SHA-256 declared at the start. Nothing was stored.");

    public static readonly Error Busy = Error.Conflict("Upload.Busy", "Another request is working on this upload right now; try again in a moment.");

    public static readonly Error AlreadyCompleted = Error.Conflict("Upload.AlreadyCompleted", "This upload is complete; its file is stored.");

    public static readonly Error StorageFull = Error.Unavailable("Upload.StorageFull", "The server has no room for this upload now.");

    public static readonly Error PendingLimit = Error.PayloadTooLarge(
        "Upload.PendingLimit",
        "Too much of your uploads is waiting to be completed; finish or abort one first.",
        new Dictionary<string, object?> { ["quota"] = "pending" });

    public static Error Incomplete(int missing) => new(
        ErrorType.Conflict,
        "Upload.Incomplete",
        $"{missing} chunk(s) are still missing.",
        Data: new Dictionary<string, object?> { ["missing"] = missing });
}
