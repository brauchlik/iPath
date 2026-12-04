using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

public enum StartActor
{
    SystemAdmin,
    CommunityAdminHome,
    CommunityAdminOther,
    PlainNonMember,
    Member,
    HomeCommunityMember,
}

public enum StartGroup
{
    HomeInherit,
    HomeOwn,
    OtherOwn,
}

// R34 (the R34-rules brief (project archive)): admins start cases in the groups they manage, members as before, everyone else is told
// the group does not exist. The rows of the table are the theory data; "My groups" stays membership-only.
public abstract class AdminStartCaseTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<StartScene>> Scenes = new();

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<StartActor, StartGroup> Rows()
    {
        var data = new TheoryData<StartActor, StartGroup>();
        foreach (var actor in Enum.GetValues<StartActor>())
        {
            foreach (var group in Enum.GetValues<StartGroup>())
            {
                data.Add(actor, group);
            }
        }

        return data;
    }

    public static HttpStatusCode Expected(StartActor actor, StartGroup group) => actor switch
    {
        StartActor.SystemAdmin => HttpStatusCode.Created,
        StartActor.CommunityAdminHome => group == StartGroup.OtherOwn ? HttpStatusCode.NotFound : HttpStatusCode.Created,
        StartActor.CommunityAdminOther => group == StartGroup.OtherOwn ? HttpStatusCode.Created : HttpStatusCode.NotFound,
        StartActor.Member => group == StartGroup.OtherOwn ? HttpStatusCode.NotFound : HttpStatusCode.Created,
        StartActor.HomeCommunityMember => group == StartGroup.HomeInherit ? HttpStatusCode.Created : HttpStatusCode.NotFound,
        _ => HttpStatusCode.NotFound,
    };

    // Break: StartCaseHandler back to the effective-member check only, or the community-admin clause widened to any community.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rows))]
    public async Task StartCase_ByActorAndGroup_AsTheRuleTableSays(StartActor actor, StartGroup group)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[actor].PostAsJsonAsync($"/api/groups/{scene.Groups[group]}/cases", new { title = "Row" }, Ct);

        var expected = Expected(actor, group);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        if (expected == HttpStatusCode.Created)
        {
            var created = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
            var stored = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id, Ct));
            stored.Should().BeEquivalentTo(new { State = CaseState.Draft, OwnerId = scene.Ids[actor], GroupId = scene.Groups[group], Title = "Row" });
        }
        else
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NotFound");
        }
    }

    // No oracle: an existing group the caller may not see answers the same as an id that does not exist.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_PlainNonMember_SameAnswerForExistingAndMissingGroup()
    {
        var scene = await SceneAsync();
        var client = scene.Clients[StartActor.PlainNonMember];

        var existing = await client.PostAsJsonAsync($"/api/groups/{scene.Groups[StartGroup.HomeOwn]}/cases", new { title = "Probe" }, Ct);
        var missing = await client.PostAsJsonAsync($"/api/groups/{Guid.NewGuid()}/cases", new { title = "Probe" }, Ct);

        existing.StatusCode.Should().Be(missing.StatusCode).And.Be(HttpStatusCode.NotFound);
        (await existing.ProblemCodeAsync(Ct)).Should().Be(await missing.ProblemCodeAsync(Ct));
    }

    public static TheoryData<StartActor, UnableToAct, string> RefusedAdmins()
    {
        var data = new TheoryData<StartActor, UnableToAct, string>();
        var refusals = new[] { (UnableToAct.Banned, "Account.Banned"), (UnableToAct.Locked, "Account.LockedByAdmin"), (UnableToAct.Unconfirmed, "Account.EmailNotConfirmed"), (UnableToAct.Disabled, "Account.Disabled") };
        foreach (var actor in new[] { StartActor.SystemAdmin, StartActor.CommunityAdminHome })
        {
            foreach (var (state, code) in refusals)
            {
                data.Add(actor, state, code);
            }
        }

        return data;
    }

    // Break: the account state checked after the group, or not at all.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(RefusedAdmins))]
    public async Task StartCase_AdminWhoCannotAct_403WithTheRefusal_ForExistingAndMissingGroup(StartActor actor, UnableToAct state, string code)
    {
        var scene = await SceneAsync();
        var roles = actor == StartActor.SystemAdmin ? [Application.Accounts.Roles.Admin] : Array.Empty<string>();
        var (client, account) = await _factory.SignedInClientAsync($"sr{(int)actor}{(int)state}", Ct, roles);
        if (actor == StartActor.CommunityAdminHome)
        {
            await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Admin, Ct);
        }

        await _factory.MakeUnableToActAsync(account.Id, state);

        var existing = await client.PostAsJsonAsync($"/api/groups/{scene.Groups[StartGroup.HomeOwn]}/cases", new { title = "Refused" }, Ct);
        var missing = await client.PostAsJsonAsync($"/api/groups/{Guid.NewGuid()}/cases", new { title = "Refused" }, Ct);

        foreach (var response in new[] { existing, missing })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await response.ProblemCodeAsync(Ct)).Should().Be(code);
        }

        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.OwnerId == account.Id, Ct))).Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(StartActor.SystemAdmin)]
    [InlineData(StartActor.CommunityAdminHome)]
    public async Task StartCase_AdminAwaitingTakeover_RefusedTheSameForExistingAndMissingGroup(StartActor actor)
    {
        var scene = await SceneAsync();
        var roles = actor == StartActor.SystemAdmin ? [Application.Accounts.Roles.Admin] : Array.Empty<string>();
        var (client, account) = await _factory.SignedInClientAsync($"st{(int)actor}", Ct, roles);
        if (actor == StartActor.CommunityAdminHome)
        {
            await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Admin, Ct);
        }

        await _factory.MakeUnableToActAsync(account.Id, UnableToAct.AwaitingTakeover);

        var existing = await client.PostAsJsonAsync($"/api/groups/{scene.Groups[StartGroup.HomeOwn]}/cases", new { title = "Refused" }, Ct);
        var missing = await client.PostAsJsonAsync($"/api/groups/{Guid.NewGuid()}/cases", new { title = "Refused" }, Ct);

        existing.IsSuccessStatusCode.Should().BeFalse();
        existing.StatusCode.Should().Be(missing.StatusCode);
        (await existing.ProblemCodeAsync(Ct)).Should().Be(await missing.ProblemCodeAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.OwnerId == account.Id, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_CommunityAdminWhoseCommunityRowIsBanned_NotFound()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("startbanned", Ct);
        await _factory.SaveAsync(
            db => db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), scene.Home, account.Id, CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()).Value),
            Ct);

        var response = await client.PostAsJsonAsync($"/api/groups/{scene.Groups[StartGroup.HomeOwn]}/cases", new { title = "Banned" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_CommunityAdminBannedInTheGroupRow_StillStartsAsTheGroupsManager()
    {
        var scene = await SceneAsync();
        var groupId = scene.Groups[StartGroup.HomeOwn];
        var (client, account) = await _factory.SignedInClientAsync("startgroupban", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Admin, Ct);
        await _factory.AddGroupMemberAsync(groupId, account.Id, Ct);
        await _factory.SaveAsync(
            db => db.GroupMembers.Single(m => m.GroupId == groupId && m.UserId == account.Id).Change(GroupRole.Banned, false, "Test ban", _factory.Time.GetUtcNow()),
            Ct);

        var response = await client.PostAsJsonAsync($"/api/groups/{groupId}/cases", new { title = "Manager" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rows))]
    public async Task GetGroup_ByActor_CanStartCaseIsWhatTheCreateRuleSays(StartActor actor, StartGroup group)
    {
        var scene = await SceneAsync();

        var response = await scene.Clients[actor].GetAsync($"/api/groups/{scene.Groups[group]}", Ct);

        if (Expected(actor, group) == HttpStatusCode.NotFound)
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            return;
        }

        var details = (await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions, Ct))!;
        details.Access.CanStartCase.Should().BeTrue();
        details.Access.IsMember.Should().Be(actor == StartActor.Member || (group == StartGroup.HomeInherit && actor is StartActor.CommunityAdminHome or StartActor.HomeCommunityMember));
    }

    // Break: ListMyGroups back to ContentAccess.GroupsOf (a community admin then lists the community's Own group).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_CommunityAdmin_ListsOnlyTheGroupsItIsAMemberOf()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("mygroupsadmin", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Admin, Ct);
        var extra = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(extra.Id, account.Id, Ct);

        var mine = await MyGroupIdsAsync(client);

        mine.Should().BeEquivalentTo([scene.Groups[StartGroup.HomeInherit], extra.Id]);
        (await client.GetAsync($"/api/groups/{scene.Groups[StartGroup.HomeOwn]}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the admin still reaches the group it manages");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_SystemAdminWhoIsNoMember_ListsOnlyItsMemberships()
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("mygroupssys", Ct, Application.Accounts.Roles.Admin);

        (await MyGroupIdsAsync(client)).Should().BeEmpty();

        var own = await _factory.CreateGroupAsync(scene.Other, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(own.Id, account.Id, Ct);
        (await MyGroupIdsAsync(client)).Should().Equal(own.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_Member_AsBefore()
    {
        var scene = await SceneAsync();

        var mine = await MyGroupIdsAsync(scene.Clients[StartActor.Member]);

        mine.Should().BeEquivalentTo([scene.Groups[StartGroup.HomeInherit], scene.Groups[StartGroup.HomeOwn]]);
    }

    // The admin who started a draft in a group it is no member of owns it: edits, adds a file, publishes; the case behaves as any other.
    // Break: RightsAsync back to owner-and-member.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AdminDraft_NonMemberSystemAdmin_EditsUploadsPublishesAndMembersAreNotified()
    {
        var scene = await SceneAsync();
        var admin = scene.Clients[StartActor.SystemAdmin];
        var started = await StartAsync(admin, scene.Groups[StartGroup.HomeOwn], "Admin case");

        var edit = await admin.PutAsJsonAsync($"/api/cases/{started.Id}", new { version = started.Version, title = "Admin case edited" }, Ct);
        var upload = await CaseEntryTests.UploadAsync(admin, started.Id, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "a.png");
        var current = (await admin.GetFromJsonAsync<CaseDto>($"/api/cases/{started.Id}", JsonOptions, Ct))!;
        var publish = await admin.PostAsJsonAsync($"/api/cases/{started.Id}/publish", new { version = current.Version }, Ct);

        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync(Ct));
        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync(Ct));
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        var stored = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == started.Id, Ct));
        stored.Should().BeEquivalentTo(new { State = CaseState.Published, OwnerId = scene.Ids[StartActor.SystemAdmin], Title = "Admin case edited" });
        (await scene.Clients[StartActor.Member].GetAsync($"/api/cases/{started.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var notices = await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == started.Id).ToListAsync(Ct));
        notices.Should().OnlyContain(n => n.Subject == "case.new" && n.ActorId == scene.Ids[StartActor.SystemAdmin]);
        var recipients = notices.Select(n => n.OwnerId).ToList();
        recipients.Should().Equal([scene.Ids[StartActor.Member]], "one notice per effective member of the group, none for the sender");
    }

    // R34 review M-1 and the maintainer's refinement ("My cases lists all cases a user created"): My cases and the Drafts chip list the
    // caller's own cases with no group scope. Break: OwnCases replaced by the group scope.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnCaseOfANonMemberSystemAdmin_IsInTheDraftsChipAndMyCases_AndTheInboxStaysOnGroupScope()
    {
        var scene = await SceneAsync();
        var (admin, _) = await _factory.SignedInClientAsync("ownscope", Ct, Application.Accounts.Roles.Admin);
        var (member, memberAccount) = await _factory.SignedInClientAsync("ownscopemember", Ct);
        var group = scene.Groups[StartGroup.OtherOwn];
        await _factory.AddGroupMemberAsync(group, memberAccount.Id, Ct);
        var started = await StartAsync(admin, group, "Own scope case");

        (await ItemsAsync(admin, "drafts=true")).Should().ContainSingle(i => i.Id == started.Id).Which.CanOpen.Should().BeTrue();
        var publish = await admin.PostAsJsonAsync($"/api/cases/{started.Id}/publish", new { version = started.Version }, Ct);
        publish.StatusCode.Should().Be(HttpStatusCode.OK, await publish.Content.ReadAsStringAsync(Ct));
        (await ItemsAsync(admin, "drafts=true")).Should().NotContain(i => i.Id == started.Id);
        (await ItemsAsync(admin, "mine=true")).Should().ContainSingle(i => i.Id == started.Id).Which.CanOpen.Should().BeTrue();

        var comment = await member.PostAsJsonAsync($"/api/cases/{started.Id}/comments", new { text = "An opinion" }, Ct);
        comment.StatusCode.Should().Be(HttpStatusCode.Created, await comment.Content.ReadAsStringAsync(Ct));

        // The New comments inbox is the group scope; list and badge agree (the admin still has the notification).
        (await ItemsAsync(admin, "newComments=true")).Should().NotContain(i => i.Id == started.Id);
        (await CountsAsync(admin)).NewComments.Should().Be(0);
    }

    // The author left the group (D1): the published row stays in My cases and opens (view only).
    // The Drafts chip keeps a draft the author left behind (a draft is its owner's to read).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyCases_AuthorLeftTheGroup_RowStaysAndOpens()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "StartLeft");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("leftauthor", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        var published = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var draft = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct);
        (await ItemsAsync(client, "mine=true")).Should().ContainSingle(i => i.Id == published.Id).Which.CanOpen.Should().BeTrue();

        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == account.Id)), Ct);

        var mine = await PageAsync(client, "mine=true");
        mine.TotalCount.Should().Be(1);
        mine.Items.Should().ContainSingle(i => i.Id == published.Id).Which.CanOpen.Should().BeTrue();
        (await client.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ItemsAsync(client, "drafts=true")).Should().ContainSingle(i => i.Id == draft.Id).Which.CanOpen.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyCases_AuthorBannedInTheGroup_RowStaysAndOpens()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "StartBannedAuthor");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("bannedauthor", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        var published = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(
            db => db.GroupMembers.Single(m => m.GroupId == group.Id && m.UserId == account.Id).Change(GroupRole.Banned, false, "Test ban", _factory.Time.GetUtcNow()),
            Ct);

        var mine = await PageAsync(client, "mine=true");

        mine.TotalCount.Should().Be(1);
        mine.Items.Should().ContainSingle(i => i.Id == published.Id).Which.CanOpen.Should().BeTrue();
        (await client.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The scope adds the caller's own cases only: a case of someone else in a group the admin is no member of stays out.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AcrossGroups_SystemAdmin_DoesNotListOthersCasesOfGroupsItIsNoMemberOf()
    {
        var scene = await SceneAsync();
        var (admin, _) = await _factory.SignedInClientAsync("ownscopeother", Ct, Application.Accounts.Roles.Admin);
        var owner = await _factory.CreateAccountAsync("ownscopeowner", Ct);
        var published = await _factory.CreateCaseAsync(scene.Groups[StartGroup.OtherOwn], owner.Id, CaseState.Published, Ct);

        (await ItemsAsync(admin, "sort=newest")).Should().NotContain(i => i.Id == published.Id);
        (await ItemsAsync(admin, "mine=true")).Should().NotContain(i => i.Id == published.Id);
    }

    private static async Task<CaseListPageDto> PageAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<CaseListPageDto>($"/api/cases?pageSize=100&{query}", JsonOptions, Ct))!;

    private static async Task<IReadOnlyList<CaseListItemDto>> ItemsAsync(HttpClient client, string query) => (await PageAsync(client, query)).Items;

    private static async Task<MyCountsDto> CountsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyCountsDto>("/api/cases/counts", JsonOptions, Ct))!;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AdminDraft_BlindRules_AreTheGroupsNotTheActors()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "StartBlind");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await _factory.SaveAsync(db => db.Groups.Single(g => g.Id == group.Id).SetBlindOpinions(BlindOpinionsMode.Default, _factory.Time.GetUtcNow()), Ct);
        var (admin, adminAccount) = await _factory.SignedInClientAsync("blindadmin", Ct);
        var (member, memberAccount) = await _factory.SignedInClientAsync("blindmember", Ct);
        await _factory.AddMembershipAsync(community.Id, adminAccount.Id, CommunityRole.Admin, Ct);
        await _factory.AddGroupMemberAsync(group.Id, memberAccount.Id, Ct);

        var byAdmin = await StartAsync(admin, group.Id, "Blind by admin");
        var byMember = await StartAsync(member, group.Id, "Blind by member");

        var flags = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == byAdmin.Id || c.Id == byMember.Id).Select(c => c.CommentsHiddenUntilOwnComment).ToListAsync(Ct));
        flags.Should().Equal(true, true);
    }

    private async Task<CaseVersionDto> StartAsync(HttpClient client, Guid group, string title)
    {
        var response = await client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
    }

    private static async Task<List<Guid>> MyGroupIdsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!.Select(g => g.Id).ToList();

    private Task<StartScene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<StartScene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "StartHome");
        var other = await factory.CreateCommunityAsync(ct, "StartOther");
        var groups = new Dictionary<StartGroup, Guid>
        {
            [StartGroup.HomeInherit] = (await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct)).Id,
            [StartGroup.HomeOwn] = (await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Own, ct)).Id,
            [StartGroup.OtherOwn] = (await factory.CreateGroupAsync(other.Id, GroupMembershipMode.Own, ct)).Id,
        };
        var clients = new Dictionary<StartActor, HttpClient>();
        var ids = new Dictionary<StartActor, Guid>();
        foreach (var actor in Enum.GetValues<StartActor>())
        {
            var roles = actor == StartActor.SystemAdmin ? [Application.Accounts.Roles.Admin] : Array.Empty<string>();
            var (client, account) = await factory.SignedInClientAsync($"start{actor}".ToLowerInvariant(), ct, roles);
            clients[actor] = client;
            ids[actor] = account.Id;
        }

        await factory.AddMembershipAsync(home.Id, ids[StartActor.CommunityAdminHome], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[StartActor.CommunityAdminOther], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(home.Id, ids[StartActor.Member], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[StartActor.HomeCommunityMember], CommunityRole.Member, ct);
        await factory.AddGroupMemberAsync(groups[StartGroup.HomeOwn], ids[StartActor.Member], ct);
        return new StartScene(clients, ids, home.Id, other.Id, groups);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    private sealed record StartScene(
        IReadOnlyDictionary<StartActor, HttpClient> Clients,
        IReadOnlyDictionary<StartActor, Guid> Ids,
        Guid Home,
        Guid Other,
        IReadOnlyDictionary<StartGroup, Guid> Groups);
}

public sealed class SqliteAdminStartCaseTests(SqliteApiFactory factory) : AdminStartCaseTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminStartCaseTests(PostgresApiFactory factory) : AdminStartCaseTests(factory), IClassFixture<PostgresApiFactory>;
