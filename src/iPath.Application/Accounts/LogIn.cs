using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// Login by email or user name (A7), in two steps so the expensive hash never runs inside the account's turn: a turn
// that waited for another request's hash would tell, by its delay, that two identifiers name the same account.
// CheckLogin finds the account and verifies the password (no transaction, no turn). LogIn then decides and counts, in
// the account's turn, on the account read again. The endpoint only issues the cookie for a granted login.
public sealed record CheckLogin(string? Identifier, string? Password) : IQuery<LoginCheck>;

public enum LoginCredential
{
    None,
    Password,
    LegacyPassword,
}

// SecurityStamp: the stamp of the account when the password was verified, so LogIn can tell whether the password
// changed in between.
public sealed record LoginCheck(Guid? UserId, string? SecurityStamp, LoginCredential Matched);

public static class CheckLoginHandler
{
    // Every path pays for exactly one hash (the account's password, its wrapped legacy password, or a dummy), and both
    // lookups run on every non-blank identifier.
    public static async Task<LoginCheck> Handle(CheckLogin query, UserManager<User> users)
    {
        var user = await LoginIdentifier.FindAsync(users, query.Identifier);
        var matched = LogInHandler.Verify(users.PasswordHasher, user, query.Password ?? string.Empty);
        return new LoginCheck(user?.Id, user?.SecurityStamp, matched);
    }
}

// Only the login endpoint sends it, with what CheckLogin found for this account.
// Address (SIGNIN1): the network address the endpoint saw; the entry of a failed sign-in of this account is written here, in the transaction of the failed-count update.
public sealed record LogIn(Guid UserId, string? Password, string? CheckedStamp, LoginCredential Matched, string? Address = null);

public static class LoginIdentifier
{
    // The email wins: a user name with the shape of another account's address never signs in as that account. New user
    // names cannot contain "@", and no new or changed email may equal an existing user name (EmailRules), so only the
    // imported data can hold such a pair (the user import reports it). Both lookups run on every non-blank identifier,
    // whichever matches, so the work done does not tell which way in exists.
    public static async Task<User?> FindAsync(UserManager<User> users, string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return null;
        }

        var trimmed = identifier.Trim();
        var byEmail = await users.FindByEmailAsync(trimmed);
        var byName = await users.FindByNameAsync(trimmed);
        return byEmail ?? byName;
    }
}

// The legacy password of an imported account was right but breaks today's rules, or (D1) the password is one the
// operator set from the server's shell: no session. The proof allows setting a new password once, until it expires
// (CompleteLegacyPasswordChange). PasswordRules are the rules the new password must meet (the same list as
// GET /api/account/password-rules). Reason: why, for the page's wording.
public sealed record PasswordChangeRequired(Guid UserId, string Proof, IReadOnlyList<PasswordRuleDto> PasswordRules, PasswordChangeReason Reason);

public enum PasswordChangeReason
{
    LegacyPassword,
    PasswordReset,
}

// A refused login is an outcome, not a failure Result: a wrong password counts towards the lockout, and that count must
// be committed with the refusal. Likewise a legacy password that must be replaced: its proof is not a sign-in.
// SIGNIN1: Method (SignInMethods) says how a granted login got in; FailureReason (SignInFailureReasons) says why a refusal of a known account happened, for the
// event log only (null: no account behind it). The endpoint writes the entry.
public sealed record LoginOutcome(Guid? UserId, Error? Refusal, PasswordChangeRequired? ChangeRequired = null, string? Method = null, string? FailureReason = null)
{
    public static LoginOutcome Granted(Guid userId, string method = SignInMethods.Password) => new(userId, null, null, method);

    public static LoginOutcome Refused(Error refusal, string? reason = null) => new(null, refusal, null, null, reason);

    public static LoginOutcome MustChangePassword(PasswordChangeRequired change) => new(
        null,
        change.Reason == PasswordChangeReason.PasswordReset ? AccountErrors.PasswordResetChangeRequired : AccountErrors.PasswordChangeRequired,
        change);
}

public static class LogInHandler
{
    private static string? _dummyHash;

