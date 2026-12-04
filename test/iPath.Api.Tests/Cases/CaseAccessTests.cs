using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Cases;

public enum ContentRole
{
    Owner,
    Member,
    NonMember,
    Moderator,
    CommunityAdminHome,
    CommunityAdminOther,

    // A member of another community, which has an Inherit group of its own.
    MemberOtherCommunity,

    // Moderator of another group of the home community.
    ModeratorOtherGroup,
    SystemAdmin,
    DeveloperOnly,
}

// Decision 21 §5 and 22 §3.1, through HTTP: one case in every publication state, in an Inherit and an Own group of the
// home community, against every role, on every endpoint that reaches a case. Not visible is 404 everywhere, the same answer
// as for an id that does not exist.
public abstract class CaseAccessTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<GroupMembershipMode, CaseState, ContentRole> AllCases()
    {
        var data = new TheoryData<GroupMembershipMode, CaseState, ContentRole>();
        foreach (var mode in Enum.GetValues<GroupMembershipMode>())
        {
            foreach (var state in Enum.GetValues<CaseState>())
            {
                foreach (var role in Enum.GetValues<ContentRole>())
                {
                    data.Add(mode, state, role);
                }
            }
        }

        return data;
    }

    public static TheoryData<GroupMembershipMode, CaseState> AllStates()
    {
        var data = new TheoryData<GroupMembershipMode, CaseState>();
        foreach (var mode in Enum.GetValues<GroupMembershipMode>())
        {
            foreach (var state in Enum.GetValues<CaseState>())
            {
                data.Add(mode, state);
            }
        }

        return data;
    }

    // CE1: a draft is its owner's alone, also for moderators, community admins and the system admin.
    public static bool Visible(CaseState state, ContentRole role) => role switch
    {
        ContentRole.SystemAdmin or ContentRole.Moderator or ContentRole.CommunityAdminHome => state != CaseState.Draft,
        ContentRole.Owner => state != CaseState.Removed,
        ContentRole.Member => state == CaseState.Published,
        _ => false,
    };

    // Whoever may open the group: an effective member, a moderator, a community admin of the home community, a system
    // admin.
    public static bool SeesGroup(ContentRole role) =>
        role is ContentRole.Owner or ContentRole.Member or ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllCases))]
    public async Task CaseDetails_ByStateAndRole_VisibleAsDecided(GroupMembershipMode mode, CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].GetAsync($"/api/cases/{scene.Cases[(mode, state)]}", Ct);

        await ExpectAsync(response, Visible(state, role), "Case.NotFound");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllCases))]
    public async Task Thumbnail_ByStateAndRole_TheCasesAccessCheck(GroupMembershipMode mode, CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].GetAsync($"/api/images/{scene.Images[(mode, state)]}/thumbnails/small", Ct);

        await ExpectAsync(response, Visible(state, role), "Image.NotFound");
        if (Visible(state, role))
        {
            response.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllCases))]
    public async Task Original_ByStateAndRole_TheCasesAccessCheck(GroupMembershipMode mode, CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].GetAsync($"/api/images/{scene.Images[(mode, state)]}", Ct);

        await ExpectAsync(response, Visible(state, role), "Image.NotFound");
        if (Visible(state, role))
        {
            response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllCases))]
    public async Task GroupCaseList_ByStateAndRole_ListsOnlyPublishedCasesTheCallerSees(GroupMembershipMode mode, CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].GetAsync($"/api/groups/{scene.Groups[mode]}/cases?pageSize=100", Ct);

        if (!SeesGroup(role))
        {
            await ExpectAsync(response, visible: false, "Group.NotFound");
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = (await response.Content.ReadFromJsonAsync<CaseListPageDto>(JsonOptions, Ct))!;
        page.Items.Select(c => c.Id).Contains(scene.Cases[(mode, state)]).Should().Be(state == CaseState.Published && Visible(state, role));
    }

    // Published and visible: 201. Visible but not published: 409. Not visible: 404.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllCases))]
    public async Task Comment_ByStateAndRole_OnlyOnAVisiblePublishedCase(GroupMembershipMode mode, CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[role].PostAsJsonAsync($"/api/cases/{scene.Cases[(mode, state)]}/comments", new { text = "Access comment" }, Ct);

        var expected = !Visible(state, role) ? HttpStatusCode.NotFound
            : state == CaseState.Published ? HttpStatusCode.Created
            : HttpStatusCode.Conflict;
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        if (expected == HttpStatusCode.NotFound)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
        }
    }

    // An owner who is not (or no longer) an effective member keeps Draft and Unpublished and, since D1, views Published; a Removed case stays hidden
    // from the owner. Commenting on a Published case stays refused (the write paths use the member scope).
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(AllStates))]
    public async Task OwnerOutsideTheGroup_ByState_ViewsEverythingButRemoved_NeverComments(GroupMembershipMode mode, CaseState state)
    {
        var scene = await SceneAsync();
        var visible = state != CaseState.Removed;
        var conflict = state is CaseState.Draft or CaseState.Unpublished;

        var details = await scene.OwnerOutside.GetAsync($"/api/cases/{scene.OwnerOutsideCases[(mode, state)]}", Ct);
        var comment = await scene.OwnerOutside.PostAsJsonAsync(
            $"/api/cases/{scene.OwnerOutsideCases[(mode, state)]}/comments", new { text = "Owner comment" }, Ct);

        await ExpectAsync(details, visible, "Case.NotFound");
        comment.StatusCode.Should().Be(conflict ? HttpStatusCode.Conflict : HttpStatusCode.NotFound);
    }

    internal static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private static async Task ExpectAsync(HttpResponseMessage response, bool visible, string notFoundCode)
    {
        var body = response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            ? await response.Content.ReadAsStringAsync(Ct)
            : string.Empty;
        response.StatusCode.Should().Be(visible ? HttpStatusCode.OK : HttpStatusCode.NotFound, body);
        if (!visible)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be(notFoundCode);
        }
    }

    private sealed record Scene(
        Dictionary<ContentRole, HttpClient> Clients,
        Dictionary<GroupMembershipMode, Guid> Groups,
        Dictionary<(GroupMembershipMode, CaseState), Guid> Cases,
        Dictionary<(GroupMembershipMode, CaseState), Guid> Images,
        HttpClient OwnerOutside,
        Dictionary<(GroupMembershipMode, CaseState), Guid> OwnerOutsideCases);

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Home");
        var other = await factory.CreateCommunityAsync(ct, "Other");
        var groups = new Dictionary<GroupMembershipMode, Guid>();
        foreach (var mode in Enum.GetValues<GroupMembershipMode>())
        {
            groups[mode] = (await factory.CreateGroupAsync(home.Id, mode, ct)).Id;
        }

        var sibling = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        await factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, ct);

        var clients = new Dictionary<ContentRole, HttpClient>();
        var ids = new Dictionary<ContentRole, Guid>();
        foreach (var role in Enum.GetValues<ContentRole>())
        {
            var roles = role switch
            {
                ContentRole.SystemAdmin => [Roles.Admin],
                ContentRole.DeveloperOnly => [Roles.Developer],
                _ => Array.Empty<string>(),
            };
            var (client, account) = await factory.SignedInClientAsync(role.ToString().ToLowerInvariant(), ct, roles);
            clients[role] = client;
            ids[role] = account.Id;
        }

        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Owner], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Member], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Moderator], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.CommunityAdminHome], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.CommunityAdminOther], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.MemberOtherCommunity], CommunityRole.Member, ct);
        await factory.AssignModeratorAsync(sibling.Id, ids[ContentRole.ModeratorOtherGroup], ct);
        await factory.AddGroupMemberAsync(groups[GroupMembershipMode.Own], ids[ContentRole.Owner], ct);
        await factory.AddGroupMemberAsync(groups[GroupMembershipMode.Own], ids[ContentRole.Member], ct);
        foreach (var group in groups.Values)
        {
            await factory.AssignModeratorAsync(group, ids[ContentRole.Moderator], ct);
        }

        // Owns cases in both groups without being an effective member of either (left the group or the community).
        var (ownerOutside, ownerOutsideAccount) = await factory.SignedInClientAsync("owneroutside", ct);

        var png = TestContent.ImageBytes(MagickFormat.Png);
        var cases = new Dictionary<(GroupMembershipMode, CaseState), Guid>();
        var images = new Dictionary<(GroupMembershipMode, CaseState), Guid>();
        var ownerOutsideCases = new Dictionary<(GroupMembershipMode, CaseState), Guid>();
        foreach (var (mode, group) in groups)
        {
            foreach (var state in Enum.GetValues<CaseState>())
            {
                var created = await factory.CreateCaseAsync(group, ids[ContentRole.Owner], state, ct);
                cases[(mode, state)] = created.Id;
                // In a nested folder: a document deep in the tree has the case's access check like any other.
                var folder = await factory.AddFolderAsync(created.Id, 0, "Levels", ct);
                var subfolder = await factory.AddFolderAsync(created.Id, 0, "Stains", ct, folder);
                images[(mode, state)] = (await factory.AddImageAsync(created.Id, 0, $"{state}.png", "image/png", png, ct, subfolder)).Id;
                ownerOutsideCases[(mode, state)] = (await factory.CreateCaseAsync(group, ownerOutsideAccount.Id, state, ct)).Id;
            }
        }

        return new Scene(clients, groups, cases, images, ownerOutside, ownerOutsideCases);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseAccessTests(SqliteApiFactory factory) : CaseAccessTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseAccessTests(PostgresApiFactory factory) : CaseAccessTests(factory), IClassFixture<PostgresApiFactory>;
