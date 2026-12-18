using iPath.Domain.Common;

namespace iPath.Domain.Accounts;

public static class AccountErrors
{
    public static readonly Error InvalidEmail =
        Error.Validation("Account.InvalidEmail", "Email", "Email must be a single valid address.");

    public static readonly Error InvalidUserName = Error.Validation(
        "Account.InvalidUserName",
        "UserName",
        $"User name must be {AccountRules.UserNameMinLength} to {AccountRules.UserNameMaxLength} characters: letters, digits and - . _ +.");

    public static readonly Error UserNameContainsAt = Error.Validation(
        "Account.UserNameContainsAt",
        "UserName",
        "User name must not contain \"@\"; sign in takes an email or a user name.");

    public static readonly Error PasswordRequired =
        Error.Validation("Account.PasswordRequired", "Password", "Password is required.");

    public static readonly Error EmailTaken =
        Error.Conflict("Account.EmailTaken", "An account with this email address already exists.");

    // Sign-in matches the email first, so a new or changed email equal to another account's user name would take that
    // account's way in by name (imported legacy names may have the shape of an address).
    public static readonly Error EmailIsUserName =
        Error.Conflict("Account.EmailIsUserName", "This email address is another account's user name.");

    // EMAIL3: the new address of the own-address change is the address the account has already.
    public static readonly Error EmailUnchanged =
        Error.Validation("Account.EmailUnchanged", "Email", "This is already the address of your account.");

    // EMAIL3: an admin's own address changes through the profile form (current password, and the code for a system admin), not the admin user page.
    public static readonly Error OwnEmailViaProfile =
        Error.Conflict("Account.OwnEmailViaProfile", "Change your own email address on your Security page.");

    public static readonly Error UserNameTaken =
        Error.Conflict("Account.UserNameTaken", "This user name is already taken.");

    public static readonly Error InvalidToken =
        Error.Validation("Account.InvalidToken", "Token", "The link is invalid or has expired.");

    public static readonly Error PasswordMismatch =
        Error.Validation("Account.PasswordMismatch", "CurrentPassword", "The current password is wrong.");

    public static readonly Error InvalidCredentials =
        Error.Unauthorized("Account.InvalidCredentials", "Email, user name or password is wrong.");

    public static readonly Error LockedByAdmin =
        Error.Forbidden("Account.LockedByAdmin", "This account is locked by an administrator.");

    public static readonly Error LockedOut =
        Error.Forbidden("Account.LockedOut", "Too many failed attempts. Try again later.");

    public static readonly Error NotSignedIn =
        Error.Unauthorized("Account.NotSignedIn", "You are not signed in.");

    public static readonly Error ExternalLoginMissing =
        Error.Unauthorized("Account.ExternalLoginMissing", "The external sign-in has expired. Sign in with Google again.");

    public static readonly Error EmailNotConfirmed =
        Error.Forbidden("Account.EmailNotConfirmed", "Confirm your email address first.");

    public static readonly Error Disabled =
        Error.Forbidden("Account.Disabled", "This account is disabled. Use \"forgot password\" to reactivate it.");

    public static readonly Error Banned =
        Error.Forbidden("Account.Banned", "This account is banned.");

    public static readonly Error PasswordChangeRequired = Error.Forbidden(
        "Account.PasswordChangeRequired",
        "Your password from the old iPath does not meet today's rules. Choose a new password to sign in.");

    // D1: the same step after the operator set the password from the server's shell (admin reset-password).
    public static readonly Error PasswordResetChangeRequired = Error.Forbidden(
        "Account.PasswordChangeRequired",
        "Your password was set by an administrator. Choose a new password to sign in.");

    public static readonly Error PasswordUnchanged =
        Error.Validation("Account.PasswordUnchanged", "NewPassword", "Choose a password different from the one you signed in with.");

    // D1: the per-address limit. The same answer whatever the request names, so it tells nothing about accounts.
    public static readonly Error AddressBlocked = Error.TooManyRequests(
        "SignIn.AddressBlocked",
        "Too many failed sign-ins from your network. Try again in a few minutes.");

    public static readonly Error EmailNotVerified =
        Error.Forbidden("Account.EmailNotVerified", "The external provider has not verified this email address.");

    // An imported or Google-created account that never accepted the general terms: every other call waits for that.
    public static readonly Error TermsRequired =
        Error.Forbidden("Account.TermsRequired", "Accept the terms of use to go on.");

    public static readonly Error NotFound =
        Error.NotFound("Account.NotFound", "There is no such account.");

    public static readonly Error ReasonTooLong = Error.Validation(
        "Account.ReasonTooLong",
        "Reason",
        $"A reason has at most {AccountRules.ReasonMaxLength} characters.");

    public static readonly Error UnknownRole =
        Error.Validation("Account.UnknownRole", "Role", "Only the roles Admin, Developer and QuestionnaireAdmin can be granted or revoked.");

    public static readonly Error LastAdmin = Error.Conflict(
        "Account.LastAdmin",
        "This is the last active system admin; appoint another one first.");

    public static readonly Error NotDisabled =
        Error.Conflict("Account.NotDisabled", "Only a disabled account can be reactivated.");

    // ACCT1: the signed-in password change of an account that has no local password (it signs in with Google or another provider): nothing to check the
    // current password against, so it is refused without counting a failed attempt (a failed try would lock the account out).
    public static readonly Error NoPassword = Error.Conflict(
        "Account.NoPassword",
        "This account has no password. Use \"forgot password\" on the sign-in page to set one.");

    public static readonly Error AdminPasswordNotHere = Error.Forbidden(
        "Account.AdminPasswordNotHere",
        "The password of a system admin is changed by that admin, on their own Security page.");

    public static readonly Error PasswordSetBanned =
        Error.Conflict("Account.PasswordSetBanned", "This account is banned; lift the ban before setting a password.");

    public static readonly Error PasswordSetAwaitsTakeover = Error.Conflict(
        "Account.PasswordSetAwaitsTakeover",
        "This imported account has not been taken over by its owner yet; the owner does that with the old password, Google or \"forgot password\".");

    public static Error WeakPassword(IReadOnlyList<string> rules) => Error.Validation("Account.WeakPassword", "Password", rules);
}
