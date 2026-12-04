using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// K1a, rule table S of the K1a report (project archive): the "active" flag per comment type, per community and per group.
public abstract class CommentTypeSettingsTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpStatusCode ExpectedForGroup(K1Role role) => role switch
    {
        K1Role.Moderator or K1Role.CommunityAdmin or K1Role.SystemAdmin => HttpStatusCode.OK,
        K1Role.Outsider or K1Role.OtherCommunityAdmin => HttpStatusCode.NotFound,
        _ => HttpStatusCode.Forbidden,
    };

    private static HttpStatusCode ExpectedForCommunity(K1Role role) => role is K1Role.CommunityAdmin or K1Role.SystemAdmin ? HttpStatusCode.OK : HttpStatusCode.Forbidden;

    public static TheoryData<K1Role> Roles() => new(Enum.GetValues<K1Role>());

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task SetGroupCommentType_ByRole_AnswersAsTheTableSays(K1Role role)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var response = await scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/comment-types/FinalAssessment", new { active = true }, Ct);

        var expected = ExpectedForGroup(role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await StoredGroupAsync(group)).CommentTypeActive(CommentType.FinalAssessment).Should().Be(expected == HttpStatusCode.OK ? true : null);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Roles))]
    public async Task SetCommunityCommentType_ByRole_AnswersAsTheTableSays(K1Role role)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1 settings");
        var (client, account) = (scene.Clients[role], scene.Ids[role]);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[K1Role.CommunityAdmin], iPath.Domain.Communities.CommunityRole.Admin, Ct);

        var response = await client.PutAsJsonAsync($"/api/communities/{community.Id}/comment-types/FollowUp", new { active = true }, Ct);

        var expected = ExpectedForCommunity(role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await StoredCommunityAsync(community.Id)).CommentTypeActive(CommentType.FollowUp).Should().Be(expected == HttpStatusCode.OK ? true : null);
        _ = account;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentType_Anonymous_401()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        using var anonymous = _factory.CreateBrowser();

        var onGroup = await anonymous.PutAsJsonAsync($"/api/groups/{group}/comment-types/FollowUp", new { active = true }, Ct);
        var onCommunity = await anonymous.PutAsJsonAsync($"/api/communities/{scene.Home}/comment-types/FollowUp", new { active = true }, Ct);

        (onGroup.StatusCode, onCommunity.StatusCode).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Note")]
    [InlineData("Bogus")]
    public async Task SetCommentType_NoteOrUnknownType_400OnBothScopes(string type)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var onGroup = await scene.Clients[K1Role.SystemAdmin].PutAsJsonAsync($"/api/groups/{group}/comment-types/{Uri.EscapeDataString(type)}", new { active = true }, Ct);
        var onCommunity = await scene.Clients[K1Role.SystemAdmin].PutAsJsonAsync($"/api/communities/{scene.Home}/comment-types/{Uri.EscapeDataString(type)}", new { active = true }, Ct);

        (onGroup.StatusCode, onCommunity.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
    }

    // Group value wins; null on the group falls back to the community; null on the community to the default. Version moves once per change.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentType_GroupOverrideAndCommunityFlag_EffectiveValueAndVersionPerWriter()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1 inherit");
        var group = (await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct)).Id;
        var admin = scene.Clients[K1Role.SystemAdmin];
        var groupVersion = (await StoredGroupAsync(group)).Version;
        var communityVersion = (await StoredCommunityAsync(community.Id)).Version;

        (await admin.PutAsJsonAsync($"/api/communities/{community.Id}/comment-types/FinalAssessment", new { active = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredCommunityAsync(community.Id)).Version.Should().Be(communityVersion + 1);
        (await EffectiveAsync(admin, group, CommentType.FinalAssessment)).Should().Be((null, true));

        (await admin.PutAsJsonAsync($"/api/groups/{group}/comment-types/FinalAssessment", new { active = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredGroupAsync(group)).Version.Should().Be(groupVersion + 1);
        (await EffectiveAsync(admin, group, CommentType.FinalAssessment)).Should().Be((false, false));

        (await admin.PutAsJsonAsync($"/api/groups/{group}/comment-types/FinalAssessment", new { active = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredGroupAsync(group)).Version.Should().Be(groupVersion + 1, "an unchanged value is not a write");

        (await admin.PutAsJsonAsync($"/api/groups/{group}/comment-types/FinalAssessment", new { active = (bool?)null }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredGroupAsync(group)).Version.Should().Be(groupVersion + 2);
        (await EffectiveAsync(admin, group, CommentType.FinalAssessment)).Should().Be((null, true));

        (await admin.PutAsJsonAsync($"/api/communities/{community.Id}/comment-types/FinalAssessment", new { active = (bool?)null }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EffectiveAsync(admin, group, CommentType.FinalAssessment)).Should().Be((null, false));
        (await EffectiveAsync(admin, group, CommentType.Comment)).Should().Be((null, true), "Comment is on by default");
        (await EffectiveAsync(admin, group, CommentType.FollowUp)).Should().Be((null, false));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentType_Changes_AreAuditedWithTheTypeAndTheValueOnly()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        await scene.Clients[K1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/comment-types/FollowUp", new { active = true }, Ct);
        await scene.Clients[K1Role.CommunityAdmin].PutAsJsonAsync($"/api/communities/{scene.Home}/comment-types/FollowUp", new { active = true }, Ct);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.Action == "CommentTypeChanged").ToListAsync(Ct));
        entries.Should().Contain(e => e.ObjectType == "Group" && e.ObjectId == group.ToString() && e.UserId == scene.Ids[K1Role.Moderator].ToString() && e.Payload.Contains("FollowUp"));
        entries.Should().Contain(e => e.ObjectType == "Community" && e.ObjectId == scene.Home.ToString() && e.UserId == scene.Ids[K1Role.CommunityAdmin].ToString());
        await scene.Clients[K1Role.CommunityAdmin].PutAsJsonAsync($"/api/communities/{scene.Home}/comment-types/FollowUp", new { active = (bool?)null }, Ct);
    }

    // A row written before K1a (no flags in the JSON) reads as the defaults: nothing changes for existing groups and communities.
    // No writer rewrites the settings JSON as a whole: the other settings survive a comment-type PUT, on both scopes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentType_KeepsEveryOtherSettingOfTheGroupAndTheCommunity()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "K1 keep");
        var group = (await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct)).Id;
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("k1keep"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var now = _factory.Time.GetUtcNow();
                var g = db.Groups.Single(x => x.Id == group);
                g.SetDescription("A description", now);
                g.SetCaseTemplate("A template", now);
                g.SetCaseTypes(["FNA", "Core biopsy"], now);
                g.SetBlindOpinions(BlindOpinionsMode.Default, now);
                db.Communities.Single(c => c.Id == community.Id).SetGeneralForm(form, now);
            },
            Ct);
        var admin = scene.Clients[K1Role.SystemAdmin];

        (await admin.PutAsJsonAsync($"/api/groups/{group}/comment-types/FollowUp", new { active = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.PutAsJsonAsync($"/api/communities/{community.Id}/comment-types/FinalAssessment", new { active = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var g2 = await StoredGroupAsync(group);
        var c2 = await StoredCommunityAsync(community.Id);
        (g2.Description, g2.CaseTemplate, g2.BlindOpinions).Should().Be(("A description", "A template", BlindOpinionsMode.Default));
        g2.CaseTypes.Should().Equal("FNA", "Core biopsy");
        (g2.CommentTypeActive(CommentType.FollowUp), c2.GeneralFormQuestionnaireId, c2.CommentTypeActive(CommentType.FinalAssessment)).Should().Be((true, form, true));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ExistingGroup_NoFlagsStored_ReadsAsTheDefaults()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var details = await scene.DetailsAsync(K1Role.SystemAdmin, caseId, Ct);

        details.WritableCommentTypes.Should().Equal(CommentType.Comment);
        (await StoredGroupAsync(group)).Settings.Should().BeEquivalentTo(new { CommentActive = (bool?)null, FinalAssessmentActive = (bool?)null, FollowUpActive = (bool?)null });
    }

    private async Task<(bool? Own, bool Effective)> EffectiveAsync(HttpClient client, Guid group, CommentType type)
    {
        var dto = (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{group}", K1Scene.JsonOptions, Ct))!;
        var entry = dto.CommentTypes.Single(t => t.Type == type);
        return (entry.Own, entry.Effective);
    }

    private Task<Group> StoredGroupAsync(Guid group) => _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == group, Ct));

    private Task<iPath.Domain.Communities.Community> StoredCommunityAsync(Guid community) =>
        _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == community, Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentTypeSettingsTests(SqliteApiFactory factory) : CommentTypeSettingsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentTypeSettingsTests(PostgresApiFactory factory) : CommentTypeSettingsTests(factory), IClassFixture<PostgresApiFactory>;
