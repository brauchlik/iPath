using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

public sealed record ConfirmAddressMail(string UserName, string Link) : IMailModel
{
    public static string TemplateName => "ConfirmAddress";
}

public enum PasswordLinkKind
{
    Reset,

    // The account has no password yet (Google only).
    SetPassword,

    // The account is disabled; setting a password re-enables it.
    Reactivate,
}

public sealed record PasswordLinkMail(string UserName, string Link, PasswordLinkKind Kind) : IMailModel
{
    public static string TemplateName => "PasswordLink";
}

public sealed record PasswordChangedMail(string UserName, PasswordChangeKind Kind) : IMailModel
{
    public static string TemplateName => "PasswordChanged";
}

public sealed record LoginLinkedMail(string UserName, string Provider) : IMailModel
{
    public static string TemplateName => "LoginLinked";
}

// To the owner of an address someone tried to register again: registration answers the same either way.
public sealed record RegistrationAttemptMail(string UserName) : IMailModel
{
    public static string TemplateName => "RegistrationAttempt";
}

// To the new address an admin gave the account: confirm it to sign in again. Not under the per-address cap below,
// which guards against strangers, not admins. EMAIL3: ByOwner: the owner asked for it (the account keeps its old address until the link is used);
// that mail is under the cap, because anyone with an account can name any address.
public sealed record EmailChangedConfirmMail(string UserName, string Link, bool ByOwner = false) : IMailModel
{
    public static string TemplateName => "EmailChangedConfirm";
}

// To the old address: a short notice only; it does not name the new address. ByOwner (EMAIL3): the owner confirmed the change, not an administrator.
// Requested (with ByOwner): sent when the change is only asked for, nothing has changed yet.
public sealed record EmailChangedNoticeMail(string UserName, bool ByOwner = false, bool Requested = false) : IMailModel
{
    public static string TemplateName => "EmailChangedNotice";
}

// Mails that anyone can trigger for an address (registration attempt, confirm resend, reset): at most PerHour per
// address and hour, so the endpoints cannot be used to flood a mailbox. Over the cap the answer stays the same.
internal static class AccountMailLimit
{
    public const int PerHour = 3;

    private static readonly string[] Templates =
        [ConfirmAddressMail.TemplateName, PasswordLinkMail.TemplateName, RegistrationAttemptMail.TemplateName, EmailChangedConfirmMail.TemplateName];

    public static async Task<bool> AllowsAsync(IAppDbContext db, string recipient, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - TimeSpan.FromHours(1);

        // Spellings of one address are one address (EMAIL3: a caller can choose the recipient of a mail); "+tags" cannot be closed here, the account's own limit bounds those.
        // EmailChangedConfirm is also queued by the admin's change of an address (not capped itself, but counted).
        var normalized = recipient.ToUpperInvariant();
        var queued = await db.MailMessages
            .CountAsync(m => m.Recipient.ToUpper() == normalized && Templates.Contains(m.TemplateName) && m.CreatedOn > since, ct);
        return queued < PerHour;
    }
}

// The reset mail has its own budget, apart from the shared AccountMailLimit: a stranger's registration attempts for an address
// must not use up the owner's resets. One per 5 minutes (the first is still on its way; both links stay valid until one is
// used) and at most PerHour an hour.
internal static class ResetMailGap
{
    public const int PerHour = 3;

    public static readonly TimeSpan Minimum = TimeSpan.FromMinutes(5);

    public static async Task<bool> AllowsAsync(IAppDbContext db, string recipient, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Minimum;
        return !await db.MailMessages.AnyAsync(m => m.Recipient == recipient && m.TemplateName == PasswordLinkMail.TemplateName && m.CreatedOn > since, ct);
    }

    public static async Task<bool> WithinHourlyCapAsync(IAppDbContext db, string recipient, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - TimeSpan.FromHours(1);
        var queued = await db.MailMessages.CountAsync(m => m.Recipient == recipient && m.TemplateName == PasswordLinkMail.TemplateName && m.CreatedOn > since, ct);
        return queued < PerHour;
    }
}

internal static class AccountMailQueue
{
    // For an address that has passed validation already: a refusal here is a bug, not a business outcome, so it throws
    // and the whole change rolls back.
    public static void EnqueueValidated<TModel>(this IMailQueue queue, string? recipient, TModel model)
        where TModel : IMailModel
    {
        var queued = queue.Enqueue(recipient, model);
        if (queued.IsFailure)
        {
            throw new InvalidOperationException($"The {TModel.TemplateName} mail could not be queued: {queued.Error.Code}.");
        }
    }
}
