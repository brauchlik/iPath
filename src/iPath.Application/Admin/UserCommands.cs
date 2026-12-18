using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Application.UploadLinks;
using iPath.Domain.UploadLinks;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

// The system admin's commands on an account (Q28). Each asks the authorizer first, then validates, then changes the
// account; every change marks an imported account to be kept by a re-run of the import (User.ChangedByAdmin).
public sealed record LockUser(Guid UserId);

public static class LockUserHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        LockUser command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var user = target.Value;
        if (await AdminGuard.IsLastActiveAdminAsync(users, user))
        {
            return AccountErrors.LastAdmin;
        }

        if (user.IsLockedByAdmin)
        {
            return Unit.Value;
        }

        user.LockByAdmin(clock.UtcNow);
        (await users.UpdateSecurityStampAsync(user)).ThrowIfFailed("Ending the sessions of the locked account");

        // TOKEN2: a key that acts as a locked account ends with the lock (an unlock does not bring it back).
        await ApiTokenRevocation.RevokeAllAsync(db, user.Id, ApiTokenRevokeReasons.SubjectDisabled, ApiTokenRevokeReasons.CreatorDisabled, currentUser.UserId, clock.UtcNow, ct);
        await UploadLinkRevocation.RevokeCreatedByAsync(db, user.Id, UploadLinkRevokeReasons.CreatorDisabled, currentUser.UserId, clock.UtcNow, ct);
        return Unit.Value;
    }
}

public sealed record UnlockUser(Guid UserId);

public static class UnlockUserHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        UnlockUser command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        target.Value.UnlockByAdmin(clock.UtcNow);
        return Unit.Value;
    }
}

// Role: Admin, Developer or QuestionnaireAdmin; the User role every account has is not managed here.
public sealed record GrantRole(Guid UserId, string? Role);

public static class GrantRoleHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        GrantRole command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        UserManager<User> users,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        // ADMIN2FA1: appointing a system admin is a sensitive function (the Developer role is not; QROLE1: nor is QuestionnaireAdmin, like Developer).
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct, AdminGuard.ManagedRole(command.Role) == Roles.Admin ? stepUp : null);
        if (target.IsFailure)
        {
            return target.Error;
        }

        if (AdminGuard.ManagedRole(command.Role) is not { } role)
        {
            return AccountErrors.UnknownRole;
        }

        var user = target.Value;
        if (await users.IsInRoleAsync(user, role))
        {
            return Unit.Value;
        }

        (await users.AddToRoleAsync(user, role)).ThrowIfFailed("Granting the role");
        user.RoleWasGranted(role, clock.UtcNow);

        // TOKEN2: a token never acts as a system admin other than its creator, so a key made for this account while it was an ordinary one ends.
        if (role == Roles.Admin)
        {
            await ApiTokenRevocation.RevokeMadeByOthersAsync(db, user.Id, ApiTokenRevokeReasons.SubjectNowAdmin, currentUser.UserId, clock.UtcNow, ct);
        }

        return Unit.Value;
    }
}

public sealed record RevokeRole(Guid UserId, string? Role);

