using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// Identity's own descriptions echo the email or user name; only the codes are read, and the texts come from
// AccountErrors. Password rules are the exception: their descriptions name the rule, never the input.
public static class IdentityErrors
{
    public static Error ToError(IdentityResult result)
    {
        var codes = result.Errors.Select(e => e.Code).ToHashSet();
        if (codes.Contains(nameof(IdentityErrorDescriber.DuplicateEmail)))
        {
            return AccountErrors.EmailTaken;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            return AccountErrors.UserNameTaken;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.InvalidUserName)))
        {
            return AccountErrors.InvalidUserName;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.InvalidEmail)))
        {
            return AccountErrors.InvalidEmail;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.PasswordMismatch)))
        {
            return AccountErrors.PasswordMismatch;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.InvalidToken)))
        {
            return AccountErrors.InvalidToken;
        }

        var passwordRules = result.Errors
            .Where(e => e.Code.StartsWith("Password", StringComparison.Ordinal))
            .Select(e => e.Description)
            .ToList();
        return passwordRules.Count > 0
            ? AccountErrors.WeakPassword(passwordRules)
            : throw new InvalidOperationException($"Identity failed unexpectedly: {string.Join(", ", codes)}.");
    }

    // For an Identity call that can only fail through a bug or a concurrent change: it throws, so nothing is committed.
    public static void ThrowIfFailed(this IdentityResult result, string operation)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"{operation} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
        }
    }
}

public static class PasswordRules
{
    // Identity's password validators, run on their own so a weak password is refused before anything is changed.
    public static async Task<List<string>> BrokenAsync(UserManager<User> users, User user, string password)
    {
        var broken = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, password);
            broken.AddRange(result.Errors.Select(e => e.Description));
        }

        return broken;
    }
}
