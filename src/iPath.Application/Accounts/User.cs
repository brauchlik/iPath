using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// The account. It lives here, not in Domain, because it is Identity's user (Domain references no ASP.NET Core
// package). Identity owns the credentials (password hash, security stamp, logins, lockout); this class adds the
// account status and the events that become audit entries. The UserName is the unique name shown as author; it is
// never used to sign in.
public sealed class User : IdentityUser<Guid>, IAuditable, IHasDomainEvents
{
    public const int BanReasonMaxLength = AccountRules.ReasonMaxLength;
    public const int LegacyPasswordHashMaxLength = 256;

    // An admin lock is Identity's lockout with this end: login refuses it like any lockout (the same answer as a wrong
    // password), but unlike Identity's own 15-minute lockout only an admin lifts it, never a password reset.
    public static readonly DateTimeOffset AdminLockEnd = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    private readonly List<IDomainEvent> _domainEvents = [];

    private User()
    {
    }

    private User(Guid id, string userName, string email)
    {
        Id = id;
        UserName = userName;
        Email = email;
    }

    public AccountStatus Status { get; private set; } = AccountStatus.Active;

    public string? BanReason { get; private set; }

    // Only for an account the legacy import created and nobody has taken over yet: Identity's password hash computed
    // over the legacy MD5 hex (never the MD5 itself), checked at the first login (LegacyPassword).
    public string? LegacyPasswordHash { get; private set; }

    public DateTimeOffset? ImportedOn { get; private set; }

    // The first time the owner of an imported account proved themselves. A re-run of the import keeps such accounts.
    public DateTimeOffset? TakenOverOn { get; private set; }

    public bool AwaitsTakeover => ImportedOn is not null && TakenOverOn is null;

    // Something happened to this imported account that a re-run of the import must not undo (the owner confirmed the
    // address; from A5, an admin changed it). Unlike TakenOverOn, it does not stop the takeover window from expiring it.
    public bool KeepOnReimport { get; private set; }

    // Created without accepting the general terms (imported, or signed up with Google): until the owner accepts them,
    // the terms gate answers every other call with Account.TermsRequired. A registration accepts them on the way in.
    public bool MustAcceptTerms { get; private set; }

    // D1: the operator set this password from the server's shell (admin reset-password). The right password then earns
    // only the proof to choose a new one (LogIn: PasswordChangeRequired), as a too-weak legacy password does.
    public bool MustChangePassword { get; private set; }

    // E1: set when the mail server says this address does not exist (5.1.x at sending); null = alerts go out. The legacy refresh
    // never sets or clears it; saving a new address or an admin's Restore does.
    public DateTimeOffset? AlertsSuspendedOn { get; private set; }

    // E1: the unread-messages digest's own bookkeeping, written only by the digest job (a set-based update of these two columns).
    // Null = never nudged. The legacy refresh does not list them.
    public DateTimeOffset? DigestSentOn { get; private set; }

