using iPath.Application.Devices;

namespace iPath.Application.UploadLinks;

// The shape of an upload link's ticket: "ipu_" and 43 base64url characters (256 random bits), a third bearer kind next to "ipt_" and the device tokens.
public static class UploadLinkFormat
{
    public const string Prefix = "ipu_";

    // "ipu_" and the first 8 characters of the random part: shown in the case page's list so a link can be recognised (32 of 256 bits).
    public const int DisplayPrefixLength = 12;

    public static string? FromAuthorizationHeader(string? header) => BearerTokens.FromAuthorizationHeader(header, Prefix);
}
