using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// What the mailbox does with a message once it is dealt with: delete it, or move it to the processed folder.
public enum MailboxAfterImport
{
    Delete,
    Move,
}

// EMAILIN1: a mailbox that cases are made from, as saved in the admin area (a list in the settings json, like the storage profiles). PasswordProtected is Data
// Protection output, never the password.
public sealed record MailboxData(
    string Id,
    string Name,
    string Host,
    int Port,
    MailSecurity Security,
    string UserName,
    string? PasswordProtected,
    DateTimeOffset? PasswordSetOn,
    string Folder,
    string? QuarantineFolder,
    MailboxAfterImport AfterImport,
    string? ProcessedFolder,
    Guid DefaultGroupId,
    int LookBackDays,
    bool PublishDirectly,
    bool RequireSenderCheck,
    int MaxAttachmentMb,
    int MaxAttachments,
    bool Enabled)
{
    // The generated print of a record would list the protected password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }
}

// What the form saves in one go (every field present). The password has its own rule (null keeps the stored one).
public sealed record MailboxValues(
    string? Name,
    string? Host,
    int? Port,
    MailSecurity? Security,
    string? UserName,
    string? Folder,
    string? QuarantineFolder,
    MailboxAfterImport? AfterImport,
    string? ProcessedFolder,
    Guid? DefaultGroupId,
    int? LookBackDays,
    bool? PublishDirectly,
    bool? RequireSenderCheck,
    int? MaxAttachmentMb,
    int? MaxAttachments,
    bool? Enabled);

