using System.Text;
using iPath.Domain.Questionnaires;

namespace iPath.Domain.Tests.Questionnaires;

// QCOMM1: a community's own text mode and templates, checked by the global rules, and the one fallback rule (QuestionnaireText.EffectiveText).
public sealed class CommunityTextOverrideTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static readonly QuestionnaireTextTemplate GlobalEn = new() { Language = "en", Text = "Global {q1}" };

    private static Questionnaire Form()
    {
        var id = $"form-{Guid.NewGuid():N}";
        var file = FhirQuestionnaireFile.Parse(Encoding.UTF8.GetBytes($$"""{"resourceType":"Questionnaire","id":"{{id}}","item":[{"linkId":"q1"}]}"""), 1024).Value;
        var questionnaire = Questionnaire.Create(Guid.NewGuid(), Guid.NewGuid(), file, null, null, QuestionnaireUsage.CaseDescription, "a.json", Now).Value.Questionnaire;
        questionnaire.ChangeSettings(questionnaire.Revision, "Form", QuestionnaireUsage.CaseDescription, ["C44"], QuestionnaireTextMode.Summary, [new("en", GlobalEn.Text)], Now)
            .IsSuccess.Should().BeTrue();
        return questionnaire;
    }

    private static CommunityQuestionnaireLink Link(Questionnaire form, CommunityTextOverride text, QuestionnaireUsage usage = QuestionnaireUsage.CaseDescription)
    {
        var link = CommunityQuestionnaireLink.Create(Guid.NewGuid(), Guid.NewGuid(), usage, new CheckedLink(form.Id, 0, null));
        link.SetText(text);
        return link;
    }

    [Theory(Timeout = 60_000)]
    [InlineData("it", "Text", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData(null, "Text", "Questionnaire.TemplateLanguageInvalid")]
    [InlineData("en", "long", "Questionnaire.TemplateLength")]
    public void Check_BadTemplate_IsRefusedByTheGlobalRule(string? language, string text, string code)
    {
        var body = text == "long" ? new string('x', Questionnaire.TemplateMaxLength + 1) : text;

        var result = CommunityTextOverride.Check(null, [new(language, body)]);

        result.Error.Code.Should().Be(code);
    }

    [Fact(Timeout = 60_000)]
    public void Check_LanguageTwice_And_UnknownMode_AreRefused()
    {
        CommunityTextOverride.Check(null, [new("de", "a"), new("de", "b")]).Error.Should().Be(QuestionnaireErrors.TemplateLanguageTwice);
        CommunityTextOverride.Check("Fancy", null).Error.Should().Be(QuestionnaireErrors.UnknownTextMode);
        CommunityTextOverride.Check("2", null).Error.Should().Be(QuestionnaireErrors.UnknownTextMode);
    }

    [Fact(Timeout = 60_000)]
    public void Check_BlankModeAndEmptyTemplates_AreTheGlobalSetting()
    {
        var result = CommunityTextOverride.Check("  ", [new("en", "   ")]);

        result.Value.Should().Be(CommunityTextOverride.None);
        result.Value.IsEmpty.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void EffectiveText_NoLink_IsGlobal()
    {
        var form = Form();

        var effective = QuestionnaireText.EffectiveText(form, null);

        effective.TextMode.Should().Be(QuestionnaireTextMode.Summary);
        effective.Templates.Should().Equal(GlobalEn);
    }

    [Fact(Timeout = 60_000)]
    public void EffectiveText_LinkWithoutOverride_IsGlobal()
    {
        var form = Form();
        var link = Link(form, CommunityTextOverride.None);

        link.TextMode.Should().BeNull();
        link.Templates.Should().BeNull();
        QuestionnaireText.EffectiveText(form, link).Should().BeEquivalentTo(QuestionnaireText.EffectiveText(form, null));
    }

    [Fact(Timeout = 60_000)]
    public void EffectiveText_ModeOnly_KeepsTheGlobalTemplates()
    {
        var form = Form();
        var link = Link(form, CommunityTextOverride.Check("Template", null).Value);

        var effective = QuestionnaireText.EffectiveText(form, link);

        effective.TextMode.Should().Be(QuestionnaireTextMode.Template);
        effective.Templates.Should().Equal(GlobalEn);
    }

    [Fact(Timeout = 60_000)]
    public void EffectiveText_TemplatesOnly_KeepsTheGlobalMode()
    {
        var form = Form();
        var link = Link(form, CommunityTextOverride.Check(null, [new("de", "Eigen {q1}")]).Value);

        var effective = QuestionnaireText.EffectiveText(form, link);

        effective.TextMode.Should().Be(QuestionnaireTextMode.Summary);
        effective.Templates.Should().Equal(new QuestionnaireTextTemplate { Language = "de", Text = "Eigen {q1}" });
    }

    [Fact(Timeout = 60_000)]
    public void EffectiveText_Both_AreTheCommunitys()
    {
        var form = Form();
        var link = Link(form, CommunityTextOverride.Check("answerlist", [new("fr", "Propre {q1}")]).Value);

        var effective = QuestionnaireText.EffectiveText(form, link);

        effective.TextMode.Should().Be(QuestionnaireTextMode.AnswerList);
        effective.Templates.Should().Equal(new QuestionnaireTextTemplate { Language = "fr", Text = "Propre {q1}" });
    }

    [Fact(Timeout = 60_000)]
    public void LinkFor_RowsOfOnePair_TakesTheFirstByUsage()
    {
        var form = Form();
        var annotation = Link(form, CommunityTextOverride.None, QuestionnaireUsage.Annotation);
        var description = Link(form, CommunityTextOverride.None, QuestionnaireUsage.CaseDescription);

        QuestionnaireText.LinkFor([annotation, description]).Should().BeSameAs(description);
        QuestionnaireText.LinkFor([]).Should().BeNull();
    }
}
