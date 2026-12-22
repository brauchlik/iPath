using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Devices;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Application.Accounts;

// ADMIN2FA1: authenticator-app codes for system admins; one verified code per session unlocks the sensitive admin functions (docs/design/admin-2fa.md).

// The secret as stored: ASP.NET Core data protection (the same key ring as the mail password), so the column alone is not the secret.
public interface ITotpSecretProtector
{
    string Protect(string secret);

    string Unprotect(string protectedSecret);
}

// Which cookie sessions have shown a code. In memory (one process, ADR 0001): a restart asks every admin for one more code. The mark is bound to
// the session id, the account's current set-up and the account's security stamp when it was made, so a password change, a ban or a lock, a new set-up
// or switching 2FA off ends it, and it is never older than MaxAge.
public interface ITwoFactorSessions
{
    TimeSpan MaxAge { get; }

    void Mark(string sessionId, Guid userId, Guid enrolmentId, string stamp, DateTimeOffset now);

    // When the session was verified; null when it was not, or the mark does not match (any more).
    DateTimeOffset? VerifiedAt(string sessionId, Guid userId, Guid enrolmentId, string stamp, DateTimeOffset now);

    void End(string sessionId);

    void EndAllOf(Guid userId);
}

// Wrong codes per account (the same sliding count as the API token failures).
public interface ITwoFactorThrottle
{
    int Limit { get; }

    TimeSpan? RetryAfter(Guid userId);

    // The count of failures in the window after this one.
    int RecordFailure(Guid userId);
}

// The one guard every sensitive handler calls, right after its authorizer and before it changes anything.
public interface IAdminStepUp
{
    Task<Result<Unit, Error>> RequireAsync(Actor actor, CancellationToken ct);
}

public sealed record TwoFactorChangedMail(string UserName, bool Enabled) : IMailModel
{
    public static string TemplateName => "TwoFactorChanged";
}

// A singleton that reads in a scope of its own, so every handler gets the same constructor-injected service (Wolverine's generated code would otherwise
// build a scoped one inline), and a host can stand in another one (the test host's pass-through) without changing that code.
public sealed class AdminStepUp(IServiceScopeFactory scopes) : IAdminStepUp
{
    public async Task<Result<Unit, Error>> RequireAsync(Actor actor, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var state = await scope.ServiceProvider.GetRequiredService<TwoFactorSessionReader>().ReadAsync(actor.UserId, ct);
        return !state.Enabled ? TwoFactorErrors.Required : state.VerifiedAt is null ? TwoFactorErrors.StepUpRequired : Unit.Value;
    }
}

public readonly record struct TwoFactorSessionState(bool Enabled, DateTimeOffset? VerifiedAt);

// What this request's session has shown: is 2FA on, and when did this session show a code (null: not, or the mark no longer matches).
public sealed class TwoFactorSessionReader(
    ICurrentUser currentUser,
    IAppDbContext db,
    UserManager<User> users,
    ITwoFactorSessions sessions,
    IOperationClock clock)
{
    public async Task<TwoFactorSessionState> ReadAsync(Guid userId, CancellationToken ct)
    {
        var row = await db.UserTwoFactors.AsNoTracking().SingleOrDefaultAsync(r => r.Id == userId, ct);
        if (row is not { IsEnabled: true })
        {
            return new(false, null);
        }

        // A bearer request (device token, API token) is never a verified session.
        if (currentUser.SessionId is not { } sessionId || currentUser.DeviceId is not null || currentUser.ApiTokenId is not null)
        {
            return new(true, null);
        }

        var user = await users.FindByIdAsync(userId.ToString());
        return new(true, user?.SecurityStamp is { } stamp ? sessions.VerifiedAt(sessionId, userId, row.EnrolmentId, stamp, clock.UtcNow) : null);
    }
}

// The shared code check: a code from the app (single-use) or a recovery code (consumed), behind the failure throttle. null: accepted, the row is changed
// (the caller's commit saves it). A refusal is an outcome, not a failed Result, so the audit of a block and the used code are saved.
public sealed class TwoFactorChecker(ITotpSecretProtector protector, ITwoFactorThrottle throttle)
{
    // A passwordless account (Google/OIDC only) re-authenticates through a fresh external sign-in of this cookie session.
    public static readonly TimeSpan PasswordlessReauthMaxAge = TimeSpan.FromMinutes(10);

