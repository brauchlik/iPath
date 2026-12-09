using System.Security.Cryptography;
using System.Text;

namespace SlideConverter;

/// <summary>The clipboard of the computer, read by the program itself (not by the page: no permission prompt, no secret in the page).</summary>
public interface IClipboard
{
    /// <summary>The text on the clipboard, or null when it holds none or cannot be read.</summary>
    string? ReadText();

    void Clear();
}

/// <summary>
/// The clipboard rules (decision of 4 Dec 2026, extended on 9 Dec 2026): the clipboard is read only when the user presses "Paste case link…" or
/// "Paste from clipboard" or when the window comes to the front; only a text that is an upload link is ever taken, anything else is neither kept nor logged;
/// a link the user said "No" to is not offered again; after a link is accepted the clipboard is cleared if it still holds
/// exactly that link.
/// </summary>
public sealed class LinkClipboard(IClipboard clipboard, bool allowLoopbackHttp = false)
{
    private string? _declinedHash;

    /// <summary>When the window comes to the front: is there a link to offer? Never offered when it was declined, or when a link is in use.</summary>
    public bool HasOffer(bool linkInUse) => HasOffer(_ => linkInUse);

    /// <summary>The same, with several links in use: a link the converter already holds is not offered again.</summary>
    public bool HasOffer(Func<UploadLink, bool> inUse) =>
        Take() is { } link && !inUse(link) && Hash(link.Text) != _declinedHash;

    /// <summary>The link on the clipboard, or null (nothing there, something else there, or too long).</summary>
    public UploadLink? Take() => UploadLinkParser.Parse(clipboard.ReadText(), allowLoopbackHttp);

    /// <summary>"No": do not offer this link again (only its hash is remembered, in memory).</summary>
    public void Decline()
    {
        if (Take() is { } link)
        {
            _declinedHash = Hash(link.Text);
        }
    }

    /// <summary>After the link was accepted: clear the clipboard, but only when it still holds exactly that link.</summary>
    public void ClearIfSame(UploadLink link)
    {
        if (Take() is { } current && current.Text == link.Text)
        {
            clipboard.Clear();
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