// The audit keeps the mailbox id, the action (Added, Changed, Removed) and the NAMES of the changed fields; "Password" is a name, never a value.
public sealed record MailboxChanged(string MailboxId, string Action, IReadOnlyList<string> Fields, bool PasswordChanged, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed partial class SystemSettings
{
    public const int MaxMailboxes = 10;
    public const int MailboxIdMaxLength = 40;
    public const int MailboxNameMaxLength = 100;
    public const int MailboxFolderMaxLength = 200;
    public const int MailboxPasswordMaxLength = 500;
    public const int DefaultLookBackDays = 10;
    public const int MaxLookBackDays = 365;
    public const int DefaultMaxAttachmentMb = 50;
    public const int MaxAttachmentMbLimit = 200;
    public const int DefaultMaxAttachments = 20;
    public const int MaxAttachmentsLimit = 100;

    // The most one message may bring in, whatever the mailbox allows per file.
    public const int MailboxTotalMb = 200;

    private static readonly JsonSerializerOptions MailboxJson = new(JsonSerializerDefaults.Web);

    public IReadOnlyList<MailboxData> GetMailboxes()
    {
        if (string.IsNullOrWhiteSpace(Settings.EmailMailboxesJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<MailboxData>>(Settings.EmailMailboxesJson, MailboxJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static bool IsValidMailboxId(string? id) => id is { Length: > 0 and <= MailboxIdMaxLength } && MailboxIdPattern().IsMatch(id);

    // The values as they will be stored (without the password), or why not. The group's existence is the caller's to check (it needs the database).
    public static Result<MailboxData, Error> ValidateMailbox(string id, MailboxValues values, string? passwordProtected, DateTimeOffset? passwordSetOn)
    {
        var name = Clean(values.Name);
        var host = Clean(values.Host);
        var user = Clean(values.UserName);
        var folder = Clean(values.Folder) ?? "INBOX";
        var quarantine = Clean(values.QuarantineFolder);
        var processed = Clean(values.ProcessedFolder);
        if (name is null || name.Length > MailboxNameMaxLength)
        {
            return MailboxErrors.Name;
        }

        if (host is null || host.Length > MailHostMaxLength || host.Any(char.IsWhiteSpace))
        {
            return MailboxErrors.Host;
        }

        if (values.Port is not (>= 1 and <= 65535))
        {
            return MailboxErrors.Port;
        }

        // A mailbox password never goes in the clear.
        if (values.Security is not { } security || security == MailSecurity.None || !Enum.IsDefined(security))
        {
            return MailboxErrors.Security;
        }

        if (user is null || user.Length > MailUserNameMaxLength)
        {
            return MailboxErrors.UserName;
        }

        if (folder.Length > MailboxFolderMaxLength || quarantine?.Length > MailboxFolderMaxLength || processed?.Length > MailboxFolderMaxLength)
        {
            return MailboxErrors.Folder;
        }

        if (values.AfterImport is not { } after || !Enum.IsDefined(after))
        {
            return MailboxErrors.AfterImport;
        }

        if (after == MailboxAfterImport.Move && processed is null)
        {
            return MailboxErrors.ProcessedFolderRequired;
        }

        if (values.DefaultGroupId is not { } group || group == Guid.Empty)
        {
            return MailboxErrors.Group;
        }

        if (values.LookBackDays is not (>= 1 and <= MaxLookBackDays))
        {
            return MailboxErrors.LookBack;
        }

        if (values.MaxAttachmentMb is not (>= 1 and <= MaxAttachmentMbLimit))
        {
            return MailboxErrors.MaxAttachmentMb;
        }

        if (values.MaxAttachments is not (>= 0 and <= MaxAttachmentsLimit))
        {
            return MailboxErrors.MaxAttachments;
        }

        if (values.PublishDirectly is null || values.RequireSenderCheck is null || values.Enabled is null)
        {
            return MailboxErrors.Flags;
        }

        return new MailboxData(
            id,
            name,
            host,
            values.Port.Value,
            security,
            user,
            passwordProtected,
            passwordSetOn,
            folder,
            quarantine,
            after,
            after == MailboxAfterImport.Move ? processed : null,
            group,
            values.LookBackDays.Value,
            values.PublishDirectly.Value,
            values.RequireSenderCheck.Value,
            values.MaxAttachmentMb.Value,
            values.MaxAttachments.Value,
            values.Enabled.Value);
    }

    public static Result<string?, Error> ValidateMailboxPassword(string? password, bool clear)
    {
        if (clear && password is not null)
        {
            return MailboxErrors.PasswordBoth;
        }

        if (password is null)
        {
            return (string?)null;
        }

        return password.Length is >= 1 and <= MailboxPasswordMaxLength && !password.Any(char.IsControl)
            ? password
            : MailboxErrors.Password;
    }

    // The route a stored password is sent along: a change of any of these needs a new password (or a clear), so the old one never reaches a server chosen later.
    public static bool ChangesMailboxRoute(MailboxData stored, MailboxData next) =>
        stored.PasswordProtected is not null
        && (stored.Host != next.Host || stored.Port != next.Port || stored.Security != next.Security || stored.UserName != next.UserName);

    // Adds or replaces the mailbox of that id. Nothing is raised when nothing changed.
    public void SaveMailbox(MailboxData mailbox, bool passwordChanged, DateTimeOffset now)
    {
        var mailboxes = GetMailboxes().ToList();
        var index = mailboxes.FindIndex(m => m.Id == mailbox.Id);
        var changed = new List<string>();
        if (index < 0)
        {
            changed.AddRange(["Name", "Host", "Port", "Security", "UserName", "Folder", "QuarantineFolder", "AfterImport", "ProcessedFolder", "DefaultGroupId", "LookBackDays", "PublishDirectly", "RequireSenderCheck", "MaxAttachmentMb", "MaxAttachments", "Enabled"]);
            mailboxes.Add(mailbox);
        }
        else
        {
            var was = mailboxes[index];
            Track(changed, "Name", was.Name, mailbox.Name);
            Track(changed, "Host", was.Host, mailbox.Host);
            Track(changed, "Port", was.Port, mailbox.Port);
            Track(changed, "Security", was.Security, mailbox.Security);
            Track(changed, "UserName", was.UserName, mailbox.UserName);
            Track(changed, "Folder", was.Folder, mailbox.Folder);
            Track(changed, "QuarantineFolder", was.QuarantineFolder, mailbox.QuarantineFolder);
            Track(changed, "AfterImport", was.AfterImport, mailbox.AfterImport);
            Track(changed, "ProcessedFolder", was.ProcessedFolder, mailbox.ProcessedFolder);
            Track(changed, "DefaultGroupId", was.DefaultGroupId, mailbox.DefaultGroupId);
            Track(changed, "LookBackDays", was.LookBackDays, mailbox.LookBackDays);
            Track(changed, "PublishDirectly", was.PublishDirectly, mailbox.PublishDirectly);
            Track(changed, "RequireSenderCheck", was.RequireSenderCheck, mailbox.RequireSenderCheck);
            Track(changed, "MaxAttachmentMb", was.MaxAttachmentMb, mailbox.MaxAttachmentMb);
            Track(changed, "MaxAttachments", was.MaxAttachments, mailbox.MaxAttachments);
            Track(changed, "Enabled", was.Enabled, mailbox.Enabled);
            if (passwordChanged)
            {
                changed.Add("Password");
            }

            if (changed.Count == 0)
            {
                return;
            }

            mailboxes[index] = mailbox;
        }

        Raise(new MailboxChanged(mailbox.Id, index < 0 ? "Added" : "Changed", changed, passwordChanged, now));
        Settings = Settings with { EmailMailboxesJson = JsonSerializer.Serialize(mailboxes.OrderBy(m => m.Id, StringComparer.Ordinal), MailboxJson) };
    }

    public bool RemoveMailbox(string id, DateTimeOffset now)
    {
        var mailboxes = GetMailboxes().ToList();
        var removed = mailboxes.Find(m => m.Id == id);
        if (removed is null)
        {
            return false;
        }

        mailboxes.Remove(removed);
        Raise(new MailboxChanged(id, "Removed", [], removed.PasswordProtected is not null, now));
        Settings = Settings with { EmailMailboxesJson = mailboxes.Count == 0 ? null : JsonSerializer.Serialize(mailboxes, MailboxJson) };
        return true;
    }

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?$")]
    private static partial Regex MailboxIdPattern();
}

public static class MailboxErrors
{
    public static readonly Error IdInvalid = Error.Validation("Mailbox.IdInvalid", "id", $"A mailbox id is lower-case letters, digits and '-', at most {SystemSettings.MailboxIdMaxLength} characters.");

    public static readonly Error NotFound = Error.NotFound("Mailbox.NotFound", "There is no such mailbox.");

    public static readonly Error TooMany = Error.Validation("Mailbox.TooMany", "id", $"At most {SystemSettings.MaxMailboxes} mailboxes can be made here.");

    public static readonly Error Name = Error.Validation("Mailbox.Name", "name", $"The name must be 1 to {SystemSettings.MailboxNameMaxLength} characters.");

    public static readonly Error Host = Error.Validation("Mailbox.Host", "host", $"The server name must be 1 to {SystemSettings.MailHostMaxLength} characters without blanks.");

    public static readonly Error Port = Error.Validation("Mailbox.Port", "port", "The port must be a number from 1 to 65535.");

    public static readonly Error Security = Error.Validation("Mailbox.Security", "security", "The connection security must be Auto, StartTls or Tls: the password is never sent in the clear.");

    public static readonly Error UserName = Error.Validation("Mailbox.UserName", "userName", $"The user name must be 1 to {SystemSettings.MailUserNameMaxLength} characters.");

    public static readonly Error Folder = Error.Validation("Mailbox.Folder", "folder", $"A folder name must not be longer than {SystemSettings.MailboxFolderMaxLength} characters.");

    public static readonly Error AfterImport = Error.Validation("Mailbox.AfterImport", "afterImport", "After import: Delete or Move.");

    public static readonly Error ProcessedFolderRequired = Error.Validation("Mailbox.ProcessedFolderRequired", "processedFolder", "Name the folder the imported messages are moved to.");

    public static readonly Error Group = Error.Validation("Mailbox.Group", "defaultGroupId", "Choose the group that new cases go to.");

    public static readonly Error GroupNotFound = Error.Validation("Mailbox.GroupNotFound", "defaultGroupId", "This group does not exist.");

    public static readonly Error LookBack = Error.Validation("Mailbox.LookBack", "lookBackDays", $"Look back 1 to {SystemSettings.MaxLookBackDays} days.");

    public static readonly Error MaxAttachmentMb = Error.Validation("Mailbox.MaxAttachmentMb", "maxAttachmentMb", $"The largest attachment is 1 to {SystemSettings.MaxAttachmentMbLimit} MB.");

    public static readonly Error MaxAttachments = Error.Validation("Mailbox.MaxAttachments", "maxAttachments", $"At most 0 to {SystemSettings.MaxAttachmentsLimit} attachments per message.");

    public static readonly Error Flags = Error.Validation("Mailbox.Flags", "enabled", "Publish directly, the sender check and enabled must each be on or off.");

    public static readonly Error Password = Error.Validation("Mailbox.Password", "password", $"The password must be 1 to {SystemSettings.MailboxPasswordMaxLength} characters without control characters.");

    public static readonly Error PasswordBoth = Error.Validation("Mailbox.PasswordBoth", "password", "Send a new password or clear it, not both.");

    public static readonly Error PasswordRequired = Error.Validation("Mailbox.PasswordRequired", "password", "A new mailbox needs its password.");

    public static readonly Error PasswordRouteChanged = Error.Validation("Mailbox.PasswordRequired", "password", "The server, port, security or user name changed: enter the password again, it is not carried to another server.");

    public static readonly Error Busy = Error.Conflict("Mailbox.Busy", "The mailboxes are being read right now. Try again in a minute.");

    public static readonly Error SecretUnreadable = Error.Conflict("Mailbox.SecretUnreadable", "The saved password cannot be read any more (the key ring is gone). Enter it again.");

    public static readonly Error NoPassword = Error.Conflict("Mailbox.NoPassword", "This mailbox has no password yet.");
}
