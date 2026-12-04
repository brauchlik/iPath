using System.Globalization;
using System.Text;

namespace iPath.Domain.Common;

public static class DisplayText
{
    // Text from an upload as it is stored and shown: without control and format characters (Unicode Cc and Cf: bidi overrides,
    // zero-width marks), trimmed and in NFC. Null: the text holds a NUL (refused outright, never silently repaired) or cannot
    // be normalised. An empty result is returned as is; the caller decides what that means.
    public static string? Clean(string? text)
    {
        if (text is null || text.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        var kept = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                kept.Append(c);
            }
        }

        var cleaned = kept.ToString().Trim();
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

    // Multi-line text (a template): Clean applied to each line, the line breaks kept as "\n", blank lines at the ends dropped.
    public static string? CleanLines(string? text)
    {
        if (text is null)
        {
            return string.Empty;
        }

        var lines = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var cleaned = Clean(line);
            if (cleaned is null)
            {
                return null;
            }

            lines.Add(cleaned);
        }

        return string.Join('\n', lines).Trim('\n');
    }
}
