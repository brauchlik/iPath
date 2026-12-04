using System.Security.Cryptography;
using System.Text;
using iPath.Application.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;

namespace iPath.Infrastructure.Identity;

// A short-lived, single-purpose token, protected by Data Protection. Identity's DataProtectorTokenProvider reads the
// system clock; this one reads the injected TimeProvider, so its expiry is testable. The token carries the account's
// security stamp, so any credential change (setting the password) makes it invalid.
public sealed class TimedTokenProvider(IDataProtectionProvider dataProtection, TimeProvider time) : IUserTwoFactorTokenProvider<User>
{
    public static readonly TimeSpan Lifespan = TimeSpan.FromMinutes(10);

    private readonly IDataProtector _protector = dataProtection.CreateProtector("iPath.TimedToken");

    public async Task<string> GenerateAsync(string purpose, UserManager<User> manager, User user)
    {
        var stamp = await manager.GetSecurityStampAsync(user);
        var expires = time.GetUtcNow() + Lifespan;
        var payload = string.Join('\n', user.Id, purpose, expires.UtcTicks, stamp);
        return WebEncoders.Base64UrlEncode(_protector.Protect(Encoding.UTF8.GetBytes(payload)));
    }

    public async Task<bool> ValidateAsync(string purpose, string token, UserManager<User> manager, User user)
    {
        string[] parts;
        try
        {
            parts = Encoding.UTF8.GetString(_protector.Unprotect(WebEncoders.Base64UrlDecode(token))).Split('\n');
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }

        var stamp = await manager.GetSecurityStampAsync(user);
        return parts.Length == 4
            && parts[0] == user.Id.ToString()
            && parts[1] == purpose
            && long.TryParse(parts[2], out var expiresTicks)
            && time.GetUtcNow().UtcTicks <= expiresTicks
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[3]), Encoding.UTF8.GetBytes(stamp));
    }

    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<User> manager, User user) => Task.FromResult(false);
}
