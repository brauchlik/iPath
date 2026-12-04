using System.Text.RegularExpressions;

namespace iPath.Domain.Common;

// ICD-O topography codes as iPath stores them: a three-character site (C77), a subsite (C77.3) or, in ICD-O-4, a sub-subsite (C92.1.100).
// The titles and the tree come from the server's value-set folder (IValueSetCatalog); the server needs the codes only.
public static partial class Topography
{
    // Upper-cased and trimmed; null when it is not a code.
    public static string? Parse(string? code)
    {
        var cleaned = code?.Trim().ToUpperInvariant();
        return cleaned is not null && Pattern().IsMatch(cleaned) ? cleaned : null;
    }

    // Walking up the tree by the shape of the code: the code itself, then each shorter level (C92.1.100, C92.1, C92).
    public static IReadOnlyList<string> Levels(string code) =>
        code.Length > 5 ? [code, code[..5], code[..3]] : code.Length > 3 ? [code, code[..3]] : [code];

    [GeneratedRegex(@"^C[0-9]{2}(\.[0-9](\.[0-9]{3})?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}
