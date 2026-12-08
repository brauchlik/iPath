using System.Globalization;
using System.Text;

namespace iPath.Application.Mail;

// NOTIF2: one mail for one new case. The model holds the only values the mail may show: the group and its community, a link to the case, and,
// while the community's "case details in mail subject" setting is on, the display text of the case's body site and of its case type (the two values
// the maintainer allowed). Never the title, subtitle, accession number, text, form answers or a person. BodySite and Material are null when the
// case has none or the setting is off; the template then words the subject as "New case in <group>".
public sealed record NewCaseMail(string GroupName, string CommunityName, string Link, string SettingsLink, string? BodySite, string? Material) : IMailModel
{
    public const string Name = "NewCase";

    public static string TemplateName => Name;
}

// Text that goes into a mail subject: one line, no control or invisible formatting characters, runs of white space made one space, capped. The display
// texts come from our own value sets and settings but are treated as data.
public static class MailSafeText
{
    public const int MaxLength = 100;

    public static string? Clean(string? text, int maxLength = MaxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var category = char.GetUnicodeCategory(c);
            if (char.IsWhiteSpace(c) || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                builder.Append(' ');
            }
            else if (!char.IsControl(c) && category != UnicodeCategory.Format && category != UnicodeCategory.OtherNotAssigned && category != UnicodeCategory.Surrogate)
            {
                builder.Append(c);
            }
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length == 0)
        {
            return null;
        }

        return cleaned.Length > maxLength ? cleaned[..(maxLength - 1)].TrimEnd() + "…" : cleaned;
    }
}

// The material of the subject: the case type's name in the recipient's language. The four types of the wizard have a name in every language; any
// other value is shown only when it is one of the group's own case-type list (text its admins typed); a free text from an import or a form answer is
// never shown.
public static class CaseTypeNames
{
    private static readonly Dictionary<string, Dictionary<string, string>> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["biopsy"] = new() { ["en"] = "Biopsy", ["de"] = "Biopsie", ["fr"] = "Biopsie" },
        ["cytology"] = new() { ["en"] = "Cytology", ["de"] = "Zytologie", ["fr"] = "Cytologie" },
        ["resection"] = new() { ["en"] = "Resection", ["de"] = "Resektat", ["fr"] = "Pièce de résection" },
        ["secondOpinion"] = new() { ["en"] = "Second opinion", ["de"] = "Zweitmeinung", ["fr"] = "Deuxième avis" },
    };

    public static string? Material(string? caseType, string language, IEnumerable<string> groupCaseTypes)
    {
        var code = caseType?.Trim();
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        if (Known.TryGetValue(code, out var names))
        {
            return names.GetValueOrDefault(language) ?? names[MailLanguages.English];
        }

        return groupCaseTypes.Contains(code, StringComparer.OrdinalIgnoreCase) ? MailSafeText.Clean(code) : null;
    }
}
