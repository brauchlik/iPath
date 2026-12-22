using iPath.Application.Mail;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Files;

namespace iPath.Api.Tests.Mail;

// NOTIF4: the plain text of the case description in the new-case mail. No host.
public sealed class NewCaseContentTests
{
    private const string Form = """{"resourceType":"Questionnaire","item":[{"linkId":"mat","text":"Material","type":"choice"},{"linkId":"note","text":"Note","type":"string"}]}""";

    private static CaseFormInput FormWith(string response, QuestionnaireTextMode mode = QuestionnaireTextMode.AnswerList, string name = "Sample form") =>
        new(name, Form, response, mode, []);

    private static string Answers(string note) =>
        "{\"item\":[{\"linkId\":\"mat\",\"answer\":[{\"valueCoding\":{\"code\":\"core\",\"display\":\"Core biopsy\"}}]},{\"linkId\":\"note\",\"answer\":[{\"valueString\":"
        + System.Text.Json.JsonSerializer.Serialize(note) + "}]}]}";

    [Fact(Timeout = 60_000)]
    public void Build_FactsFormAndSenderComment_InThePagesOrder_ForEachLanguage()
    {
        var forms = new[] { FormWith(Answers("stable")) };
        NewCaseContent.Build("en", "Breast (C50.4)", "Histology", forms, "Please check the margins.", false).Should().Be(
            "Body site: Breast (C50.4)\nMaterial: Histology\n\nSample form · form\nMaterial: Core biopsy\nNote: stable\n\nSender's comment\nPlease check the margins.");
        NewCaseContent.Build("de", "Brust (C50.4)", "Histologie", forms, "Bitte Ränder prüfen.", false).Should().Be(
            "Lokalisation: Brust (C50.4)\nMaterial: Histologie\n\nSample form · Formular\nMaterial: Core biopsy\nNote: stable\n\nKommentar der Einsendung\nBitte Ränder prüfen.");
        NewCaseContent.Build("fr", "Sein (C50.4)", "Histologie", forms, "Merci.", false).Should().Be(
            "Localisation: Sein (C50.4)\nMatériel: Histologie\n\nSample form · formulaire\nMaterial: Core biopsy\nNote: stable\n\nCommentaire de l’envoi\nMerci.");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TemplateWithMarkdown_MailGetsPlainText_MarksGone_ValuesUntouched()
    {
        // TPLMD1: the mail is plain text: the template's marks are removed, a bullet reads "- item", and an answer that looks like Markdown stays as typed. The line breaks stay.
        var templates = new List<QuestionnaireTextTemplate> { new() { Language = "en", Text = "# Findings\n**Material:** {mat}\n- *Note:* {note}" } };
        var form = new CaseFormInput("F", Form, Answers("**stable** # x"), QuestionnaireTextMode.Template, templates);
        NewCaseContent.Build("en", null, null, [form], null, false).Should().Be("F · form\nFindings\nMaterial: Core biopsy\n- Note: **stable** # x");
    }

    [Fact(Timeout = 60_000)]
    public void Build_SenderCommentWithoutAForm_HasNoCommentLabel() =>
        NewCaseContent.Build("en", null, null, [], "Just the free text", false).Should().Be("Just the free text");

    [Fact(Timeout = 60_000)]
    public void Build_NothingToShow_IsNull()
    {
        NewCaseContent.Build("en", null, null, [], null, false).Should().BeNull();
        NewCaseContent.Build("en", " ", "\u200B", [FormWith("""{"item":[]}""")], "  \n ", false).Should().BeNull("a form without answers and a blank comment add nothing");
    }

    [Fact(Timeout = 60_000)]
    public void Build_SummaryMode_UsesTheReadableText_NotTheAnswerList()
    {
        var summary = new CaseFormInput("F", """{"item":[{"linkId":"g","text":"History","type":"group"}]}""", """{"item":[{"linkId":"g","item":[{"linkId":"a","text":"Pain","answer":[{"valueBoolean":true}]}]}]}""", QuestionnaireTextMode.Summary, []);
        NewCaseContent.Build("en", null, null, [summary], null, false).Should().Be("F · form\nHistory: Pain");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TemplateOfTheFormsLanguage_ForAnyReader_WordsAroundItStayTheReaders()
    {
        // TPLLANG1 + WIZTXT1: a German form read in English gets the German template and its own small words (yes/no), labels stay the reader's.
        var germanForm = """{"resourceType":"Questionnaire","language":"de","item":[{"linkId":"mat","text":"Material","type":"choice"},{"linkId":"pain","text":"Schmerz","type":"boolean"}]}""";
        var response = """{"item":[{"linkId":"mat","answer":[{"valueCoding":{"code":"core","display":"Stanzbiopsie"}}]},{"linkId":"pain","answer":[{"valueBoolean":true}]}]}""";
        var templates = new List<QuestionnaireTextTemplate>
        {
            new() { Language = "en", Text = "Material {mat}" },
            new() { Language = "de", Text = "Entnahme: {mat}; Schmerz: {pain}" },
        };
        var forms = new[] { new CaseFormInput("F", germanForm, response, QuestionnaireTextMode.Template, templates) };

        NewCaseContent.Build("en", "Breast", null, forms, null, false).Should().Be("Body site: Breast\n\nF · form\nEntnahme: Stanzbiopsie; Schmerz: ja");
        NewCaseContent.Build("de", "Brust", null, forms, null, false).Should().Be("Lokalisation: Brust\n\nF · Formular\nEntnahme: Stanzbiopsie; Schmerz: ja");
    }

    [Fact(Timeout = 60_000)]
    public void Build_UntrustedText_StaysText_NoMarkupIsInterpretedOrAdded()
    {
        var content = NewCaseContent.Build("en", null, null, [FormWith(Answers("<script>alert(1)</script> & <b>x</b>"))], "<img src=x onerror=alert(1)>\r\nsecond\u0007 line\u202E", false)!;
        content.Should().Contain("<script>alert(1)</script> & <b>x</b>", "the text part keeps the characters as they are; the HTML part escapes them");
        content.Should().Contain("<img src=x onerror=alert(1)>\nsecond line").And.NotContain("\r").And.NotContain("\u0007").And.NotContain("\u202E");
    }

    [Fact(Timeout = 60_000)]
    public void Build_LongText_IsCutWithAMarker_AtMostTheCapPlusTheMarker()
    {
        var content = NewCaseContent.Build("en", null, null, [], string.Join('\n', Enumerable.Repeat("a line of the free text of the case", 400)), false)!;
        content.Should().EndWith("[… shortened, the rest is in the case]");
        content.Length.Should().BeLessThan(NewCaseContent.MaxLength + 60);
        content[..^"\n[… shortened, the rest is in the case]".Length].Length.Should().BeLessThanOrEqualTo(NewCaseContent.MaxLength);

        var german = NewCaseContent.Build("de", null, null, [], new string('x', 10_000), false)!;
        german.Should().EndWith("[… gekürzt, den Rest zeigt der Fall]");
    }

    [Fact(Timeout = 60_000)]
    public void Build_TextCutInsideAPair_NeverLeavesALoneSurrogate()
    {
        var text = new string('x', NewCaseContent.MaxLength - 1) + "😀😀😀";
        var content = NewCaseContent.Build("en", null, null, [], text, false)!;
        content.Where(char.IsSurrogate).Should().BeEmpty();
    }

    [Fact(Timeout = 60_000)]
    public void Build_FormNameWithControlCharacters_IsOneCleanLine()
    {
        var content = NewCaseContent.Build("en", null, null, [FormWith(Answers("x"), name: "Bad\r\nname\u0000")], null, false)!;
        content.Split('\n')[0].Should().Be("Bad name · form");
    }

    [Fact(Timeout = 60_000)]
    public void Build_ResponseWithALoneSurrogate_DoesNotThrow_TheUnreadableFieldIsSkipped()
    {
        const string Raw = "{\"item\":[{\"linkId\":\"mat\",\"answer\":[{\"valueString\":\"x\\ud800y\"}]},{\"linkId\":\"note\",\"answer\":[{\"valueString\":\"readable\"}]}]}";
        NewCaseContent.Build("en", null, null, [FormWith(Raw)], null, false).Should().Be("Sample form · form\nNote: readable");
    }

    [Fact(Timeout = 60_000)]
    public void CleanMultiline_KeepsParagraphs_DropsControlAndInvisibleCharacters_CollapsesBlankRuns()
    {
        MailSafeText.CleanMultiline("a\r\nb\rc\u2028d\u2029e\n\n\n\nf\t g\u0000\u200B\u202E h  ").Should().Be("a\nb\nc\nd\ne\n\nf  g h");
        MailSafeText.CleanMultiline("  \r\n \t ").Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void LegacyHtml_AsText_BlocksBreakLines_LinksKeepTheirAddress_ScriptIsGone()
    {
        var sanitizer = new LegacyHtmlSanitizer();
        var text = sanitizer.ToText("<p>First <b>bold</b> line</p><div>Second<br>third</div><ul><li>one</li><li>two</li></ul><p>See <a href=\"https://example.org/x\">the page</a> and <a href=\"https://example.org/y\">https://example.org/y</a><script>alert(1)</script></p><p>Evil <a href=\"javascript:alert(1)\">link</a></p>");
        text.Should().Be("First bold line\nSecond\nthird\n• one\n• two\n\nSee the page (https://example.org/x) and https://example.org/y\nEvil link");
        text.Should().NotContain("alert").And.NotContain("<");
    }

    // TPLLANG1 addendum 2: the subject (switch on) already says body site and case type, so the body starts with the form's text.
    [Fact(Timeout = 60_000)]
    public void Build_SubjectCarriesDetails_NoFactsNoFormName_TextFirst_CommentLabelStays()
    {
        var forms = new[] { FormWith(Answers("stable")) };

        NewCaseContent.Build("en", "Breast (C50.4)", "Histology", forms, "Please check.", true).Should().Be("Material: Core biopsy\nNote: stable\n\nSender's comment\nPlease check.");
        NewCaseContent.Build("de", "Brust (C50.4)", "Histologie", forms, null, true).Should().Be("Material: Core biopsy\nNote: stable");
    }

    [Fact(Timeout = 60_000)]
    public void Build_SubjectDetailsOff_FactsAndFormNameStayAsBefore()
    {
        var forms = new[] { FormWith(Answers("stable")) };

        NewCaseContent.Build("en", "Breast (C50.4)", "Histology", forms, null, false).Should().Be("Body site: Breast (C50.4)\nMaterial: Histology\n\nSample form · form\nMaterial: Core biopsy\nNote: stable");
    }

    [Fact(Timeout = 60_000)]
    public void Build_SubjectCarriesDetails_TwoFormsWithText_KeepTheirNames_OneEmptyFormDoesNotCount()
    {
        var empty = FormWith("""{"item":[]}""", name: "Empty form");
        var two = new[] { FormWith(Answers("one"), name: "First"), FormWith(Answers("two"), name: "Second") };

        NewCaseContent.Build("en", "Breast", "Histology", two, "Comment", true).Should().Be(
            "First · form\nMaterial: Core biopsy\nNote: one\n\nSecond · form\nMaterial: Core biopsy\nNote: two\n\nSender's comment\nComment");
        NewCaseContent.Build("en", "Breast", "Histology", [two[0], empty], null, true).Should().Be("Material: Core biopsy\nNote: one", "only one form shows text: no name line");
    }

    [Fact(Timeout = 60_000)]
    public void Build_SubjectCarriesDetails_NoFormText_CommentAloneWithoutLabel_NothingAtAllIsNull()
    {
        NewCaseContent.Build("en", "Breast", "Histology", [FormWith("""{"item":[]}""")], "Just a comment", true).Should().Be("Just a comment");
        NewCaseContent.Build("en", "Breast", "Histology", [], null, true).Should().BeNull();
    }
}