    // Wrong password, empty password and a locked account get the same answer as an unknown identifier (which the
    // endpoint refuses without coming here). The account's status is revealed only after the right password. After the
    // takeover window a legacy password is no credential any more, even before the daily cleanup has removed it.
    public static async Task<Result<LoginOutcome, Error>> Handle(
        LogIn command,
        UserManager<User> users,
        IProvenAccount provenAccount,
        ILegacyTakeoverWindow takeoverWindow,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var result = await DecideAsync(command, users, provenAccount, takeoverWindow, clock);

        // SIGNIN1: a refusal of a known account is one entry of the event log, committed with the failed count (same turn, same save), so the answer takes no
        // further round trip and a write that fails fails like the count would.
        if (result is { IsSuccess: true, Value.FailureReason: { } reason })
        {
            await SignInAudit.RecordFailureAsync(db, command.UserId, reason, command.Address, clock.UtcNow, ct);
        }

        return result;
    }

    private static async Task<Result<LoginOutcome, Error>> DecideAsync(
        LogIn command,
        UserManager<User> users,
        IProvenAccount provenAccount,
        ILegacyTakeoverWindow takeoverWindow,
        IOperationClock clock)
    {
        var password = command.Password ?? string.Empty;
        var user = await users.FindByIdAsync(command.UserId.ToString());
        if (user is null)
        {
            return LoginOutcome.Refused(AccountErrors.InvalidCredentials);
        }

        // The password changed between the check and this turn (rare): the check no longer counts.
        var matched = string.Equals(user.SecurityStamp, command.CheckedStamp, StringComparison.Ordinal)
            ? command.Matched
            : Verify(users.PasswordHasher, user, password);
        if (matched == LoginCredential.LegacyPassword && !takeoverWindow.IsOpen(clock.UtcNow))
        {
            matched = LoginCredential.None;
        }

        if (await users.IsLockedOutAsync(user))
        {
            return LoginOutcome.Refused(AccountErrors.InvalidCredentials, user.IsLockedByAdmin ? SignInFailureReasons.LockedByAdmin : SignInFailureReasons.LockedOut);
        }

        if (password.Length == 0)
        {
            return LoginOutcome.Refused(AccountErrors.InvalidCredentials, SignInFailureReasons.WrongPassword);
        }

        if (matched == LoginCredential.None)
        {
            (await users.AccessFailedAsync(user)).ThrowIfFailed("Counting the failed login");
            return LoginOutcome.Refused(AccountErrors.InvalidCredentials, SignInFailureReasons.WrongPassword);
        }

        await ResetFailedCountAsync(users, user);
        if (matched == LoginCredential.LegacyPassword)
        {
            return await TakeOverAsync(users, user, password, provenAccount, clock);
        }

        if (user.SignInRefusal() is { } refusal)
        {
            return LoginOutcome.Refused(refusal, SignInFailureReasons.Of(refusal));
        }

        return user.MustChangePassword
            ? LoginOutcome.MustChangePassword(await ProofAsync(users, user, PasswordChangeReason.PasswordReset))
            : LoginOutcome.Granted(user.Id);
    }

    private static async Task<PasswordChangeRequired> ProofAsync(UserManager<User> users, User user, PasswordChangeReason reason)
    {
        var proof = await users.GenerateUserTokenAsync(user, LegacyPassword.TokenProvider, LegacyPassword.TokenPurpose);
        return new PasswordChangeRequired(user.Id, proof, PasswordRuleSet.From(users.Options.Password), reason);
    }

    public static LoginCredential Verify(IPasswordHasher<User> hasher, User? user, string password)
    {
        if (user?.PasswordHash is { } hash)
        {
            return hasher.VerifyHashedPassword(user, hash, password) != PasswordVerificationResult.Failed ? LoginCredential.Password : LoginCredential.None;
        }

        if (user?.LegacyPasswordHash is not null)
        {
            return LegacyPassword.Matches(hasher, user, password) ? LoginCredential.LegacyPassword : LoginCredential.None;
        }

        _ = hasher.VerifyHashedPassword(user!, DummyHash(hasher), password);
        return LoginCredential.None;
    }

