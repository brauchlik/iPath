using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// What the push block saves in one go (the key has its own rule): the switch and the Firebase project id. Blank project id: none saved here.
public sealed record PushValues(bool Enabled, string? ProjectId);

public sealed partial class SystemSettings
{
    public const int PushProjectIdMaxLength = 40;
    public const int PushKeyMaxLength = 8192;

    // PUSH1: validated values as they will be stored, or why not. A Firebase project id is 6 to 30 lowercase letters, digits and hyphens; the pattern is a little wider
    // (4 to 40), because it ends up in the path of the one fixed FCM address and must never carry anything else.
    public static Result<PushValues, Error> ValidatePush(PushValues values)
    {
        var projectId = Clean(values.ProjectId);
        if (projectId is not null && !IsValidPushProjectId(projectId))
        {
            return PushErrors.ProjectId;
        }

        return new PushValues(values.Enabled, projectId);
    }

    public static bool IsValidPushProjectId(string text) => text.Length <= PushProjectIdMaxLength && PushProjectId().IsMatch(text);

    // newProtected: the Data Protection output of a new key (already checked as a service-account key); clearKey drops the stored one; neither keeps it.
    // The audit entry names the fields and never a value.
    public void UpdatePush(PushValues values, string? newProtected, bool clearKey, DateTimeOffset now)
    {
        var changed = new List<string>();
        Track(changed, "Enabled", Settings.PushEnabled, values.Enabled);
        Track(changed, "ProjectId", Settings.PushProjectId, values.ProjectId);
        var (key, setOn) = NextSecret(changed, Settings.PushKeyProtected, Settings.PushKeySetOn, newProtected, clearKey, now);
        if (changed.Count == 0)
        {
            return;
        }

        Raise(new PushSettingsChanged(changed, values.Enabled, now));
        Settings = Settings with
        {
            PushEnabled = values.Enabled,
            PushProjectId = values.ProjectId,
            PushKeyProtected = key,
            PushKeySetOn = setOn,
        };
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{2,38}[a-z0-9]$")]
    private static partial Regex PushProjectId();
}

public static class PushErrors
{
    public static readonly Error ProjectId = Error.Validation("Push.ProjectId", "projectId", "The Firebase project id has 4 to 40 lowercase letters, digits and hyphens (for example my-project-1a2b3).");

    public static readonly Error Key = Error.Validation("Push.Key", "serviceAccountKey", "That is not a Firebase service-account key: paste or upload the JSON file of the key (it holds the type \"service_account\", a client e-mail and a private key).");

    public static readonly Error KeyBoth = Error.Validation("Push.KeyBoth", "serviceAccountKey", "Send a new key or clear it, not both.");

    public static readonly Error Incomplete = Error.Validation("Push.Incomplete", "enabled", "Switching push on needs the Firebase project id and the service-account key.");
}