    public (Error? Refusal, long? Step) Check(UserTwoFactor row, string? input, DateTimeOffset now, bool pending = false)
    {
        if (!pending && !row.IsEnabled)
        {
            return (TwoFactorErrors.Required, null);
        }

        if (throttle.RetryAfter(row.Id) is { } wait)
        {
            return (TwoFactorErrors.Throttled with { Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = (int)Math.Ceiling(wait.TotalSeconds) } }, null);
        }

        var compact = new string((input ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        if (compact.Length == Totp.Digits && compact.All(char.IsAsciiDigit))
        {
            var secret = pending ? row.PendingSecret : row.ProtectedSecret;
            if (secret is not null && Totp.Match(protector.Unprotect(secret), compact, now, pending ? 0 : row.LastUsedStep) is { } step)
            {
                if (!pending)
                {
                    row.UseStep(step);
                }

                return (null, step);
            }
        }
        else if (!pending && compact.Length == UserTwoFactor.RecoveryCodeLength && row.TryUseRecoveryCode(UserTwoFactor.NormalizeRecoveryCode(compact), now))
        {
            return (null, null);
        }

        if (throttle.RecordFailure(row.Id) == throttle.Limit)
        {
            row.WasBlocked(now);
        }

        return (TwoFactorErrors.CodeInvalid, null);
    }

    // The re-authentication of the profile: the current password (a wrong one counts towards the lockout, as for a password change).
    // An account without a local password re-authenticates through a recent Google/OIDC sign-in on this session instead.
    public static async Task<Error?> CheckReauthenticationAsync(UserManager<User> users, User user, string? password, ICurrentUser currentUser, DateTimeOffset now)
    {
        if (user.PasswordHash is null)
        {
            return currentUser.SessionId is not null
                && currentUser.SessionSignInMethod is LoginProviders.Google or LoginProviders.Oidc
                && currentUser.SessionSignedInAt is { } signedInAt
                && signedInAt <= now
                && now - signedInAt <= PasswordlessReauthMaxAge
                    ? null
                    : TwoFactorErrors.RecentSignInRequired;
        }

        if (await users.IsLockedOutAsync(user))
        {
            return AccountErrors.LockedOut;
        }

        if (await users.CheckPasswordAsync(user, password ?? string.Empty))
        {
            (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");
            return null;
        }

        (await users.AccessFailedAsync(user)).ThrowIfFailed("Counting the failed password check");
        return AccountErrors.PasswordMismatch;
    }
}

// An outcome carries a refusal that must still save what the handler changed (the failed-code audit, the used recovery code).
public sealed record TwoFactorOutcome<T>(T? Value, Error? Refusal)
{
    public static TwoFactorOutcome<T> Done(T value) => new(value, null);

    public static TwoFactorOutcome<T> Refused(Error refusal) => new(default, refusal);
}

public sealed record TwoFactorStatusDto(bool Enabled, DateTimeOffset? EnabledOn, int RecoveryCodesLeft, bool SetupPending, bool Verified, DateTimeOffset? VerifiedUntil);

public sealed record TwoFactorSetupDto(string Secret, string Uri, DateTimeOffset ExpiresOn);

public sealed record RecoveryCodesDto(IReadOnlyList<string> RecoveryCodes);

public sealed record TwoFactorVerifiedDto(DateTimeOffset VerifiedUntil);

// R34: the name the authenticator app lists the account under. "iPath (<environment name>)" when App:EnvironmentName is set (ENV1), else "iPath", so
// several installations do not show up as one entry. Used for the label prefix and the issuer parameter of the otpauth address alike.
public sealed record TwoFactorIssuer(string Name)
{
    public const string Default = "iPath";

    public static TwoFactorIssuer From(string? environmentName) =>
        new(EnvironmentLabel.From(environmentName) is { } label ? $"{Default} ({label})" : Default);
}

public sealed record GetTwoFactorStatus : IQuery<Result<TwoFactorStatusDto, Error>>;

public static class GetTwoFactorStatusHandler
{
    public static async Task<Result<TwoFactorStatusDto, Error>> Handle(
        GetTwoFactorStatus query,
        IAuthorizer authorizer,
        IAppDbContext db,
        TwoFactorSessionReader reader,
        ITwoFactorSessions sessions,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.UserTwoFactors.AsNoTracking().SingleOrDefaultAsync(r => r.Id == actor.Value.UserId, ct);
        var verified = (await reader.ReadAsync(actor.Value.UserId, ct)).VerifiedAt;
        return new TwoFactorStatusDto(
            row?.IsEnabled == true,
            row?.EnabledOn,
            row?.IsEnabled == true ? row.RecoveryCodesLeft : 0,
            row?.HasPending(clock.UtcNow) == true,
            verified is not null,
            verified?.Add(sessions.MaxAge));
    }
}

// Starts a set-up (or, when already on, a new one): re-authentication (the current password, or a recent external sign-in for a passwordless account)
// and, when on, a code. The secret is returned once, here; the pending secret is stored protected and a confirmation turns it on.
public sealed record StartTwoFactorSetup(string? Password, string? Code)
{
    public override string ToString() => nameof(StartTwoFactorSetup);
}

public static class StartTwoFactorSetupHandler
{
    public static async Task<Result<TwoFactorOutcome<TwoFactorSetupDto>, Error>> Handle(
        StartTwoFactorSetup command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ITotpSecretProtector protector,
        TwoFactorChecker checker,
        TwoFactorIssuer issuer,
        IOperationClock clock,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        if (await TwoFactorChecker.CheckReauthenticationAsync(users, user, command.Password, currentUser, clock.UtcNow) is { } reauthRefusal)
        {
            return TwoFactorOutcome<TwoFactorSetupDto>.Refused(reauthRefusal);
        }

        var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == user.Id, ct);
        if (row is { IsEnabled: true } && checker.Check(row, command.Code, clock.UtcNow).Refusal is { } codeRefusal)
        {
            return TwoFactorOutcome<TwoFactorSetupDto>.Refused(codeRefusal);
        }

        if (row is null)
        {
            row = UserTwoFactor.Create(user.Id);
            db.UserTwoFactors.Add(row);
        }

        var secret = Totp.NewSecret();
        row.StartSetup(protector.Protect(secret), clock.UtcNow);
        return TwoFactorOutcome<TwoFactorSetupDto>.Done(new TwoFactorSetupDto(
            secret,
            Totp.Uri(issuer.Name, user.UserName!, secret),
            clock.UtcNow.AddMinutes(UserTwoFactor.PendingMinutes)));
    }
}

// The first code of the new secret switches 2FA on. The recovery codes are returned once. The confirming session counts as verified.
public sealed record ConfirmTwoFactor(string? Code);

public static class ConfirmTwoFactorHandler
{
    public static async Task<Result<TwoFactorOutcome<RecoveryCodesDto>, Error>> Handle(
        ConfirmTwoFactor command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        ITwoFactorSessions sessions,
        ICurrentUser currentUser,
        TwoFactorChecker checker,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == actor.Value.UserId, ct);
        if (user is null || row is null || !row.HasPending(clock.UtcNow))
        {
            return TwoFactorErrors.NoSetupPending;
        }

