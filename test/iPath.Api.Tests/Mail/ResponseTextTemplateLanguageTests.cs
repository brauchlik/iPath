using iPath.Application.Mail;
using iPath.Domain.Questionnaires;

namespace iPath.Api.Tests.Mail;

// TPLLANG1: the template follows the FORM's language, not the reader's (form content is never translated). Same rule as the page's templateFor (see the "tpllang-*" cases of
// test/fixtures/case-text/parity.json, which ResponseTextParityTests checks against the page's output).
public sealed class ResponseTextTemplateLanguageTests
{
    private static readonly QuestionnaireTextTemplate En = new() { Language = "en", Text = "Age {age}" };
    private static readonly QuestionnaireTextTemplate De = new() { Language = "de", Text = "Alter {age}" };
    private static readonly QuestionnaireTextTemplate Fr = new() { Language = "fr", Text = "Âge {age}" };

    private static QuestionnaireTextTemplate Blank(string language) => new() { Language = language, Text = "  \n " };

    private static string? Pick(string reader, string? form, params QuestionnaireTextTemplate[] templates) => ResponseText.TemplateFor(templates, reader, form);

    [Fact(Timeout = 60_000)]
    public void TemplateFor_FormLanguage_BeatsTheReadersLanguage()
    {
        Pick("en", "de", En, De).Should().Be("Alter {age}");
        Pick("fr", "de", En, De).Should().Be("Alter {age}");
        Pick("de", "en", En, De).Should().Be("Age {age}");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("de-CH")]
    [InlineData("DE")]
    [InlineData("de_CH")]
    [InlineData(" de ")]
    public void TemplateFor_PrimarySubtag_IsComparedCaseInsensitive(string form) => Pick("en", form, En, De).Should().Be("Alter {age}");

    [Fact(Timeout = 60_000)]
    public void TemplateFor_FormWithLanguageButNoMatch_IsTheOnlyTemplateOrNone()
    {
        Pick("de", "de", En).Should().Be("Age {age}");
        Pick("de", "de", En, Blank("de")).Should().Be("Age {age}");
        Pick("de", "de", En, Fr).Should().BeNull();
        Pick("de", "de", Blank("de"), En, Fr).Should().BeNull("a blank template of the form's language is no match");
    }

    [Fact(Timeout = 60_000)]
    public void TemplateFor_FormWithoutLanguage_KeepsTheReadersLanguage_ElseTheOnlyTemplate()
    {
        Pick("de", null, En, De).Should().Be("Alter {age}");
        Pick("en", null, En, De).Should().Be("Age {age}");
        Pick("fr", null, En, De).Should().BeNull();
        Pick("fr", null, De, Blank("fr")).Should().Be("Alter {age}");
        Pick("fr", " ", En, De).Should().BeNull("a blank language is no language, so the reader's language rule applies");
        Pick("fr", "-CH", En, De).Should().BeNull();
        ResponseText.TemplateFor([], "en", null).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void FormText_ReadsTheLanguageFromTheQuestionnaire_ToleratesAnythingElse()
    {
        const string items = "\"item\":[{\"linkId\":\"age\",\"text\":\"Age\",\"type\":\"integer\"}]";
        const string response = """{"item":[{"linkId":"age","answer":[{"valueInteger":54}]}]}""";
        string Text(string questionnaire, string reader, params QuestionnaireTextTemplate[] templates) =>
            ResponseText.FormText(questionnaire, response, QuestionnaireTextMode.Template, templates, reader, TextWords.For(reader)).Text;

        Text("{\"language\":\"de\"," + items + "}", "en", En, De).Should().Be("Alter 54");
        Text("{\"language\":\"de-CH\"," + items + "}", "fr", En, De).Should().Be("Alter 54");
        Text("{" + items + "}", "en", En, De).Should().Be("Age 54");
        Text("{\"language\":42," + items + "}", "de", En, De).Should().Be("Alter 54", "not a string: no language, the reader's language rules");
        Text("{\"language\":\"fr\"," + items + "}", "de", En, De).Should().Be("Age: 54", "no template of the form's language and two others: the answer list");
    }

    // TPLLANG1 addendum: an empty placeholder takes its punctuation-only separator with it (the page's templateLine; more cases in the parity fixture, "tplsep-*").
    [Theory(Timeout = 60_000)]
    [InlineData("{sex}, {age}, {side}", "sex,age,side", "Female, 68 years, Left")]
    [InlineData("{sex}, {age}, {side}", "sex,side", "Female, Left")]
    [InlineData("{sex}, {age}, {side}", "sex", "Female")]
    [InlineData("{sex}, {age}, {side}", "age,side", "68 years, Left")]
    [InlineData("{sex}, {age}, {side}", "side", "Left")]
    [InlineData("{sex} · {age} ; {side}", "sex,side", "Female ; Left")]
    [InlineData("Side: {side}, {age}", "age", "Side: 68 years")]
    [InlineData("{sex} and {age}", "sex", "Female and")]
    [InlineData("Head\nSymptoms: {side}\n{sex}, {age}\nTail", "sex", "Head\nFemale\nTail")]
    [InlineData("Head\nSymptoms: {side}\n{sex}, {age}\nTail", "", "Head\nTail")]
    public void FormText_EmptyPlaceholder_TakesItsSeparatorWithIt(string template, string answered, string expected)
    {
        var values = new Dictionary<string, string> { ["sex"] = "Female", ["age"] = "68 years", ["side"] = "Left" };
        var items = string.Join(',', answered.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => $"{{\"linkId\":\"{id}\",\"answer\":[{{\"valueString\":\"{values[id]}\"}}]}}"));
        var result = ResponseText.FormText("{\"item\":[]}", "{\"item\":[" + items + "]}", QuestionnaireTextMode.Template, [new() { Language = "en", Text = template }], "en", TextWords.For("en"));

        result.Text.Should().Be(expected);
    }
}
