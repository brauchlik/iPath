using System.Text;

namespace iPath.Domain.Cases;

// W2 (rule T2), used by the publish check (WIZ3): whether the free text is more than the group's template. Only letters and decimal
// digits count, without case, so whitespace, line breaks and punctuation alone are no change.
public static class ClinicalText
{
    public static string Key(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string normalized;
        try
        {
            normalized = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            normalized = text;
        }

        var key = new StringBuilder(normalized.Length);
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                key.Append(Rune.ToLowerInvariant(rune).ToString());
            }
        }

        return key.ToString();
    }

    public static bool IsChanged(string? text, string? template)
    {
        var key = Key(text);
        return key.Length > 0 && (string.IsNullOrEmpty(template) || key != Key(template));
    }
}
