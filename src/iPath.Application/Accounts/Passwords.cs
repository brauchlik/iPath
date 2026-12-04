using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Application.UploadLinks;
using iPath.Domain.UploadLinks;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// "Forgot password" (rule table in the R31 report (project archive)). The answer is the same for every address; a mail is queued only
// for an account that can use it. An imported account without a password gets a link that sets one, a disabled account a link
// that reactivates it. Not mailed: unknown, banned, locked by an admin (the admin's unlock comes first), and an account without a local password that was not
// imported (Google only).
public sealed record RequestPasswordReset(string? Email);

public static class RequestPasswordResetHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RequestPasswordReset command,
        UserManager<User> users,
        IMailQueue mail,
        IAppDbContext db,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(command.Email);
        if (email.IsFailure)
        {
            return email.Error;
        }

        var user = await users.FindByEmailAsync(email.Value);
        if (user is null
            || !WantsResetMail(user)
            || !await ResetMailGap.AllowsAsync(db, user.Email!, clock.UtcNow, ct)
            || !await ResetMailGap.WithinHourlyCapAsync(db, user.Email!, clock.UtcNow, ct))
        {
            return Unit.Value;
        }

        var kind = user.Status == AccountStatus.Disabled ? PasswordLinkKind.Reactivate
            : user.PasswordHash is null ? PasswordLinkKind.SetPassword
            : PasswordLinkKind.Reset;
        var token = await users.GeneratePasswordResetTokenAsync(user);

        // An address the mail queue refuses (possible for an imported account) gets no mail; the answer stays the same.
        _ = mail.Enqueue(user.Email, new PasswordLinkMail(user.UserName!, settings.ResetPasswordLink(user.Id, token), kind));
        return Unit.Value;
    }

    private static bool WantsResetMail(User user) =>
        user.Status != AccountStatus.Banned
        && !user.IsLockedByAdmin
        && (user.PasswordHash is not null || user.ImportedOn is not null);
}

public sealed record ResetPassword(Guid UserId, string? Token, string? NewPassword);

public static class ResetPasswordHandler
{
    // The link was mailed to the account's address, so following it also proves the address and lifts a lockout.
    public static async Task<Result<Unit, Error>> Handle(
        ResetPassword command,
        UserManager<User> users,
        IMailQueue mail,
        IProvenAccount provenAccount,
        IOperationClock clock,
        IAppDbContext db,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(command.Token))
        {
            return AccountErrors.InvalidToken;
        }

        if (string.IsNullOrEmpty(command.NewPassword))
        {
            return AccountErrors.PasswordRequired;
        }

        var user = await users.FindByIdAsync(command.UserId.ToString());
        if (user is null || user.Status == AccountStatus.Banned)
        {
            return AccountErrors.InvalidToken;
        }

        var kind = user.PasswordHash is null ? PasswordChangeKind.Set : PasswordChangeKind.Reset;

        // Checks the token, then the password rules, before it changes anything.
        var reset = await users.ResetPasswordAsync(user, command.Token, command.NewPassword);
        if (!reset.Succeeded)
        {
            return IdentityErrors.ToError(reset);
        }

        provenAccount.Prove(user.Id);
        user.Reactivate(clock.UtcNow);
        user.TakeOver(TakeoverMethods.PasswordReset, clock.UtcNow);
        user.ConfirmEmail(clock.UtcNow);
        user.PasswordWasChanged(kind, clock.UtcNow);
        await DeviceRemoval.RemoveAllAsync(db, user.Id, clock.UtcNow, ct);
        await ApiTokenRevocation.RevokeAllAsync(db, user.Id, ApiTokenRevokeReasons.Recovery, ApiTokenRevokeReasons.Recovery, ActingUser.System, clock.UtcNow, ct);
        await UploadLinkRevocation.RevokeCreatedByAsync(db, user.Id, UploadLinkRevokeReasons.Recovery, ActingUser.System, clock.UtcNow, ct);
        (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");

        // Identity's lockout is lifted by the proven address; an admin's lock only by an admin.
        if (!user.IsLockedByAdmin)
        {
            (await users.SetLockoutEndDateAsync(user, null)).ThrowIfFailed("Lifting the lockout");
        }

        mail.EnqueueValidated(user.Email, new PasswordChangedMail(user.UserName!, kind));
        return Unit.Value;
    }
}

public sealed record ChangePassword(string? CurrentPassword, string? NewPassword);

// A wrong current password is an outcome, not a failure Result: it counts towards the lockout, like a wrong login.
public sealed record PasswordChangeOutcome(Guid? UserId, Error? Refusal);

public static class ChangePasswordHandler
{
    public static async Task<Result<PasswordChangeOutcome, Error>> Handle(
        ChangePassword command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IMailQueue mail,
        IOperationClock clock,
        CancellationToken ct)
    {
        // A cookie is revalidated only every few minutes; a ban or an admin lock in between already counts here.
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.FindByIdAsync(actor.Value.UserId.ToString());
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        // No stored password (a Google-only account): there is nothing to compare, and a "wrong" try would count towards a lockout.
        if (!await users.HasPasswordAsync(user))
        {
            return AccountErrors.NoPassword;
        }

        if (string.IsNullOrEmpty(command.NewPassword))
        {
            return AccountErrors.PasswordRequired;
        }

        var broken = await PasswordRules.BrokenAsync(users, user, command.NewPassword);
        if (broken.Count > 0)
        {
            return AccountErrors.WeakPassword(broken);
        }

        if (await users.IsLockedOutAsync(user))
        {
            return AccountErrors.LockedOut;
        }

        if (!await users.CheckPasswordAsync(user, command.CurrentPassword ?? string.Empty))
        {
            (await users.AccessFailedAsync(user)).ThrowIfFailed("Counting the failed password check");
            return new PasswordChangeOutcome(null, AccountErrors.PasswordMismatch);
        }

        (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");
        (await users.ChangePasswordAsync(user, command.CurrentPassword!, command.NewPassword)).ThrowIfFailed("Changing the password");
        user.PasswordWasChanged(PasswordChangeKind.Changed, clock.UtcNow);
        mail.EnqueueValidated(user.Email, new PasswordChangedMail(user.UserName!, PasswordChangeKind.Changed));
        return new PasswordChangeOutcome(user.Id, null);
    }
}
