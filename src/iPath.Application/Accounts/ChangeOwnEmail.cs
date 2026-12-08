using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// EMAIL3: a person changes their own address. Two steps, and nothing is stored as "pending": the link carries the new address and an Identity change-email
// token, which is bound to that address and to the account's security stamp.
//   1. RequestEmailChange: the current password (and, for a system admin, the code of the sensitive-function gate); a link goes to the NEW address.
//      The old address stays the sign-in and mail address.
//   2. ConfirmEmailChange: the link switches the address; the old address gets a notice.
public sealed record RequestEmailChange(string? NewEmail, string? CurrentPassword);

// A wrong current password is an outcome, not a failure Result: it counts towards the lockout, like a wrong login. UserId: the request was accepted (the caller
// then renews this browser's cookie, because the security stamp changed).
public sealed record EmailChangeOutcome(Guid? UserId, Error? Refusal);

public static class RequestEmailChangeHandler
{
    // Whether the new address is free is NOT told to the caller: for an address another account uses the answer is the same as for a free one, and the
    // work is the same except that no mail is queued. A free address that is over the per-address mail cap gets no mail either, with the same answer.
    // The security stamp is renewed in every accepted case (also when no mail goes): that ends every earlier link of this account (a newer request replaces
    // a pending one) and the account's other sessions.
    public static async Task<Result<EmailChangeOutcome, Error>> Handle(
        RequestEmailChange command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        UserManager<User> users,
        IMailQueue mail,
        IAppDbContext db,
        AccountSettings settings,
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

        // No stored password (a Google-only account): there is nothing to compare, and a "wrong" try would count towards a lockout. Asked before the code of
        // the gate: such an admin cannot have a second factor (setting it up needs the password), so "set a password first" is the useful answer.
        if (!await users.HasPasswordAsync(user))
        {
            return AccountErrors.NoPassword;
        }

        // ADMIN2FA1: a system admin shows the code of this session next (the one shared guard), before the password is tried or anything is changed.
        if (actor.Value.IsSystemAdmin && await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        var email = AccountRules.ValidEmail(command.NewEmail?.Normalize(NormalizationForm.FormC));
        if (email.IsFailure)
        {
            return email.Error;
        }

        if (await users.IsLockedOutAsync(user))
        {
            return AccountErrors.LockedOut;
        }

        if (!await users.CheckPasswordAsync(user, command.CurrentPassword ?? string.Empty))
        {
            (await users.AccessFailedAsync(user)).ThrowIfFailed("Counting the failed password check");
            return new EmailChangeOutcome(null, AccountErrors.PasswordMismatch);
        }

        (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");

        // The person knows their own address and the user names are public: these two may be told.
        if (string.Equals(user.Email, email.Value, StringComparison.OrdinalIgnoreCase))
        {
            return AccountErrors.EmailUnchanged;
        }

        if (await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value, user.Id))
        {
            return AccountErrors.EmailIsUserName;
        }

        var taken = await users.FindByEmailAsync(email.Value) is { } owner && owner.Id != user.Id;

        // The stamp first: the token carries it, so it must be the new one.
        (await users.UpdateSecurityStampAsync(user)).ThrowIfFailed("Ending the sessions and the older links of the account");
        var token = await users.GenerateChangeEmailTokenAsync(user, email.Value);
        user.EmailChangeWasRequested(clock.UtcNow);

        // The cap is asked in both cases, so the two paths differ only by the insert of the link mail.
        var mayMail = await AccountMailLimit.AllowsAsync(db, email.Value, clock.UtcNow, ct);

        // The old address always hears of the request, taken or free (identical, so it tells nothing), without the new address or a link: it is the owner's own
        // mailbox, so it is not under the per-address cap; the per-account limit of the route bounds it.
        _ = mail.Enqueue(user.Email, new EmailChangedNoticeMail(user.UserName!, ByOwner: true, Requested: true));

        if (!taken && mayMail)
        {
            // An address the mail queue refuses gets no mail; the answer stays the same.
            _ = mail.Enqueue(email.Value, new EmailChangedConfirmMail(user.UserName!, settings.ChangeEmailLink(user.Id, email.Value, token), ByOwner: true));
        }

        return new EmailChangeOutcome(user.Id, null);
    }
}

public sealed record ConfirmEmailChange(Guid UserId, string? Email, string? Token);

public static class ConfirmEmailChangeHandler
{
    // Every way the link can fail is the same answer (InvalidToken): unknown or banned account, a bad or expired token, a token of an older request, of
    // another address, or from before a password change or a sign-out; and an address that has been taken meanwhile. It works for a signed-in or a signed-out
    // browser and never signs anyone in. Identity's ChangeEmailAsync checks the token, sets the address (confirmed: the link proves it) and renews the
    // security stamp: the link cannot be used again, and every session of the account ends (this browser's included).
    public static async Task<Result<Unit, Error>> Handle(
        ConfirmEmailChange command,
        UserManager<User> users,
        IMailQueue mail,
        IOperationClock clock,
        CancellationToken ct)
    {
        var email = AccountRules.ValidEmail(command.Email?.Normalize(NormalizationForm.FormC));
        if (string.IsNullOrEmpty(command.Token) || email.IsFailure)
        {
            return AccountErrors.InvalidToken;
        }

        var user = await users.FindByIdAsync(command.UserId.ToString());
        if (user is null || user.Status == AccountStatus.Banned)
        {
            return AccountErrors.InvalidToken;
        }

        // Taken meanwhile (or another account's user name): checked before Identity touches the account, so a refused change leaves it untouched. The
        // answer is the same as for a bad token. (The Api runs this one at a time with every registration.)
        if ((await users.FindByEmailAsync(email.Value) is { } owner && owner.Id != user.Id)
            || await EmailRules.IsAnotherAccountsUserNameAsync(users, email.Value, user.Id))
        {
            return AccountErrors.InvalidToken;
        }

        // Identity checks the token (bound to this address and to the security stamp) before it changes anything.
        var old = user.Email;
        var changed = await users.ChangeEmailAsync(user, email.Value, command.Token);
        if (!changed.Succeeded)
        {
            return AccountErrors.InvalidToken;
        }

        user.EmailWasChanged(old, clock.UtcNow);

        // An old address the mail queue refuses (possible for an imported account) gets no notice; the change stands.
        _ = mail.Enqueue(old, new EmailChangedNoticeMail(user.UserName!, ByOwner: true));
        return Unit.Value;
    }
}