    public int? DigestNudgedCount { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public string CreatedBy { get; private set; } = string.Empty;

    public DateTimeOffset ModifiedOn { get; private set; }

    public string ModifiedBy { get; private set; } = string.Empty;

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    // An address proven by the provider (Google) is confirmed from the start; a typed one needs the confirm link.
    public static User Register(Guid id, string userName, string email, string method, bool emailVerified, DateTimeOffset now)
    {
        var user = new User(id, userName, email)
        {
            EmailConfirmed = emailVerified,
            MustAcceptTerms = method != RegistrationMethods.EmailAndPassword,
        };
        user._domainEvents.Add(new AccountRegistered(id, method, now));
        return user;
    }

    // An account of the legacy iPath, as the import writes it in bulk: no events (one audit entry per run instead), and
    // the normalized names and stamps are set by the import, which bypasses UserManager.
    public static User Import(
        Guid id,
        string userName,
        string email,
        bool emailConfirmed,
        AccountStatus status,
        string? banReason,
        string? legacyPasswordHash,
        DateTimeOffset now) =>
        new(id, userName, email)
        {
            EmailConfirmed = emailConfirmed,
            Status = status,
            BanReason = banReason,
            LegacyPasswordHash = legacyPasswordHash,
            ImportedOn = now,
            LockoutEnabled = true,
            MustAcceptTerms = true,
        };

    // The legacy import's in-place refresh of an imported account that nobody took over or protected (I1). The status is
    // only ever tightened (Active < Disabled < Banned), so a ban or disable made here survives; lockout and roles are not
    // touched. The security stamp rotates when the status, the address or the user name changes. No events: the import
    // records one audit entry per run.
    public LegacyRefresh RefreshFromLegacy(
        string userName,
        string normalizedUserName,
        string email,
        string normalizedEmail,
        bool emailConfirmed,
        AccountStatus legacyStatus,
        string? banReason,
        string? legacyPasswordHash)
    {
        var status = StatusAfterRefresh(Status, legacyStatus);
        var reason = status == Status && status != legacyStatus ? BanReason : status == AccountStatus.Banned ? banReason : null;
        var stamp = status != Status || normalizedEmail != NormalizedEmail || normalizedUserName != NormalizedUserName;
        var changed = stamp
            || userName != UserName
            || email != Email
            || emailConfirmed != EmailConfirmed
            || reason != BanReason
            || legacyPasswordHash != LegacyPasswordHash;
        if (changed)
        {
            UserName = userName;
            NormalizedUserName = normalizedUserName;
            Email = email;
            NormalizedEmail = normalizedEmail;
            EmailConfirmed = emailConfirmed;
            Status = status;
            BanReason = reason;
            LegacyPasswordHash = legacyPasswordHash;
        }

        if (stamp)
        {
            SecurityStamp = Guid.NewGuid().ToString();
        }

        return new LegacyRefresh(changed, status != legacyStatus);
    }

    // I1 fix round: an imported account whose legacy row is deleted or gone (and that nobody protected) can no longer be
    // claimed with the legacy password: tightened only (Active becomes Disabled, a ban stays), the wrapped legacy password
    // goes. Nothing is deleted. True when something changed; the security stamp rotates with the status.
    public bool DisableAsOrphanedImport()
    {
        var disable = Status == AccountStatus.Active;
        if (!disable && LegacyPasswordHash is null)
        {
            return false;
        }

        LegacyPasswordHash = null;
        if (disable)
        {
            Status = AccountStatus.Disabled;
            SecurityStamp = Guid.NewGuid().ToString();
        }

        return true;
    }

    public static AccountStatus StatusAfterRefresh(AccountStatus current, AccountStatus legacy) =>
        Severity(legacy) >= Severity(current) ? legacy : current;

    private static int Severity(AccountStatus status) => status switch
    {
        AccountStatus.Active => 0,
        AccountStatus.Disabled => 1,
        _ => 2,
    };

    // The one rule for "may this account be signed in", used at login and every time the cookie is revalidated.
    public Error? SignInRefusal() => Status switch
    {
        AccountStatus.Banned => AccountErrors.Banned,
        AccountStatus.Disabled => AccountErrors.Disabled,
        _ when !EmailConfirmed => AccountErrors.EmailNotConfirmed,
        _ => null,
    };

    public void ConfirmEmail(DateTimeOffset now)
    {
        if (EmailConfirmed)
        {
            return;
        }

        EmailConfirmed = true;
        KeepOnReimport |= ImportedOn is not null;
        _domainEvents.Add(new AccountConfirmed(Id, now));
    }

    public void Reactivate(DateTimeOffset now)
    {
        if (Status != AccountStatus.Disabled)
        {
            return;
        }

        Status = AccountStatus.Active;
        _domainEvents.Add(new AccountReactivated(Id, now));
    }

    // The hash itself is set by UserManager; this records that it happened. Any change but the operator's own reset
    // lifts the must-change flag (an admin's set from the UI included).
    public void PasswordWasChanged(PasswordChangeKind kind, DateTimeOffset now, string? via = null, string? @operator = null)
    {
        MustChangePassword = kind == PasswordChangeKind.ServerCliReset;
        if (kind is PasswordChangeKind.ServerCliReset or PasswordChangeKind.AdminSet)
        {
            ChangedByAdmin();
        }

        _domainEvents.Add(new PasswordChanged(Id, kind, now, via, @operator));
    }

    public void LoginWasLinked(string provider, DateTimeOffset now) =>
        _domainEvents.Add(new ExternalLoginLinked(Id, provider, now));

    // The owner proved themselves (Method: the legacy password, Google, a reset link). The wrapped legacy password goes;
    // the legacy login row stays as the reference to the old user id.
    public void TakeOver(string method, DateTimeOffset now)
    {
        LegacyPasswordHash = null;
        if (!AwaitsTakeover)
        {
            return;
        }

        TakenOverOn = now;
        _domainEvents.Add(new LegacyAccountTakenOver(Id, method, now));
    }

    // The takeover window has passed without the owner: the wrapped legacy password goes, and an active account is
    // disabled, so only a reactivation link ("forgot password") brings it back. A banned account stays banned.
    public void ExpireTakeover(DateTimeOffset now)
    {
        var disable = Status == AccountStatus.Active;
        if (!AwaitsTakeover || (!disable && LegacyPasswordHash is null))
        {
            return;
        }

        LegacyPasswordHash = null;
        if (disable)
        {
            Status = AccountStatus.Disabled;
        }

        _domainEvents.Add(new LegacyTakeoverExpired(Id, disable, now));
    }

    public bool IsLockedByAdmin => LockoutEnd >= AdminLockEnd;

    // The one rule for "may this account act now", for the authorizer and for every guard that counts who can still act
    // (the last-admin guard). Beyond the sign-in rule: not locked by an admin, and taken over if it was imported (an
    // account that awaits its owner has no session yet). Identity's own short lockout (wrong passwords, which anyone can
    // cause) does not count: it does not end a running session.
    public Error? ActRefusal() =>
        SignInRefusal()
        ?? (IsLockedByAdmin ? AccountErrors.LockedByAdmin
            : AwaitsTakeover ? AccountErrors.NotSignedIn
            : null);

    public bool CanAct => ActRefusal() is null;

    // CanAct as a query condition, for lists that offer only accounts a Save would accept (candidate search). Keep in step with
    // ActRefusal.
    public static readonly System.Linq.Expressions.Expression<Func<User, bool>> CanActWhere = u =>
        u.Status == AccountStatus.Active
        && u.EmailConfirmed
        && !(u.LockoutEnd >= AdminLockEnd)
        && !(u.ImportedOn != null && u.TakenOverOn == null);

    // Every admin command calls this on the account it changes (A4 fix 6): a re-run of the import never undoes it.
    public void ChangedByAdmin() => KeepOnReimport |= ImportedOn is not null;

    // The role itself is added by UserManager; this records it. Via/Operator: see RoleGranted.
    public void RoleWasGranted(string role, DateTimeOffset now, string? via = null, string? @operator = null)
    {
        ChangedByAdmin();
        _domainEvents.Add(new RoleGranted(Id, role, via, @operator, now));
    }

    public void AdminWasCreatedWithForce(int existingAdmins, string via, string @operator, DateTimeOffset now) =>
        _domainEvents.Add(new AdminCreatedWithForce(Id, existingAdmins, via, @operator, now));

    public void RoleWasRevoked(string role, DateTimeOffset now)
    {
        ChangedByAdmin();
        _domainEvents.Add(new RoleRevoked(Id, role, now));
    }

    // Banning a banned account changes only its reason. The caller also renews the security stamp; the session ends at
    // the next cookie revalidation (SignInRefusal), every sign-in path refuses it, and the authorizer refuses every
    // request before that.
    public void Ban(string? reason, DateTimeOffset now)
    {
        if (Status == AccountStatus.Banned && BanReason == reason)
        {
            return;
        }

        ChangedByAdmin();
        _domainEvents.Add(new AccountBanned(Id, reason, BanReason, Status, now));
        Status = AccountStatus.Banned;
        BanReason = reason;
    }

    // Back to Active; whatever the account still lacks (a confirmed address) is asked for at the next sign-in.
    public void Unban(string? reason, DateTimeOffset now, string? via = null, string? @operator = null)
    {
        if (Status != AccountStatus.Banned)
        {
            return;
        }

        ChangedByAdmin();
        _domainEvents.Add(new AccountUnbanned(Id, reason, BanReason, now, via, @operator));
        Status = AccountStatus.Active;
        BanReason = null;
    }

    // The caller also renews the security stamp, so a running session ends at the next revalidation.
    public void LockByAdmin(DateTimeOffset now)
    {
        if (IsLockedByAdmin)
        {
            return;
        }

        ChangedByAdmin();
        LockoutEnabled = true;
        LockoutEnd = AdminLockEnd;
        _domainEvents.Add(new AccountLocked(Id, now));
    }

    // Lifts an admin lock and Identity's own lockout and failed-login count (A3: anyone can lock anyone by guessing).
    public void UnlockByAdmin(DateTimeOffset now, string? via = null, string? @operator = null)
    {
        if (LockoutEnd is null && AccessFailedCount == 0)
        {
            return;
        }

        ChangedByAdmin();
        _domainEvents.Add(new AccountUnlocked(Id, IsLockedByAdmin, now, via, @operator));
        LockoutEnd = null;
        AccessFailedCount = 0;
    }

    // UserManager sets the name and the address (and their normalized forms and the stamp); these record it.
    public void UserNameWasChanged(string oldUserName, DateTimeOffset now)
    {
        ChangedByAdmin();
        _domainEvents.Add(new UserNameChanged(Id, oldUserName, UserName!, now));
    }

    public void EmailWasChanged(string? oldEmail, DateTimeOffset now)
    {
        ChangedByAdmin();
        AlertsSuspendedOn = null;
        _domainEvents.Add(new EmailChanged(Id, oldEmail, Email!, now));
    }

    public void EmailChangeWasRequested(DateTimeOffset now) => _domainEvents.Add(new EmailChangeRequested(Id, now));

    public void ReactivationWasStarted(string? oldEmail, DateTimeOffset now)
    {
        ChangedByAdmin();
        _domainEvents.Add(new ReactivationStarted(Id, oldEmail, Email!, now));
    }

    // The acceptance record itself (TermsAcceptance) carries the audit event.
    public void GeneralTermsWereAccepted() => MustAcceptTerms = false;

    // A grant of an application changes no field of the account, but it was decided on the account's status: a new
    // concurrency stamp makes a ban or lock saved meanwhile conflict with the grant, so the grant is decided again.
    public void ApplicationWasGranted() => ConcurrencyStamp = Guid.NewGuid().ToString();

    // A corrected address ends a suspension that the old one earned; no event of its own (the address change is the audit entry).
    public void AlertsAreRestoredByNewAddress() => AlertsSuspendedOn = null;

    public bool SuspendAlerts(string code, DateTimeOffset now)
    {
        if (AlertsSuspendedOn is not null)
        {
            return false;
        }

        AlertsSuspendedOn = now;
        _domainEvents.Add(new AlertsSuspended(Id, code, now));
        return true;
    }

    public bool RestoreAlerts(DateTimeOffset now)
    {
        if (AlertsSuspendedOn is null)
        {
            return false;
        }

        ChangedByAdmin();
        AlertsSuspendedOn = null;
        _domainEvents.Add(new AlertsRestored(Id, now));
        return true;
    }

    public void ClearDomainEvents() => _domainEvents.Clear();
}

// StatusNotRelaxed: the legacy row asked for a milder status than the account has here, which was kept.
public readonly record struct LegacyRefresh(bool Changed, bool StatusNotRelaxed);