        var (refusal, step) = checker.Check(row, command.Code, clock.UtcNow, pending: true);
        if (refusal is not null)
        {
            return TwoFactorOutcome<RecoveryCodesDto>.Refused(refusal);
        }

        var (codes, hashes) = UserTwoFactor.NewRecoveryCodes();
        row.Enable(step!.Value, hashes, clock.UtcNow);

        // An earlier set-up's verified sessions end; this one has just shown a code of the new secret.
        sessions.EndAllOf(user.Id);
        if (currentUser.SessionId is { } sessionId)
        {
            sessions.Mark(sessionId, user.Id, row.EnrolmentId, user.SecurityStamp!, clock.UtcNow);
        }

        mail.EnqueueValidated(user.Email, new TwoFactorChangedMail(user.UserName!, true));
        return TwoFactorOutcome<RecoveryCodesDto>.Done(new RecoveryCodesDto(codes));
    }
}

// The code once per session (or a recovery code): marks the current session verified.
public sealed record VerifyTwoFactor(string? Code);

public static class VerifyTwoFactorHandler
{
    public static async Task<Result<TwoFactorOutcome<TwoFactorVerifiedDto>, Error>> Handle(
        VerifyTwoFactor command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ITwoFactorSessions sessions,
        ICurrentUser currentUser,
        TwoFactorChecker checker,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == actor.Value.UserId, ct);
        if (row is not { IsEnabled: true })
        {
            return TwoFactorErrors.Required;
        }

