using System.Globalization;
using System.Text;

namespace iPath.Domain.Content;

// A Markdown text as it is stored: as typed, except that control characters other than tab and line breaks and format
// characters (bidi overrides, zero-width marks) are removed and the text is in NFC. It is never rendered here; the one
// renderer in the browser is the defence against markup. Null: the text holds a NUL (refused, never repaired) or cannot
// be normalised.
public static class MarkdownText
{
    public static string? Clean(string? text)
    {
        if (text is null || text.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var kept = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var category = char.GetUnicodeCategory(c);
            if (c is '\t' or '\n' or '\r' || category is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                kept.Append(c);
            }
        }

        var cleaned = kept.ToString();
        if (cleaned.IsNormalized(NormalizationForm.FormC))
        {
            return cleaned;
        }

        try
        {
            return cleaned.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
