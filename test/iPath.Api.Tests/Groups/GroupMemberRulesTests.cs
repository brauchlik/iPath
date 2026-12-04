using System.Net;
using System.Net.Http.Json;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Groups;

// UI P3, since R1b through the Save: one rule for adding and removing a group's members (Permission.ManageGroupMembers): the group's
// moderators, the home community's admins, the system admin. Moderators are appointed and removed by the admins only, and a moderator
// cannot remove a moderator's membership. Break checks: let a member add members (the member test turns red); let a moderator
// appoint a moderator (the appoint test turns red).
public abstract class GroupMemberRulesTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record Scene(Guid Group, Person Moderator, Person SecondModerator, Person Member, Person OtherGroupModerator, Person Admin, Person Candidate);

    // R1b: the rules go through the grid's Save (PUT /api/groups/{id}/member-rows, the one engine GroupMembershipSaver); the
    // single-member routes are retired.
    private Task<HttpResponseMessage> SaveAsync(Person caller, Guid group, Guid user, string? role) =>
        _factory.SaveGroupRowAsync(caller.Client, group, user, role, Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorOfThisGroup_AddsAndRemovesAMemberOfTheCommunity()
    {
        var s = await SceneAsync();

        var added = await SaveAsync(s.Moderator, s.Group, s.Candidate.Id, "Member");
        added.StatusCode.Should().Be(HttpStatusCode.NoContent, await added.Content.ReadAsStringAsync(Ct));
        var removed = await SaveAsync(s.Moderator, s.Group, s.Candidate.Id, "None");

        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowOfAsync(s.Group, s.Candidate.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorAddingAnAccountThatCannotAct_GetsTheOneAnswer_AnExistingMemberIsStale()
    {
        var s = await SceneAsync();
        await _factory.MakeUnableToActAsync(s.Candidate.Id, UnableToAct.Banned);

        var banned = await SaveAsync(s.Moderator, s.Group, s.Candidate.Id, "Member");
        var stale = await s.Moderator.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/groups/{s.Group}/member-rows",
            new { items = new[] { new { userId = s.Member.Id, role = "Member", expectedRole = (string?)null } } },
            Ct);

        banned.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await banned.ProblemCodeAsync(Ct)).Should().Be("Group.UserCannotAct", "a moderator gets one answer for every account state (M1 N1)");
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale", "the client loaded the person as not listed, the row is there");
        (await RowOfAsync(s.Group, s.Candidate.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorOfAnotherGroup_Gets403ForAddAndRemove()
    {
        var s = await SceneAsync();

        var add = await SaveAsync(s.OtherGroupModerator, s.Group, s.Candidate.Id, "Member");
        var remove = await SaveAsync(s.OtherGroupModerator, s.Group, s.Member.Id, "None");

        add.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        remove.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowOfAsync(s.Group, s.Member.Id)).Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_PlainMember_Gets403ForAddAndRemove_AndForTheCandidateSearch()
    {
        var s = await SceneAsync();

        var add = await SaveAsync(s.Member, s.Group, s.Candidate.Id, "Member");
        var remove = await SaveAsync(s.Member, s.Group, s.SecondModerator.Id, "None");
        var search = await s.Member.Client.PostAsJsonAsync($"/api/groups/{s.Group}/member-candidates", new { text = "gm-candidate" }, Ct);

        add.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        remove.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        search.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowOfAsync(s.Group, s.SecondModerator.Id)).Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorRemovingAModeratorsRow_Gets403_TheirOwnIncluded()
    {
        var s = await SceneAsync();

        var other = await SaveAsync(s.Moderator, s.Group, s.SecondModerator.Id, "None");
        var own = await SaveAsync(s.Moderator, s.Group, s.Moderator.Id, "None");

        other.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowOfAsync(s.Group, s.SecondModerator.Id))!.Role.Should().Be(GroupRole.Moderator);
        (await RowOfAsync(s.Group, s.Moderator.Id))!.Role.Should().Be(GroupRole.Moderator);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_CommunityAdminRemovingAModeratorsRow_204()
    {
        var s = await SceneAsync();

        var response = await SaveAsync(s.Admin, s.Group, s.SecondModerator.Id, "None");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowOfAsync(s.Group, s.SecondModerator.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorAppointingOrDemotingAModerator_Gets403()
    {
        var s = await SceneAsync();

        var appoint = await SaveAsync(s.Moderator, s.Group, s.Member.Id, "Moderator");
        var demote = await SaveAsync(s.Moderator, s.Group, s.SecondModerator.Id, "Member");

        appoint.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        demote.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowOfAsync(s.Group, s.Member.Id))!.Role.Should().Be(GroupRole.Member);
        (await RowOfAsync(s.Group, s.SecondModerator.Id))!.Role.Should().Be(GroupRole.Moderator);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_CommunityAdminAppointsAModerator_204()
    {
        var s = await SceneAsync();

        var response = await SaveAsync(s.Admin, s.Group, s.Member.Id, "Moderator");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowOfAsync(s.Group, s.Member.Id))!.Role.Should().Be(GroupRole.Moderator);
    }

    private Task<GroupMember?> RowOfAsync(Guid group, Guid user) =>
        _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleOrDefaultAsync(m => m.GroupId == group && m.UserId == user, Ct));

    private async Task<Scene> SceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Members rule");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var other = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        async Task<Person> PersonAsync(string prefix)
        {
            var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
            return new Person(client, account.Id);
        }

        var moderator = await PersonAsync("gm-mod");
        var second = await PersonAsync("gm-mod2");
        var member = await PersonAsync("gm-member");
        var foreign = await PersonAsync("gm-foreign");
        var admin = await PersonAsync("gm-admin");
        var candidate = await PersonAsync("gm-candidate");
        foreach (var moderated in new[] { moderator, second })
        {
            await _factory.AddGroupMemberAsync(group.Id, moderated.Id, Ct);
            await _factory.AssignModeratorAsync(group.Id, moderated.Id, Ct);
        }

        await _factory.AddGroupMemberAsync(group.Id, member.Id, Ct);
        await _factory.AssignModeratorAsync(other.Id, foreign.Id, Ct);
        await _factory.AddMembershipAsync(community.Id, admin.Id, CommunityRole.Admin, Ct);

        // M1: a moderator adds only people of the group's community (MembershipRuleTableTests covers outsiders).
        await _factory.AddMembershipAsync(community.Id, candidate.Id, CommunityRole.Member, Ct);
        return new Scene(group.Id, moderator, second, member, foreign, admin, candidate);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupMemberRulesTests(SqliteApiFactory factory) : GroupMemberRulesTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupMemberRulesTests(PostgresApiFactory factory) : GroupMemberRulesTests(factory), IClassFixture<PostgresApiFactory>;
