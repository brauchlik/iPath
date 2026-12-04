using System.Text.RegularExpressions;

namespace SlideConverter;

/// <summary>
/// A case upload link as iPath shows it: <c>https://host/upload#ipu_...</c>. The part after the "#" is the ticket, a
/// secret: it is never printed, logged or put into a request address (it travels in the Authorization header only).
/// </summary>
public sealed class UploadLink
{
    internal UploadLink(Uri baseAddress, string ticket, string text)
    {
        BaseAddress = baseAddress;
        Ticket = ticket;
        Text = text;
    }

    /// <summary>Scheme, host and port with a trailing slash: where the calls go.</summary>
    public Uri BaseAddress { get; }

    public string Ticket { get; }

    /// <summary>The whole link in its cleaned form (what the link store keeps).</summary>
    public string Text { get; }

    /// <summary>The server in plain ASCII, lower case, with the port when it is not the default: what is shown, and what a record of an open upload is tied to.</summary>
    public string Host => HostOf(BaseAddress);

    public static string HostOf(Uri address) =>
        (address.IsDefaultPort ? address.IdnHost : $"{address.IdnHost}:{address.Port}").ToLowerInvariant();

    /// <summary>The ticket must never reach a log or a message by accident.</summary>
    public override string ToString() => "UploadLink";
}

public enum LinkParse
{
    Ok,
    NotALink,
    /// <summary>The address has letters that look like plain ones but are not (a look-alike server). Refused with a plain message.</summary>
    UnusualCharacters,
}

public static class UploadLinkParser
{
    /// <summary>A longer text is no link (the clipboard may hold anything).</summary>
    public const int MaxLength = 400;

    private static readonly Regex TicketPattern = new("^ipu_[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads a pasted link. Only https is accepted; <paramref name="allowLoopbackHttp"/> adds plain http for the
    /// own computer (tests and development), never for another host. Spaces and line breaks around the link are removed;
    /// anything inside or any other shape is "not an upload link".
    /// </summary>
    public static UploadLink? Parse(string? text, bool allowLoopbackHttp = false) =>
        TryParse(text, allowLoopbackHttp, out var link) == LinkParse.Ok ? link : null;

    public static LinkParse TryParse(string? text, bool allowLoopbackHttp, out UploadLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength)
        {
            return LinkParse.NotALink;
        }
        var trimmed = text.Trim();
        if (trimmed.Any(char.IsWhiteSpace) || trimmed.Any(char.IsControl))
        {
            return LinkParse.NotALink;
        }
        // A real link is plain ASCII. A letter that only looks like a Latin one (a Cyrillic "i" in the server name) would show
        // a look-alike server, so such a link is refused outright.
        if (trimmed.Any(c => c > 127))
        {
            return LinkParse.UnusualCharacters;
        }
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length > 0)
        {
            return LinkParse.NotALink;
        }
        var secure = uri.Scheme == Uri.UriSchemeHttps;
        var loopback = uri.Scheme == Uri.UriSchemeHttp && allowLoopbackHttp && uri.IsLoopback;
        if (!secure && !loopback)
        {
            return LinkParse.NotALink;
        }
        if (uri.AbsolutePath.TrimEnd('/') != "/upload" || uri.Query.Length > 0 || uri.Fragment.Length < 2)
        {
            return LinkParse.NotALink;
        }
        var ticket = uri.Fragment[1..];
        if (!TicketPattern.IsMatch(ticket))
        {
            return LinkParse.NotALink;
        }
        var baseAddress = new Uri($"{uri.Scheme}://{uri.Authority}/");
        link = new UploadLink(baseAddress, ticket, $"{baseAddress}upload#{ticket}");
        return LinkParse.Ok;
    }
}
