using iPath.Domain.Accounts;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// The one way an administrator's password reaches an account (the CLI's reset-password and the admin user page): the rules are
// checked first by the caller (PasswordRules.BrokenAsync); then the hash is replaced, the sessions end (security stamp), and the
// failed-login count and Identity's lockout (not an admin lock) are cleared. The caller records PasswordWasChanged with its kind.
public static class PasswordSetter
{
    public static async Task SetAsync(UserManager<User> users, User user, string password)
    {
        if (user.PasswordHash is not null)
        {
            (await users.RemovePasswordAsync(user)).ThrowIfFailed("Removing the old password");
        }

        (await users.AddPasswordAsync(user, password)).ThrowIfFailed("Setting the password");
        (await users.UpdateSecurityStampAsync(user)).ThrowIfFailed("Ending the account's sessions");
        (await users.ResetAccessFailedCountAsync(user)).ThrowIfFailed("Resetting the failed login count");
        if (!user.IsLockedByAdmin)
        {
            (await users.SetLockoutEndDateAsync(user, null)).ThrowIfFailed("Lifting the lockout");
        }
    }
}
