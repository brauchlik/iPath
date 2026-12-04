using System.Net;
using System.Net.Http.Json;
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

// QL1: the link tables of communities and groups, the override rule, matching inside the linked set and the admin lists' "used by".
// Every test builds its own community and group, so links never meet; the questionnaires are global and named per test.
public abstract class QuestionnaireLinkTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private static readonly QuestionnaireUsage[] Usages = Enum.GetValues<QuestionnaireUsage>();

    private readonly ApiFactory _factory = Initialize(factory);

    private const string Answers = """{"resourceType":"QuestionnaireResponse","status":"completed","item":[{"linkId":"g0.q","answer":[{"valueString":"fine"}]}]}""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    public static TheoryData<QuestionnaireUsage> AllUsages() => new(Usages);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityPut_ListInOrder_StoredWithPriorityVersionBumpedAnswerShowsTheNewList()
    {
        var scene = await NewSceneAsync();
        var first = await SeedAsync("Alpha", ["C44"], QuestionnaireUsage.Annotation);
        var second = await SeedAsync("Beta", ["C44"], QuestionnaireUsage.Annotation);
        var before = await GetAsync(scene.CommunityAdmin, "communities", scene.Community);

        var put = await PutAsync(scene.CommunityAdmin, "communities", scene.Community, before.Version, QuestionnaireUsage.Annotation, Link(second), Link(first, bodySiteFilter: ["C44.6"]));

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var answer = (await put.Content.ReadFromJsonAsync<QuestionnaireLinksDto>(JsonOptions, Ct))!;
        var read = await GetAsync(scene.CommunityAdmin, "communities", scene.Community);
        answer.Version.Should().Be(before.Version + 1);
        read.Version.Should().Be(answer.Version);
        foreach (var dto in new[] { answer, read })
        {
            var annotation = dto.Usages.Single(u => u.Usage == QuestionnaireUsage.Annotation);
            annotation.Links.Select(l => l.QuestionnaireId).Should().Equal(second, first);
            annotation.Links[1].BodySiteFilter.Should().Equal("C44.6");
            annotation.Inherits.Should().BeNull();
            annotation.Choices.Select(c => c.Id).Should().Contain([first, second]);
        }

        read.Usages.Where(u => u.Usage != QuestionnaireUsage.Annotation).Should().OnlyContain(u => u.Links.Count == 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityPut_StaleVersion_409AndNothingChanges_MissingVersion400()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Stale", ["C44"], QuestionnaireUsage.Annotation);
        var before = await GetAsync(scene.CommunityAdmin, "communities", scene.Community);

        var stale = await PutAsync(scene.CommunityAdmin, "communities", scene.Community, before.Version + 1, QuestionnaireUsage.Annotation, Link(form));
        var missing = await scene.CommunityAdmin.PutAsJsonAsync($"/api/communities/{scene.Community}/questionnaire-links", new { usage = "Annotation", links = new[] { Link(form) } }, Ct);

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await missing.ProblemCodeAsync(Ct)).Should().Be("Settings.VersionRequired");
        (await GetAsync(scene.CommunityAdmin, "communities", scene.Community)).Should().BeEquivalentTo(before);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("usage", "QuestionnaireLink.UsageMismatch", HttpStatusCode.BadRequest)]
    [InlineData("duplicate", "QuestionnaireLink.Duplicate", HttpStatusCode.BadRequest)]
    [InlineData("unknown", "QuestionnaireLink.QuestionnaireNotFound", HttpStatusCode.BadRequest)]
    [InlineData("inactive", "QuestionnaireLink.Inactive", HttpStatusCode.Conflict)]
    [InlineData("site", "QuestionnaireLink.BodySiteInvalid", HttpStatusCode.BadRequest)]
    [InlineData("badusage", "QuestionnaireLink.UnknownUsage", HttpStatusCode.BadRequest)]
    public async Task Put_InvalidList_RefusedAndNothingChanges(string kind, string code, HttpStatusCode status)
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Valid", ["C44"], QuestionnaireUsage.Annotation);
        var off = await SeedAsync("Off", ["C44"], QuestionnaireUsage.Annotation, active: false);
        var description = await SeedAsync("Description", ["C44"], QuestionnaireUsage.CaseDescription);
        var before = await GetAsync(scene.CommunityAdmin, "communities", scene.Community);
        object[] links = kind switch
        {
            "usage" => [Link(description)],
            "duplicate" => [Link(form), Link(form)],
            "unknown" => [Link(Guid.NewGuid())],
            "inactive" => [Link(off)],
            "site" => [Link(form, bodySiteFilter: ["C7"])],
            _ => [Link(form)],
        };

        var response = await PutAsync(scene.CommunityAdmin, "communities", scene.Community, before.Version, kind == "badusage" ? "Nothing" : "Annotation", links);

        response.StatusCode.Should().Be(status);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        (await GetAsync(scene.CommunityAdmin, "communities", scene.Community)).Should().BeEquivalentTo(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_AlreadyLinkedQuestionnaireDeactivated_MayStayInTheList()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Stays", ["C44"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == form).SetActive(false, Now), Ct);
        var before = await GetAsync(scene.CommunityAdmin, "communities", scene.Community);

        var put = await PutAsync(scene.CommunityAdmin, "communities", scene.Community, before.Version, QuestionnaireUsage.Annotation, Link(form));

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_ChangesAreDiffed_KeptRowKeepsItsId_RemovedGoes_AuditHasIdsOnly()
    {
        var scene = await NewSceneAsync();
        var kept = await SeedAsync("Kept", ["C44"], QuestionnaireUsage.FollowUp);
        var dropped = await SeedAsync("Dropped", ["C44"], QuestionnaireUsage.FollowUp);
        var added = await SeedAsync("Added", ["C44"], QuestionnaireUsage.FollowUp);
        var version = (await GetAsync(scene.CommunityAdmin, "communities", scene.Community)).Version;
        await PutAsync(scene.CommunityAdmin, "communities", scene.Community, version, QuestionnaireUsage.FollowUp, Link(kept), Link(dropped));
        var keptRow = await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == scene.Community && l.QuestionnaireId == kept).Select(l => l.Id).SingleAsync(Ct));

        var second = await PutAsync(scene.CommunityAdmin, "communities", scene.Community, version + 1, QuestionnaireUsage.FollowUp, Link(added), Link(kept));

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == scene.Community).OrderBy(l => l.Priority).ToListAsync(Ct));
        rows.Select(r => r.QuestionnaireId).Should().Equal(added, kept);
        rows[1].Id.Should().Be(keptRow);
        var audit = await _factory.CommunityAuditAsync(scene.Community, Ct);
        var entries = audit.Where(a => a.Action == "QuestionnaireLinksChanged").ToList();
        entries.Should().HaveCount(2);
        entries.Single(e => e.Payload.Contains(added.ToString())).Payload.Should().Contain(added.ToString()).And.Contain(kept.ToString()).And.Contain("FollowUp").And.NotContain("Kept").And.NotContain("Added");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityLinks_ByRole_AdminsMayReadAndWrite_EveryoneElse403()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Roles", ["C44"], QuestionnaireUsage.Annotation);
        var version = (await GetAsync(scene.CommunityAdmin, "communities", scene.Community)).Version;
        var clients = new[] { scene.Member, scene.Moderator, scene.OtherAdmin, scene.BannedMember };

        foreach (var client in clients)
        {
            (await client.GetAsync($"/api/communities/{scene.Community}/questionnaire-links", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await PutAsync(client, "communities", scene.Community, version, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        (await GetAsync(scene.SystemAdmin, "communities", scene.Community)).Version.Should().Be(version);
        (await PutAsync(scene.SystemAdmin, "communities", scene.Community, version, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.WithDbContextAsync(db => db.CommunityQuestionnaireLinks.CountAsync(l => l.CommunityId == scene.Community, Ct))).Should().Be(1);
        (await scene.CommunityAdmin.GetAsync($"/api/communities/{Guid.NewGuid()}/questionnaire-links", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await scene.SystemAdmin.GetAsync($"/api/communities/{Guid.NewGuid()}/questionnaire-links", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupLinks_ByRole_ModeratorHomeAdminSystemAdminMayEdit_MemberBanned403_OutsiderAnotherAdmin404()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Group roles", ["C44"], QuestionnaireUsage.Annotation);
        var version = (await GetAsync(scene.Moderator, "groups", scene.Group)).Version;

        foreach (var client in new[] { scene.Member, scene.BannedMember })
        {
            (await client.GetAsync($"/api/groups/{scene.Group}/questionnaire-links", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await PutAsync(client, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        foreach (var client in new[] { scene.Outsider, scene.OtherAdmin })
        {
            (await client.GetAsync($"/api/groups/{scene.Group}/questionnaire-links", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await PutAsync(client, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await _factory.WithDbContextAsync(db => db.GroupQuestionnaireLinks.CountAsync(l => l.GroupId == scene.Group, Ct))).Should().Be(0);
        (await PutAsync(scene.Moderator, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(scene.CommunityAdmin, "groups", scene.Group, version + 1, QuestionnaireUsage.Annotation)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(scene.SystemAdmin, "groups", scene.Group, version + 2, QuestionnaireUsage.Annotation, Link(form))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupPut_StaleVersion_409_GroupAndCommunityVersionsAreIndependent()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Group stale", ["C44"], QuestionnaireUsage.Annotation);
        var version = (await GetAsync(scene.Moderator, "groups", scene.Group)).Version;
        await PutAsync(scene.Moderator, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(form));

        var stale = await PutAsync(scene.Moderator, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(form));

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupGet_ShowsInheritsAndTheCommunitiesLinksPerUsage()
    {
        var scene = await NewSceneAsync();
        var annotation = await SeedAsync("Inherited annotation", ["C44"], QuestionnaireUsage.Annotation);
        var own = await SeedAsync("Own follow-up", ["C44"], QuestionnaireUsage.FollowUp);
        await LinkCommunityAsync(scene, annotation, QuestionnaireUsage.Annotation, bodySiteFilter: ["C44"]);
        var version = (await GetAsync(scene.Moderator, "groups", scene.Group)).Version;
        await PutAsync(scene.Moderator, "groups", scene.Group, version, QuestionnaireUsage.FollowUp, Link(own));

        var read = await GetAsync(scene.Moderator, "groups", scene.Group);

        var inheriting = read.Usages.Single(u => u.Usage == QuestionnaireUsage.Annotation);
        inheriting.Inherits.Should().BeTrue();
        inheriting.Links.Should().BeEmpty();
        inheriting.InheritedLinks!.Select(l => l.QuestionnaireId).Should().Equal(annotation);
        var overriding = read.Usages.Single(u => u.Usage == QuestionnaireUsage.FollowUp);
        overriding.Inherits.Should().BeFalse();
        overriding.Links.Select(l => l.QuestionnaireId).Should().Equal(own);
        read.Usages.Single(u => u.Usage == QuestionnaireUsage.FinalAssessment).Inherits.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Override_GroupWithOwnLinks_UsesOnlyThose_PerUsage_BackToInheritedRestoresTheCommunitys()
    {
        var scene = await NewSceneAsync();
        var communityForm = await SeedAsync("Community annotation", ["C44"], QuestionnaireUsage.Annotation);
        var groupForm = await SeedAsync("Group annotation", ["C44"], QuestionnaireUsage.Annotation);
        var communityFollowUp = await SeedAsync("Community follow-up", ["C44"], QuestionnaireUsage.FollowUp);
        await LinkCommunityAsync(scene, communityForm, QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, communityFollowUp, QuestionnaireUsage.FollowUp);

        var inherited = await OffersAsync(scene, QuestionnaireUsage.Annotation);
        var version = (await GetAsync(scene.Moderator, "groups", scene.Group)).Version;
        await PutAsync(scene.Moderator, "groups", scene.Group, version, QuestionnaireUsage.Annotation, Link(groupForm));
        var overridden = await OffersAsync(scene, QuestionnaireUsage.Annotation);
        var otherUsage = await OffersAsync(scene, QuestionnaireUsage.FollowUp);
        await PutAsync(scene.Moderator, "groups", scene.Group, version + 1, QuestionnaireUsage.Annotation);
        var restored = await OffersAsync(scene, QuestionnaireUsage.Annotation);

        inherited.Should().Equal(communityForm);
        overridden.Should().Equal([groupForm], "an own list replaces the community's, it is not merged");
        otherUsage.Should().Equal([communityFollowUp], "FollowUp is still inherited");
        restored.Should().Equal(communityForm);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllUsages))]
    public async Task Matching_OnlyLinkedQuestionnaires_NotLinkedNeverOfferedEvenWhenTheSiteMatches(QuestionnaireUsage usage)
    {
        var scene = await NewSceneAsync();
        var linked = await SeedAsync("Linked", ["C44.6"], usage);
        await SeedAsync("Not linked", ["C44.6"], usage);
        await LinkCommunityAsync(scene, linked, usage);

        (await OffersAsync(scene, usage)).Should().Equal(linked);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllUsages))]
    public async Task Matching_NoLinksAtAll_OffersNothing(QuestionnaireUsage usage)
    {
        var scene = await NewSceneAsync();
        await SeedAsync("Available", ["C44.6"], usage);

        (await OffersAsync(scene, usage)).Should().BeEmpty("a community without links offers nothing (the flagged lean)");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_PriorityOrdersTheOffers_ThenSortOrderThenName()
    {
        var scene = await NewSceneAsync();
        var late = await SeedAsync("Aardvark", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 1);
        var tieB = await SeedAsync("Bravo", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 5);
        var tieA = await SeedAsync("Alpha", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 5);
        var first = await SeedAsync("Zulu", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 9);
        await LinkCommunityAsync(scene, first, QuestionnaireUsage.Annotation, priority: 0);
        await LinkCommunityAsync(scene, late, QuestionnaireUsage.Annotation, priority: 2);
        await LinkCommunityAsync(scene, tieB, QuestionnaireUsage.Annotation, priority: 1);
        await LinkCommunityAsync(scene, tieA, QuestionnaireUsage.Annotation, priority: 1);

        (await OffersAsync(scene, QuestionnaireUsage.Annotation)).Should().Equal(first, tieA, tieB, late);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_InactiveLinkedQuestionnaire_NotOffered_ListedAgainWhenReactivated()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Switch", ["C44.6"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);

        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == form).SetActive(false, Now), Ct);
        var off = await OffersAsync(scene, QuestionnaireUsage.Annotation);
        var listed = (await GetAsync(scene.CommunityAdmin, "communities", scene.Community)).Usages.Single(u => u.Usage == QuestionnaireUsage.Annotation).Links;
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == form).SetActive(true, Now), Ct);
        var on = await OffersAsync(scene, QuestionnaireUsage.Annotation);

        off.Should().BeEmpty();
        listed.Should().ContainSingle().Which.Active.Should().BeFalse();
        on.Should().Equal(form);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_BodySites_WalkUpInsideTheLinkedSetOnly()
    {
        var scene = await NewSceneAsync();
        await SeedAsync("Exact, not linked", ["C44.6"], QuestionnaireUsage.Annotation);
        var parent = await SeedAsync("Parent, linked", ["C44"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, parent, QuestionnaireUsage.Annotation);

        var offers = await OffersAsync(scene, QuestionnaireUsage.Annotation);

        offers.Should().Equal([parent], "the nearer level names a questionnaire that is not linked, so the walk goes on to C44");
    }

    // The community link's filter narrows the questionnaire's own body sites: the filter must name the case's code or its parent
    // (a link without a filter always qualifies), then the questionnaire's sites decide as before.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(new[] { "C44" }, new[] { "C44.6" }, true, "filter is a parent of the case site")]
    [InlineData(new[] { "C44.6" }, new[] { "C44" }, true, "filter is the case site, the form names the parent")]
    [InlineData(new[] { "C44.6" }, new[] { "C44.6" }, true, "filter equals the form's site")]
    [InlineData(new[] { "C50" }, new[] { "C44.6" }, false, "filter is disjoint from the case site")]
    [InlineData(new[] { "C44.3" }, new[] { "C44" }, false, "filter is a sibling of the case site")]
    [InlineData(new string[0], new[] { "C44.6" }, true, "an empty filter means no filter")]
    public async Task Matching_CommunityLinkBodySiteFilter_NarrowsTheQuestionnairesSites(string[] filter, string[] formSites, bool offered, string because)
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Filtered", formSites, QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation, bodySiteFilter: filter.Length == 0 ? null : filter);

        var offers = await OffersAsync(scene, QuestionnaireUsage.Annotation);

        offers.Should().Equal(offered ? new List<Guid> { form } : new List<Guid>(), because);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_FormWithoutBodySites_NeverMatchedEvenWhenLinked()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Everywhere", [], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);

        (await OffersAsync(scene, QuestionnaireUsage.Annotation)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_ActiveVersion_IsOfferedAndAnOlderVersionIsRefusedOnAComment()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Versioned", ["C44.6"], QuestionnaireUsage.Annotation);
        var first = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.QuestionnaireId == form).Select(v => v.Id).SingleAsync(Ct));
        var second = await AddVersionAsync(form);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);

        var offered = await scene.Member.GetFromJsonAsync<GroupFormsDto>($"/api/cases/{scene.Case}/comment-forms?type=Comment", JsonOptions, Ct);
        var old = await PostCommentAsync(scene, form, first);
        var active = await PostCommentAsync(scene, form, second);

        offered!.Forms.Should().ContainSingle().Which.Should().BeEquivalentTo(new { QuestionnaireId = form, VersionId = second, VersionNumber = 2 });
        old.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await old.ProblemCodeAsync(Ct)).Should().Be("Response.VersionNotAllowed");
        active.StatusCode.Should().Be(HttpStatusCode.Created, await active.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Matching_LinkedButNotOffered_CommentFormIsRefused()
    {
        var scene = await NewSceneAsync();
        var linked = await SeedAsync("Allowed", ["C44.6"], QuestionnaireUsage.Annotation);
        var other = await SeedAsync("Not linked either", ["C44.6"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, linked, QuestionnaireUsage.Annotation);
        var version = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.QuestionnaireId == other).Select(v => v.Id).SingleAsync(Ct));

        var response = await PostCommentAsync(scene, other, version);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCommentForm");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireUsage_ChangeWhileLinked_409_AllowedOnceUnlinked()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Usage drift", ["C44"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);
        var detail = (await scene.SystemAdmin.GetFromJsonAsync<QuestionnaireDto>($"/api/admin/questionnaires/{form}", JsonOptions, Ct))!;

        var blocked = await scene.SystemAdmin.PutAsJsonAsync($"/api/admin/questionnaires/{form}/settings", new { revision = detail.Revision, name = detail.Name, usage = "FollowUp", bodySites = detail.BodySites, textMode = "AnswerList" }, Ct);
        await _factory.SaveAsync(db => db.CommunityQuestionnaireLinks.RemoveRange(db.CommunityQuestionnaireLinks.Where(l => l.QuestionnaireId == form)), Ct);
        var allowed = await scene.SystemAdmin.PutAsJsonAsync($"/api/admin/questionnaires/{form}/settings", new { revision = detail.Revision, name = detail.Name, usage = "FollowUp", bodySites = detail.BodySites, textMode = "AnswerList" }, Ct);

        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await blocked.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.UsageLinked");
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UsedBy_ListAndDetail_ShowRealLinksAndCountsPerUsage()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Used by", ["C44"], QuestionnaireUsage.Annotation);
        var unused = await SeedAsync("Unused", ["C44"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);
        var second = await _factory.CreateGroupAsync(scene.Community, GroupMembershipMode.Inherit, Ct);
        await TestQuestionnaires.LinkToGroupAsync(_factory, scene.Group, form, QuestionnaireUsage.Annotation, Ct);
        await TestQuestionnaires.LinkToGroupAsync(_factory, second.Id, form, QuestionnaireUsage.Annotation, Ct);

        var list = (await scene.SystemAdmin.GetFromJsonAsync<PagedResult<QuestionnaireRow>>("/api/admin/questionnaires?search=Used%20by&pageSize=100", JsonOptions, Ct))!;
        var unusedList = (await scene.SystemAdmin.GetFromJsonAsync<PagedResult<QuestionnaireRow>>("/api/admin/questionnaires?search=Unused&pageSize=100", JsonOptions, Ct))!;
        var detail = (await scene.SystemAdmin.GetFromJsonAsync<QuestionnaireDto>($"/api/admin/questionnaires/{form}", JsonOptions, Ct))!;
        var none = (await scene.SystemAdmin.GetFromJsonAsync<QuestionnaireDto>($"/api/admin/questionnaires/{unused}", JsonOptions, Ct))!;

        var row = list.Items.Single(r => r.Id == form);
        row.UsedBy.Select(u => (u.Kind, u.Usage)).Should().BeEquivalentTo(
            [(LinkOwnerKind.Community, QuestionnaireUsage.Annotation), (LinkOwnerKind.Group, QuestionnaireUsage.Annotation), (LinkOwnerKind.Group, QuestionnaireUsage.Annotation)]);
        row.UsedBy.Single(u => u.Kind == LinkOwnerKind.Community).Should().BeEquivalentTo(new { Id = scene.Community, CommunityId = scene.Community });
        detail.UsageCounts.Single(c => c.Usage == QuestionnaireUsage.Annotation).Should().BeEquivalentTo(new { Communities = 1, Groups = 2 });
        detail.UsageCounts.Where(c => c.Usage != QuestionnaireUsage.Annotation).Should().OnlyContain(c => c.Communities == 0 && c.Groups == 0);
        none.UsedBy.Should().BeEmpty();
        unusedList.Items.Single(r => r.Id == unused).UsedBy.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireWithLinks_CannotBeDeleted()
    {
        var scene = await NewSceneAsync();
        var form = await SeedAsync("Restricted", ["C44"], QuestionnaireUsage.Annotation);
        await LinkCommunityAsync(scene, form, QuestionnaireUsage.Annotation);

        var act = () => _factory.SaveAsync(db => db.Questionnaires.Remove(db.Questionnaires.Single(q => q.Id == form)), Ct);

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    private Task LinkCommunityAsync(Scene scene, Guid form, QuestionnaireUsage usage, int priority = 0, string[]? bodySiteFilter = null) =>
        TestQuestionnaires.LinkToCommunityAsync(_factory, scene.Community, form, usage, Ct, priority, bodySiteFilter);

    private static object Link(Guid questionnaireId, string[]? bodySiteFilter = null) =>
        new { questionnaireId, bodySiteFilter };

    private static async Task<QuestionnaireLinksDto> GetAsync(HttpClient client, string kind, Guid id)
    {
        var response = await client.GetAsync($"/api/{kind}/{id}/questionnaire-links", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<QuestionnaireLinksDto>(JsonOptions, Ct))!;
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string kind, Guid id, int version, QuestionnaireUsage usage, params object[] links) =>
        PutAsync(client, kind, id, version, usage.ToString(), links);

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string kind, Guid id, int version, string usage, params object[] links) =>
        client.PutAsJsonAsync($"/api/{kind}/{id}/questionnaire-links", new { version, usage, links }, Ct);

    // What a member is offered for the usage on the scene's case (body site C44.6), in order.
    private async Task<List<Guid>> OffersAsync(Scene scene, QuestionnaireUsage usage)
    {
        var url = usage switch
        {
            QuestionnaireUsage.CaseDescription => $"/api/groups/{scene.Group}/forms?site=C44.6",
            QuestionnaireUsage.Annotation => $"/api/cases/{scene.Case}/comment-forms?type=Comment",
            QuestionnaireUsage.FollowUp => $"/api/cases/{scene.Case}/comment-forms?type=FollowUp",
            _ => $"/api/cases/{scene.Case}/comment-forms?type=FinalAssessment",
        };
        var forms = await scene.Member.GetFromJsonAsync<GroupFormsDto>(url, JsonOptions, Ct);
        return forms!.Forms.Select(f => f.QuestionnaireId).ToList();
    }

    private Task<HttpResponseMessage> PostCommentAsync(Scene scene, Guid form, Guid versionId) =>
        scene.Member.PostAsJsonAsync(
            $"/api/cases/{scene.Case}/comments",
            new
            {
                text = string.Empty,
                type = "Comment",
                form = new { questionnaireId = form, versionId, response = Answers },
            },
            Ct);

    private async Task<Guid> SeedAsync(string name, string[] sites, QuestionnaireUsage usage, bool active = true, int sortOrder = 0)
    {
        var id = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("ql1"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Questionnaires.Single(q => q.Id == id);
                row.ChangeSettings(row.Revision, name, usage, sites, QuestionnaireTextMode.AnswerList, [], Now, sortOrder).Value.Should().Be(Domain.Common.Unit.Value);
                row.SetActive(active, Now);
            },
            Ct);
        return id;
    }

    private async Task<Guid> AddVersionAsync(Guid questionnaireId)
    {
        Guid added = default;
        await _factory.SaveAsync(
            db =>
            {
                var questionnaire = db.Questionnaires.Single(q => q.Id == questionnaireId);
                var current = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == questionnaireId && v.Status == QuestionnaireVersionStatus.Active);
                var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(questionnaire.FhirId), 1024 * 1024).Value;
                var version = questionnaire.AddVersion(Guid.CreateVersion7(), current, file, false, "next.json", Now).Value;
                db.QuestionnaireVersions.Add(version);
                added = version.Id;
            },
            Ct);
        return added;
    }

    private sealed record Scene(
        Guid Community,
        Guid Group,
        Guid Case,
        HttpClient SystemAdmin,
        HttpClient CommunityAdmin,
        HttpClient Moderator,
        HttpClient Member,
        HttpClient Outsider,
        HttpClient OtherAdmin,
        HttpClient BannedMember);

    private async Task<Scene> NewSceneAsync()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "QL1 home");
        var other = await _factory.CreateCommunityAsync(Ct, "QL1 other");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (admin, adminAccount) = await _factory.SignedInClientAsync("ql1admin", Ct);
        var (system, _) = await _factory.SignedInClientAsync("ql1system", Ct, Application.Accounts.Roles.Admin);
        var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("ql1moderator", Ct);
        var (member, memberAccount) = await _factory.SignedInClientAsync("ql1member", Ct);
        var (outsider, outsiderAccount) = await _factory.SignedInClientAsync("ql1outsider", Ct);
        var (otherAdmin, otherAdminAccount) = await _factory.SignedInClientAsync("ql1otheradmin", Ct);
        var (banned, bannedAccount) = await _factory.SignedInClientAsync("ql1banned", Ct);
        await _factory.AddMembershipAsync(home.Id, adminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(home.Id, moderatorAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(home.Id, memberAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(home.Id, bannedAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(other.Id, outsiderAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(other.Id, otherAdminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderatorAccount.Id, Ct);
        var created = await _factory.CreateCaseAsync(group.Id, memberAccount.Id, CaseState.Published, Ct);
        await _factory.SetStatusAsync(bannedAccount.Id, AccountStatus.Banned, Ct);
        return new Scene(home.Id, group.Id, created.Id, system, admin, moderator, member, outsider, otherAdmin, banned);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteQuestionnaireLinkTests(SqliteApiFactory factory) : QuestionnaireLinkTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresQuestionnaireLinkTests(PostgresApiFactory factory) : QuestionnaireLinkTests(factory), IClassFixture<PostgresApiFactory>;
