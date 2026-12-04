using System.Security.Cryptography;
using System.Text;
using iPath.Domain.Common;

namespace iPath.Domain.Accounts;

public static class TwoFactorErrors
{
    // 2FA is not set up (or the pending set-up is gone): the sensitive function, or the call, needs it first.
    public static readonly Error Required = Error.Forbidden("Admin.TwoFactorRequired", "Set up two-factor authentication on your Security page first.");

    // The session has no verified code (yet, or any more): the UI asks for one and repeats the call.
    public static readonly Error StepUpRequired = Error.Forbidden("Admin.TwoFactorStepUpRequired", "Enter a code from your authenticator app to go on.");

    public static readonly Error CodeInvalid = Error.Forbidden("Admin.TwoFactorCodeInvalid", "The code is wrong or was already used.");

    public static readonly Error Throttled = Error.TooManyRequests("Admin.TwoFactorThrottled", "Too many wrong codes. Try again later.");

    public static readonly Error AlreadyEnabled = Error.Conflict("Admin.TwoFactorAlreadyEnabled", "Two-factor authentication is already on; setting it up again needs a code.");

    public static readonly Error NoSetupPending = Error.Conflict("Admin.TwoFactorNoSetupPending", "There is no set-up to confirm; start it again.");

    // The re-authentication is the account's password (as for a password change); an account that has none (Google only) sets one first.
    public static readonly Error NeedsPassword = Error.Conflict("Admin.TwoFactorNeedsPassword", "Set a password for this account first (use \"forgot password\" on the sign-in page).");

    public static readonly Error NotEnabled = Error.Conflict("Admin.TwoFactorNotEnabled", "Two-factor authentication is not on.");
}

public sealed record TwoFactorEnabled(Guid UserId, bool Replaced, DateTimeOffset OccurredOn) : IDomainEvent;

// Via/Operator: as for RoleGranted ("CLI": the host's admin reset-2fa).
public sealed record TwoFactorDisabled(Guid UserId, DateTimeOffset OccurredOn, string? Via = null, string? Operator = null) : IDomainEvent;

public sealed record RecoveryCodeUsed(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record RecoveryCodesRegenerated(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// Five wrong codes: the account's code checks are paused. Written once when the pause starts.
public sealed record TwoFactorBlocked(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// ADMIN2FA1: the authenticator-app secret of one system admin (Id = the account's id). The secret is stored protected (ASP.NET Core data protection),
// never as it is shown; recovery codes only as hashes. LastUsedStep makes a code single-use; EnrolmentId is new for every set-up, so a verified
// session of an earlier set-up ends. A pending secret (set-up started, not confirmed) lives PendingMinutes and is never a way to pass a check.
public sealed class UserTwoFactor : Entity
{
    public const int PendingMinutes = 15;
    public const int RecoveryCodeCount = 10;
    public const int RecoveryCodeLength = 16;
    public const int SecretMaxLength = 400;
    public const int RecoveryHashesMaxLength = RecoveryCodeCount * 65;

    private UserTwoFactor(Guid id) : base(id)
    {
    }

    public string? ProtectedSecret { get; private set; }

    public string? PendingSecret { get; private set; }

    public DateTimeOffset? PendingOn { get; private set; }

    public DateTimeOffset? EnabledOn { get; private set; }

    public Guid EnrolmentId { get; private set; }

    public long LastUsedStep { get; private set; }

    // SHA-256 (hex) of each unused recovery code, space separated; a used code's hash is removed.
    public string RecoveryCodeHashes { get; private set; } = string.Empty;

    public bool IsEnabled => ProtectedSecret is not null;

    public int RecoveryCodesLeft => RecoveryCodeHashes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    public static UserTwoFactor Create(Guid userId) => new(userId);

    public bool HasPending(DateTimeOffset now) => PendingSecret is not null && PendingOn is { } on && now < on.AddMinutes(PendingMinutes);

    public void StartSetup(string protectedSecret, DateTimeOffset now)
    {
        PendingSecret = protectedSecret;
        PendingOn = now;
    }

    // The pending secret becomes the secret. step: the code that confirmed it (already used).
    public void Enable(long step, IEnumerable<string> recoveryHashes, DateTimeOffset now)
    {
        var replaced = IsEnabled;
        ProtectedSecret = PendingSecret ?? throw new InvalidOperationException("No pending secret.");
        PendingSecret = null;
        PendingOn = null;
        EnabledOn = now;
        EnrolmentId = Guid.CreateVersion7(now);
        LastUsedStep = step;
        RecoveryCodeHashes = string.Join(' ', recoveryHashes);
        Raise(new TwoFactorEnabled(Id, replaced, now));
    }

    public void Disable(DateTimeOffset now, string? via = null, string? @operator = null)
    {
        ProtectedSecret = null;
        PendingSecret = null;
        PendingOn = null;
        EnabledOn = null;
        EnrolmentId = Guid.Empty;
        LastUsedStep = 0;
        RecoveryCodeHashes = string.Empty;
        Raise(new TwoFactorDisabled(Id, now, via, @operator));
    }

    public void UseStep(long step) => LastUsedStep = step;

    // True and consumed when the code is one of the unused recovery codes.
    public bool TryUseRecoveryCode(string normalizedCode, DateTimeOffset now)
    {
        var hash = HashRecoveryCode(normalizedCode);
        var hashes = RecoveryCodeHashes.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var index = hashes.FindIndex(h => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(h), Encoding.ASCII.GetBytes(hash)));
        if (index < 0)
        {
            return false;
        }

        hashes.RemoveAt(index);
        RecoveryCodeHashes = string.Join(' ', hashes);
        Raise(new RecoveryCodeUsed(Id, now));
        return true;
    }

    public void ReplaceRecoveryCodes(IEnumerable<string> hashes, DateTimeOffset now)
    {
        RecoveryCodeHashes = string.Join(' ', hashes);
        Raise(new RecoveryCodesRegenerated(Id, now));
    }

    public void WasBlocked(DateTimeOffset now) => Raise(new TwoFactorBlocked(Id, now));

    // Ten codes of 16 characters (80 random bits) from an alphabet without look-alikes, written in four groups; and their hashes. 80 bits make
    // an unsalted SHA-256 safe against a copy of the table.
    public static (IReadOnlyList<string> Codes, IReadOnlyList<string> Hashes) NewRecoveryCodes()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var codes = new List<string>(RecoveryCodeCount);
        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var chars = new char[RecoveryCodeLength];
            for (var c = 0; c < chars.Length; c++)
            {
                chars[c] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
            }

            var plain = new string(chars);
            codes.Add($"{plain[..4]}-{plain[4..8]}-{plain[8..12]}-{plain[12..]}");
        }

        return (codes, codes.Select(c => HashRecoveryCode(NormalizeRecoveryCode(c))).ToList());
    }

    // Spaces, hyphens and case do not matter when a person types it.
    public static string NormalizeRecoveryCode(string input) =>
        new(input.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static string HashRecoveryCode(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
}
