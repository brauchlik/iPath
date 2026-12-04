using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

public static class EmailRules
{
    // A new or changed email may not equal another account's user name (AccountErrors.EmailIsUserName). User names are
    // public, so saying so reveals nothing.
    public static async Task<bool> IsAnotherAccountsUserNameAsync(UserManager<User> users, string email, Guid? self = null) =>
        await users.FindByNameAsync(email) is { } owner && owner.Id != self;
}
