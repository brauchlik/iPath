namespace iPath.Domain.EmailImport;

// What became of one message of a mailbox. Retrying: it failed and is tried again on the next run (Attempts counts them). The others are final.
// Published / Draft: a case was made (Draft: the sender may not publish it, or the mailbox is set to draft only, or the publication was refused: Reason says which).
// UnknownSender and SenderNotVerified are dropped without a reply (a forged sender would get one); Rejected and Failed get one (the sender is a known account).
public enum EmailImportStatus
{
    Retrying,
    Published,
    Draft,
    UnknownSender,
    SenderNotVerified,
    Rejected,
    Ignored,
    Failed,
}

// One row per message and mailbox (unique on MailboxId and MessageKey, so a message is never imported twice, also after a restart). It keeps counts, ids and
// stable codes only: no subject, no text, no file names. MessageKey is the SHA-256 of the Message-ID header (or, for a message without one, of the folder's
// own message id), not the header. Retention follows the event log.
public sealed class EmailImportLog
{
    public const int MailboxIdMaxLength = 40;
    public const int MessageKeyLength = 64;
    public const int ReasonMaxLength = 100;
    public const int MaxAttempts = 3;

    public Guid Id { get; set; }

    public required string MailboxId { get; set; }

    public required string MessageKey { get; set; }

    // The From address as the mail gave it, lower case; null when there was none.
    public string? Sender { get; set; }

    public EmailImportStatus Status { get; set; }

    // A stable code (an error code of the case rules, "AutoReply", "Bounce", "ContentRequired", an exception type), never a message.
    public string? Reason { get; set; }

    public Guid? CaseId { get; set; }

    public int Attempts { get; set; }

    // Attachments stored as case files, and attachments left out.
    public int Files { get; set; }

    public int FilesSkipped { get; set; }

    public DateTimeOffset CreatedOn { get; set; }

    // Null while Retrying.
    public DateTimeOffset? ProcessedOn { get; set; }

    public bool IsFinal => Status != EmailImportStatus.Retrying;
}
