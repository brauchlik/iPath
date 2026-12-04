using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Cases;
using iPath.Application.Questionnaires;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Questionnaires;

// CTPL1: a questionnaire has a main usage and additional usages ("also usable as comment template" is the additional usage Annotation).
// Every test builds its own community, group and case; the questionnaires are global and named per test.
public abstract class CommentTemplateTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    // Answers of a case-description form, including the case-type item the wizard would write through to the case.
    private const string Answers = """{"resourceType":"QuestionnaireResponse","status":"completed","item":[{"linkId":"case-type","answer":[{"valueCoding":{"code":"biopsy"}}]},{"linkId":"g0.q","answer":[{"valueString":"fine"}]}]}""";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LinkPut_MainUsageAdditionalUsageNeitherAndDuplicate_AdditionalIsAcceptedOnlyForItsUsage()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Both", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        var version = (await GetLinksAsync(scene, scene.Community)).Version;

        var main = await PutLinksAsync(scene, version, "CaseDescription", template);
        var additional = await PutLinksAsync(scene, version + 1, "Annotation", template);
        var neither = await PutLinksAsync(scene, version + 2, "FollowUp", template);
        var duplicate = await PutLinksAsync(scene, version + 2, "Annotation", template, template);

        main.StatusCode.Should().Be(HttpStatusCode.OK, await main.Content.ReadAsStringAsync(Ct));
        additional.StatusCode.Should().Be(HttpStatusCode.OK, await additional.Content.ReadAsStringAsync(Ct));
        neither.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await neither.ProblemCodeAsync(Ct)).Should().Be("QuestionnaireLink.UsageMismatch");
        (await duplicate.ProblemCodeAsync(Ct)).Should().Be("QuestionnaireLink.Duplicate");
        var rows = await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == scene.Community).Select(l => l.Usage).ToListAsync(Ct));
        rows.Should().BeEquivalentTo([QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_RemovingAnAdditionalUsageThatIsLinked_409UsageInUseWithTheNumberOfLinks_AllowedOnceUnlinked()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Used", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        var second = await _factory.CreateGroupAsync(scene.Community, GroupMembershipMode.Inherit, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.Annotation, Ct);
        await TestQuestionnaires.LinkToGroupAsync(_factory, second.Id, template, QuestionnaireUsage.Annotation, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.CaseDescription, Ct);

        var blocked = await SaveSettingsAsync(scene, template, "CaseDescription", []);
        await _factory.SaveAsync(db => db.GroupQuestionnaireLinks.RemoveRange(db.GroupQuestionnaireLinks.Where(l => l.QuestionnaireId == template)), Ct);
        var stillBlocked = await SaveSettingsAsync(scene, template, "CaseDescription", []);
        await _factory.SaveAsync(db => db.CommunityQuestionnaireLinks.RemoveRange(db.CommunityQuestionnaireLinks.Where(l => l.QuestionnaireId == template && l.Usage == QuestionnaireUsage.Annotation)), Ct);
        var allowed = await SaveSettingsAsync(scene, template, "CaseDescription", []);

        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.UsageInUse");
        (await blocked.Content.ReadAsStringAsync(Ct)).Should().Contain("2 link(s)");
        (await stillBlocked.Content.ReadAsStringAsync(Ct)).Should().Contain("1 link(s)");
        allowed.StatusCode.Should().Be(HttpStatusCode.OK, await allowed.Content.ReadAsStringAsync(Ct));
        (await allowed.Content.ReadFromJsonAsync<QuestionnaireSettingsDto>(JsonOptions, Ct))!.AlsoUsages.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_MainUsageChangeKeepsItsRule_LinkedMain409UsageLinked_AdditionalUsagesAreValidated()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Main", ["C44"], QuestionnaireUsage.CaseDescription);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.CaseDescription, Ct);

        var blocked = await SaveSettingsAsync(scene, template, "FollowUp", []);
        var invalid = await SaveSettingsAsync(scene, template, "CaseDescription", ["CaseDescription"]);
        var unknown = await SaveSettingsAsync(scene, template, "CaseDescription", ["Nothing"]);

        (await blocked.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.UsageLinked");
        (await invalid.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.AlsoUsageInvalid");
        (await unknown.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.AlsoUsageInvalid");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Offered_MainAndAdditionalUsage_ByBodySite_InTheCommentFormsThePickersAndTheAdminFilter()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Template", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        var otherSite = await SeedAsync("Other site", ["C50"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        var plain = await SeedAsync("Plain", ["C44"], QuestionnaireUsage.CaseDescription);
        foreach (var id in new[] { template, otherSite, plain })
        {
            await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, id, QuestionnaireUsage.CaseDescription, Ct);
        }

        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.Annotation, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, otherSite, QuestionnaireUsage.Annotation, Ct);

        var wizard = await scene.Member.GetFromJsonAsync<GroupFormsDto>($"/api/groups/{scene.Group}/forms?site=C44.6", JsonOptions, Ct);
        var comment = await scene.Member.GetFromJsonAsync<GroupFormsDto>($"/api/cases/{scene.Case}/comment-forms?type=Comment", JsonOptions, Ct);
        var followUp = await scene.Member.GetFromJsonAsync<GroupFormsDto>($"/api/cases/{scene.Case}/comment-forms?type=FollowUp", JsonOptions, Ct);
        var links = await GetLinksAsync(scene, scene.Community);
        var annotationList = await scene.System.GetFromJsonAsync<PagedResult<QuestionnaireRow>>("/api/admin/questionnaires?usage=Annotation&pageSize=100", JsonOptions, Ct);
        var followUpList = await scene.System.GetFromJsonAsync<PagedResult<QuestionnaireRow>>("/api/admin/questionnaires?usage=FollowUp&pageSize=100", JsonOptions, Ct);
        var caseList = await scene.System.GetFromJsonAsync<PagedResult<QuestionnaireRow>>("/api/admin/questionnaires?usage=CaseDescription&pageSize=100", JsonOptions, Ct);

        wizard!.Forms.Select(f => f.QuestionnaireId).Should().BeEquivalentTo([template, plain]);
        comment!.Forms.Select(f => f.QuestionnaireId).Should().Equal(template);
        followUp!.Forms.Should().BeEmpty();
        links.Usages.Single(u => u.Usage == QuestionnaireUsage.Annotation).Choices.Select(c => c.Id).Should().Contain([template, otherSite]).And.NotContain(plain);
        annotationList!.Items.Select(r => r.Id).Should().Contain([template, otherSite]).And.NotContain(plain);
        annotationList.Items.Single(r => r.Id == template).AlsoUsages.Should().Equal(QuestionnaireUsage.Annotation);
        followUpList!.Items.Select(r => r.Id).Should().NotContain([template, otherSite, plain]);
        caseList!.Items.Select(r => r.Id).Should().Contain([template, otherSite, plain]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_CaseDescriptionFormAsTemplate_StoredOnTheActiveVersionWithItsTextMode_TheCaseIsUntouched()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Case form as comment", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation, QuestionnaireTextMode.Template);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.Annotation, Ct);
        var before = await CaseFieldsAsync(scene.Case);

        var response = await PostAsync(scene, template, null, Answers);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var stored = await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(r => r.QuestionnaireId == template, Ct));
        var active = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().SingleAsync(v => v.QuestionnaireId == template && v.Status == QuestionnaireVersionStatus.Active, Ct));
        (stored.VersionId, stored.Json).Should().Be((active.Id, Answers));
        var details = await scene.Member.GetFromJsonAsync<CaseDto>($"/api/cases/{scene.Case}", JsonOptions, Ct);
        details!.Comments.Single().Form.Should().BeEquivalentTo(new { QuestionnaireId = template, VersionId = active.Id });
        details.CommentForms.Should().ContainSingle().Which.TextMode.Should().Be(QuestionnaireTextMode.Template);
        (await CaseFieldsAsync(scene.Case)).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_TemplateAnswers_ValidatedLikeAnyCommentForm_NotAnObjectAndTooLargeRefused_OldVersionRefused_NotLinkedRefused()
    {
        var scene = await NewSceneAsync();
        var template = await SeedAsync("Validated", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        var notLinked = await SeedAsync("Not linked", ["C44"], QuestionnaireUsage.CaseDescription, QuestionnaireUsage.Annotation);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, template, QuestionnaireUsage.Annotation, Ct);
        var first = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().Where(v => v.QuestionnaireId == template).Select(v => v.Id).SingleAsync(Ct));
        await AddVersionAsync(template);
        var huge = $$"""{"resourceType":"QuestionnaireResponse","status":"completed","pad":"{{new string('a', CommentResponse.MaxBytes)}}"}""";

        var notAnObject = await PostAsync(scene, template, null, "[1]");
        var tooLarge = await PostAsync(scene, template, null, huge);
        var old = await PostAsync(scene, template, first, Answers);
        var other = await PostAsync(scene, notLinked, null, Answers);

        (await notAnObject.ProblemCodeAsync(Ct)).Should().Be("Response.Invalid");
        (await tooLarge.ProblemCodeAsync(Ct)).Should().Be("Response.Invalid");
        (await old.ProblemCodeAsync(Ct)).Should().Be("Response.VersionNotAllowed");
        (await other.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCommentForm");
        (await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().CountAsync(r => r.QuestionnaireId == template || r.QuestionnaireId == notLinked, Ct))).Should().Be(0);
    }

    // The case's own fields a comment must never change.
    private async Task<(string Title, string? CaseType, string? BodySite, int Version)> CaseFieldsAsync(Guid id)
    {
        var row = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == id, Ct));
        return (row.Title, row.CaseType, row.BodySiteCode, row.Version);
    }

    private Task<HttpResponseMessage> PostAsync(Scene scene, Guid form, Guid? versionId, string response) =>
        scene.Member.PostAsJsonAsync($"/api/cases/{scene.Case}/comments", new { text = string.Empty, type = "Comment", form = new { questionnaireId = form, versionId, response } }, Ct);

    private async Task<HttpResponseMessage> SaveSettingsAsync(Scene scene, Guid id, string usage, string[] also)
    {
        var detail = await _factory.WithDbContextAsync(db => db.Questionnaires.AsNoTracking().SingleAsync(q => q.Id == id, Ct));
        return await scene.System.PutAsJsonAsync(
            $"/api/admin/questionnaires/{id}/settings",
            new { revision = detail.Revision, name = detail.Name, usage, alsoUsages = also, bodySites = detail.Settings.BodySites, textMode = detail.Settings.TextMode.ToString() },
            Ct);
    }

    private static async Task<QuestionnaireLinksDto> GetLinksAsync(Scene scene, Guid community)
    {
        var response = await scene.CommunityAdmin.GetAsync($"/api/communities/{community}/questionnaire-links", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<QuestionnaireLinksDto>(JsonOptions, Ct))!;
    }

    private Task<HttpResponseMessage> PutLinksAsync(Scene scene, int version, string usage, params Guid[] ids) =>
        scene.CommunityAdmin.PutAsJsonAsync(
            $"/api/communities/{scene.Community}/questionnaire-links",
            new { version, usage, links = ids.Select(id => new { questionnaireId = id }).ToArray() },
            Ct);

    private async Task<Guid> SeedAsync(string name, string[] sites, QuestionnaireUsage usage, QuestionnaireUsage? also = null, QuestionnaireTextMode mode = QuestionnaireTextMode.AnswerList)
    {
        var id = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("ctpl1"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Questionnaires.Single(q => q.Id == id);
                row.ChangeSettings(row.Revision, name, usage, sites, mode, [], Now, null, also is { } u ? [u] : null).Value.Should().Be(Domain.Common.Unit.Value);
            },
            Ct);
        return id;
    }

    private async Task AddVersionAsync(Guid questionnaireId)
    {
        await _factory.SaveAsync(
            db =>
            {
                var questionnaire = db.Questionnaires.Single(q => q.Id == questionnaireId);
                var current = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == questionnaireId && v.Status == QuestionnaireVersionStatus.Active);
                var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(questionnaire.FhirId), 1024 * 1024).Value;
                db.QuestionnaireVersions.Add(questionnaire.AddVersion(Guid.CreateVersion7(), current, file, false, "next.json", Now).Value);
            },
            Ct);
    }

    private sealed record Scene(Guid Community, Guid Group, Guid Case, HttpClient System, HttpClient CommunityAdmin, HttpClient Member);

    private async Task<Scene> NewSceneAsync()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "CTPL1 home");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (admin, adminAccount) = await _factory.SignedInClientAsync("ctpl1admin", Ct);
        var (system, _) = await _factory.SignedInClientAsync("ctpl1system", Ct, Application.Accounts.Roles.Admin);
        var (member, memberAccount) = await _factory.SignedInClientAsync("ctpl1member", Ct);
        await _factory.AddMembershipAsync(home.Id, adminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(home.Id, memberAccount.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(group.Id, memberAccount.Id, CaseState.Published, Ct);
        return new Scene(home.Id, group.Id, created.Id, system, admin, member);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentTemplateTests(SqliteApiFactory factory) : CommentTemplateTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentTemplateTests(PostgresApiFactory factory) : CommentTemplateTests(factory), IClassFixture<PostgresApiFactory>;
