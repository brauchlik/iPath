using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Cases;

// UI P2: Previous / Next in a group's list walk only the cases the caller sees, in the list's order, without drafts (a
// draft opens in the wizard). One Inherit group, eight cases from oldest (1) to newest (8), by two senders A and B:
// 1 P(A), 2 Unpublished(A), 3 P(B, blind opinions), 4 Draft(B), 5 Removed(B), 6 P(A), 7 Draft(A), 8 P(B).
// A second group holds five published cases, three of them entered at the same moment (the Id breaks the tie).
public abstract class CaseNeighboursTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Viewer
    {
        Member,
        Moderator,
        SenderA,
        SenderB,
        CommunityAdmin,
        SystemAdmin,
    }

    // 0: none (first or last). Everyone walks the published cases 8 6 3 1 (the list lists nothing else); an unpublished or
    // removed case a viewer sees (2: SenderA, moderators and admins; 5: moderators and admins) has its place among them.
    // Position: the place in the list (published cases newest first).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.Member, 8, 0, 6, 1)]
    [InlineData(Viewer.Member, 6, 8, 3, 2)]
    [InlineData(Viewer.Member, 3, 6, 1, 3)]
    [InlineData(Viewer.Member, 1, 3, 0, 4)]
    [InlineData(Viewer.Moderator, 6, 8, 3, 2)]
    [InlineData(Viewer.Moderator, 5, 6, 3, 3)]
    [InlineData(Viewer.Moderator, 2, 3, 1, 4)]
    [InlineData(Viewer.Moderator, 1, 3, 0, 4)]
    [InlineData(Viewer.SenderA, 8, 0, 6, 1)]
    [InlineData(Viewer.SenderA, 6, 8, 3, 2)]
    [InlineData(Viewer.SenderA, 2, 3, 1, 4)]
    [InlineData(Viewer.SenderB, 8, 0, 6, 1)]
    [InlineData(Viewer.SenderB, 3, 6, 1, 3)]
    [InlineData(Viewer.CommunityAdmin, 6, 8, 3, 2)]
    [InlineData(Viewer.CommunityAdmin, 5, 6, 3, 3)]
    [InlineData(Viewer.SystemAdmin, 6, 8, 3, 2)]
    [InlineData(Viewer.SystemAdmin, 5, 6, 3, 3)]
    public async Task Neighbours_ByViewer_OnlyTheVisibleCasesInListOrder(Viewer viewer, int @case, int previous, int next, int position)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[viewer].GetAsync(Url(scene.Group, scene.Cases[@case]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var neighbours = (await response.Content.ReadFromJsonAsync<CaseNeighboursDto>(CaseAccessTests.JsonOptions, Ct))!;
        neighbours.Should().Be(new CaseNeighboursDto(Id(scene, previous), Id(scene, next), position));
    }

    // The list and the neighbours agree: Next from the first browsable case visits the list without drafts, Previous from
    // the last visits it backwards, each within the list's length (a missing tie-break loops or stops early).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.Member, false)]
    [InlineData(Viewer.Moderator, false)]
    [InlineData(Viewer.SenderA, false)]
    [InlineData(Viewer.SenderB, false)]
    [InlineData(Viewer.SystemAdmin, false)]
    [InlineData(Viewer.Member, true)]
    [InlineData(Viewer.SystemAdmin, true)]
    public async Task Neighbours_WalkedBothWays_MatchTheList(Viewer viewer, bool tiedGroup)
    {
        var scene = await SceneAsync();
        var client = scene.Clients[viewer];
        var group = tiedGroup ? scene.TiedGroup : scene.Group;
        var list = (await client.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=100", CaseAccessTests.JsonOptions, Ct))!;
        var expected = list.Items.Where(c => c.State != CaseState.Draft).Select(c => c.Id).ToList();

        var forward = await WalkAsync(client, group, expected[0], n => n.NextId, expected.Count);
        var backward = await WalkAsync(client, group, expected[^1], n => n.PreviousId, expected.Count);

        forward.Should().Equal(expected);
        backward.Should().Equal(Enumerable.Reverse(expected));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Neighbours_TiedGroup_HasThreeCasesOfTheSameMoment()
    {
        var scene = await SceneAsync();
        var list = (await scene.Clients[Viewer.Member].GetFromJsonAsync<CaseListPageDto>(
            $"/api/groups/{scene.TiedGroup}/cases?pageSize=100", CaseAccessTests.JsonOptions, Ct))!;

        list.Items.GroupBy(c => c.EnteredOn).Max(g => g.Count()).Should().Be(3);
    }

    private static async Task<List<Guid>> WalkAsync(HttpClient client, Guid group, Guid start, Func<CaseNeighboursDto, Guid?> step, int limit)
    {
        var walked = new List<Guid>();
        Guid? current = start;
        while (current is { } id && walked.Count <= limit)
        {
            walked.Add(id);
            current = step((await client.GetFromJsonAsync<CaseNeighboursDto>(Url(group, id), CaseAccessTests.JsonOptions, Ct))!);
        }

        return walked;
    }

    // Never revealing that a case exists: a case the caller does not see, or one of another group, is the same 404. The
    // caller's own draft is not on the case page's walk either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.Member, 2)]
    [InlineData(Viewer.Member, 4)]
    [InlineData(Viewer.Member, 5)]
    [InlineData(Viewer.SenderB, 7)]
    [InlineData(Viewer.SenderB, 2)]
    [InlineData(Viewer.Moderator, 7)]
    [InlineData(Viewer.SystemAdmin, 4)]
    [InlineData(Viewer.CommunityAdmin, 7)]
    [InlineData(Viewer.SenderA, 7)]
    [InlineData(Viewer.SenderB, 4)]
    public async Task Neighbours_CaseNotVisible_NotFound(Viewer viewer, int @case)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[viewer].GetAsync(Url(scene.Group, scene.Cases[@case]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Neighbours_CaseOfAnotherGroup_NotFound()
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[Viewer.Member].GetAsync(Url(scene.Group, scene.SiblingCase), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Neighbours_GroupNotVisible_NotFound()
    {
        var scene = await SceneAsync();

        var response = await scene.NonMember.GetAsync(Url(scene.Group, scene.Cases[6]), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NotFound");
    }

    private static string Url(Guid group, Guid @case) => $"/api/groups/{group}/cases/{@case}/neighbours";

    private static Guid? Id(Scene scene, int number) => number == 0 ? null : scene.Cases[number];

    private sealed record Scene(Dictionary<Viewer, HttpClient> Clients, HttpClient NonMember, Guid Group, Dictionary<int, Guid> Cases, Guid SiblingCase, Guid TiedGroup);

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var community = await factory.CreateCommunityAsync(ct, "Neighbours");
        var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, ct);
        var sibling = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, ct);

        var clients = new Dictionary<Viewer, HttpClient>();
        var ids = new Dictionary<Viewer, Guid>();
        foreach (var viewer in Enum.GetValues<Viewer>())
        {
            var (client, account) = await factory.SignedInClientAsync(
                $"nb-{viewer.ToString().ToLowerInvariant()}", ct, viewer == Viewer.SystemAdmin ? [Roles.Admin] : []);
            (clients[viewer], ids[viewer]) = (client, account.Id);
            if (viewer is not Viewer.SystemAdmin)
            {
                await factory.AddMembershipAsync(community.Id, account.Id, viewer == Viewer.CommunityAdmin ? CommunityRole.Admin : CommunityRole.Member, ct);
            }
        }

        await factory.AssignModeratorAsync(group.Id, ids[Viewer.Moderator], ct);
        var (nonMember, _) = await factory.SignedInClientAsync("nb-nonmember", ct);

        var shape = new (Viewer Sender, CaseState State)[]
        {
            (Viewer.SenderA, CaseState.Published),
            (Viewer.SenderA, CaseState.Unpublished),
            (Viewer.SenderB, CaseState.Published),
            (Viewer.SenderB, CaseState.Draft),
            (Viewer.SenderB, CaseState.Removed),
            (Viewer.SenderA, CaseState.Published),
            (Viewer.SenderA, CaseState.Draft),
            (Viewer.SenderB, CaseState.Published),
        };
        var start = factory.Time.GetUtcNow().AddDays(-30);
        var cases = new Dictionary<int, Guid>();
        for (var i = 0; i < shape.Length; i++)
        {
            var created = await factory.CreateCaseAsync(group.Id, ids[shape[i].Sender], shape[i].State, ct, enteredOn: start.AddDays(i));
            cases[i + 1] = created.Id;
        }

        await factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == cases[3])).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, ct);
        var siblingCase = await factory.CreateCaseAsync(sibling.Id, ids[Viewer.SenderA], CaseState.Published, ct, enteredOn: start.AddDays(3));
        var tied = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, ct);
        foreach (var day in new[] { 0, 1, 1, 1, 2 })
        {
            await factory.CreateCaseAsync(tied.Id, ids[Viewer.SenderA], CaseState.Published, ct, enteredOn: start.AddDays(day));
        }

        return new Scene(clients, nonMember, group.Id, cases, siblingCase.Id, tied.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseNeighboursTests(SqliteApiFactory factory) : CaseNeighboursTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseNeighboursTests(PostgresApiFactory factory) : CaseNeighboursTests(factory), IClassFixture<PostgresApiFactory>;
