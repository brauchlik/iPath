namespace iPath.Domain.Cases;

// STORE4: an original that was saved in the local spool first and is not in its storage profile yet. One row per image, made in the same save as the image
// row and removed by the upload job once the profile confirmed the write. While the row exists the bytes are served from the spool. StorageProfileId and
// BlobKey are those of the image row (the job drops the row when the image row says otherwise or is gone); Sha256 and Size are what the spool received.
// Written by the upload job only after the insert, so its fields have no concurrent writer.
public sealed class PendingUpload
{
    public const int ErrorMaxLength = 100;

    // After this many failed tries the row is flagged (FailedOn) for the admin; the job then only tries again slowly (the profile may have been repaired).
    public const int MaxTries = 8;

    public Guid ImageId { get; set; }

    public Guid CaseId { get; set; }

    public required string StorageProfileId { get; set; }

    public required string BlobKey { get; set; }

    public long Size { get; set; }

    public required string Sha256 { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? NextAttemptOn { get; set; }

    // Set when Attempts reached MaxTries: the row shows as "failed" in the admin area until an upload works.
    public DateTimeOffset? FailedOn { get; set; }

    // A stable code (a StorageException reason or an exception type), never a message, key or secret.
    public string? LastError { get; set; }

    // The pause before the next try: a minute, doubling, at most 30 minutes; a flagged row waits 6 hours.
    public static TimeSpan PauseAfter(int attempts) =>
        attempts >= MaxTries ? TimeSpan.FromHours(6) : TimeSpan.FromMinutes(Math.Min(30, Math.Pow(2, Math.Max(0, attempts - 1))));
}