public static class RevokeRoleHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RevokeRole command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        ITwoFactorSessions twoFactorSessions,
        UserManager<User> users,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct, AdminGuard.ManagedRole(command.Role) == Roles.Admin ? stepUp : null);
        if (target.IsFailure)
        {
            return target.Error;
        }

        if (AdminGuard.ManagedRole(command.Role) is not { } role)
        {
            return AccountErrors.UnknownRole;
        }

        var user = target.Value;
        if (!await users.IsInRoleAsync(user, role))
        {
            return Unit.Value;
        }

        if (role == Roles.Admin && await AdminGuard.IsLastActiveAdminAsync(users, user))
        {
            return AccountErrors.LastAdmin;
        }

        (await users.RemoveFromRoleAsync(user, role)).ThrowIfFailed("Revoking the role");
        user.RoleWasRevoked(role, clock.UtcNow);

        // An API token is an admin's credential (TOKEN1): it ends with the role, and a new grant does not bring it back. TOKEN2: so do the tokens the
        // admin made for other accounts.
        if (role == Roles.Admin)
        {
            await ApiTokenRevocation.RevokeAllAsync(db, user.Id, ApiTokenRevokeReasons.RoleRemoved, ApiTokenRevokeReasons.CreatorRoleRemoved, currentUser.UserId, clock.UtcNow, ct);

            // ADMIN2FA1: the verified sessions of the account end with the role; a later grant starts from a fresh code.
            twoFactorSessions.EndAllOf(user.Id);
        }

        // QROLE1: the questionnaire admin's code counts for that role only; an account that is still a system admin keeps its sessions.
        if (role == Roles.QuestionnaireAdmin && !await users.IsInRoleAsync(user, Roles.Admin))
        {
            twoFactorSessions.EndAllOf(user.Id);
        }

        return Unit.Value;
    }
}

// The rule for names chosen in iPath (A4); unique in every case. A user name is no credential (login is by email), so
// the security stamp is kept and the account's sessions go on (decision Q3); Identity's SetUserNameAsync would renew it.
public sealed record ChangeUserName(Guid UserId, string? UserName);

public static class ChangeUserNameHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ChangeUserName command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var userName = AccountRules.ValidUserName(command.UserName);
        if (userName.IsFailure)
        {
            return userName.Error;
        }

        var user = target.Value;
        var old = user.UserName!;
        if (string.Equals(old, userName.Value, StringComparison.Ordinal))
        {
            return Unit.Value;
        }

        if (await users.FindByNameAsync(userName.Value) is { } owner && owner.Id != user.Id)
        {
            return AccountErrors.UserNameTaken;
        }

        user.UserName = userName.Value;
        await users.UpdateNormalizedUserNameAsync(user);
        (await users.UpdateAsync(user)).ThrowIfFailed("Changing the user name");
        user.UserNameWasChanged(old, clock.UtcNow);
        return Unit.Value;
    }
}

// EMAIL3: an admin's own address is not changed here (it would be switched at once and lock the admin out until it is confirmed); the profile's Security page
// takes the current password, the code for a system admin, and keeps the old address until the new one is confirmed.
// Default (A5 brief): the new address is unconfirmed. A confirmation link goes to it and a short notice to the old one;
// until the link is used the account cannot sign in (Identity also renews the security stamp, which ends its sessions).
public sealed record ChangeEmail(Guid UserId, string? Email);

public static class ChangeEmailHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ChangeEmail command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        // EMAIL3 fix round: changing a person's address is as good as taking the account over (the reset mail goes to the new address), so it needs the
        // verified session of the admin like setting a password does, for every target.
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct, stepUp);
        if (target.IsFailure)
        {
            return target.Error;
        }

        if (command.UserId == currentUser.AccountId)
        {
            return AccountErrors.OwnEmailViaProfile;
        }

        var email = AccountRules.ValidEmail(command.Email?.Normalize(NormalizationForm.FormC));
        if (email.IsFailure)
        {
            return email.Error;
        }

        var user = target.Value;
        var old = user.Email;
        if (string.Equals(old, email.Value, StringComparison.Ordinal))
        {
            return Unit.Value;
        }

        if (await users.FindByEmailAsync(email.Value) is { } owner && owner.Id != user.Id)
        {
            return AccountErrors.EmailTaken;
        }

        if (await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value, user.Id))
        {
            return AccountErrors.EmailIsUserName;
        }

        // The new address is unconfirmed, so the account cannot act until its owner confirms it (and never, after a typo).
        if (await AdminGuard.IsLastActiveAdminAsync(users, user))
        {
            return AccountErrors.LastAdmin;
        }

        (await users.SetEmailAsync(user, email.Value)).ThrowIfFailed("Changing the email");
        user.EmailWasChanged(old, clock.UtcNow);
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        mail.EnqueueValidated(email.Value, new EmailChangedConfirmMail(user.UserName!, settings.ConfirmEmailLink(user.Id, token)));

        // An old address the mail queue refuses (possible for an imported account) gets no notice; the change stands.
        _ = mail.Enqueue(old, new EmailChangedNoticeMail(user.UserName!));
        return Unit.Value;
    }
}

