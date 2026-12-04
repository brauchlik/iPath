using iPath.Domain.Common;

namespace iPath.Domain.Communities;

public enum MailSecurity
{
    Auto,
    None,
    StartTls,
    Tls,
}

// What the Sending settings form saves in one go (the password has its own rule). Host, from address and user name all blank: use the Mail:* configuration.
public sealed record OutgoingMailValues(
    string? Host,
    int? Port,
    MailSecurity? Security,
    string? UserName,
    string? FromAddress,
    string? FromName,
    string? ReplyTo);

public sealed partial class SystemSettings
{
    public const int MailHostMaxLength = 255;
    public const int MailUserNameMaxLength = 200;
    public const int MailFromNameMaxLength = 100;
    public const int MailPasswordMaxLength = 500;

    public bool HasOutgoingMail => Settings.MailHost is not null;

    public bool SendingPaused => Settings.SendingPausedOn is not null;

    // Validated values as they will be stored, or why not. The password is not here: see UpdateOutgoing.
    public static Result<OutgoingMailValues, Error> ValidateOutgoing(OutgoingMailValues values)
    {
        var host = Clean(values.Host);
        var from = Clean(values.FromAddress);
        var user = Clean(values.UserName);
        var fromName = Clean(values.FromName);
        var replyTo = Clean(values.ReplyTo);
        if (host is null && from is null && user is null)
        {
            return new OutgoingMailValues(null, null, null, null, null, fromName, replyTo);
        }

        if (host is null || host.Length > MailHostMaxLength || host.Any(char.IsWhiteSpace))
        {
            return MailSettingsErrors.Host;
        }

        if (values.Port is not (>= 1 and <= 65535))
        {
            return MailSettingsErrors.Port;
        }

        if (values.Security is not { } security || !Enum.IsDefined(security))
        {
            return MailSettingsErrors.Security;
        }

        if (from is null || !EmailAddress.IsValid(from))
        {
            return MailSettingsErrors.FromAddress;
        }

        if (security == MailSecurity.None && user is not null)
        {
            return MailSettingsErrors.NoTlsWithSignIn;
        }

        if (replyTo is not null && !EmailAddress.IsValid(replyTo))
        {
            return MailSettingsErrors.ReplyTo;
        }

        if (user?.Length > MailUserNameMaxLength)
        {
            return MailSettingsErrors.UserName;
        }

        if (fromName?.Length > MailFromNameMaxLength)
        {
            return MailSettingsErrors.FromName;
        }

        return new OutgoingMailValues(host, values.Port, security, user, from, fromName, replyTo);
    }

    public static Result<string?, Error> ValidatePassword(string? password, bool clear)
    {
        if (clear && password is not null)
        {
            return MailSettingsErrors.PasswordBoth;
        }

        if (password is null)
        {
            return (string?)null;
        }

        return password.Length is >= 1 and <= MailPasswordMaxLength && !password.Any(char.IsControl)
            ? password
            : MailSettingsErrors.Password;
    }

    // The route a stored password is sent along: a change of any of these must come with a new password or a clear (M1), or the old
    // password would be paired with a server the admin chose later.
    public bool ChangesRouteOfStoredPassword(OutgoingMailValues values) =>
        Settings.MailPasswordProtected is not null
        && (Settings.MailHost != values.Host || Settings.MailPort != values.Port || Settings.MailSecurity != values.Security || Settings.MailUserName != values.UserName);

