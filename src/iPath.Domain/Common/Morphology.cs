using System.Text.RegularExpressions;

namespace iPath.Domain.Common;

// ICD-O morphology codes as iPath stores them: four or five digits (ICD-O-4), an optional letter, a slash and one behaviour digit (9901/3).
// Titles and the allowed set come from the server's value-set folder (IValueSetCatalog); the pattern is all that is checked without it.
public static partial class Morphology
{
    // Trimmed; null when it is not a code.
    public static string? Parse(string? code)
    {
        var cleaned = code?.Trim();
        return cleaned is not null && Pattern().IsMatch(cleaned) ? cleaned : null;
    }

    [GeneratedRegex(@"^[0-9]{4,5}[A-Z]?/[012369]$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
