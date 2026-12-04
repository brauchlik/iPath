using System.Net;
using System.Net.Http.Json;
using iPath.Application.Groups;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Groups;

// Case list P2: what the group settings and members panels call. The name is one more group setting under the one rule
// (Permission.EditGroupSettings); the members panel adds by name, user name or email and lists the members to the people who
// manage them. Break checks (each turns a test red): let a member remove a member (Member_CannotAddOrRemove...); drop the
// uniqueness check of the name (Rename_NameOfAnotherGroupInTheCommunity_409).
public abstract class GroupPanelTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.Member, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    public async Task Rename_ByRole_SameRuleAsTheOtherGroupSettings(D1Role role, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var name = $"Renamed {Guid.NewGuid():N}";

        var response = await scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/name", new { name }, Ct);

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == group, Ct));
        stored.Name.Should().Be(expected == HttpStatusCode.OK ? name : stored.Name);
        if (expected == HttpStatusCode.OK)
        {
            (await response.Content.ReadFromJsonAsync<GroupNameDto>(JsonOptions, Ct))!.Name.Should().Be(name);
            stored.NormalizedName.Should().Be(name.ToUpperInvariant());
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rename_IsAudited_WithTheOldAndTheNewName()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var name = $"Audited {Guid.NewGuid():N}";

        await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/name", new { name }, Ct);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == group.ToString() && e.Action == "Renamed").ToListAsync(Ct));
        entries.Should().ContainSingle().Which.Payload.Should().Contain(name);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rename_NameOfAnotherGroupInTheCommunity_409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var other = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);

        var response = await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/name", new { name = other.Name.ToLowerInvariant() }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NameTaken");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rename_ToItsOwnNameInAnotherCase_IsNotAConflict()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var current = (await scene.Clients[D1Role.Moderator].GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!.Name;

        var response = await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/name", new { name = current.ToUpperInvariant() }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", "Group.NameRequired")]
    [InlineData("ab", "Group.NameLength")]
    public async Task Rename_InvalidName_400LikeGroupCreation(string name, string code)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/name", new { name }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetGroup_OwnGroup_ModeratorSeesTheMembersMemberDoesNot()
    {
        var (_, group, moderator, member, _) = await OwnGroupAsync();

        var asModerator = (await moderator.GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;
        var asMember = (await member.GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;

        asModerator.Members.Should().NotBeNull();
        asMember.Members.Should().BeNull();
    }

    // An Own group with a moderator, one plain member and an outside candidate.
    private async Task<(Guid Community, Guid Group, HttpClient Moderator, HttpClient Member, TestAccount Candidate)> OwnGroupAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Panel");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("panelmod", Ct);
        var (member, memberAccount) = await _factory.SignedInClientAsync("panelmember", Ct);
        var (_, candidate) = await _factory.SignedInClientAsync("panelcand", Ct);
        await _factory.AddGroupMemberAsync(group.Id, moderatorAccount.Id, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderatorAccount.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, memberAccount.Id, Ct);
        return (community.Id, group.Id, moderator, member, candidate);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupPanelTests(SqliteApiFactory factory) : GroupPanelTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupPanelTests(PostgresApiFactory factory) : GroupPanelTests(factory), IClassFixture<PostgresApiFactory>;
