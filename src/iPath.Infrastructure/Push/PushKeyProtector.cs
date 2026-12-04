using iPath.Application.Push;
using Microsoft.AspNetCore.DataProtection;

namespace iPath.Infrastructure.Push;

// PUSH1: the FCM service-account key goes through Data Protection under its own purpose. A value that cannot be unprotected (the key ring is gone, the text is damaged, or it was
// protected for another purpose) reads as null; nothing about the value reaches a log.
public sealed class DataProtectionPushKeyProtector(IDataProtectionProvider provider) : IPushKeyProtector
{
    public const string Purpose = "iPath.Push.FcmServiceAccountKey.v1";

    private readonly IDataProtector _protector = provider.CreateProtector(Purpose);

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}