    // First login of an imported account with its legacy password. A blocked account is refused like any other and
    // keeps its legacy password; otherwise a password that meets the rules becomes the Identity password at once, and a
    // weak one earns only the proof to replace it.
    private static async Task<LoginOutcome> TakeOverAsync(
        UserManager<User> users,
        User user,
        string password,
        IProvenAccount provenAccount,
        IOperationClock clock)
    {
        if (user.SignInRefusal() is { } refusal)
        {
            return LoginOutcome.Refused(refusal, SignInFailureReasons.Of(refusal));
        }

        var broken = await PasswordRules.BrokenAsync(users, user, password);
        if (broken.Count > 0)
        {
            return LoginOutcome.MustChangePassword(await ProofAsync(users, user, PasswordChangeReason.LegacyPassword));
        }

        provenAccount.Prove(user.Id);
        (await users.AddPasswordAsync(user, password)).ThrowIfFailed("Taking over the legacy password");
        user.TakeOver(TakeoverMethods.LegacyPassword, clock.UtcNow);
        return LoginOutcome.Granted(user.Id, SignInMethods.LegacyPassword);
    }

    private static async Task ResetFailedCountAsync(UserManager<User> users, User user)
    {
        if (await users.GetAccessFailedCountAsync(user) > 0)
        {
            (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");
        }
    }

    private static string DummyHash(IPasswordHasher<User> hasher) =>
        _dummyHash ??= hasher.HashPassword(null!, Guid.NewGuid().ToString());
}

// The second step after PasswordChangeRequired: the proof and a new password that meets the rules. For a legacy
// password, the new password replaces it (deleted) and the account counts as taken over; for a password the operator
// set (D1), the new one replaces that, and the must-change flag goes.
public sealed record CompleteLegacyPasswordChange(Guid UserId, string? Proof, string? NewPassword);

public static class CompleteLegacyPasswordChangeHandler
{
    public static async Task<Result<Guid, Error>> Handle(
        CompleteLegacyPasswordChange command,
        UserManager<User> users,
        IProvenAccount provenAccount,
        IMailQueue mail,
        ILegacyTakeoverWindow takeoverWindow,
        IOperationClock clock)
    {
        if (string.IsNullOrEmpty(command.Proof))
        {
            return AccountErrors.InvalidToken;
        }

        if (string.IsNullOrEmpty(command.NewPassword))
        {
            return AccountErrors.PasswordRequired;
        }

        // The proof is single-use twice over: setting the password rotates the security stamp the proof carries, and
        // deletes the legacy password (or lifts the must-change flag) it was issued for.
        var user = await users.FindByIdAsync(command.UserId.ToString());
        var reset = user is { MustChangePassword: true, PasswordHash: not null };
        if (user is null
            || (!reset && (user.LegacyPasswordHash is null || !takeoverWindow.IsOpen(clock.UtcNow)))
            || user.Status == AccountStatus.Banned
            || user.IsLockedByAdmin
            || !await users.VerifyUserTokenAsync(user, LegacyPassword.TokenProvider, LegacyPassword.TokenPurpose, command.Proof))
        {
            return AccountErrors.InvalidToken;
        }

        if (user.SignInRefusal() is { } refusal)
        {
            return refusal;
        }

        var broken = await PasswordRules.BrokenAsync(users, user, command.NewPassword);
        if (broken.Count > 0)
        {
            return AccountErrors.WeakPassword(broken);
        }

        if (reset && users.PasswordHasher.VerifyHashedPassword(user, user.PasswordHash!, command.NewPassword) != PasswordVerificationResult.Failed)
        {
            return AccountErrors.PasswordUnchanged;
        }

        provenAccount.Prove(user.Id);
        var kind = reset ? PasswordChangeKind.ReplacedAfterReset : PasswordChangeKind.ReplacedLegacy;
        if (reset)
        {
            (await users.RemovePasswordAsync(user)).ThrowIfFailed("Removing the password the operator set");
        }

        (await users.AddPasswordAsync(user, command.NewPassword)).ThrowIfFailed("Replacing the password");
        user.TakeOver(reset ? TakeoverMethods.PasswordReset : TakeoverMethods.ReplacedLegacyPassword, clock.UtcNow);
        user.PasswordWasChanged(kind, clock.UtcNow);

        // An imported address the mail queue refuses gets no mail; the change itself stands.
        _ = mail.Enqueue(user.Email, new PasswordChangedMail(user.UserName!, kind));
        return user.Id;
    }
}