    // newProtected: the Data Protection output of a new password; clearPassword drops it; neither keeps the stored one.
    // The audit entry names the fields and never a value.
    public void UpdateOutgoing(OutgoingMailValues values, string? newProtected, bool clearPassword, DateTimeOffset now)
    {
        var changed = new List<string>();
        Track(changed, nameof(Settings.MailHost), Settings.MailHost, values.Host);
        Track(changed, nameof(Settings.MailPort), Settings.MailPort, values.Port);
        Track(changed, nameof(Settings.MailSecurity), Settings.MailSecurity, values.Security);
        Track(changed, nameof(Settings.MailUserName), Settings.MailUserName, values.UserName);
        Track(changed, nameof(Settings.MailFromAddress), Settings.MailFromAddress, values.FromAddress);
        Track(changed, nameof(Settings.MailFromName), Settings.MailFromName, values.FromName);
        Track(changed, nameof(Settings.MailReplyTo), Settings.MailReplyTo, values.ReplyTo);

        var password = Settings.MailPasswordProtected;
        var setOn = Settings.MailPasswordSetOn;
        if (newProtected is not null)
        {
            password = newProtected;
            setOn = now;
            changed.Add("Password");
        }
        else if (clearPassword && password is not null)
        {
            password = null;
            setOn = null;
            changed.Add("Password");
        }

        if (changed.Count == 0)
        {
            return;
        }

        Raise(new MailSettingsChanged(changed, Settings.MailHost, values.Host, now));
        Settings = Settings with
        {
            MailHost = values.Host,
            MailPort = values.Port,
            MailSecurity = values.Security,
            MailUserName = values.UserName,
            MailFromAddress = values.FromAddress,
            MailFromName = values.FromName,
            MailReplyTo = values.ReplyTo,
            MailPasswordProtected = password,
            MailPasswordSetOn = setOn,
        };
    }

    public bool PauseSending(Guid by, DateTimeOffset now)
    {
        if (SendingPaused)
        {
            return false;
        }

        Raise(new MailSendingPaused(now));
        Settings = Settings with { SendingPausedOn = now, SendingPausedBy = by };
        return true;
    }

    public bool ResumeSending(DateTimeOffset now)
    {
        if (!SendingPaused)
        {
            return false;
        }

        Raise(new MailSendingResumed(now));
        Settings = Settings with { SendingPausedOn = null, SendingPausedBy = null };
        return true;
    }
}

public static class MailSettingsErrors
{
    public static readonly Error Host = Error.Validation("Mail.Host", "host", $"The server name must be 1 to {SystemSettings.MailHostMaxLength} characters without blanks.");

    public static readonly Error Port = Error.Validation("Mail.Port", "port", "The port must be a number from 1 to 65535.");

    public static readonly Error Security = Error.Validation("Mail.Security", "security", "The connection security must be Auto, None, StartTls or Tls.");

    public static readonly Error FromAddress = Error.Validation("Mail.FromAddress", "fromAddress", "The sender must be one valid e-mail address.");

    public static readonly Error ReplyTo = Error.Validation("Mail.ReplyTo", "replyTo", "The reply-to address must be one valid e-mail address or empty.");

    public static readonly Error UserName = Error.Validation("Mail.UserName", "userName", $"The user name must not be longer than {SystemSettings.MailUserNameMaxLength} characters.");

    public static readonly Error FromName = Error.Validation("Mail.FromName", "fromName", $"The sender name must not be longer than {SystemSettings.MailFromNameMaxLength} characters.");

    public static readonly Error Password = Error.Validation("Mail.Password", "password", $"The password must be 1 to {SystemSettings.MailPasswordMaxLength} characters without control characters.");

    public static readonly Error PasswordBoth = Error.Validation("Mail.PasswordBoth", "password", "Send a new password or clear it, not both.");

    public static readonly Error PasswordRequired = Error.Validation("Mail.PasswordRequired", "password", "The server, port, security or user name changed: enter the password again (or remove it), it is not carried to another server.");

    public static readonly Error NoTlsWithSignIn = Error.Validation("Mail.SecurityNone", "security", "Signing in without any connection security would send the password in the clear: choose Automatic, STARTTLS or TLS, or leave the user name empty.");

    public static readonly Error Paused = Error.Conflict("Mail.Paused", "Sending is paused. Switch it on first.");

    public static readonly Error NotConfigured = Error.Conflict("Mail.NotConfigured", "No outgoing mail server is set up.");

    public static readonly Error TestAddressUnconfirmed = Error.Conflict("Mail.TestAddressUnconfirmed", "Your own e-mail address is not confirmed, so no test mail can go there.");

    public static readonly Error TestFailed = Error.Unavailable("Mail.TestFailed", "The test mail could not be sent.");

    public static readonly Error TestMessage = Error.Validation("Mail.TestMessage", "message", "The test text must not be longer than 500 characters.");
}
