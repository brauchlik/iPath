using System.Globalization;
using System.Text;

namespace iPath.Infrastructure.ValueSets;

// Search text folding: case and accents do not matter, ß is ss. Umlauts have two spellings (ä as a, or as ae), so a text has two variants
// and a typed word matches when either of its variants is found; this lets "groesse" and "grosse" both find "Größe".
internal static class TextFold
{
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        // Lower-casing first: the capital ẞ (U+1E9E) becomes ß only then.
        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant().Replace("ß", "ss", StringComparison.Ordinal);
    }

    // FormC first: a decomposed ä (a and U+0308) must meet the same replacement as the single character.
    private static string Expand(string text) =>
        Fold(text.Normalize(NormalizationForm.FormC).Replace("ä", "ae", StringComparison.OrdinalIgnoreCase).Replace("ö", "oe", StringComparison.OrdinalIgnoreCase).Replace("ü", "ue", StringComparison.OrdinalIgnoreCase));

    public static string[] Variants(string text)
    {
        var plain = Fold(text);
        var expanded = Expand(text);
        return plain == expanded ? [plain] : [plain, expanded];
    }

    public static string[][] Words(string text) =>
        [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Variants)];
}
