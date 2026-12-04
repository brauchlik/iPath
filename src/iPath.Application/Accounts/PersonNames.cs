namespace iPath.Application.Accounts;

// How a person is named to others (N1b rule table A, the architect's decision on S6): a user name that looks like an address is never
// shown; the full name stands in, and with none the UI says "iPath user" (null here). A7 refuses "@" in new user names, so only
// imported names have one.
public static class PersonNames
{
    public static bool LooksLikeAnAddress(string? userName) => userName?.Contains('@', StringComparison.Ordinal) == true;

    public static string? ShownUserName(string? userName) => LooksLikeAnAddress(userName) ? null : userName;

    public static string? ShownUserName(string? userName, string? firstName, string? familyName) =>
        LooksLikeAnAddress(userName) ? FullName(firstName, familyName) : userName;

    public static string? FullName(string? firstName, string? familyName)
    {
        var parts = new[] { firstName, familyName }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
        return parts.Count == 0 ? null : string.Join(' ', parts);
    }
}
