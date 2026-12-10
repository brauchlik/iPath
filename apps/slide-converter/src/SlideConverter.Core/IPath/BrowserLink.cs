namespace SlideConverter;

/// <summary>Why a link from the browser was refused. The reason is a word for the log; the person gets a plain sentence.</summary>
public enum BrowserLinkProblem
{
    None,
    /// <summary>Not an <c>ipath-wsi:</c> address at all.</summary>
    NotOurs,
    /// <summary>The shape is not the fixed one: another action word, a missing, double or extra parameter, a bad percent sequence, too long.</summary>
    BadShape,
    /// <summary>The inner address is not an upload link of iPath (or not https).</summary>
    BadUploadLink,
}

public sealed record BrowserLink(BrowserLinkProblem Problem, string? UploadLink)
{
    public bool Ok => Problem == BrowserLinkProblem.None;

    /// <summary>The sentence for the person. It never holds any part of the link.</summary>
    public string Sentence => Problem switch
    {
        BrowserLinkProblem.None => "",
        BrowserLinkProblem.NotOurs => "This is not a link the converter opens.",
        BrowserLinkProblem.BadShape => "The link from the browser is not in the form the converter knows. Nothing was done. Use the upload link of the case instead (Paste case link).",
        _ => "The link from the browser does not hold a valid iPath upload link (it must be a secure https link). Nothing was done. Use the upload link of the case instead (Paste case link).",
    };

    public override string ToString() => $"BrowserLink({Problem})";
}

/// <summary>
/// The link the case page in iPath hands to the program: <c>ipath-wsi://open?link=&lt;upload link, percent-encoded&gt;</c>. The upload link
/// (with its ticket) is inside the encoded value, so the browser never sends it anywhere; the system gives the whole text to the program.
/// Anybody can put such a link on a web page, so the shape is fixed and strict, and the program only reads it: it never acts on it before the
/// person has confirmed.
/// </summary>
public static class BrowserLinkParser
{
    public const string Scheme = "ipath-wsi";

    /// <summary>The longest text read: the upload link is at most 400 characters, percent-encoding triples some of them.</summary>
    public const int MaxLength = 1600;

    public static bool LooksLikeOne(string? argument) =>
        argument is not null && argument.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);

    public static BrowserLink Parse(string? argument, bool allowLoopbackHttp = false)
    {
        if (!LooksLikeOne(argument))
        {
            return new BrowserLink(BrowserLinkProblem.NotOurs, null);
        }
        var text = argument!.Trim();
        if (text.Length > MaxLength || text.Any(c => c <= ' ' || c > 126))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        // ipath-wsi://open?link=...   (a browser may add a slash after the action word: ipath-wsi://open/?link=...)
        var rest = text[(Scheme.Length + 1)..];
        if (!rest.StartsWith("//", StringComparison.Ordinal))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        rest = rest[2..];
        var q = rest.IndexOf('?');
        if (q < 0 || rest.Contains('#'))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        var action = rest[..q].TrimEnd('/');
        if (!string.Equals(action, "open", StringComparison.OrdinalIgnoreCase))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        var parts = rest[(q + 1)..].Split('&');
        if (parts.Length != 1 || !parts[0].StartsWith("link=", StringComparison.Ordinal))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        var encoded = parts[0]["link=".Length..];
        if (!Decode(encoded, out var inner))
        {
            return new BrowserLink(BrowserLinkProblem.BadShape, null);
        }
        // The same reading as for a pasted link (https only, the form /upload#ticket, plain ASCII), nothing looser.
        return UploadLinkParser.TryParse(inner, allowLoopbackHttp, out _) == LinkParse.Ok
            ? new BrowserLink(BrowserLinkProblem.None, inner.Trim())
            : new BrowserLink(BrowserLinkProblem.BadUploadLink, null);
    }

    /// <summary>Percent-decoding as encodeURIComponent writes it: only %XX with two hex digits (any other percent is a bad shape); the result must be plain ASCII.</summary>
    private static bool Decode(string encoded, out string decoded)
    {
        var bytes = new List<byte>(encoded.Length);
        decoded = "";
        for (var i = 0; i < encoded.Length; i++)
        {
            var c = encoded[i];
            if (c == '%')
            {
                if (i + 2 >= encoded.Length)
                {
                    return false;
                }
                if (!Uri.IsHexDigit(encoded[i + 1]) || !Uri.IsHexDigit(encoded[i + 2]))
                {
                    return false;
                }
                bytes.Add(Convert.ToByte(encoded.Substring(i + 1, 2), 16));
                i += 2;
            }
            else if (c == '+' || c <= ' ' || c > 126)
            {
                return false;
            }
            else
            {
                bytes.Add((byte)c);
            }
        }
        if (bytes.Any(b => b is < 0x21 or > 0x7E))
        {
            return false;
        }
        decoded = System.Text.Encoding.ASCII.GetString([.. bytes]);
        return true;
    }
}
