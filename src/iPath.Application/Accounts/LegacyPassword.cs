using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;

namespace iPath.Application.Accounts;

// The legacy iPath stored unsalted MD5 hex digests of the password (PHP md5() over the UTF-8 input). The import wraps
// that hex in Identity's password hash, so the table never holds the MD5 itself; a typed password is checked by
// hashing it the legacy way first and verifying the result against the wrapped value.
public static class LegacyPassword
{
    // The proof a too-weak legacy password earns: it allows setting a new password once, for a short time.
    public const string TokenProvider = "LegacyTakeover";
    public const string TokenPurpose = "ReplaceLegacyPassword";

    // Identity's hasher does not use the user, so the import can wrap before it builds the accounts.
    public static string Wrap(IPasswordHasher<User> hasher, string md5Hex) =>
        hasher.HashPassword(null!, md5Hex.ToLowerInvariant());

    public static bool Matches(IPasswordHasher<User> hasher, User user, string password) =>
        user.LegacyPasswordHash is { } wrapped
        && hasher.VerifyHashedPassword(user, wrapped, Md5Hex(password)) != PasswordVerificationResult.Failed;

    public static string Md5Hex(string password) =>
#pragma warning disable CA5351 // Reproduces the legacy digest so it can be checked; nothing new is hashed with MD5.
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5351
}
