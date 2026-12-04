using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Accounts;

// UI P3, the person card (GET /api/users/{id}/card?groupId=): only for callers who share a group with the person (a
// uniform 404 otherwise), only profile fields, case counts that follow the caller's own view, group facts only for a
// group both share. Break check: drop the shared-group condition in GetPersonCardHandler and the NonMember and
// OtherCommunityAdmin rows, the removed-membership test and the uniform-404 test turn red; use ContentAccess.GroupsOf for
// both sides again (community admin counts as taking part) and the community-admin tests turn red.
public abstract class PersonCardTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private static readonly string[] AllowedFields =
        ["userId", "name", "title", "organisation", "place", "specialisation", "canMessage", "memberSince"];

    private static readonly ProfileValues Filled =
        new("Anna", "Muster", "AM", "Breast pathology", "Test Hospital", "000 00 00", "Teststreet 1", "0000", "Testville", "Testland", "Consultant pathologist");

    private readonly ApiFactory _factory = Initialize(factory);

    public enum GroupAs
    {
        Moderator,
        CommunityAdmin,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Target: a member of the scene's home community, so a member of its Inherit group.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, HttpStatusCode.OK)]
    [InlineData(D1Role.Member, HttpStatusCode.OK)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.OK)]
    [InlineData(D1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task Card_ByCaller_AnswersByTheSharedGroup(D1Role caller, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var response = await scene.Clients[caller].GetAsync($"/api/users/{person}/card?groupId={scene.Group}", Ct);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_NoSharedGroup_IsTheSameAnswerAsAnUnknownUser()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var notShared = await scene.Clients[D1Role.NonMember].GetAsync($"/api/users/{person}/card", Ct);
        var unknown = await scene.Clients[D1Role.NonMember].GetAsync($"/api/users/{Guid.CreateVersion7()}/card", Ct);

        notShared.StatusCode.Should().Be(HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemAsync(notShared)).Should().Be(await ProblemAsync(unknown));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_UnknownUser_ForAMember_Is404()
    {
        var scene = await D1Scene.OfAsync(_factory);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/users/{Guid.CreateVersion7()}/card", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_SignedOut_IsRefused()
    {
        var scene = await D1Scene.OfAsync(_factory);
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.GetAsync($"/api/users/{scene.Ids[D1Role.Owner]}/card", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_OwnCard_NeedsNoGroup()
    {
        var (client, account) = await _factory.SignedInClientAsync("cardself", Ct);

        var response = await client.GetAsync($"/api/users/{account.Id}/card", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_ProfileFilled_ShowsTheProfileFields()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene, Filled);

        var card = await CardAsync(scene, D1Role.Member, person, scene.Group);

        card.Should().BeEquivalentTo(new
        {
            UserId = person,
            Name = "Anna Muster",
            Title = "Consultant pathologist",
            Organisation = "Test Hospital",
            Place = "Testville, Testland",
            Specialisation = "Breast pathology",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_ProfileWithoutOptionalFields_LeavesThemNull()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);

        var card = await CardAsync(scene, D1Role.Member, person);

        card.Title.Should().BeNull();
        card.Organisation.Should().BeNull();
        card.Place.Should().BeNull();
        card.Specialisation.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_Body_HoldsNoAccountData()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene, Filled);
        var account = await _factory.FindUserAsync(person, Ct);

        var response = await scene.Clients[D1Role.SystemAdmin].GetAsync($"/api/users/{person}/card?groupId={scene.Group}", Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        JsonNode.Parse(text)!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(AllowedFields);
        text.Should().NotContain(account.Email!).And.NotContain(account.UserName!).And.NotContain("000 00 00").And.NotContain("Teststreet");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Disabled)]
    [InlineData(UnableToAct.Locked)]
    public async Task Card_PersonBannedDisabledOrLocked_Is404ForAMemberButNotForTheSystemAdmin(UnableToAct state)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var person = await NewPersonAsync(scene);
        await _factory.MakeUnableToActAsync(person, state);

        var member = await scene.Clients[D1Role.Member].GetAsync($"/api/users/{person}/card", Ct);
        var admin = await scene.Clients[D1Role.SystemAdmin].GetAsync($"/api/users/{person}/card", Ct);

        member.StatusCode.Should().Be(HttpStatusCode.NotFound);
        admin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.Content.ReadAsStringAsync(Ct)).Should().NotContain("ban", "no ban data, not even for the admin");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_MembershipRemoved_IsNoLongerShared()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Card own");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var person = await _factory.CreateAccountAsync("cardperson", Ct);
        var (viewer, viewerAccount) = await _factory.SignedInClientAsync("cardviewer", Ct);
        await _factory.AddGroupMemberAsync(group.Id, person.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, viewerAccount.Id, Ct);
        (await viewer.GetAsync($"/api/users/{person.Id}/card?groupId={group.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == person.Id)), Ct);

        (await viewer.GetAsync($"/api/users/{person.Id}/card?groupId={group.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // An Own group with a moderator who is a member, two members, and an admin of the home community who is in none of the
    // community's groups: being community admin alone is no part in a group, in either direction.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_OwnGroup_ModeratorMemberAndMemberSeeEachOther()
    {
        var own = await OwnGroupSceneAsync();

        (await own.Moderator.Client.GetAsync($"/api/users/{own.Member.Id}/card?groupId={own.Group}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var seen = await own.Member.Client.GetFromJsonAsync<PersonCardDto>($"/api/users/{own.Moderator.Id}/card?groupId={own.Group}", JsonOptions, Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_CommunityAdminInNoGroup_Gets404ForTheGroupsMembers()
    {
        var own = await OwnGroupSceneAsync();

        var response = await own.Admin.Client.GetAsync($"/api/users/{own.Member.Id}/card?groupId={own.Group}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_MembersDoNotGetTheCardOfACommunityAdminInNoGroup()
    {
        var own = await OwnGroupSceneAsync();

        var response = await own.Member.Client.GetAsync($"/api/users/{own.Admin.Id}/card", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Card_ModeratorWhoIsNoMember_SharesTheGroupAsModerator()
    {
        var own = await OwnGroupSceneAsync();
        var (outsider, account) = await _factory.SignedInClientAsync("cardmodonly", Ct);
        await _factory.AssignModeratorAsync(own.Group, account.Id, Ct);

        (await outsider.GetAsync($"/api/users/{own.Member.Id}/card?groupId={own.Group}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await own.Member.Client.GetAsync($"/api/users/{account.Id}/card", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private sealed record Signed(HttpClient Client, Guid Id);

    private sealed record OwnScene(Guid Group, Signed Moderator, Signed Member, Signed Admin);

    private async Task<OwnScene> OwnGroupSceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Card own scene");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        async Task<Signed> PersonAsync(string prefix)
        {
            var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
            return new Signed(client, account.Id);
        }

        var moderator = await PersonAsync("cardown-mod");
        var member = await PersonAsync("cardown-member");
        var admin = await PersonAsync("cardown-admin");
        await _factory.AddGroupMemberAsync(group.Id, moderator.Id, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderator.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, member.Id, Ct);
        await _factory.AddMembershipAsync(community.Id, admin.Id, CommunityRole.Admin, Ct);
        return new OwnScene(group.Id, moderator, member, admin);
    }

    private async Task<Guid> NewPersonAsync(D1Scene scene, ProfileValues? profile = null)
    {
        var account = await _factory.CreateAccountAsync("cardtarget", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        if (profile is not null)
        {
            await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == account.Id).Update(profile), Ct);
        }

        return account.Id;
    }

    private static async Task<PersonCardDto> CardAsync(D1Scene scene, D1Role caller, Guid person, Guid? groupId = null)
    {
        var url = groupId is { } id ? $"/api/users/{person}/card?groupId={id}" : $"/api/users/{person}/card";
        var response = await scene.Clients[caller].GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PersonCardDto>(JsonOptions, Ct))!;
    }

    private static async Task<string> ProblemAsync(HttpResponseMessage response)
    {
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        problem.Remove("traceId");
        problem.Remove("instance");
        return problem.ToJsonString();
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqlitePersonCardTests(SqliteApiFactory factory) : PersonCardTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresPersonCardTests(PostgresApiFactory factory) : PersonCardTests(factory), IClassFixture<PostgresApiFactory>;
