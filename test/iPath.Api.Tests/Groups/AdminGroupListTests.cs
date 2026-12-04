using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Groups;

// Admin P1: GET /api/admin/groups, one scoped, paged, sortable call. A system admin sees all groups, a community admin the groups of
// their communities, a moderator the groups they moderate; anyone else is refused. The sort key is a whitelist.
// Break check: remove the "administered.Contains / moderated.Contains" scope in ListAdminGroupsHandler and the community admin and
// moderator rows turn red.
public abstract class AdminGroupListTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(string Token, HttpClient SystemAdmin, HttpClient CommunityAdmin, HttpClient Moderator, HttpClient Plain, Guid A1, Guid A2, Guid B1, Guid CommunityA);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_SystemAdmin_SeesGroupsOfEveryCommunity()
    {
        var scene = await NewSceneAsync();

        var ids = await IdsAsync(scene.SystemAdmin, scene.Token);

        ids.Should().BeEquivalentTo([scene.A1, scene.A2, scene.B1]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_CommunityAdmin_SeesOnlyTheirCommunitysGroups()
    {
        var scene = await NewSceneAsync();

        var ids = await IdsAsync(scene.CommunityAdmin, scene.Token);

        ids.Should().BeEquivalentTo([scene.A1, scene.A2]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Moderator_SeesOnlyTheGroupsTheyModerate()
    {
        var scene = await NewSceneAsync();

        var ids = await IdsAsync(scene.Moderator, scene.Token);

        ids.Should().BeEquivalentTo([scene.B1]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_PlainMember_IsRefused()
    {
        var scene = await NewSceneAsync();

        var response = await scene.Plain.GetAsync($"/api/admin/groups?search={scene.Token}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_CommunityFilter_NarrowsWithinTheScope()
    {
        var scene = await NewSceneAsync();

        var response = await scene.CommunityAdmin.GetAsync($"/api/admin/groups?search={scene.Token}&community={scene.CommunityA}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await IdsAsync(scene.CommunityAdmin, scene.Token, $"&community={scene.CommunityA}")).Should().HaveCount(2);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sort=password")]
    [InlineData("sort=name;drop")]
    [InlineData("pageSize=101")]
    [InlineData("pageSize=0")]
    [InlineData("page=0")]
    public async Task List_UnknownSortOrBadPaging_Is400(string query)
    {
        var scene = await NewSceneAsync();

        var response = await scene.SystemAdmin.GetAsync($"/api/admin/groups?search={scene.Token}&{query}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("community", false)]
    [InlineData("community", true)]
    [InlineData("members", false)]
    [InlineData("mode", true)]
    public async Task List_EqualSortValues_PagesInAStableOrderWithoutOverlap(string sort, bool desc)
    {
        var scene = await NewSceneAsync();
        var all = await IdsAsync(scene.SystemAdmin, scene.Token, $"&sort={sort}&desc={desc.ToString().ToLowerInvariant()}&pageSize=3");

        var paged = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            paged.AddRange(await IdsAsync(scene.SystemAdmin, scene.Token, $"&sort={sort}&desc={desc.ToString().ToLowerInvariant()}&pageSize=1&page={page}"));
        }

        paged.Should().Equal(all);
        paged.Should().OnlyHaveUniqueItems();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Users_UnknownSortOrFilter_Is400AndKnownOnesWork()
    {
        var scene = await NewSceneAsync();

        (await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/search", new { sort = "passwordHash" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/search", new { filter = "bogus" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/search", new { pageSize = 201 }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        foreach (var filter in new[] { "all", "active", "locked", "banned", "notConfirmed", "imported", "admin" })
        {
            var response = await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/search", new { filter, sort = "name", desc = true, pageSize = 5 }, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, filter);
        }

        var counts = await (await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/counts", new { }, Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct);
        counts!["all"]!.GetValue<int>().Should().BeGreaterThan(0);
        (await scene.Plain.PostAsJsonAsync("/api/admin/users/counts", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // The sidebar badges: a published case of someone else that was never opened is new; opening it clears the count.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyCounts_NewCase_CountsUntilItIsVisited()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Counts");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (reader, readerAccount) = await _factory.SignedInClientAsync("cntread", Ct);
        var owner = await _factory.CreateAccountAsync("cntown", Ct);
        await _factory.AddMembershipAsync(community.Id, readerAccount.Id, CommunityRole.Member, Ct);
        (await reader.GetFromJsonAsync<JsonObject>("/api/cases/counts", Ct))!["newCases"]!.GetValue<int>().Should().Be(0);

        var made = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct);

        (await reader.GetFromJsonAsync<JsonObject>("/api/cases/counts", Ct))!["newCases"]!.GetValue<int>().Should().Be(1);
        (await reader.PostAsync($"/api/cases/{made.Id}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await reader.GetFromJsonAsync<JsonObject>("/api/cases/counts", Ct))!["newCases"]!.GetValue<int>().Should().Be(0);
    }

    // D1 and D2: the search reaches the organisation; each row carries the number of groups the person takes part in (no extra requests).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Users_SearchByOrganisation_FindsThemWithTheirGroupCount()
    {
        var scene = await NewSceneAsync();
        var token = $"org{Guid.NewGuid().ToString("N")[..8]}";
        var person = await _factory.CreateAccountAsync("grpcount", Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Single(p => p.Id == person.Id).Update(new ProfileValues("Gina", "Count", null, null, token, null, null, null, null, null)), Ct);
        await _factory.AddMembershipAsync(scene.CommunityA, person.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(scene.A1, person.Id, Ct);
        await _factory.AssignModeratorAsync(scene.A2, person.Id, Ct);

        var response = await scene.SystemAdmin.PostAsJsonAsync("/api/admin/users/search", new { text = token, sort = "name" }, Ct);

        var item = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["items"]!.AsArray().Single()!;
        item["organisation"]!.GetValue<string>().Should().Be(token);
        item["groups"]!.GetValue<int>().Should().Be(2, "one member row and one moderated group");
    }

    private async Task<List<Guid>> IdsAsync(HttpClient client, string token, string extra = "")
    {
        var json = await client.GetFromJsonAsync<JsonObject>($"/api/admin/groups?search={token}{extra}", Ct);
        return json!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();
    }

    private async Task<Scene> NewSceneAsync()
    {
        var token = $"adm{Guid.NewGuid().ToString("N")[..8]}";
        var a = await _factory.CreateCommunityAsync(Ct, $"{token} A");
        var b = await _factory.CreateCommunityAsync(Ct, $"{token} B");
        var a1 = await GroupAsync(a.Id, $"{token} one", GroupMembershipMode.Own);
        var a2 = await GroupAsync(a.Id, $"{token} two", GroupMembershipMode.Own);
        var b1 = await GroupAsync(b.Id, $"{token} three", GroupMembershipMode.Inherit);
        var (admin, _) = await _factory.SignedInClientAsync("lstsys", Ct, [Application.Accounts.Roles.Admin]);
        var (communityAdmin, communityAdminAccount) = await _factory.SignedInClientAsync("lstcadm", Ct);
        await _factory.AddMembershipAsync(a.Id, communityAdminAccount.Id, CommunityRole.Admin, Ct);
        var (moderator, moderatorAccount) = await _factory.SignedInClientAsync("lstmod", Ct);
        await _factory.AddMembershipAsync(b.Id, moderatorAccount.Id, CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(b1, moderatorAccount.Id, Ct);
        var (plain, _) = await _factory.SignedInClientAsync("lstplain", Ct);
        return new Scene(token, admin, communityAdmin, moderator, plain, a1, a2, b1, a.Id);
    }

    private async Task<Guid> GroupAsync(Guid community, string name, GroupMembershipMode mode)
    {
        var group = Group.Create(Guid.CreateVersion7(), community, name, mode, null, _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.Groups.Add(group), Ct);
        return group.Id;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminGroupListTests(SqliteApiFactory factory) : AdminGroupListTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminGroupListTests(PostgresApiFactory factory) : AdminGroupListTests(factory), IClassFixture<PostgresApiFactory>;
