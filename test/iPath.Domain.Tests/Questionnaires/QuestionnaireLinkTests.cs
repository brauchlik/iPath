using System.Text;
using iPath.Domain.Questionnaires;

namespace iPath.Domain.Tests.Questionnaires;

public sealed class QuestionnaireLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlySet<Guid> NoneLinked = new HashSet<Guid>();

    private static Questionnaire Form(QuestionnaireUsage usage = QuestionnaireUsage.Annotation, bool active = true, int versions = 1)
    {
        var id = $"form-{Guid.NewGuid():N}";
        var file = FhirQuestionnaireFile.Parse(Encoding.UTF8.GetBytes($$"""{"resourceType":"Questionnaire","id":"{{id}}","item":[{"linkId":"1"}]}"""), 1024).Value;
        var created = Questionnaire.Create(Guid.NewGuid(), Guid.NewGuid(), file, null, null, usage, "a.json", Now).Value;
        var current = created.Version;
        for (var number = 2; number <= versions; number++)
        {
            current = created.Questionnaire.AddVersion(Guid.NewGuid(), current, file, false, "a.json", Now).Value;
        }

        created.Questionnaire.SetActive(active, Now);
        return created.Questionnaire;
    }

    private static Dictionary<Guid, Questionnaire> Known(params Questionnaire[] forms) => forms.ToDictionary(f => f.Id);

    [Fact(Timeout = 60_000)]
    public void Check_TwoLinksOfOneQuestionnaire_IsRefused()
    {
        var form = Form();

        var result = QuestionnaireLinks.Check(
            QuestionnaireUsage.Annotation,
            [new LinkRequest(form.Id, null), new LinkRequest(form.Id, null)],
            Known(form),
            NoneLinked,
            false);

        result.Error.Should().Be(QuestionnaireLinkErrors.Duplicate);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(QuestionnaireUsage.CaseDescription)]
    [InlineData(QuestionnaireUsage.FollowUp)]
    [InlineData(QuestionnaireUsage.FinalAssessment)]
    public void Check_UsageDiffersFromTheQuestionnaires_IsRefused(QuestionnaireUsage asked)
    {
        var form = Form(QuestionnaireUsage.Annotation);

        var result = QuestionnaireLinks.Check(asked, [new LinkRequest(form.Id, null)], Known(form), NoneLinked, false);

        result.Error.Should().Be(QuestionnaireLinkErrors.UsageMismatch);
    }

    [Fact(Timeout = 60_000)]
    public void Check_UnknownQuestionnaire_IsRefused()
    {
        var result = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, [new LinkRequest(Guid.NewGuid(), null)], Known(), NoneLinked, false);

        result.Error.Should().Be(QuestionnaireLinkErrors.QuestionnaireNotFound);
    }

    [Fact(Timeout = 60_000)]
    public void Check_InactiveQuestionnaire_NewlyLinkedIsRefused_AlreadyLinkedMayStay()
    {
        var form = Form(active: false);
        var request = new[] { new LinkRequest(form.Id, null) };

        var added = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, request, Known(form), NoneLinked, false);
        var kept = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, request, Known(form), new HashSet<Guid> { form.Id }, false);

        added.Error.Should().Be(QuestionnaireLinkErrors.Inactive);
        kept.IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Check_List_PriorityIsTheIndex_FilterCleanedForCommunitiesOnly()
    {
        var first = Form();
        var second = Form();
        var requests = new[] { new LinkRequest(first.Id, [" c77.3 ", "C77.3", "C42"]), new LinkRequest(second.Id, ["C50"]) };

        var community = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, requests, Known(first, second), NoneLinked, true).Value;
        var group = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, requests, Known(first, second), NoneLinked, false).Value;

        community.Select(l => (l.QuestionnaireId, l.Priority)).Should().Equal((first.Id, 0), (second.Id, 1));
        community[0].BodySiteFilter.Should().Equal("C77.3", "C42");
        group.Should().OnlyContain(l => l.BodySiteFilter == null);
    }

    [Fact(Timeout = 60_000)]
    public void Check_BodySiteFilterNotACode_IsRefused_EmptyMeansNoFilter()
    {
        var form = Form();

        var bad = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, [new LinkRequest(form.Id, ["C7"])], Known(form), NoneLinked, true);
        var empty = QuestionnaireLinks.Check(QuestionnaireUsage.Annotation, [new LinkRequest(form.Id, [])], Known(form), NoneLinked, true);

        bad.Error.Should().Be(QuestionnaireLinkErrors.BodySiteInvalid);
        empty.Value.Single().BodySiteFilter.Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void Check_EmptyList_IsAValidReplacement()
    {
        QuestionnaireLinks.Check(QuestionnaireUsage.FollowUp, [], Known(), NoneLinked, false).Value.Should().BeEmpty();
    }
}
