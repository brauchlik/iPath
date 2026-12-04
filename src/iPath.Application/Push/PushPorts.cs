using System.Security.Cryptography;
using System.Text.Json;
using iPath.Application.Mail;
using iPath.Domain.Communities;
using iPath.Domain.Common;
using iPath.Domain.Notifications;

namespace iPath.Application.Push;

// PUSH1: push with the app closed (Firebase Cloud Messaging), optional and off until an admin switches it on and enters the key. Nothing here is called while
// the state is not On: no token is stored, no connection is opened.

// The Push:Fcm:* values of the server's own configuration (the environment): the fallback for a value the admin has not saved. ReadKeyFile is the content of
// Push:Fcm:ServiceAccountKeyFile (null when no path is set, or the file is missing, too big or unreadable); KeyFileConfigured says a path is set.
public interface IPushConfiguration
{
    string? ProjectId { get; }

    bool KeyFileConfigured { get; }

    string? ReadKeyFile();
}

// The protector of the push key only: its own Data Protection purpose (the other admin-entered secrets still share one), so a key ring user that can unprotect the SMTP password
// cannot unprotect this key by the same call. Same two methods; a text protected for another purpose reads as null.
public interface IPushKeyProtector : ISecretProtector;

public enum PushState
{
    // The switch is off (the default).
    Off,

    // Switched on, but the project id or the key is not there.
    KeyMissing,

    // A key is there but cannot be used: the key ring that protected it is gone, the file cannot be read, or it is no service-account key.
    KeyUnreadable,

    On,
}

public enum PushValueSource
{
    None,
    Settings,
    Configuration,
}

// The key of a service account: the two parts the server uses. The token address of the key file is deliberately not read: the server calls the one fixed Google
// address, whatever the file says.
public sealed record PushServiceAccount(string ClientEmail, string PrivateKeyPem)
{
    // The generated print of a record would list the key.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ClientEmail = ").Append(ClientEmail);
        return true;
    }
}

// What push is right now. Account is set only while State is On.
public sealed record EffectivePush(PushState State, string? ProjectId, PushValueSource ProjectIdSource, PushValueSource KeySource, PushServiceAccount? Account)
{
    public static readonly EffectivePush Off = new(PushState.Off, null, PushValueSource.None, PushValueSource.None, null);

    public bool IsOn => State == PushState.On;
}

public static class PushServiceAccountKey
{
    // Split so that the repository's private-key guard does not mistake the header check for a key.
    private const string PemHeader = "-----BEGIN " + "PRIVATE KEY-----";

    // The file's own text: a service-account key is about 2.4 KB.
    public static Result<PushServiceAccount, Error> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > SystemSettings.PushKeyMaxLength)
        {
            return PushErrors.Key;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "type") != "service_account"
                || Text(root, "client_email") is not { Length: > 0 and <= 200 } email
                || email.Any(char.IsWhiteSpace)
                || !email.Contains('@')
                || Text(root, "private_key") is not { } pem
                || !pem.StartsWith(PemHeader, StringComparison.Ordinal))
            {
                return PushErrors.Key;
            }

            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            return new PushServiceAccount(email, pem);
        }
        catch (Exception e) when (e is JsonException or CryptographicException or ArgumentException)
        {
            // Never the exception's text: it can quote the file.
            return PushErrors.Key;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

// One rule for the admin page, the token endpoint and the sender. Values the admin saved win; a value that is not saved falls back to the configuration
// (project id, key file). The switch is never read from the configuration: push is on only when an admin switched it on.
public static class PushResolver
{
    public static EffectivePush Resolve(SystemSettingsData? settings, IPushKeyProtector protector, IPushConfiguration configuration)
    {
        var s = settings ?? new SystemSettingsData();
        var configuredProject = string.IsNullOrWhiteSpace(configuration.ProjectId) ? null : configuration.ProjectId.Trim();

        // The project id ends up in the path of the one fixed FCM address: a configured value gets the same check as a saved one.
        if (configuredProject is not null && !SystemSettings.IsValidPushProjectId(configuredProject))
        {
            configuredProject = null;
        }

        // The saved one is checked again too: whatever the database holds ends up in that path.
        var savedProject = s.PushProjectId is { } saved && SystemSettings.IsValidPushProjectId(saved) ? saved : null;
        var projectId = savedProject ?? configuredProject;
        var projectSource = savedProject is not null ? PushValueSource.Settings : configuredProject is not null ? PushValueSource.Configuration : PushValueSource.None;
        var keySource = s.PushKeyProtected is not null ? PushValueSource.Settings : configuration.KeyFileConfigured ? PushValueSource.Configuration : PushValueSource.None;
        if (!s.PushEnabled)
        {
            return new EffectivePush(PushState.Off, projectId, projectSource, keySource, null);
        }

        if (projectId is null || keySource == PushValueSource.None)
        {
            return new EffectivePush(PushState.KeyMissing, projectId, projectSource, keySource, null);
        }

        var json = keySource == PushValueSource.Settings ? protector.Unprotect(s.PushKeyProtected!) : configuration.ReadKeyFile();
        var account = PushServiceAccountKey.Parse(json);
        return account.IsFailure
            ? new EffectivePush(PushState.KeyUnreadable, projectId, projectSource, keySource, null)
            : new EffectivePush(PushState.On, projectId, projectSource, keySource, account.Value);
    }
}

// The effective push settings, cached (the bell is written all the time; the database is not asked for each row). Invalidate is called when the settings were saved.
public interface IPushStatus
{
    ValueTask<EffectivePush> GetAsync(CancellationToken ct);

    void Invalidate();
}

// What goes to a phone: the kind and the id of the bell row, nothing else (ADR 0001). The payload is built here and only here.
public sealed record PushMessage(NotificationKind Kind, Guid NotificationId)
{
    public const string KindKey = "kind";
    public const string IdKey = "id";

    // The data of the message: exactly two text values. The collapse key (one waiting message per kind on the phone) is the kind.
    public IReadOnlyDictionary<string, string> Data => new Dictionary<string, string>
    {
        [KindKey] = Kind.ToString(),
        [IdKey] = NotificationId.ToString("D"),
    };

    public string CollapseKey => Kind.ToString();
}

public enum PushSendOutcome
{
    Sent,

    // FCM says the token is not (or no longer) valid: unregistered, or an invalid argument for the token. The caller clears it.
    TokenInvalid,

    // Anything else (no connection, timeout, a refusal, a server error). Logged by status only; not retried.
    Failed,
}

// The one outbound call of push. The real one talks to Google; tests use a fake (a real push is never sent from a test).
public interface IPushSender
{
    Task<PushSendOutcome> SendAsync(EffectivePush push, string token, PushMessage message, CancellationToken ct);
}
