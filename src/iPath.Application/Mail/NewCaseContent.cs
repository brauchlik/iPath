using iPath.Domain.Questionnaires;

namespace iPath.Application.Mail;

// One form of the case as the page shows it: its name, the form version's JSON, the stored response and the questionnaire's text settings.
public sealed record CaseFormInput(string Name, string Questionnaire, string Response, QuestionnaireTextMode TextMode, IReadOnlyList<QuestionnaireTextTemplate> Templates);

// NOTIF4: the plain text of the case description for the new-case mail, in the recipient's language. It is what the case page shows under "Description":
//   1. the two clinical facts, body site (display text and code) and material;
//   2. for each form with at least one answer: the form's name line, then its readable text (ResponseText: template of the form's language, summary or answer list;
//      empty and "unanswered" answers left out);
//   3. the sender's free text (the case's description; an imported HTML description as its plain text), after a "Sender's comment" line when a form came first.
// TPLLANG1 (addendum 2): when the subject already carries body site and case type (subjectCarriesDetails, the community's CaseDetailsInMailSubject switch, the subject's own condition),
// the body starts with the readable text: (1) is left out, and so is the form's name line (2) when exactly ONE form shows text. With two or more forms the name lines stay, or the
// blocks could not be told apart. With the switch off the body is as before.
// NOT in it, whatever the case holds: title and subtitle (the title is the subject's, and only with its own setting), accession number, owner or any person, images and
// files, comments, blind opinions, other people's answers. The text is cut at MaxLength characters with a marker. Plain text only: the HTML part of the mail escapes it.
public static class NewCaseContent
{
    public const int MaxLength = 4000;

    // The text, or null when the case has nothing to show (the mail then has no content block).
    public static string? Build(string language, string? bodySite, string? material, IEnumerable<CaseFormInput> forms, string? comment, bool subjectCarriesDetails)
    {
        var words = Words.For(language);
        var textWords = TextWords.For(language);
        var blocks = new List<string>();
        var facts = new List<string>();
        if (MailSafeText.Clean(bodySite) is { } site)
        {
            facts.Add($"{words.BodySite}: {site}");
        }

        if (MailSafeText.Clean(material) is { } type)
        {
            facts.Add($"{words.Material}: {type}");
        }

        if (facts.Count > 0 && !subjectCarriesDetails)
        {
            blocks.Add(string.Join('\n', facts));
        }

        var shown = new List<(string? Name, string Text)>();
        foreach (var form in forms)
        {
            var result = ResponseText.FormText(form.Questionnaire, form.Response, form.TextMode, form.Templates, language, textWords);
            if (result.Count == 0)
            {
                continue;
            }

            var body = result.Mode == QuestionnaireTextMode.AnswerList ? AnswerLines(result.Groups) : result.Text;
            if (MailSafeText.CleanMultiline(body) is not { } cleaned)
            {
                continue;
            }

            shown.Add((MailSafeText.Clean(form.Name), cleaned));
        }

        // One form block whose subject already says body site and case type needs no name line; several blocks need theirs.
        var withNames = !(subjectCarriesDetails && shown.Count == 1);
        foreach (var (name, text) in shown)
        {
            blocks.Add(name is null || !withNames ? text : $"{string.Format(words.FormSource, name)}\n{text}");
        }

        var anyForm = shown.Count > 0;
        if (MailSafeText.CleanMultiline(comment) is { } free)
        {
            blocks.Add(anyForm ? $"{words.SenderComment}\n{free}" : free);
        }

        if (blocks.Count == 0)
        {
            return null;
        }

        return MailSafeText.CutWithMarker(string.Join("\n\n", blocks), MaxLength, words.Shortened);
    }

    // The case page's grouped answer list as lines: a group's name, then "question: answer" for each answered item.
    private static string AnswerLines(IReadOnlyList<AnswerGroup> groups)
    {
        var lines = new List<string>();
        foreach (var group in groups)
        {
            if (group.Group is not null)
            {
                lines.Add(group.Group);
            }

            lines.AddRange(group.Rows.Select(r => $"{r.Question}: {r.Answer}"));
        }

        return string.Join('\n', lines);
    }

    private sealed record Words(string BodySite, string Material, string FormSource, string SenderComment, string Shortened)
    {
        public static Words For(string language) => language switch
        {
            "de" => new("Lokalisation", "Material", "{0} · Formular", "Kommentar der Einsendung", "[… gekürzt, den Rest zeigt der Fall]"),
            "fr" => new("Localisation", "Matériel", "{0} · formulaire", "Commentaire de l’envoi", "[… abrégé, la suite est dans le cas]"),
            _ => new("Body site", "Material", "{0} · form", "Sender's comment", "[… shortened, the rest is in the case]"),
        };
    }
}
