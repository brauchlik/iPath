using System.Net;
using System.Net.Http.Json;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Communities;

// W1, rules C1 to C5 (the community's General form link) and G1 to G5 (the group's case template) of the W1 report (project archive). The
// authorization matrix covers who may call each endpoint; these tests cover what the calls do.
public abstract class GeneralFormTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Set_ThenGet_ShowsTheLinkAndOnlyActiveCaseDescriptionChoices()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("choice", QuestionnaireUsage.CaseDescription, name: "Patient and case");
        await SeedAsync("annotation", QuestionnaireUsage.Annotation);
        var retired = await SeedAsync("inactive", QuestionnaireUsage.CaseDescription);
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == retired).SetActive(false, _factory.Time.GetUtcNow()), Ct);

        var set = await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);
        var read = await scene.CommunityAdmin.GetFromJsonAsync<CommunityGeneralFormDto>($"/api/communities/{scene.Community}/general-form", JsonOptions, Ct);

        set.StatusCode.Should().Be(HttpStatusCode.OK, await set.Content.ReadAsStringAsync(Ct));
        read!.QuestionnaireId.Should().Be(form);
        read.Name.Should().Be("Patient and case");
        read.Choices.Select(c => c.Id).Should().Contain(form).And.NotContain(retired);
        read.Choices.Select(c => c.Name).Should().NotContain("annotation");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unknown")]
    [InlineData("annotation")]
    [InlineData("inactive")]
    public async Task Set_QuestionnaireThatCannotBeAGeneralForm_400AndNothingChanges(string kind)
    {
        var scene = await NewSceneAsync();
        var target = kind switch
        {
            "annotation" => await SeedAsync("annot", QuestionnaireUsage.Annotation),
            "inactive" => await SeedAsync("off", QuestionnaireUsage.CaseDescription),
            _ => Guid.NewGuid(),
        };
        if (kind == "inactive")
        {
            await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == target).SetActive(false, _factory.Time.GetUtcNow()), Ct);
        }

        var response = await scene.SystemAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = target }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Community.GeneralFormInvalid");
        (await LinkAsync(scene.Community)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Set_Null_ClearsTheLinkAndIsAudited()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("clear", QuestionnaireUsage.CaseDescription);
        await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);

        var cleared = await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = (Guid?)null }, Ct);

        cleared.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LinkAsync(scene.Community)).Should().BeNull();
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == scene.Community.ToString() && a.Action == "GeneralFormChanged").ToListAsync(Ct));
        audit.Should().HaveCount(2);
    }

    // C1: a member and the admins of other communities are refused before anything is looked up; C4 follows from the link.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Set_ByMemberAndAdminOfAnotherCommunity_403()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("denied", QuestionnaireUsage.CaseDescription);

        var member = await scene.Member.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);
        var elsewhere = await scene.OtherAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);

        (member.StatusCode, elsewhere.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
        (await LinkAsync(scene.Community)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupGeneralForm_FollowsTheCommunityLinkVersionsAndActiveState()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("inherit", QuestionnaireUsage.CaseDescription, name: "Inherited form");
        var none = await scene.Member.GetAsync($"/api/groups/{scene.Group}/general-form", Ct);
        await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);

        var first = await scene.Member.GetFromJsonAsync<GroupGeneralFormDto>($"/api/groups/{scene.Group}/general-form", JsonOptions, Ct);
        await AddVersionAsync(form);
        var second = await scene.Member.GetFromJsonAsync<GroupGeneralFormDto>($"/api/groups/{scene.Group}/general-form", JsonOptions, Ct);
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == form).SetActive(false, _factory.Time.GetUtcNow()), Ct);
        var inactive = await scene.Member.GetAsync($"/api/groups/{scene.Group}/general-form", Ct);
        var outsider = await scene.OtherAdmin.GetAsync($"/api/groups/{scene.Group}/general-form", Ct);

        none.StatusCode.Should().Be(HttpStatusCode.NoContent);
        first!.Should().BeEquivalentTo(new { QuestionnaireId = form, Name = "Inherited form", VersionNumber = 1 });
        first.Questionnaire.Should().Contain("\"resourceType\":\"Questionnaire\"");
        second!.VersionNumber.Should().Be(2);
        inactive.StatusCode.Should().Be(HttpStatusCode.NoContent);
        outsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await LinkAsync(scene.Community)).Should().Be(form);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupDto_CarriesTheTemplateAndWhetherTheCommunityHasAForm()
    {
        var scene = await NewSceneAsync();
        var before = await scene.Member.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", JsonOptions, Ct);
        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "Age:\nQuestion:" }, Ct);
        var form = await SeedAsync("dto", QuestionnaireUsage.CaseDescription);
        await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/general-form", new { questionnaireId = form }, Ct);

        var after = await scene.Member.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", JsonOptions, Ct);

        before!.Should().BeEquivalentTo(new { CaseTemplate = (string?)null, HasGeneralForm = false });
        after!.Should().BeEquivalentTo(new { CaseTemplate = "Age:\nQuestion:", HasGeneralForm = true });
    }

    // G1
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTemplate_ModeratorAdminSystemAdminMayMemberMayNot()
    {
        var scene = await NewSceneAsync();

        var results = new[]
        {
            await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "by moderator" }, Ct),
            await scene.CommunityAdmin.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "by admin" }, Ct),
            await scene.SystemAdmin.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "by system admin" }, Ct),
            await scene.Member.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "by member" }, Ct),
            await scene.OtherAdmin.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "by outsider" }, Ct),
        };

        results.Select(r => (int)r.StatusCode).Should().Equal(200, 200, 200, 403, 404);
        (await TemplateAsync(scene.Group)).Should().Be("by system admin");
    }

    // G2 and G3
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTemplate_CleanedLineBreaksKeptBlankClearsAndLimited()
    {
        var scene = await NewSceneAsync();

        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "  Patient: \r\nAge:\u0007 \n\n<b>Question:</b>  " }, Ct);
        var cleaned = await TemplateAsync(scene.Group);
        var tooLong = await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = new string('a', Group.CaseTemplateMaxLength + 1) }, Ct);
        var atLimit = await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = new string('a', Group.CaseTemplateMaxLength) }, Ct);
        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "  \n " }, Ct);

        cleaned.Should().Be("Patient: \nAge: \n\n<b>Question:</b>");
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooLong.ProblemCodeAsync(Ct)).Should().Be("Group.CaseTemplateLength");
        atLimit.StatusCode.Should().Be(HttpStatusCode.OK);
        (await TemplateAsync(scene.Group)).Should().BeNull();
    }

    // G4 at the API: the other group settings keep the template, and it keeps them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTemplate_DescriptionAndBlindSettingKeepItAndItKeepsThem()
    {
        var scene = await NewSceneAsync();
        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "Template text" }, Ct);

        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/description", new { description = "A description" }, Ct);
        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/blind-opinions", new { mode = "Default" }, Ct);
        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "Changed template" }, Ct);

        var stored = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == scene.Group, Ct));
        stored.Should().BeEquivalentTo(new { Description = "A description", BlindOpinions = BlindOpinionsMode.Default, CaseTemplate = "Changed template" });
    }

    // The audit entry says that the template changed, not what it says.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTemplate_AuditAndLogsCarryNoText()
    {
        var scene = await NewSceneAsync();
        var logsBefore = _factory.Logs.Events.Count;

        await scene.Moderator.PutAsJsonAsync($"/api/groups/{scene.Group}/case-template", new { text = "SECRET-TEMPLATE-WORDING" }, Ct);

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == scene.Group.ToString() && a.Action == "CaseTemplateChanged").ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Payload.Should().NotContain("SECRET");
        _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).Should().NotContain(t => t.Contains("SECRET-TEMPLATE", StringComparison.Ordinal));
    }

    private Task<Guid?> LinkAsync(Guid community) =>
        _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().Where(c => c.Id == community).Select(c => c.Settings.GeneralFormQuestionnaireId).SingleAsync(Ct));

    private Task<string?> TemplateAsync(Guid group) =>
        _factory.WithDbContextAsync(async db => (await db.Groups.AsNoTracking().SingleAsync(g => g.Id == group, Ct)).CaseTemplate);

    private async Task<Guid> SeedAsync(string prefix, QuestionnaireUsage usage, string? name = null)
    {
        var fhirId = TestQuestionnaires.NewId(prefix);
        var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(fhirId), 1024 * 1024).Value;
        var created = Questionnaire.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), file, null, name, usage, "seed.json", _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(
            db =>
            {
                db.Questionnaires.Add(created.Questionnaire);
                db.QuestionnaireVersions.Add(created.Version);
            },
            Ct);
        return created.Questionnaire.Id;
    }

    private Task AddVersionAsync(Guid questionnaireId) => _factory.SaveAsync(
        db =>
        {
            var questionnaire = db.Questionnaires.Single(q => q.Id == questionnaireId);
            var current = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == questionnaireId && v.Status == QuestionnaireVersionStatus.Active);
            var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(questionnaire.FhirId, items: 3), 1024 * 1024).Value;
            db.QuestionnaireVersions.Add(questionnaire.AddVersion(Guid.CreateVersion7(), current, file, false, "next.json", _factory.Time.GetUtcNow()).Value);
        },
        Ct);

    private sealed record Scene(
        Guid Community,
        Guid Group,
        HttpClient CommunityAdmin,
        HttpClient SystemAdmin,
        HttpClient Moderator,
        HttpClient Member,
        HttpClient OtherAdmin);

    // Every test builds its own community, so links and templates never meet.
    private async Task<Scene> NewSceneAsync()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "FormHome");
        var other = await _factory.CreateCommunityAsync(Ct, "FormOther");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (admin, adminAccount) = await _factory.SignedInClientAsync("formadmin", Ct);
        var (system, _) = await _factory.SignedInClientAsync("formsystem", Ct, Application.Accounts.Roles.Admin);
        var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("formmoderator", Ct);
        var (member, memberAccount) = await _factory.SignedInClientAsync("formmember", Ct);
        var (outsider, outsiderAccount) = await _factory.SignedInClientAsync("formoutsider", Ct);
        await _factory.AddMembershipAsync(home.Id, adminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(home.Id, moderatorAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(home.Id, memberAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(other.Id, outsiderAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderatorAccount.Id, Ct);
        return new Scene(home.Id, group.Id, admin, system, moderator, member, outsider);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGeneralFormTests(SqliteApiFactory factory) : GeneralFormTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGeneralFormTests(PostgresApiFactory factory) : GeneralFormTests(factory), IClassFixture<PostgresApiFactory>;
