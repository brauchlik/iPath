using iPath.Application.Jobs;
using iPath.Domain.Communities;

namespace iPath.Application.Mail;

public sealed record RenderedMail(string Subject, string HtmlBody, string TextBody);

public sealed record OutgoingMail(Guid MailId, string Recipient, string Subject, string HtmlBody, string TextBody);

public interface IMailRenderer
{
    Task<RenderedMail> RenderAsync(string templateName, string language, string model, CancellationToken ct);
}

// Sends one rendered mail. Throws MailRejectedException when the server refuses it permanently (5xx);
// any other exception is treated as transient and retried by the job worker.
public interface IOutboundMail
{
    Task SendAsync(OutgoingMail mail, CancellationToken ct);
}

// The messages carry the SMTP status only: server replies can echo the recipient address. EnhancedCode: the server's
// x.y.z status (only that, never its text), when it sent one.
public sealed class MailRejectedException(int statusCode, string errorCode, string? enhancedCode = null)
    : PermanentJobException($"SMTP server rejected the mail permanently: {statusCode} ({errorCode}).")
{
    public int StatusCode { get; } = statusCode;

    public string? EnhancedCode { get; } = enhancedCode;

    public string ErrorCode { get; } = errorCode;

    // The recipient's address does not exist (E1 rule B2): the server refused the RECIPIENT (RCPT TO) with 5.1.1, .2, .3, .6 or .10. A
    // refused sender (5.1.7, 5.1.8, at MAIL FROM) says nothing about the recipient.
    public bool AddressDoesNotExist =>
        ErrorCode == "RecipientNotAccepted" && EnhancedCode is "5.1.1" or "5.1.2" or "5.1.3" or "5.1.6" or "5.1.10";
}

public sealed class MailDeliveryException(int statusCode, string errorCode)
    : JobException($"SMTP server refused the mail temporarily: {statusCode} ({errorCode}).")
{
    public int StatusCode { get; } = statusCode;
}

public enum MailSource
{
    None,
    Settings,
    Configuration,
}

// Where the sender takes its values from, decided at the moment of asking (M7): the system settings, else Mail:*, else
// None: mail stays queued and nothing is sent.
public interface IMailConfiguration
{
    Task<MailSource> SourceAsync(CancellationToken ct);

    // Whether the Mail:* configuration alone could send (the fallback when the settings hold no server).
    bool ConfigurationIsSet { get; }

    // SETSRC1: what the sender would use for this row of the system settings, decided by the very code the sender runs (so the admin page shows what is used).
    // Worked out from the row given (the answer of a save shows the saved state). Never carries a secret: the password is only "set" or not.
    MailEffective Describe(SystemSettings? row);
}

// The outgoing mail in force. Source None: nothing can send; all other values are then empty. Security: Auto, None, StartTls or Tls.
public sealed record MailEffective(
    MailSource Source,
    string? Host,
    int? Port,
    string? Security,
    string? UserName,
    string? FromAddress,
    string? FromName,
    string? ReplyTo,
    bool PasswordSet)
{
    public static readonly MailEffective NotConfigured = new(MailSource.None, null, null, null, null, null, null, null, false);
}

// ASP.NET Data Protection around one secret. Unprotect answers null when the value cannot be read (the key ring is gone).
public interface ISecretProtector
{
    string Protect(string secret);

    string? Unprotect(string protectedSecret);
}

// Send now: makes every queued mail due and wakes the sender. Returns how many were made due.
public interface IMailQueueControl
{
    Task<int> MakeQueuedMailDueAsync(CancellationToken ct);
}

// Saves the suspension in a scope of its own: the job worker drops what a failing attempt's scope changed.
public interface IBounceSuspension
{
    Task SuspendAsync(string recipient, string code, CancellationToken ct);
}