// For a disabled (legacy) account whose old address is dead: the new address replaces it, and the reactivation link
// (A3/A4: "forgot password" on a disabled account) goes there. Using the link proves the address and re-enables it.
public sealed record ReactivateWithEmail(Guid UserId, string? Email);

public static class ReactivateWithEmailHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ReactivateWithEmail command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IMailQueue mail,
        AccountSettings settings,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var email = AccountRules.ValidEmail(command.Email?.Normalize(NormalizationForm.FormC));
        if (email.IsFailure)
        {
            return email.Error;
        }

        var user = target.Value;
        if (user.Status != AccountStatus.Disabled)
        {
            return AccountErrors.NotDisabled;
        }

        if (await users.FindByEmailAsync(email.Value) is { } owner && owner.Id != user.Id)
        {
            return AccountErrors.EmailTaken;
        }

        if (await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value, user.Id))
        {
            return AccountErrors.EmailIsUserName;
        }

        var old = user.Email;
        if (!string.Equals(old, email.Value, StringComparison.Ordinal))
        {
            (await users.SetEmailAsync(user, email.Value)).ThrowIfFailed("Changing the email");
        }

        user.ReactivationWasStarted(old, clock.UtcNow);
        if (!string.Equals(old, email.Value, StringComparison.Ordinal))
        {
            user.AlertsAreRestoredByNewAddress();
        }
        var token = await users.GeneratePasswordResetTokenAsync(user);
        mail.EnqueueValidated(
            email.Value,
            new PasswordLinkMail(user.UserName!, settings.ResetPasswordLink(user.Id, token), PasswordLinkKind.Reactivate));
        return Unit.Value;
    }
}

// Reason: optional (D1).
public sealed record BanUser(Guid UserId, string? Reason);

public static class BanUserHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        BanUser command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var reason = AccountRules.OptionalReason(command.Reason);
        if (reason.IsFailure)
        {
            return reason.Error;
        }

        var user = target.Value;
        if (await AdminGuard.IsLastActiveAdminAsync(users, user))
        {
            return AccountErrors.LastAdmin;
        }

        if (user.Status == AccountStatus.Banned && user.BanReason == reason.Value)
        {
            return Unit.Value;
        }

        user.Ban(reason.Value, clock.UtcNow);
        (await users.UpdateSecurityStampAsync(user)).ThrowIfFailed("Ending the sessions of the banned account");
        await ApiTokenRevocation.RevokeAllAsync(db, user.Id, ApiTokenRevokeReasons.SubjectDisabled, ApiTokenRevokeReasons.CreatorDisabled, currentUser.UserId, clock.UtcNow, ct);
        await UploadLinkRevocation.RevokeCreatedByAsync(db, user.Id, UploadLinkRevokeReasons.CreatorDisabled, currentUser.UserId, clock.UtcNow, ct);
        return Unit.Value;
    }
}

public sealed record UnbanUser(Guid UserId, string? Reason);

public static class UnbanUserHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        UnbanUser command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var reason = AccountRules.OptionalReason(command.Reason);
        if (reason.IsFailure)
        {
            return reason.Error;
        }

        target.Value.Unban(reason.Value, clock.UtcNow);
        return Unit.Value;
    }
}

// R32: a system admin sets the password of another account from the admin user page (rule table in the R32 report (project archive)).
// The password is a plain string in the command: it is never logged (the message payload is not), echoed, audited or mailed.
public sealed record SetUserPassword(Guid UserId, string? Password)
{
    public override string ToString() => $"{nameof(SetUserPassword)} {{ UserId = {UserId} }}";
}

