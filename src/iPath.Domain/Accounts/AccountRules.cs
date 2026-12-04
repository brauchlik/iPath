using iPath.Domain.Common;

namespace iPath.Domain.Accounts;

public static class AccountRules
{
    // Identity's column sizes for the user name and the email.
    public const int EmailMaxLength = 256;
    public const int UserNameMinLength = 3;
    public const int UserNameMaxLength = 50;

    // A ban or unban reason; also the column size of the stored ban reason.
    public const int ReasonMaxLength = 500;

    public static Result<string, Error> ValidEmail(string? email)
    {
        var trimmed = email?.Trim();
        return trimmed is { Length: <= EmailMaxLength } && EmailAddress.IsValid(trimmed) ? trimmed : AccountErrors.InvalidEmail;
    }

    // Only for a name chosen in iPath. Imported legacy names keep whatever characters they had (an "@" included), so
    // Identity's own validator allows any character and this rule is the only character check. No "@" (A7): sign-in
    // takes an email or a user name, and a new name must never have the shape of an address.
    public const string UserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._+";

    // D1: a ban or unban reason is optional; blank means none.
    public static Result<string?, Error> OptionalReason(string? reason)
    {
        var trimmed = reason?.Trim();
        return trimmed switch
        {
            null or { Length: 0 } => (string?)null,
            { Length: > ReasonMaxLength } => AccountErrors.ReasonTooLong,
            _ => trimmed,
        };
    }

    public static Result<string, Error> ValidUserName(string? userName)
    {
        var trimmed = userName?.Trim();
        if (trimmed?.Contains('@', StringComparison.Ordinal) == true)
        {
            return AccountErrors.UserNameContainsAt;
        }

        return trimmed is { Length: >= UserNameMinLength and <= UserNameMaxLength } && trimmed.All(UserNameCharacters.Contains)
            ? trimmed
            : AccountErrors.InvalidUserName;
    }
}
