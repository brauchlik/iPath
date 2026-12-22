using System.Globalization;
using System.Text;

namespace iPath.Application.Mail;

// NOTIF2/NOTIF4: one mail for one new case. The model holds the only values the mail may show:
//   always: the group and its community, a link to the case, the link to the notification settings;
//   Title:       the case title, only while the community's "case title in the subject" setting is on (and the NOTIF2 "case details" master);
//   BodySite, BodySiteCode, Material: the body region's display text and stored topography code and the case type's name, only while the NOTIF2 "case details in mail
//                subject" master is on (they form the subject and, with Content, the body's two first lines);
//   Content:     the case description as plain text (NewCaseContent.Build), only while the community allows case content AND the person wants it AND the person may see the case.
// Never the subtitle, accession number, images, comments or other people's answers, and never a person. Everything is null when it is not allowed or the case has none;
// the template then words the subject without it ("New case in <group>" when nothing is left). Every value is data and goes out escaped (the HTML part) or as plain text.
// A mail row written before NOTIF4 has no Title, BodySiteCode or Content and renders as it did.
public sealed record NewCaseMail(
    string GroupName,
    string CommunityName,
    string Link,
    string SettingsLink,
    string? BodySite,
    string? Material,
    string? Title = null,
    string? BodySiteCode = null,
    string? Content = null,
    string? BodySiteQualifiers = null,
    string? Summary = null) : IMailModel
{
    public const string Name = "NewCase";

    public static string TemplateName => Name;
}

// NOTIF4: the subject, "New case: <title> · <body region name> (<ICD-O code>) · <material>", in the recipient's language. A part that is missing is left out with its
// separator ("New case: Brust (C50.4) · Histologie"; no region: "New case: <title> · Histologie"); nothing left: "New case in <group>". The whole line stays near
// MaxLength: only the TITLE is cut (with an ellipsis, and dropped when no useful room is left), never the region name, the code or the material. Every part is one line
// without control characters (MailSafeText), and the subject is assembled from our own words and these parts only: a title cannot add a header.
public static class NewCaseSubject
{
    public const int MaxLength = 120;

    // A title shorter than this is not worth the ellipsis: it is left out.
    private const int MinTitleRoom = 8;

    private const string Separator = " · ";

    public static string Build(string language, NewCaseMail model)
    {
        var (lead, noDetails) = language switch
        {
            "de" => ("Neuer Fall:", "Neuer Fall in "),
            "fr" => ("Nouveau cas :", "Nouveau cas dans "),
            _ => ("New case:", "New case in "),
        };
        if (!string.IsNullOrWhiteSpace(model.Summary))
        {
            return $"{lead} {model.Summary}";
        }

        if (model.Summary is not null)
        {
            return noDetails + (MailSafeText.Clean(model.GroupName) ?? "iPath");
        }

        return Build(language, model.GroupName, model.Title, model.BodySite, model.BodySiteCode, model.Material, model.BodySiteQualifiers);
    }

    public static string Build(string language, string groupName, string? title, string? bodySite, string? bodySiteCode, string? material, string? qualifiers = null)
    {
        var (lead, noDetails) = language switch
        {
            "de" => ("Neuer Fall:", "Neuer Fall in "),
            "fr" => ("Nouveau cas :", "Nouveau cas dans "),
            _ => ("New case:", "New case in "),
        };
        return Compose(lead, noDetails, groupName, title, bodySite, bodySiteCode, material, qualifiers);
    }