        // A bearer request (device token, API token) is not a session that can be verified.
        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user is null || currentUser.SessionId is not { } sessionId || currentUser.DeviceId is not null || currentUser.ApiTokenId is not null)
        {
            return TwoFactorErrors.StepUpRequired;
        }

        var refusal = checker.Check(row, command.Code, clock.UtcNow).Refusal;
        if (refusal is not null)
        {
            return TwoFactorOutcome<TwoFactorVerifiedDto>.Refused(refusal);
        }

        sessions.Mark(sessionId, user.Id, row.EnrolmentId, user.SecurityStamp!, clock.UtcNow);
        return TwoFactorOutcome<TwoFactorVerifiedDto>.Done(new TwoFactorVerifiedDto(clock.UtcNow.Add(sessions.MaxAge)));
    }
}

// Switching off needs re-authentication (the password, or a recent external sign-in for a passwordless account) and a fresh code (a recovery code works too);
// the session mark alone is not enough.
public sealed record DisableTwoFactor(string? Password, string? Code)
{
    public override string ToString() => nameof(DisableTwoFactor);
}

public static class DisableTwoFactorHandler
{
    public static async Task<Result<TwoFactorOutcome<Unit>, Error>> Handle(
        DisableTwoFactor command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IMailQueue mail,
        ITwoFactorSessions sessions,
        TwoFactorChecker checker,
        IOperationClock clock,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == actor.Value.UserId, ct);
        if (user is null || row is not { IsEnabled: true })
        {
            return TwoFactorErrors.NotEnabled;
        }

        if (await TwoFactorChecker.CheckReauthenticationAsync(users, user, command.Password, currentUser, clock.UtcNow) is { } reauthRefusal)
        {
            return TwoFactorOutcome<Unit>.Refused(reauthRefusal);
        }

        if (checker.Check(row, command.Code, clock.UtcNow).Refusal is { } codeRefusal)
        {
            return TwoFactorOutcome<Unit>.Refused(codeRefusal);
        }

        row.Disable(clock.UtcNow);
        sessions.EndAllOf(user.Id);
        mail.EnqueueValidated(user.Email, new TwoFactorChangedMail(user.UserName!, false));
        return TwoFactorOutcome<Unit>.Done(Unit.Value);
    }
}

// Ten new recovery codes replace the old ones; needs a code.
public sealed record NewRecoveryCodes(string? Code);

public static class NewRecoveryCodesHandler
{
    public static async Task<Result<TwoFactorOutcome<RecoveryCodesDto>, Error>> Handle(
        NewRecoveryCodes command,
        IAuthorizer authorizer,
        IAppDbContext db,
        TwoFactorChecker checker,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageTwoFactor, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.UserTwoFactors.SingleOrDefaultAsync(r => r.Id == actor.Value.UserId, ct);
        if (row is not { IsEnabled: true })
        {
            return TwoFactorErrors.NotEnabled;
        }

        if (checker.Check(row, command.Code, clock.UtcNow).Refusal is { } refusal)
        {
            return TwoFactorOutcome<RecoveryCodesDto>.Refused(refusal);
        }

        var (codes, hashes) = UserTwoFactor.NewRecoveryCodes();
        row.ReplaceRecoveryCodes(hashes, clock.UtcNow);
        return TwoFactorOutcome<RecoveryCodesDto>.Done(new RecoveryCodesDto(codes));
    }
}
