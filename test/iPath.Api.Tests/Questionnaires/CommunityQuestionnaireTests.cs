using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Application.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Questionnaires;

// QCOMM1: community admins see every active questionnaire, preview it and set the community's own text mode and templates; the producers of the
// readable text (case page, wizard offers) send the effective values. Every test builds its own communities; questionnaires are named per test.
public abstract class CommunityQuestionnaireTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private const string Answers = """{"resourceType":"QuestionnaireResponse","status":"completed","item":[{"linkId":"g0","item":[{"linkId":"g0.q","answer":[{"valueString":"fine"}]}]}]}""";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_CommunityAdmin_SeesEveryActiveQuestionnaire_NotTheInactive_OtherAdminAndMember403_SystemAdminToo()
    {
        var scene = await NewSceneAsync();
        var linked = await SeedAsync("QCOMM list linked");
        var unlinked = await SeedAsync("QCOMM list unlinked");
        var off = await SeedAsync("QCOMM list off", active: false);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, linked, QuestionnaireUsage.CaseDescription, Ct);

        var list = await ListAsync(scene.CommunityAdmin, scene.Community);
        var bySystem = await ListAsync(scene.SystemAdmin, scene.Community);
        var other = await scene.OtherAdmin.GetAsync($"/api/communities/{scene.Community}/questionnaires", Ct);
        var member = await scene.Member.GetAsync($"/api/communities/{scene.Community}/questionnaires", Ct);

        list.Items.Select(i => i.Id).Should().Contain([linked, unlinked]).And.NotContain(off);
        var row = list.Items.Single(i => i.Id == linked);
        row.LinkedFor.Should().Equal(QuestionnaireUsage.CaseDescription);
        row.OwnTextMode.Should().BeNull();
        row.OwnTemplates.Should().BeNull();
        row.EffectiveTextMode.Should().Be(QuestionnaireTextMode.Summary);
        list.Items.Single(i => i.Id == unlinked).LinkedFor.Should().BeEmpty();
        bySystem.Items.Select(i => i.Id).Should().Contain(linked);
        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        member.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Preview_ActiveOnly_CarriesTheFormAndTheEffectiveText_OtherAdmin403()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("QCOMM preview");
        var off = await SeedAsync("QCOMM preview off", active: false);

        var preview = await scene.CommunityAdmin.GetFromJsonAsync<CommunityQuestionnaireDto>($"/api/communities/{scene.Community}/questionnaires/{form}", JsonOptions, Ct);
        var inactive = await scene.CommunityAdmin.GetAsync($"/api/communities/{scene.Community}/questionnaires/{off}", Ct);
        var other = await scene.OtherAdmin.GetAsync($"/api/communities/{scene.Community}/questionnaires/{form}", Ct);

        preview!.Fhir.Should().Contain("g0.q");
        preview.EffectiveTemplates.Should().BeEquivalentTo([new { Language = "en", Text = "Global {g0.q}" }]);
        inactive.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await inactive.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.NotFound");
        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetText_WritesEveryRowOfThePair_BumpsTheVersion_Audited_EmptyGoesBackToGlobal()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("QCOMM set", also: [QuestionnaireUsage.Annotation]);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, QuestionnaireUsage.CaseDescription, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, QuestionnaireUsage.Annotation, Ct);
        var before = await ListAsync(scene.CommunityAdmin, scene.Community);

        var put = await PutTextAsync(scene.CommunityAdmin, scene.Community, form, before.Version, "Template", [new { language = "de", text = "Eigen {g0.q}" }]);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var answer = (await put.Content.ReadFromJsonAsync<CommunityQuestionnaireDto>(JsonOptions, Ct))!;
        answer.Version.Should().Be(before.Version + 1);
        answer.Questionnaire.OwnTextMode.Should().Be(QuestionnaireTextMode.Template);
        answer.EffectiveTemplates.Should().BeEquivalentTo([new { Language = "de", Text = "Eigen {g0.q}" }]);
        var rows = await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == scene.Community).ToListAsync(Ct));
        rows.Should().HaveCount(2).And.OnlyContain(r => r.TextMode == QuestionnaireTextMode.Template && r.Templates!.Single().Language == "de");
        var audit = (await _factory.CommunityAuditAsync(scene.Community, Ct)).Single(a => a.Action == "QuestionnaireTextChanged");
        audit.Payload.Should().Contain(form.ToString()).And.Contain("Template").And.NotContain("Eigen");

        var back = await PutTextAsync(scene.CommunityAdmin, scene.Community, form, answer.Version, null, []);

        back.StatusCode.Should().Be(HttpStatusCode.OK);
        var global = (await back.Content.ReadFromJsonAsync<CommunityQuestionnaireDto>(JsonOptions, Ct))!;
        global.Questionnaire.OwnTextMode.Should().BeNull();
        global.Questionnaire.OwnTemplates.Should().BeNull();
        global.EffectiveTemplates.Should().BeEquivalentTo([new { Language = "en", Text = "Global {g0.q}" }]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetText_Refusals_OtherAdmin403_Member403_NotLinked409_Stale409_BadTemplate400_Inactive404_NothingChanges()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("QCOMM refuse");
        var unlinked = await SeedAsync("QCOMM refuse unlinked");
        var off = await SeedAsync("QCOMM refuse off");
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, QuestionnaireUsage.CaseDescription, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, off, QuestionnaireUsage.CaseDescription, Ct);
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == off).SetActive(false, Now), Ct);
        var version = (await ListAsync(scene.CommunityAdmin, scene.Community)).Version;
        object[] good = [new { language = "en", text = "Own {g0.q}" }];

        var otherAdmin = await PutTextAsync(scene.OtherAdmin, scene.Community, form, version, "Template", good);
        var member = await PutTextAsync(scene.Member, scene.Community, form, version, "Template", good);
        var notLinked = await PutTextAsync(scene.CommunityAdmin, scene.Community, unlinked, version, "Template", good);
        var stale = await PutTextAsync(scene.CommunityAdmin, scene.Community, form, version + 1, "Template", good);
        var badLanguage = await PutTextAsync(scene.CommunityAdmin, scene.Community, form, version, "Template", [new { language = "it", text = "x" }]);
        var badMode = await PutTextAsync(scene.CommunityAdmin, scene.Community, form, version, "Fancy", good);
        var inactive = await PutTextAsync(scene.CommunityAdmin, scene.Community, off, version, "Template", good);

        otherAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        member.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        notLinked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await notLinked.ProblemCodeAsync(Ct)).Should().Be("QuestionnaireLink.NotLinked");
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
        badLanguage.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badLanguage.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.TemplateLanguageInvalid");
        badMode.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await badMode.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.UnknownTextMode");
        inactive.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var after = await ListAsync(scene.CommunityAdmin, scene.Community);
        after.Version.Should().Be(version);
        after.Items.Single(i => i.Id == form).OwnTextMode.Should().BeNull();
    }

    // The case page (responses) and the wizard's offers send the effective mode and templates; the AI step takes its forms from the same offers.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Producers_CasePageAndWizard_SendTheHomeCommunitysText_OtherCommunityUntouched()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("QCOMM producers");
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, QuestionnaireUsage.CaseDescription, Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.OtherCommunity, form, QuestionnaireUsage.CaseDescription, Ct);
        await SetTextAsync(scene.Community, form, "AnswerList", "Own {g0.q}");
        await AnswerAsync(scene.Case, form);

        var responses = await scene.Member.GetFromJsonAsync<List<CaseResponseDto>>($"/api/cases/{scene.Case}/responses", JsonOptions, Ct);
        var offers = await scene.Member.GetFromJsonAsync<GroupFormsDto>($"/api/groups/{scene.Group}/forms?site=C44.6", JsonOptions, Ct);
        var otherOffers = await scene.OtherMember.GetFromJsonAsync<GroupFormsDto>($"/api/groups/{scene.OtherGroup}/forms?site=C44.6", JsonOptions, Ct);

        var response = responses!.Single(r => r.QuestionnaireId == form);
        response.TextMode.Should().Be(QuestionnaireTextMode.AnswerList);
        response.Templates.Should().BeEquivalentTo([new { Language = "en", Text = "Own {g0.q}" }]);
        var offer = offers!.Forms.Single(f => f.QuestionnaireId == form);
        offer.TextMode.Should().Be(QuestionnaireTextMode.AnswerList);
        offer.Templates.Should().BeEquivalentTo(response.Templates);
        var otherOffer = otherOffers!.Forms.Single(f => f.QuestionnaireId == form);
        otherOffer.TextMode.Should().Be(QuestionnaireTextMode.Summary);
        otherOffer.Templates.Should().BeEquivalentTo([new { Language = "en", Text = "Global {g0.q}" }]);
    }

    // A form the group links itself reads with its home community's text where that community has a link row for it; without one, the global text.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupLinkedForm_UsesTheHomeCommunitysText_AndWithoutACommunityRowTheGlobal()
    {
        var scene = await NewSceneAsync();
        var withRow = await SeedAsync("QCOMM group row", also: [QuestionnaireUsage.Annotation]);
        var withoutRow = await SeedAsync("QCOMM group norow");
        await TestQuestionnaires.LinkToGroupAsync(_factory, scene.Group, withRow, QuestionnaireUsage.CaseDescription, Ct);
        await TestQuestionnaires.LinkToGroupAsync(_factory, scene.Group, withoutRow, QuestionnaireUsage.CaseDescription, Ct, priority: 1);

        // The community links it for another usage only: the pair still has its row, so the group's case form reads with the community's text.
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, withRow, QuestionnaireUsage.Annotation, Ct);
        await SetTextAsync(scene.Community, withRow, "Template", "Home {g0.q}");
        await AnswerAsync(scene.Case, withRow);
        await AnswerAsync(scene.Case, withoutRow);

        var responses = await scene.Member.GetFromJsonAsync<List<CaseResponseDto>>($"/api/cases/{scene.Case}/responses", JsonOptions, Ct);

        var home = responses!.Single(r => r.QuestionnaireId == withRow);
        home.TextMode.Should().Be(QuestionnaireTextMode.Template);
        home.Templates.Should().BeEquivalentTo([new { Language = "en", Text = "Home {g0.q}" }]);
        var global = responses!.Single(r => r.QuestionnaireId == withoutRow);
        global.TextMode.Should().Be(QuestionnaireTextMode.Summary);
        global.Templates.Should().BeEquivalentTo([new { Language = "en", Text = "Global {g0.q}" }]);
    }

    // A row the community adds later for another usage of a questionnaire it already set takes the pair's text (all rows agree).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LinksPut_NewRowOfAPairWithText_CopiesTheText()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("QCOMM copy", also: [QuestionnaireUsage.Annotation]);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, QuestionnaireUsage.CaseDescription, Ct);
        await SetTextAsync(scene.Community, form, "Template", "Copied {g0.q}");
        var version = (await ListAsync(scene.CommunityAdmin, scene.Community)).Version;

        var put = await scene.CommunityAdmin.PutAsJsonAsync(
            $"/api/communities/{scene.Community}/questionnaire-links",
            new { version, usage = "Annotation", links = new[] { new { questionnaireId = form, bodySiteFilter = (string[]?)null } } },
            Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var rows = await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == scene.Community).ToListAsync(Ct));
        rows.Should().HaveCount(2).And.OnlyContain(r => r.TextMode == QuestionnaireTextMode.Template && r.Templates!.Single().Text == "Copied {g0.q}");
    }

    private static async Task<CommunityQuestionnairesDto> ListAsync(HttpClient client, Guid community)
    {
        var response = await client.GetAsync($"/api/communities/{community}/questionnaires", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommunityQuestionnairesDto>(JsonOptions, Ct))!;
    }

    private static Task<HttpResponseMessage> PutTextAsync(HttpClient client, Guid community, Guid questionnaire, int version, string? textMode, object[] templates) =>
        client.PutAsJsonAsync($"/api/communities/{community}/questionnaire-links/{questionnaire}/text", new { version, textMode, templates }, Ct);

    private Task SetTextAsync(Guid community, Guid form, string mode, string englishTemplate) =>
        _factory.SaveAsync(
            db =>
            {
                var text = CommunityTextOverride.Check(mode, [new("en", englishTemplate)]).Value;
                foreach (var row in db.CommunityQuestionnaireLinks.Where(l => l.CommunityId == community && l.QuestionnaireId == form).ToList())
                {
                    row.SetText(text);
                }
            },
            Ct);

    private async Task AnswerAsync(Guid caseId, Guid form)
    {
        var version = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().Where(v => v.QuestionnaireId == form).Select(v => v.Id).SingleAsync(Ct));
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), caseId, form, version, Answers)), Ct);
    }

    // A case form for C44 with the global text "Summary" and an English template.
    private async Task<Guid> SeedAsync(string name, bool active = true, QuestionnaireUsage[]? also = null)
    {
        var id = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("qcomm"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Questionnaires.Single(q => q.Id == id);
                row.ChangeSettings(row.Revision, name, QuestionnaireUsage.CaseDescription, ["C44"], QuestionnaireTextMode.Summary, [new("en", "Global {g0.q}")], Now, 0, also ?? [])
                    .IsSuccess.Should().BeTrue();
                row.SetActive(active, Now);
            },
            Ct);
        return id;
    }

    private sealed record Scene(
        Guid Community,
        Guid OtherCommunity,
        Guid Group,
        Guid OtherGroup,
        Guid Case,
        HttpClient SystemAdmin,
        HttpClient CommunityAdmin,
        HttpClient OtherAdmin,
        HttpClient Member,
        HttpClient OtherMember);

    private async Task<Scene> NewSceneAsync()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "QCOMM home");
        var other = await _factory.CreateCommunityAsync(Ct, "QCOMM other");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var otherGroup = await _factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, Ct);
        var (admin, adminAccount) = await _factory.SignedInClientAsync("qcommadmin", Ct);
        var (system, _) = await _factory.SignedInClientAsync("qcommsystem", Ct, Application.Accounts.Roles.Admin);
        var (member, memberAccount) = await _factory.SignedInClientAsync("qcommmember", Ct);
        var (otherAdmin, otherAdminAccount) = await _factory.SignedInClientAsync("qcommotheradmin", Ct);
        var (otherMember, otherMemberAccount) = await _factory.SignedInClientAsync("qcommothermember", Ct);
        await _factory.AddMembershipAsync(home.Id, adminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(home.Id, memberAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(other.Id, otherAdminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(other.Id, otherMemberAccount.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(group.Id, memberAccount.Id, CaseState.Published, Ct);
        return new Scene(home.Id, other.Id, group.Id, otherGroup.Id, created.Id, system, admin, otherAdmin, member, otherMember);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommunityQuestionnaireTests(SqliteApiFactory factory) : CommunityQuestionnaireTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommunityQuestionnaireTests(PostgresApiFactory factory) : CommunityQuestionnaireTests(factory), IClassFixture<PostgresApiFactory>;
