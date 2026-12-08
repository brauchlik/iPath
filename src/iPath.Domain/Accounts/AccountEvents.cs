using iPath.Domain.Common;

namespace iPath.Domain.Accounts;

public enum PasswordChangeKind
{
    // The owner changed it, knowing the old one.
    Changed,

    // Replaced through a reset link.
    Reset,

    // The account had no password (Google only) and got one through a reset link.
    Set,

    // An imported account's legacy password was too weak; the owner chose a new one at the first login.
    ReplacedLegacy,

    // D1: the operator set a new password from the server's shell (admin reset-password); the owner must change it.
    ServerCliReset,

    // D1: the owner replaced the password the operator set, as the next sign-in required.
    ReplacedAfterReset,

    // R32: a system admin set the password from the admin user page; the owner keeps it (no must-change).
    AdminSet,
}

// SIGNIN1: a sign-in completed (the cookie or the device token is about to be issued) / failed for a known account. Method and Reason are the closed
// code lists of SignInMethods and SignInFailureReasons (Application); never free text. Address: the network address as SignInAddress.Key sees it,
// only while the system setting "Record the network address of sign-ins" is on (otherwise null). Never a user agent, never a typed identifier.
public sealed record SignedIn(Guid UserId, string Method, string? Address, DateTimeOffset OccurredOn) : IDomainEvent;

// Capped: the last row the per-minute cap allows for this account; the failures after it, within the minute, are not listed.
public sealed record SignInFailed(Guid UserId, string Reason, string? Address, DateTimeOffset OccurredOn, bool Capped = false) : IDomainEvent;

public sealed record AccountRegistered(Guid UserId, string Method, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record AccountConfirmed(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record AccountReactivated(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// Via/Operator: as for RoleGranted (D1: the break-glass reset).
public sealed record PasswordChanged(Guid UserId, PasswordChangeKind Kind, DateTimeOffset OccurredOn, string? Via = null, string? Operator = null)
    : IDomainEvent;

public sealed record ExternalLoginLinked(Guid UserId, string Provider, DateTimeOffset OccurredOn) : IDomainEvent;

// The owner of an imported account proved themselves for the first time (Method: the legacy password, Google, a reset
// link). From now on a re-run of the import never touches the account.
public sealed record LegacyAccountTakenOver(Guid UserId, string Method, DateTimeOffset OccurredOn) : IDomainEvent;

// The takeover window passed before the owner came back: the wrapped legacy password is gone, and an active account
// was disabled.
public sealed record LegacyTakeoverExpired(Guid UserId, bool Disabled, DateTimeOffset OccurredOn) : IDomainEvent;

// Via: null when an admin did it through the API; "CLI" for the host's grant-role command, which also names the
// operator (Operator), as the import does.
// LegacyId: set by the legacy import (the person's id in the old iPath).
public sealed record RoleGranted(Guid UserId, string Role, string? Via, string? Operator, DateTimeOffset OccurredOn, int? LegacyId = null) : IDomainEvent;

// create-admin --force created an admin although others exist (recovery): who, how many there were. Via/Operator: as for RoleGranted.
public sealed record AdminCreatedWithForce(Guid UserId, int ExistingAdmins, string Via, string Operator, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record RoleRevoked(Guid UserId, string Role, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record AccountBanned(Guid UserId, string? Reason, string? OldReason, AccountStatus OldStatus, DateTimeOffset OccurredOn)
    : IDomainEvent;

// Via/Operator: as for RoleGranted; "CLI" for the host's break-glass command (D1).
public sealed record AccountUnbanned(Guid UserId, string? Reason, string? BanReason, DateTimeOffset OccurredOn, string? Via = null, string? Operator = null)
    : IDomainEvent;

public sealed record AccountLocked(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

// WasLockedByAdmin: an admin lock was lifted; otherwise Identity's lockout or failed-login count. Via/Operator: as for
// RoleGranted.
public sealed record AccountUnlocked(Guid UserId, bool WasLockedByAdmin, DateTimeOffset OccurredOn, string? Via = null, string? Operator = null)
    : IDomainEvent;

// E1: the mail server said the address does not exist. Code: the enhanced status (5.1.x), never the server's text or the address.
public sealed record AlertsSuspended(Guid UserId, string Code, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record AlertsRestored(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record UserNameChanged(Guid UserId, string OldUserName, string NewUserName, DateTimeOffset OccurredOn) : IDomainEvent;

// EMAIL3: the owner asked for a new address (a link went, or silently did not go, to it). No address in the event: the requested one may belong to
// someone else, and the old one stays the account's until the link is used (then EmailChanged).
public sealed record EmailChangeRequested(Guid UserId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record EmailChanged(Guid UserId, string? OldEmail, string NewEmail, DateTimeOffset OccurredOn) : IDomainEvent;

// An admin sent the reactivation link of a disabled account to a (new) address.
public sealed record ReactivationStarted(Guid UserId, string? OldEmail, string NewEmail, DateTimeOffset OccurredOn) : IDomainEvent;

// One run of the legacy user import, dry or real; the run's only audit entry (the import bypasses per-row audit).
public sealed record LegacyUserImportRan(
    Guid RunId,
    string StartedBy,
    bool DryRun,
    string Outcome,
    IReadOnlyDictionary<string, int> Counts,
    long DurationMilliseconds,
    DateTimeOffset OccurredOn) : IDomainEvent;

// D1: the break-glass unlock cleared every per-address sign-in block (Count: the failure rows deleted).
public sealed record SignInBlocksCleared(Guid UserId, int Count, DateTimeOffset OccurredOn, string Via, string Operator) : IDomainEvent;