public static class SetUserPasswordHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetUserPassword command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        UserManager<User> users,
        IMailQueue mail,
        IAppDbContext db,
        ICurrentUser currentUser,
        IOperationClock clock,
        CancellationToken ct)
    {
        // ADMIN2FA1: a sensitive function; the session must have shown a code.
        var target = await AdminTarget.FindAsync(authorizer, users, command.UserId, ct, stepUp);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var user = target.Value;
        if (await users.IsInRoleAsync(user, Roles.Admin))
        {
            return AccountErrors.AdminPasswordNotHere;
        }

        if (user.Status == AccountStatus.Banned)
        {
            return AccountErrors.PasswordSetBanned;
        }

        // PWSET1: refused unless the system setting allows it (off by default).
        var awaitsTakeover = user.AwaitsTakeover;
        if (awaitsTakeover)
        {
            var settings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
            if (settings?.AdminSetsImportedPasswords != true)
            {
                return AccountErrors.PasswordSetAwaitsTakeover;
            }
        }

        if (string.IsNullOrEmpty(command.Password))
        {
            return AccountErrors.PasswordRequired;
        }

        var broken = await PasswordRules.BrokenAsync(users, user, command.Password);
        if (broken.Count > 0)
        {
            return AccountErrors.WeakPassword(broken);
        }

        await PasswordSetter.SetAsync(users, user, command.Password);

        // The owner now has a password they can only have from an administrator: the account counts as taken over (the wrapped legacy
        // password goes, the takeover window no longer disables it). A status the expiry set stays: reactivation is the link's or an admin's.
        if (awaitsTakeover)
        {
            user.TakeOver(TakeoverMethods.AdminSet, clock.UtcNow);
        }

        user.PasswordWasChanged(PasswordChangeKind.AdminSet, clock.UtcNow);
        await DeviceRemoval.RemoveAllAsync(db, user.Id, clock.UtcNow, ct);
        await UploadLinkRevocation.RevokeCreatedByAsync(db, user.Id, UploadLinkRevokeReasons.Recovery, currentUser.UserId, clock.UtcNow, ct);
        _ = mail.Enqueue(user.Email, new PasswordChangedMail(user.UserName!, PasswordChangeKind.AdminSet));
        return Unit.Value;
    }
}

internal static class AdminTarget
{
    // Authorization comes before the lookup, so only a system admin can tell an unknown id from a known one.
    // stepUp: ADMIN2FA1, for the sensitive calls: the verified code of the session is asked right after the authorizer, before anything else.
    public static async Task<Result<User, Error>> FindAsync(IAuthorizer authorizer, UserManager<User> users, Guid userId, CancellationToken ct, IAdminStepUp? stepUp = null)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (stepUp is not null && await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        return await users.FindByIdAsync(userId.ToString()) is { } user ? user : AccountErrors.NotFound;
    }
}

public static class AdminGuard
{
    public static string? ManagedRole(string? role) =>
        string.Equals(role, Roles.Admin, StringComparison.OrdinalIgnoreCase) ? Roles.Admin
        : string.Equals(role, Roles.Developer, StringComparison.OrdinalIgnoreCase) ? Roles.Developer
        : string.Equals(role, Roles.QuestionnaireAdmin, StringComparison.OrdinalIgnoreCase) ? Roles.QuestionnaireAdmin
        : null;

    // Default (A5 brief): the last system admin who can still act (User.CanAct, the authorizer's rule) cannot lose that
    // ability through an admin command: revoke Admin, ban, lock, and an email change (the new address is unconfirmed).
    // Callers that can reduce the number of such admins run one at a time (the Api's account gate, key admin-guard), so
    // two of them cannot pass the check at the same moment.
    public static async Task<bool> IsLastActiveAdminAsync(UserManager<User> users, User target)
    {
        if (!IsActiveAdmin(target) || !await users.IsInRoleAsync(target, Roles.Admin))
        {
            return false;
        }

        var admins = await users.GetUsersInRoleAsync(Roles.Admin);
        return !admins.Any(a => a.Id != target.Id && IsActiveAdmin(a));
    }

    private static bool IsActiveAdmin(User user) => user.CanAct;
}
