using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Memberships;

// D1 item 3: the consultant flag lives on the group's own membership row, so a consultant is listed only in the groups whose row carries
// it. Read through the one place the flag is shown (the group's member rows, filter "consultant"); the FinalAssessment right is in CommentTypeRulesTests.
public abstract class ConsultantScopeTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Consultant_IsListedInTheirGroup_NotInAnotherGroupOfTheCommunity_NotInAnotherCommunity()
    {
        var (admin, consultant) = await ActorsAsync();
        var home = await _factory.CreateCommunityAsync(Ct, "Scope home");
        var elsewhere = await _factory.CreateCommunityAsync(Ct, "Scope other");
        await _factory.AddMembershipAsync(home.Id, consultant, CommunityRole.Member, Ct);
        var own = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, Ct);
        var sibling = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, Ct);
        var foreign = await _factory.CreateGroupAsync(elsewhere.Id, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(sibling.Id, consultant, Ct);
        await _factory.AddGroupMemberAsync(foreign.Id, consultant, Ct);
        await SetRowAsync(own.Id, consultant, GroupRole.Member, consultant: true);

        (await ConsultantsOfAsync(admin, own.Id)).Should().Equal(consultant);
        (await ConsultantsOfAsync(admin, sibling.Id)).Should().BeEmpty("a plain member row there, the flag is the other group's");
        (await ConsultantsOfAsync(admin, foreign.Id)).Should().BeEmpty();
        (await RowOfAsync(admin, sibling.Id, consultant))!["consultant"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Consultant_InAnInheritGroup_OnlyAModeratorRowCarriesIt_TheCommunityDoesNotHandItOn()
    {
        var (admin, consultant) = await ActorsAsync();
        var home = await _factory.CreateCommunityAsync(Ct, "Scope inherit");
        await _factory.AddMembershipAsync(home.Id, consultant, CommunityRole.Member, Ct);
        var own = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, Ct);
        var inherit = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        await SetRowAsync(own.Id, consultant, GroupRole.Member, consultant: true);

        var inherited = await RowOfAsync(admin, inherit.Id, consultant);
        (await ConsultantsOfAsync(admin, inherit.Id)).Should().BeEmpty();
        inherited!["inherited"]!.GetValue<bool>().Should().BeTrue("a member through the community, with no row of the group");
        inherited["consultant"]!.GetValue<bool>().Should().BeFalse();

        await SetRowAsync(inherit.Id, consultant, GroupRole.Moderator, consultant: true);

        (await ConsultantsOfAsync(admin, inherit.Id)).Should().Equal([consultant], "the group's own moderator row carries the flag");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Consultant_RemovedOrBannedInTheGroup_IsNoLongerListedThere_AndStaysInTheOtherGroup()
    {
        var (admin, consultant) = await ActorsAsync();
        var home = await _factory.CreateCommunityAsync(Ct, "Scope removed");
        await _factory.AddMembershipAsync(home.Id, consultant, CommunityRole.Member, Ct);
        var first = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, Ct);
        var second = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, Ct);
        await SetRowAsync(first.Id, consultant, GroupRole.Member, consultant: true);
        await SetRowAsync(second.Id, consultant, GroupRole.Member, consultant: true);

        await _factory.SaveAsync(db => db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == first.Id && m.UserId == consultant)), Ct);
        await _factory.SaveAsync(db => db.GroupMembers.Single(m => m.GroupId == second.Id && m.UserId == consultant).Change(GroupRole.Banned, false, "Test ban", _factory.Time.GetUtcNow()), Ct);

        (await ConsultantsOfAsync(admin, first.Id)).Should().BeEmpty("the row is gone");
        (await ConsultantsOfAsync(admin, second.Id)).Should().BeEmpty("a ban clears the flag");

        await SetRowAsync(second.Id, consultant, GroupRole.Member, consultant: true);
        await _factory.SaveAsync(db => db.GroupMembers.Single(m => m.GroupId == second.Id && m.UserId == consultant).Change(GroupRole.Banned, false, "Again", _factory.Time.GetUtcNow()), Ct);
        (await _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleAsync(m => m.GroupId == second.Id && m.UserId == consultant, Ct))).Consultant.Should().BeFalse();
    }

    private async Task<(HttpClient Admin, Guid Consultant)> ActorsAsync()
    {
        var (admin, _) = await _factory.SignedInClientAsync("d1scopeadmin", Ct, Roles.Admin);
        var (_, account) = await _factory.SignedInClientAsync("d1scopeconsultant", Ct);
        return (admin, account.Id);
    }

    private Task SetRowAsync(Guid groupId, Guid userId, GroupRole role, bool consultant) =>
        _factory.SaveAsync(
            db =>
            {
                var now = _factory.Time.GetUtcNow();
                var row = db.GroupMembers.SingleOrDefault(m => m.GroupId == groupId && m.UserId == userId);
                if (row is null)
                {
                    db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, userId, role, consultant, null, now).Value);
                }
                else
                {
                    row.Change(role, consultant, null, now);
                }
            },
            Ct);

    private static async Task<JsonNode?> RowsAsync(HttpClient admin, Guid groupId, string filter)
    {
        var response = await admin.PostAsJsonAsync($"/api/groups/{groupId}/member-rows/search", new { filter, pageSize = 100 }, Ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<List<Guid>> ConsultantsOfAsync(HttpClient admin, Guid groupId) =>
        (await RowsAsync(admin, groupId, "consultant"))!["items"]!.AsArray().Select(i => i!["userId"]!.GetValue<Guid>()).ToList();

    private static async Task<JsonNode?> RowOfAsync(HttpClient admin, Guid groupId, Guid userId) =>
        (await RowsAsync(admin, groupId, "all"))!["items"]!.AsArray().SingleOrDefault(i => i!["userId"]!.GetValue<Guid>() == userId);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteConsultantScopeTests(SqliteApiFactory factory) : ConsultantScopeTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresConsultantScopeTests(PostgresApiFactory factory) : ConsultantScopeTests(factory), IClassFixture<PostgresApiFactory>;
