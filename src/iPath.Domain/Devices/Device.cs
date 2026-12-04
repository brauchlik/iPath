using iPath.Domain.Common;

namespace iPath.Domain.Devices;

public static class DeviceErrors
{
    // One answer for a wrong, a used and an expired code, and for a creator who can no longer act.
    public static readonly Error CodeInvalid = Error.Validation("Pairing.CodeInvalid", "code", "The code is wrong, was used already or has expired.");

    public static Error LimitReached(int max) =>
        Error.Conflict("Device.LimitReached", $"You have reached the limit of {max} paired devices. Remove a device in \"My devices\" first, then pair again.");

    public static readonly Error NotFound = Error.NotFound("Device.NotFound", "The device was not found.");

    // PUSH1: the push registration token of the phone (Firebase Cloud Messaging). Letters, digits, ":", "-" and "_", 20 to 512 characters.
    public static readonly Error PushTokenInvalid = Error.Validation("Push.TokenInvalid", "token", $"The push token must be {Device.PushTokenMinLength} to {Device.PushTokenMaxLength} characters: letters, digits, \":\", \"-\" and \"_\".");

    // The server's switch is off (the default): nothing is stored, nothing is sent. A plain answer, not a failure of the app.
    public static readonly Error PushOff = Error.Conflict("Push.Off", "Push notifications are off on this server.");

    public static readonly Error NameInvalid = Error.Validation("Device.NameInvalid", "deviceName", "The device name must not contain a NUL character.");

    // The 401 of a bearer request names why (MOB2), so the app can say "removed" or "unused too long" instead of a bare failure. A token that matches
    // no device, and an account that can no longer act, share one answer.
    public static readonly Error Removed = Error.Unauthorized("Device.Removed", "This device was removed.");

    public static readonly Error Expired = Error.Unauthorized("Device.Expired", "This device was not used for too long.");

    public static readonly Error Refused = Error.Unauthorized("Device.Refused", "The device token was refused.");

    // Only an answer for a bearer request to something a device may not do (the guard in the host); never a business outcome.
    public static readonly Error NotAllowed = Error.Forbidden("Device.NotAllowed", "A paired device may not do this.");
}

public sealed record DevicePaired(Guid DeviceId, Guid AccountId, string Name, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record DeviceRemoved(Guid DeviceId, Guid AccountId, string Name, DateTimeOffset OccurredOn) : IDomainEvent;

// A phone paired to an account (MOB1). Only the SHA-256 of the token is stored. Append-and-mark like Notification: its own times
// instead of the audit fields, because LastUsedOn is written by a set-based update on the request path that must not stamp anything.
// A device is usable while it is not removed and was used (else paired) within the unused-for window.
public sealed class Device : Entity
{
    public const int NameMaxLength = 60;
    public const int TokenHashLength = 64;
    public const int PushTokenMinLength = 20;
    public const int PushTokenMaxLength = 512;
    public const string DefaultName = "Mobile device";

    private Device(Guid id, Guid accountId, string name, string tokenHash, DateTimeOffset pairedOn) : base(id)
    {
        AccountId = accountId;
        Name = name;
        TokenHash = tokenHash;
        PairedOn = pairedOn;
    }

    public Guid AccountId { get; private set; }

    public string Name { get; private set; }

    public string TokenHash { get; private set; }

    public DateTimeOffset PairedOn { get; private set; }

    public DateTimeOffset? LastUsedOn { get; private set; }

    public DateTimeOffset? RemovedOn { get; private set; }

    // PUSH1: the phone's Firebase registration token, null when push is not used (the server's switch is off, the app has no token, it was cleared). Never returned by
    // any endpoint, never logged, never in an audit entry or an export; the import never writes it. Cleared with the device (Remove).
    public string? PushToken { get; private set; }

    // The name comes from the app: control and format characters out, one line, at most NameMaxLength characters; empty becomes the default.
    public static Result<string, Error> CleanName(string? name)
    {
        var cleaned = DisplayText.Clean(name ?? string.Empty);
        if (cleaned is null)
        {
            return DeviceErrors.NameInvalid;
        }

        if (cleaned.Length > NameMaxLength)
        {
            var cut = char.IsHighSurrogate(cleaned[NameMaxLength - 1]) ? NameMaxLength - 1 : NameMaxLength;
            cleaned = cleaned[..cut].TrimEnd();
        }

        return cleaned.Length == 0 ? DefaultName : cleaned;
    }

    // The token comes from the app: a Firebase registration token is URL-safe text; anything else is refused before it is stored or used in a request.
    public static Result<string, Error> CleanPushToken(string? token)
    {
        if (token is null || token.Length is < PushTokenMinLength or > PushTokenMaxLength || !token.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ':' or '-' or '_'))
        {
            return DeviceErrors.PushTokenInvalid;
        }

        return token;
    }

    public void SetPushToken(string cleanedToken) => PushToken = cleanedToken;

    public void ClearPushToken() => PushToken = null;

    public static Device Pair(Guid id, Guid accountId, string cleanedName, string tokenHash, DateTimeOffset now)
    {
        var device = new Device(id, accountId, cleanedName, tokenHash, now);
        device.Raise(new DevicePaired(id, accountId, cleanedName, now));
        return device;
    }

    public void Remove(DateTimeOffset now)
    {
        if (RemovedOn is not null)
        {
            return;
        }

        RemovedOn = now;
        PushToken = null;
        Raise(new DeviceRemoved(Id, AccountId, Name, now));
    }

    // The one rule for "may this token still be used", for the sign-in, the stream's heartbeat and the list.
    public bool IsExpired(DateTimeOffset now, TimeSpan unusedFor) => now >= (LastUsedOn ?? PairedOn) + unusedFor;

    public bool IsActive(DateTimeOffset now, TimeSpan unusedFor) => RemovedOn is null && !IsExpired(now, unusedFor);
}
