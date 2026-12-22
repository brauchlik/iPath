using iPath.Application.Mail;

namespace iPath.Api.Tests.Mail;

public sealed class CaseSummaryTemplatesTests
{
    private static readonly CaseTemplateFields Full = new("Mamma-PE links", "Second opinion", "A-1", "Breast", "C50.4", "Biopsy", "Left", "Proximal", "Metaphysis", "Biopsy material", "54", "female");

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Defaults_FullFields()
    {
        CaseSummaryTemplates.RenderSummary(CaseSummaryTemplates.SummaryDefault, Full)
            .Should().Be("Mamma-PE links · Breast (C50.4) · Biopsy material · 54 female");
        CaseSummaryTemplates.RenderTitle(CaseSummaryTemplates.TitleDefault, Full)
            .Should().Be("Breast · Biopsy material · 54 female");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void EmptyFields_SeparatorsAndBracketsDisappear_WhitespaceCollapses()
    {
        CaseSummaryTemplates.RenderSummary(CaseSummaryTemplates.SummaryDefault, new CaseTemplateFields(Title: "Only title"))
            .Should().Be("Only title");
        CaseSummaryTemplates.RenderSummary(CaseSummaryTemplates.SummaryDefault, new CaseTemplateFields(BodySite: "Breast", MaterialKind: "Biopsy"))
            .Should().Be("Breast · Biopsy");
        CaseSummaryTemplates.RenderSummary("{title} · {bodySite} ({bodySiteCode})", new CaseTemplateFields(Title: "T", BodySite: "Breast"))
            .Should().Be("T · Breast");
        CaseSummaryTemplates.RenderSummary("{age} {sex}", new CaseTemplateFields(Sex: "female")).Should().Be("female");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Length_TitleShortenedFirst_ThenEndCut()
    {
        var longTitle = new string('x', 200);
        var summary = CaseSummaryTemplates.RenderSummary(CaseSummaryTemplates.SummaryDefault, Full with { Title = longTitle }, 80);
        summary.Length.Should().BeLessThanOrEqualTo(80);
        summary.Should().StartWith("xxx").And.Contain("… · Breast");
        var title = CaseSummaryTemplates.RenderTitle(CaseSummaryTemplates.TitleDefault, Full with { BodySite = new string('y', 200) });
        title.Length.Should().BeLessThanOrEqualTo(CaseSummaryTemplates.MaxLength);
        title.Should().EndWith("…");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Validation_UnknownPlaceholderAndTitleInTitleTemplate_Refused()
    {
        CaseSummaryTemplates.Validate("{unknown}", false, "CaseTemplate.Invalid", "summaryTemplate").IsFailure.Should().BeTrue();
        CaseSummaryTemplates.Validate("{title} · {bodySite}", true, "CaseTemplate.Invalid", "titleTemplate").IsFailure.Should().BeTrue();
        CaseSummaryTemplates.Validate("{bodySite} ({bodySiteCode})", false, "CaseTemplate.Invalid", "summaryTemplate").IsSuccess.Should().BeTrue();
    }
}
