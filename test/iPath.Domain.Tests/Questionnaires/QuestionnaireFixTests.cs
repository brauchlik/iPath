using System.Text;
using System.Text.Json;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;

namespace iPath.Domain.Tests.Questionnaires;

// Q1 fix round: duplicate keys, id rules, and cleaning of the display text taken from an upload.
public sealed class QuestionnaireFixTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 12, 0, 0, TimeSpan.Zero);

    private static Result<FhirQuestionnaireFile, Error> Parse(string json) => FhirQuestionnaireFile.Parse(Encoding.UTF8.GetBytes(json), 4096);

    private static FhirQuestionnaireFile FileWith(string id, string? title = null) =>
        Parse($$"""{"resourceType":"Questionnaire","id":"{{id}}","title":{{(title is null ? "null" : JsonSerializer.Serialize(title))}},"item":[]}""").Value;

    private static Result<NewQuestionnaire, Error> Create(FhirQuestionnaireFile file, string? fhirId = null, string? fileName = null) =>
        Questionnaire.Create(Guid.NewGuid(), Guid.NewGuid(), file, fhirId, null, QuestionnaireUsage.Annotation, fileName, Now);

    private static NewQuestionnaire NewOne() => Create(FileWith("form-a")).Value;

    [Fact(Timeout = 60_000)]
    public void Create_UnderscoreInTheFileIdWithValidOverride_StoresTheOverrideAlsoInTheJson()
    {
        var created = Create(FileWith("lymph_node"), "lymphnode-cd").Value;

        created.Questionnaire.FhirId.Should().Be("lymphnode-cd");
        created.Version.Json.Should().Contain("\"id\":\"lymphnode-cd\"");
    }

    [Fact(Timeout = 60_000)]
    public void Create_UnderscoreInTheFileIdWithInvalidOverride_ReturnsFhirIdInvalid()
    {
        Create(FileWith("lymph_node"), "also_bad").Error.Should().Be(QuestionnaireErrors.FhirIdInvalid);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(false)]
    [InlineData(true)]
    public void AddVersion_UnderscoreInTheFileId_ReturnsFhirIdInvalidAlsoWhenImportingAnyway(bool importAnyway)
    {
        var created = NewOne();

        var result = created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, FileWith("a_b"), importAnyway, null, Now);

        result.Error.Should().Be(QuestionnaireErrors.FhirIdInvalid);
        created.Version.Status.Should().Be(QuestionnaireVersionStatus.Active);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("\u212A-form")]
    [InlineData("form-\u212A")]
    public void Create_KelvinSignInTheFileId_IsRefusedNotFoldedToK(string id)
    {
        var file = FileWith(id);

        file.Id.Should().Contain("\u212A");
        Create(file).Error.Should().Be(QuestionnaireErrors.FhirIdInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Create_KelvinSignInTheOverride_ReturnsFhirIdInvalid()
    {
        Create(FileWith("form-a"), "\u212A-form").Error.Should().Be(QuestionnaireErrors.FhirIdInvalid);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("""{"resourceType":"Questionnaire","id":"a","id":"b","item":[]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"a","item":[{"linkId":"1","linkId":"2"}]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"a","item":[{"linkId":"1","extension":[{"url":"x","url":"y"}]}]}""")]
    [InlineData("""{"resourceType":"Questionnaire","id":"a","item":[{"linkId":"1","answerOption":[{"valueCoding":{"code":"1","code":"2"}}]}]}""")]
    public void Parse_RepeatedPropertyName_ReturnsNotJson(string json)
    {
        Parse(json).Error.Should().Be(QuestionnaireErrors.NotJson);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("ABC", "abc", true)]
    [InlineData(" abc", "abc", true)]
    [InlineData("abc", "abc", false)]
    public void IdRewritten_StoredIdDiffersFromTheUploadedSpelling_IsTrue(string uploaded, string stored, bool rewritten)
    {
        var file = FileWith(uploaded);

        file.Id.Should().Be(stored);
        file.UploadedId.Should().Be(uploaded);
        file.IdRewritten.Should().Be(rewritten);
    }

    [Fact(Timeout = 60_000)]
    public void AddVersion_IdDiffersOnlyInCase_RaisesVersionAddedWithIdRewritten()
    {
        var created = NewOne();
        created.Questionnaire.ClearDomainEvents();

        created.Questionnaire.AddVersion(Guid.NewGuid(), created.Version, FileWith("FORM-A"), false, null, Now);

        created.Questionnaire.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<QuestionnaireVersionAdded>()
            .Which.IdRewritten.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("C77")]
    [InlineData("c42.2")]
    public void ChangeSettings_AsciiTopographyCode_IsAccepted(string code)
    {
        NewOne().Questionnaire
            .ChangeSettings(0, "N", QuestionnaireUsage.Annotation, [code], QuestionnaireTextMode.AnswerList, null, Now)
            .IsSuccess.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("C\u0667\u0667")]
    [InlineData("C7\u0667")]
    [InlineData("C77.\u0667")]
    public void ChangeSettings_NonAsciiDigitsInTopographyCode_ReturnsBodySiteInvalid(string code)
    {
        var result = NewOne().Questionnaire
            .ChangeSettings(0, "N", QuestionnaireUsage.Annotation, [code], QuestionnaireTextMode.AnswerList, null, Now);

        result.Error.Should().Be(QuestionnaireErrors.BodySiteInvalid);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("a\u202Egnp.exe", "agnp.exe")]
    [InlineData("zero\u200Bwidth", "zerowidth")]
    [InlineData("tab\tbell\a", "tabbell")]
    public void Create_ControlOrFormCharactersInTheTitle_AreStrippedFromTheName(string title, string expected)
    {
        Create(FileWith("x", title)).Value.Questionnaire.Name.Should().Be(expected);
    }

    [Fact(Timeout = 60_000)]
    public void Create_NulInTheTitle_ReturnsNameInvalid()
    {
        Create(FileWith("x", "a\0b")).Error.Should().Be(QuestionnaireErrors.NameInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Create_TitleOfOnlyFormatCharacters_FallsBackToTheFhirId()
    {
        Create(FileWith("x", "\u200B\u200B")).Value.Questionnaire.Name.Should().Be("x");
    }

    [Fact(Timeout = 60_000)]
    public void Create_LongTitleEndingInAnEmojiAtTheCut_IsCutBeforeTheEmoji()
    {
        var title = new string('a', Questionnaire.NameMaxLength - 1) + "\U0001F600";

        var name = Create(FileWith("x", title)).Value.Questionnaire.Name;

        name.Should().Be(new string('a', Questionnaire.NameMaxLength - 1));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("a\u202Egnp.exe", "agnp.exe")]
    [InlineData("C:\\dir\\form\u200B.json", "form.json")]
    [InlineData("a\0b.json", null)]
    public void Create_FileName_IsCleanedLikeACaseImageFileName(string fileName, string? expected)
    {
        Create(FileWith("x"), fileName: fileName).Value.Version.FileName.Should().Be(expected);
    }

    [Fact(Timeout = 60_000)]
    public void Create_LongFileNameEndingInAnEmojiAtTheCut_IsCutBeforeTheEmoji()
    {
        var fileName = new string('a', QuestionnaireVersion.FileNameMaxLength - 1) + "\U0001F600";

        var stored = Create(FileWith("x"), fileName: fileName).Value.Version.FileName;

        stored.Should().Be(new string('a', QuestionnaireVersion.FileNameMaxLength - 1));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("a\u202Egnp", "agnp")]
    [InlineData("a\u200Bb", "ab")]
    public void ChangeSettings_ControlOrFormCharactersInTheName_AreStripped(string name, string expected)
    {
        var created = NewOne();

        created.Questionnaire
            .ChangeSettings(0, name, QuestionnaireUsage.Annotation, [], QuestionnaireTextMode.AnswerList, null, Now)
            .IsSuccess.Should().BeTrue();

        created.Questionnaire.Name.Should().Be(expected);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("a\0b", "Questionnaire.NameInvalid")]
    [InlineData("\u200B", "Questionnaire.NameRequired")]
    public void ChangeSettings_NulOrOnlyFormCharactersInTheName_IsRefused(string name, string code)
    {
        var result = NewOne().Questionnaire
            .ChangeSettings(0, name, QuestionnaireUsage.Annotation, [], QuestionnaireTextMode.AnswerList, null, Now);

        result.Error.Code.Should().Be(code);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("abc", 5, "abc")]
    [InlineData("abcdef", 3, "abc")]
    [InlineData("ab\U0001F600", 3, "ab")]
    [InlineData("ab\U0001F600", 4, "ab\U0001F600")]
    [InlineData("ae\u0301x", 2, "a")]
    public void CutAtTextElement_NeverSplitsAnElement(string value, int max, string expected)
    {
        TextLimit.CutAtTextElement(value, max).Should().Be(expected);
    }
}
