using iPath.Domain.Common;
using iPath.Domain.Communities;

namespace iPath.Application.EmailImport;

// The seam to a real IMAP server (EMAILIN1). The tests use a fake behind it; the real one (MailKit) is the Infrastructure's.
public sealed record MailboxConnection(string Host, int Port, MailSecurity Security, string UserName, string Password, string Folder)
{
    // The generated print of a record would list the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Host = ").Append(Host);
        return true;
    }
}

// Handle: the folder's own id of the message (an IMAP UID), only meaningful to the session that listed it. MessageId: the Message-ID header, if any. Size: bytes, if known.
public sealed record MailboxMessageRef(string Handle, string? MessageId, DateTimeOffset? Date, long? Size = null);

public sealed record MessageHeader(string Name, string Value);

// OpenAsync reads the decoded bytes (a stream the caller disposes). SizeHint: the size in the mail as sent (encoded), if known: a first cheap test of the limit.
public sealed record IncomingAttachment(string? FileName, string? ContentType, long? SizeHint, Func<CancellationToken, Task<Stream>> OpenAsync);

// Text: the plain text of the message (an HTML part is already reduced to text, nothing is fetched from the net). Headers: all of them, in order.
// DeliveryReport: the text of the delivery-status part of a bounce, null for any other message.
public sealed record IncomingMessage(
    string? FromAddress,
    string Subject,
    string Text,
    IReadOnlyList<MessageHeader> Headers,
    string? DeliveryReport,
    IReadOnlyList<IncomingAttachment> Attachments);

// A refusal of the server or the network, as a stable code: Unreachable, CertificateNotTrusted, AuthenticationFailed, FolderNotFound, Timeout, Failed.
public sealed class MailboxException(string code) : Exception($"The mailbox answered: {code}.")
{
    public string Code { get; } = code;
}

public interface IMailboxSource
{
    Task<IMailboxSession> OpenAsync(MailboxConnection connection, CancellationToken ct);
}

public interface IMailboxSession : IAsyncDisposable
{
    Task<int> CountAsync(CancellationToken ct);

    // The messages received since the date, oldest first, at most max.
    Task<IReadOnlyList<MailboxMessageRef>> ListAsync(DateTimeOffset since, int max, CancellationToken ct);

    Task<IncomingMessage?> ReadAsync(MailboxMessageRef message, CancellationToken ct);

    Task DeleteAsync(MailboxMessageRef message, CancellationToken ct);

    Task MoveAsync(MailboxMessageRef message, string folder, CancellationToken ct);
}

public sealed record MailboxCheckDto(bool Ok, string Code, int? Messages);

// What the last run of the importer did, per mailbox. Kept in memory (a restart empties it); the log table is the record.
public sealed record MailboxRunStatus(DateTimeOffset? LastRunOn, string? LastResult, int LastMessages);

public interface IEmailImportRunner
{
    Task<MailboxCheckDto> CheckAsync(string mailboxId, CancellationToken ct);

    // Asks the import host to run now (it serialises with the timer: one run at a time). False when a run is going on already.
    bool RequestFetch();

    bool IsRunning { get; }

    MailboxRunStatus? StatusOf(string mailboxId);
}
