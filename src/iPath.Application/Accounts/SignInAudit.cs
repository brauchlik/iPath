using iPath.Application.Abstractions;
using iPath.Application.Audit;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Accounts;

// SIGNIN1: how an account signed in. A closed list: the entry stores one of these codes, never text.
public static class SignInMethods
{
    public const string Password = "Password";

    // An imported account's first sign-in with its old password (and a new password set at once).
    public const string LegacyPassword = "LegacyPassword";

    // The step after "password change required": the proof and a new password (an old imported password, or one the operator set).
    public const string PasswordChangeProof = "PasswordChangeProof";

    public const string Google = "Google";

    public const string Oidc = "Oidc";

    // Pairing a phone: issuing its device token. Later requests with that token are not sign-ins.
    public const string DevicePairing = "DevicePairing";

    public static string ForProvider(string provider) => provider == LoginProviders.Oidc ? Oidc : Google;
}

// SIGNIN1: why a sign-in of a known account did not complete. A closed list, never text. The caller learns none of it (the answers stay uniform);
// only whoever reads the event log does.
public static class SignInFailureReasons
{
    public const string WrongPassword = "WrongPassword";

    // The automatic lockout after repeated wrong passwords (an attack, or a person who forgot) and an administrator's lock (a decision) are different stories.
    public const string LockedOut = "LockedOut";

    public const string LockedByAdmin = "LockedByAdmin";

    public const string NotConfirmed = "NotConfirmed";

    public const string Banned = "Banned";

    public const string Disabled = "Disabled";

    // A refusal this list does not know (kept so an entry never carries free text).
    public const string Refused = "Refused";

    // The code of the second step (the authenticator app) was wrong or already used.
    public const string TwoFactor = "TwoFactor";

    // What an account's refusal (SignInRefusal, the admin lock) is called here; null: not a refusal of the account.
    public static string? Of(Error? refusal) => refusal?.Code switch
    {
        var code when code == AccountErrors.Banned.Code => Banned,
        var code when code == AccountErrors.Disabled.Code => Disabled,
        var code when code == AccountErrors.EmailNotConfirmed.Code => NotConfirmed,
        var code when code == AccountErrors.LockedByAdmin.Code => LockedByAdmin,
        _ => null,
    };
}

// Written by the endpoint after the use case that decided: a completed sign-in (just before the cookie or the device token is handed out), or a failed one
// for an account that exists. Address: as SignInAddress.Key sees the remote end; it is stored only while the system setting is on.
public sealed record RecordSignedIn(Guid UserId, string Method, string? Address);

public sealed record RecordSignInFailed(Guid UserId, string Reason, string? Address);

public static class RecordSignedInHandler
{
    public static async Task Handle(RecordSignedIn command, IAppDbContext db, IOperationClock clock, CancellationToken ct) =>
        db.Record(new SignedIn(command.UserId, command.Method, await SignInAudit.AddressToKeepAsync(db, command.Address, ct), clock.UtcNow));
}

public static class RecordSignInFailedHandler
{
    public static async Task Handle(RecordSignInFailed command, IAppDbContext db, IOperationClock clock, CancellationToken ct) =>
        await SignInAudit.RecordFailureAsync(db, command.UserId, command.Reason, command.Address, clock.UtcNow, ct);
}

public static class SignInAudit
{
    // At most this many "SignInFailed" rows per account in any minute, so a burst of wrong passwords cannot flood the event log. The last of them
    // is marked Capped ("more failures in this minute are not listed"). The audit table stays append-only, so the later failures are not counted
    // anywhere (the per-address limit counts them). The caller takes the account's turn, so two failures never meet the same count.
    public const int FailureRowsPerMinute = 5;

    public static readonly TimeSpan CapWindow = TimeSpan.FromMinutes(1);

    // Null while the system setting is off (the default): then nothing about the network is stored. Entries written while it was on keep theirs.
    internal static async Task<string?> AddressToKeepAsync(IAppDbContext db, string? address, CancellationToken ct) =>
        address is not null && (await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.RecordSignInAddress == true
            ? SignInAddress.Normalize(address)
            : null;

    // ObjectType must stay in the predicate: the audit table's only index is (ObjectType, ObjectId), so without it the count scans the whole table, and only
    // for accounts that exist (a timing difference from an unknown identifier).
    public static IQueryable<AuditLogEntry> FailuresSince(IQueryable<AuditLogEntry> entries, string accountId, DateTimeOffset since) =>
        entries.Where(e => e.ObjectType == DomainEventMappings.SignInObjectType && e.ObjectId == accountId && e.Action == DomainEventMappings.SignInFailedAction && e.OccurredOn > since);

    public static async Task RecordFailureAsync(IAppDbContext db, Guid userId, string reason, string? address, DateTimeOffset now, CancellationToken ct)
    {
        var objectId = userId.ToString();
        var since = now - CapWindow;
        var listed = await FailuresSince(db.AuditLog, objectId, since).CountAsync(ct);
        if (listed >= FailureRowsPerMinute)
        {
            return;
        }

        db.Record(new SignInFailed(userId, reason, await AddressToKeepAsync(db, address, ct), now, Capped: listed == FailureRowsPerMinute - 1));
    }
}
