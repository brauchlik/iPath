using System.Text;
using iPath.Domain.Questionnaires;

namespace iPath.Domain.Tests.Questionnaires;

public sealed class QuestionnaireTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);

    private static FhirQuestionnaireFile File(string id = "form-a", string? title = "A form") =>
        FhirQuestionnaireFile.Parse(
            Encoding.UTF8.GetBytes($$"""{"resourceType":"Questionnaire","id":"{{id}}","title":{{(title is null ? "null" : $"\"{title}\"")}},"item":[{"linkId":"1","item":[{"linkId":"1.1"},{"linkId":"1.2"}]},{"linkId":"2"}]}"""),
            1024).Value;

    private static NewQuestionnaire NewOne() =>
        Questionnaire.Create(Guid.NewGuid(), Guid.NewGuid(), File(), null, null, QuestionnaireUsage.Annotation, "a.json", Now).Value;

    [Fact(Timeout = 60_000)]
    public void Parse_NestedItems_CountsEveryItem()
    {
        File().ItemCount.Should().Be(4);
    }

    [Fact(Timeout = 60_000)]
    public void WithId_Rewrites_OnlyTheId()
    {
        var rewritten = File("form-a").WithId("form-b");

        rewritten.Id.Should().Be("form-b");
        rewritten.Json.Should().Contain("\"id\":\"form-b\"").And.Contain("\"title\":\"A form\"");
        rewritten.ItemCount.Should().Be(4);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("ok", true)]
    [InlineData("lymphnode-cd", true)]
    [InlineData("case_lymphnodes", false)]
    [InlineData("Ok", false)]
    [InlineData("a.b-c-d", true)]
    [InlineData("", false)]
    [InlineData("_x", false)]
    [InlineData("a b", false)]
    [InlineData("é", false)]
    public void IsValidId_Slug_FollowsTheRule(string id, bool valid)
    {
        FhirQuestionnaireFile.IsValidId(id).Should().Be(valid);
    }

    [Fact(Timeout = 60_000)]
    public void Parse_UpperCaseId_IsLowerCasedInTheIdAndInTheJson()
    {
        var file = File("Form-A");

        file.Id.Should().Be("form-a");
        file.Json.Should().Contain("\"id\":\"form-a\"");
    }

    [Fact(Timeout = 60_000)]
    public void Create_UnderscoreInTheFileIdWithoutOverride_ReturnsFhirIdInvalid()
    {
        var file = FhirQuestionnaireFile.Parse(
            System.Text.Encoding.UTF8.GetBytes("{\"resourceType\":\"Questionnaire\",\"id\":\"a_b\",\"item\":[]}"),
            1024).Value;

        var result = Questionnaire.Create(Guid.NewGuid(), Guid.NewGuid(), file, null, null, QuestionnaireUsage.Annotation, null, Now);

        result.Error.Should().Be(QuestionnaireErrors.FhirIdInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void AddVersion_IdDiffersOnlyInCase_IsNoMismatch()
    {
        var created = NewOne();

        var result = created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, File("FORM-A"), false, null, Now);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void Parse_OverTheCap_ReturnsTooLarge()
    {
        var result = FhirQuestionnaireFile.Parse(new byte[11], 10);

        result.Error.Code.Should().Be("Questionnaire.TooLarge");
    }

    [Fact(Timeout = 60_000)]
    public void Create_Valid_StartsActiveAtVersionOneAndRaisesCreated()
    {
        var created = NewOne();

        created.Questionnaire.Active.Should().BeTrue();
        created.Questionnaire.CurrentVersionNumber.Should().Be(1);
        created.Questionnaire.Revision.Should().Be(0);
        created.Version.Number.Should().Be(1);
        created.Version.Status.Should().Be(QuestionnaireVersionStatus.Active);
        created.Questionnaire.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<QuestionnaireCreated>();
    }

    [Fact(Timeout = 60_000)]
    public void AddVersion_OtherId_ReturnsMismatchAndChangesNothing()
    {
        var created = NewOne();

        var result = created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, File("other"), false, null, Now);

        result.Error.Code.Should().Be("Questionnaire.FhirIdMismatch");
        created.Version.Status.Should().Be(QuestionnaireVersionStatus.Active);
        created.Questionnaire.CurrentVersionNumber.Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public void AddVersion_OtherIdImportAnyway_RetiresTheOldOneAndStoresTheQuestionnairesId()
    {
        var created = NewOne();

        var added = created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, File("other"), true, "b.json", Now).Value;

        created.Version.Status.Should().Be(QuestionnaireVersionStatus.Retired);
        added.Number.Should().Be(2);
        added.Status.Should().Be(QuestionnaireVersionStatus.Active);
        added.Json.Should().Contain("\"id\":\"form-a\"");
        created.Questionnaire.CurrentVersionNumber.Should().Be(2);
        created.Questionnaire.Revision.Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public void AddVersion_NotTheActiveVersion_Throws()
    {
        var created = NewOne();
        var added = created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, File(), false, null, Now).Value;

        var act = () => created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, File(), false, null, Now);

        act.Should().Throw<InvalidOperationException>();
        added.Status.Should().Be(QuestionnaireVersionStatus.Active);
    }

    [Fact(Timeout = 60_000)]
    public void ChangeSettings_StaleRevision_ReturnsRevisionConflict()
    {
        var created = NewOne();

        var result = created.Questionnaire.ChangeSettings(5, "Name", QuestionnaireUsage.Annotation, [], QuestionnaireTextMode.AnswerList, null, Now);

        result.Error.Should().Be(QuestionnaireErrors.RevisionConflict);
    }

    [Fact(Timeout = 60_000)]
    public void ChangeSettings_Valid_NormalizesBodySitesAndBumpsTheRevisionOnce()
    {
        var created = NewOne();

        var result = created.Questionnaire.ChangeSettings(0, " New ", QuestionnaireUsage.FollowUp, [" c77 ", "C77", "c42.2"], QuestionnaireTextMode.Template, null, Now);

        result.IsSuccess.Should().BeTrue();
        created.Questionnaire.Settings.BodySites.Should().Equal("C77", "C42.2");
        created.Questionnaire.Name.Should().Be("New");
        created.Questionnaire.Revision.Should().Be(1);
        created.Questionnaire.CurrentVersionNumber.Should().Be(1, "settings are not versioned");
    }

    [Fact(Timeout = 60_000)]
    public void SetActive_SameValue_DoesNothing()
    {
        var created = NewOne();
        created.Questionnaire.ClearDomainEvents();

        created.Questionnaire.SetActive(true, Now);

        created.Questionnaire.Revision.Should().Be(0);
        created.Questionnaire.DomainEvents.Should().BeEmpty();
    }
}