    // NOTIF5: the same line with other lead words (the new-comment mail: "New comment: ..."), so both subjects follow one rule.
    internal static string Compose(string lead, string noDetails, string groupName, string? title, string? bodySite, string? bodySiteCode, string? material, string? qualifiers = null)
    {
        var region = Region(MailSafeText.Clean(bodySite), MailSafeText.Clean(bodySiteCode));
        var qualifierText = MailSafeText.Clean(qualifiers);
        if (qualifierText is not null)
        {
            region = region is null ? qualifierText : $"{region} · {qualifierText}";
        }
        var rest = new[] { region, MailSafeText.Clean(material) }.Where(p => p is not null).Select(p => p!).ToList();
        var cleanTitle = MailSafeText.Clean(title, TitleMaxLength);
        if (cleanTitle is null && rest.Count == 0)
        {
            return noDetails + (MailSafeText.Clean(groupName) ?? "iPath");
        }

        // The room for the title: the whole line minus the lead, the other parts and their separators.
        var fixedLength = lead.Length + 1 + rest.Sum(p => p.Length) + (rest.Count > 1 ? (rest.Count - 1) * Separator.Length : 0);
        if (cleanTitle is not null)
        {
            var room = MaxLength - fixedLength - (rest.Count > 0 ? Separator.Length : 0);
            cleanTitle = cleanTitle.Length <= room ? cleanTitle : room >= MinTitleRoom ? MailSafeText.Clean(cleanTitle, room) : null;
        }

        var parts = new List<string>();
        if (cleanTitle is not null)
        {
            parts.Add(cleanTitle);
        }

        parts.AddRange(rest);
        return parts.Count == 0 ? noDetails + (MailSafeText.Clean(groupName) ?? "iPath") : $"{lead} {string.Join(Separator, parts)}";
    }

    public const int TitleMaxLength = 80;

    // "Brust (C50.4)"; the code alone when there is no name (or the name is the code); the name alone when there is no code.
    public static string? Region(string? name, string? code)
    {
        if (name is null)
        {
            return code;
        }

        return code is null || string.Equals(name, code, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({code})";
    }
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
        // Runes, so a character outside the basic plane (an emoji, rare CJK) stays whole; a lone surrogate reads as the replacement character and is dropped.
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (Rune.IsWhiteSpace(rune) || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                builder.Append(' ');
            }
            else if (!Rune.IsControl(rune) && category is not (UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) && rune != Rune.ReplacementChar)
            {
                builder.Append(rune.ToString());
            }
        }

        var cleaned = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length == 0)
        {
            return null;
        }

        return cleaned.Length > maxLength ? Truncate(cleaned, maxLength) : cleaned;
    }

    // NOTIF4: a longer text for a mail body (the case description): line breaks stay (CR, LF, CRLF and the Unicode line and paragraph separators all become one LF), a tab
    // and any other white space become one space, control, invisible formatting (so no bidirectional override), unassigned and private-use characters are dropped, trailing
    // blanks of a line go, more than one empty line in a row becomes one. It is data: the caller escapes it where it goes into HTML.
    public static string? CleanMultiline(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder(text.Length);
        var previous = default(Rune);
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (rune.Value == '\n')
            {
                if (previous.Value != '\r')
                {
                    builder.Append('\n');
                }
            }
            else if (rune.Value == '\r' || category is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                builder.Append('\n');
            }
            else if (Rune.IsWhiteSpace(rune))
            {
                builder.Append(' ');
            }
            else if (!Rune.IsControl(rune) && category is not (UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse) && rune != Rune.ReplacementChar)
            {
                builder.Append(rune.ToString());
            }

            previous = rune;
        }

        var lines = builder.ToString().Split('\n').Select(l => l.TrimEnd()).ToList();
        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && kept.Count > 0 && kept[^1].Length == 0)
            {
                continue;
            }

            kept.Add(line);
        }

        var cleaned = string.Join('\n', kept).Trim('\n', ' ');
        return cleaned.Length == 0 ? null : cleaned;
    }

    // The text cut to at most maxLength characters (never inside a surrogate pair), at a line or word end when one is near, and the marker appended on its own line.
    public static string CutWithMarker(string text, int maxLength, string marker)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = maxLength;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        var head = text[..cut];
        var boundary = head.LastIndexOfAny(['\n', ' ']);
        if (boundary >= cut * 3 / 4)
        {
            head = head[..boundary];
        }

        return head.TrimEnd() + "\n" + marker;
    }

    // At most maxLength characters including the "…", never cutting a surrogate pair in half.
    private static string Truncate(string text, int maxLength)
    {
        var cut = maxLength - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut].TrimEnd() + "…";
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
