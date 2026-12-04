using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Cases;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Cases;

// CL1: the Drafts filter of the case list (the CL1 report (project archive), rule table). It lists the caller's own drafts and
// nobody else's, on the group list and on the list over all of the caller's groups. Break checks (each turns a test red):
// drop `OwnerId == userId` from the drafts branch of ListGroupCasesHandler (Drafts_ByRole...); let drafts=true keep the
// published cases in the answer (Drafts_OnlyDrafts...); apply the drafts branch when drafts is off (Drafts_Off_...).
public abstract class CaseListDraftsTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private static readonly D1Role[] Senders =
        [D1Role.Owner, D1Role.Member, D1Role.SecondMember, D1Role.Moderator, D1Role.CommunityAdmin, D1Role.SystemAdmin];

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string GroupUrl(Guid group, string query = "") => $"/api/groups/{group}/cases?pageSize=100{query}";

    private static string AllUrl(string query = "") => $"/api/cases?pageSize=100{query}";

    private async Task<Guid> CaseAsync(D1Scene scene, Guid group, CaseState state, D1Role owner, string? title = null) =>
        (await _factory.CreateCaseAsync(group, scene.Ids[owner], state, Ct, title: title)).Id;

    private async Task<CaseListPageDto> GetAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<CaseListPageDto>(url, JsonOptions, Ct))!;

    private async Task<Dictionary<D1Role, Guid>> DraftEachAsync(D1Scene scene, Guid group)
    {
        var drafts = new Dictionary<D1Role, Guid>();
        foreach (var role in Senders)
        {
            drafts[role] = await CaseAsync(scene, group, CaseState.Draft, role, $"Draft of {role}");
        }

        return drafts;
    }

    // Matrix: sender, moderator, community admin, system admin, another member. Everybody has a draft in each group;
    // each sees their own and none of the others'. R34 (the maintainer: the Drafts chip lists what the user created): across groups a
    // system admin who is no member of the groups sees its own drafts too, no group scope.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner)]
    [InlineData(D1Role.Member)]
    [InlineData(D1Role.SecondMember)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task Drafts_ByRole_OnlyTheCallersOwnDraftsInTheGroupAndAcrossGroups(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var first = await scene.NewGroupAsync(_factory, Ct);
        var second = await scene.NewGroupAsync(_factory, Ct);
        var inFirst = await DraftEachAsync(scene, first);
        var inSecond = await DraftEachAsync(scene, second);
        await CaseAsync(scene, first, CaseState.Published, role);

        var group = await GetAsync(scene.Clients[role], GroupUrl(first, "&drafts=true"));
        var all = await GetAsync(scene.Clients[role], AllUrl("&drafts=true"));

        group.Items.Select(c => c.Id).Should().Equal(inFirst[role]);
        group.TotalCount.Should().Be(1);
        group.Items.Single().State.Should().Be(CaseState.Draft);
        var expectedAcross = new[] { inFirst[role], inSecond[role] };
        all.Items.Where(c => c.GroupId == first || c.GroupId == second).Select(c => c.Id).Should().BeEquivalentTo(expectedAcross);
        all.Items.Where(c => c.Owner.UserId != scene.Ids[role] || c.State != CaseState.Draft).Should().BeEmpty();
        all.Items.Should().OnlyContain(c => c.CanOpen, "a draft is always its owner's to open");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.NonMember)]
    [InlineData(D1Role.OtherCommunityAdmin)]
    public async Task Drafts_AGroupTheCallerDoesNotSee_404AndTheAllGroupsListHasNothingOfIt(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await DraftEachAsync(scene, group);

        (await scene.Clients[role].GetAsync(GroupUrl(group, "&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync(scene.Clients[role], AllUrl("&drafts=true"))).Items.Should().NotContain(c => c.GroupId == group);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_OnlyDrafts_NoPublishedOrUnpublished_AndTheOtherChipsAreIgnored()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var draft = await CaseAsync(scene, group, CaseState.Draft, D1Role.Member, "Femur draft");
        await CaseAsync(scene, group, CaseState.Published, D1Role.Member, "Femur published");
        await CaseAsync(scene, group, CaseState.Published, D1Role.Owner, "Femur by another");
        await CaseAsync(scene, group, CaseState.Unpublished, D1Role.Member, "Femur unpublished");
        var member = scene.Clients[D1Role.Member];

        foreach (var query in new[] { "", "&mine=true", "&unread=true", "&new=true", "&newComments=true", "&mine=true&unread=true&new=true", "&sort=title", "&sort=activity", "&sort=oldest" })
        {
            var page = await GetAsync(member, GroupUrl(group, $"&drafts=true{query}"));
            page.Items.Select(c => c.Id).Should().Equal([draft], query);
            page.TotalCount.Should().Be(1, query);
        }

        var unreadWhileDrafts = await GetAsync(member, GroupUrl(group, "&drafts=true"));
        unreadWhileDrafts.UnreadCount.Should().Be(1, "unreadCount counts the published cases, whatever drafts says: only \"Femur by another\" is unread for the member");
        (await GetAsync(member, AllUrl("&drafts=true"))).UnreadCount.Should().Be(0, "the all-groups list does not count");
        (await GetAsync(member, GroupUrl(group, "&drafts=true&search=femur"))).Items.Select(c => c.Id).Should().Equal(draft);
        (await GetAsync(member, GroupUrl(group, "&drafts=true&search=published"))).Items.Should().BeEmpty();
        (await GetAsync(member, GroupUrl(group, "&drafts=true&search=by another"))).Items.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_Cursor_WalksTheOwnDraftsOnceInTheSortOrder()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var start = _factory.Time.GetUtcNow();
        var own = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            own.Add((await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Member], CaseState.Draft, Ct, enteredOn: start.AddMinutes(-i))).Id);
            await CaseAsync(scene, group, CaseState.Draft, D1Role.Owner);
        }

        var seen = new List<Guid>();
        string? after = null;
        do
        {
            var page = await GetAsync(scene.Clients[D1Role.Member], $"/api/groups/{group}/cases?drafts=true&pageSize=2{(after is null ? "" : $"&after={after}")}");
            seen.AddRange(page.Items.Select(c => c.Id));
            after = page.NextCursor;
        }
        while (after is not null);

        seen.Should().Equal(own);
    }

    // The other chips are what they were: drafts that exist change no list, no total and no unread count while the filter is off.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_Off_NoChipListOrCountChangesWhenDraftsExist()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var start = _factory.Time.GetUtcNow();
        await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: "Femur one", enteredOn: start.AddMinutes(-3));
        await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Member], CaseState.Published, Ct, title: "Femur two", enteredOn: start.AddMinutes(-2));
        var queries = new[] { "", "&mine=true", "&unread=true", "&new=true", "&newComments=true", "&search=femur", "&sort=title", "&sort=activity", "&drafts=false" };

        async Task<string[]> SnapshotAsync()
        {
            var snapshot = new List<string>();
            foreach (var query in queries)
            {
                var inGroup = await GetAsync(scene.Clients[D1Role.Member], GroupUrl(group, query));
                var all = await GetAsync(scene.Clients[D1Role.Member], AllUrl(query));
                snapshot.Add(JsonSerializer.Serialize(new { inGroup, all = all.Items.Where(c => c.GroupId == group).ToList() }));
            }

            return [.. snapshot];
        }

        var before = await SnapshotAsync();
        await CaseAsync(scene, group, CaseState.Draft, D1Role.Member, "Femur draft of the viewer");
        await CaseAsync(scene, group, CaseState.Draft, D1Role.Owner, "Femur draft of another");
        var after = await SnapshotAsync();

        after.Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_InTheTrash_AreListedForNobody()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var draft = await CaseAsync(scene, group, CaseState.Draft, D1Role.Member);
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == draft)).Property(c => c.TrashedOn).CurrentValue = now, Ct);

        foreach (var role in Senders)
        {
            (await GetAsync(scene.Clients[role], GroupUrl(group, "&drafts=true"))).Items.Should().NotContain(c => c.Id == draft);
            (await GetAsync(scene.Clients[role], AllUrl("&drafts=true"))).Items.Should().NotContain(c => c.Id == draft);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_BannedAccount_403OnBothLists()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var (client, account) = await _factory.SignedInClientAsync("draftbanned", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        await _factory.CreateCaseAsync(group, account.Id, CaseState.Draft, Ct);
        (await GetAsync(client, GroupUrl(group, "&drafts=true"))).Items.Should().HaveCount(1);

        await _factory.SetStatusAsync(account.Id, AccountStatus.Banned, Ct);

        (await client.GetAsync(GroupUrl(group, "&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync(AllUrl("&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("community")]
    [InlineData("group")]
    public async Task Drafts_SenderBannedFromTheCommunityOrGroup_NotInTheGroupListButStillInTheOwnDraftsAcrossGroups(string kind)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var (client, account) = await _factory.SignedInClientAsync($"draftban{kind}", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var draft = await _factory.CreateCaseAsync(group, account.Id, CaseState.Draft, Ct);
        (await GetAsync(client, AllUrl("&drafts=true"))).Items.Should().Contain(c => c.Id == draft.Id);

        if (kind == "community")
        {
            await _factory.SaveAsync(
                db =>
                {
                    db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id));
                    db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), scene.Home, account.Id, CommunityRole.Banned, "Spam", _factory.Time.GetUtcNow()).Value);
                },
                Ct);
        }
        else
        {
            await _factory.BanGroupMemberAsync(group, account.Id, "Spam", Ct);
        }

        (await client.GetAsync(GroupUrl(group, "&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var across = await GetAsync(client, AllUrl("&drafts=true"));
        across.Items.Should().ContainSingle(c => c.Id == draft.Id).Which.CanOpen.Should().BeTrue("a draft stays its owner's to read, whatever the membership");
        (await client.GetAsync($"/api/cases/{draft.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drafts_SignedOut_401()
    {
        using var anonymous = _factory.CreateBrowser();

        (await anonymous.GetAsync(AllUrl("&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync(GroupUrl(Guid.NewGuid(), "&drafts=true"), Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AllGroups_PublishedCasesOfTheCallersGroupsOnly_WithTheGroupOnEachRow()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var first = await scene.NewGroupAsync(_factory, Ct);
        var second = await scene.NewGroupAsync(_factory, Ct);
        var other = await _factory.CreateCommunityAsync(Ct, "CL1 other");
        var foreign = (await _factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, Ct)).Id;
        var a = await CaseAsync(scene, first, CaseState.Published, D1Role.Owner);
        var b = await CaseAsync(scene, second, CaseState.Published, D1Role.Owner);
        var hidden = await CaseAsync(scene, foreign, CaseState.Published, D1Role.Owner);
        await CaseAsync(scene, first, CaseState.Unpublished, D1Role.Owner);

        var page = await GetAsync(scene.Clients[D1Role.Member], AllUrl());

        page.Items.Where(c => c.GroupId == first || c.GroupId == second).Select(c => c.Id).Should().BeEquivalentTo([a, b]);
        page.Items.Should().NotContain(c => c.Id == hidden);
        page.Items.Should().OnlyContain(c => c.State == CaseState.Published && c.GroupName != "");
        (await GetAsync(scene.Clients[D1Role.NonMember], AllUrl())).Items.Should().NotContain(c => c.GroupId == first);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AllGroups_NewAndNewCommentsFilters_AreSeparate()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var seen = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        var fresh = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        var member = scene.Clients[D1Role.Member];
        (await member.PostAsync($"/api/cases/{seen}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(seen, scene.Ids[D1Role.Owner], "A later remark", _factory.Time.GetUtcNow(), Ct);

        var news = await GetAsync(member, AllUrl("&new=true"));
        var commented = await GetAsync(member, AllUrl("&newComments=true"));
        var unread = await GetAsync(member, AllUrl("&unread=true"));

        news.Items.Where(c => c.GroupId == group).Select(c => c.Id).Should().Equal(fresh);
        commented.Items.Where(c => c.GroupId == group).Select(c => c.Id).Should().Equal(seen);
        unread.Items.Where(c => c.GroupId == group).Select(c => c.Id).Should().BeEquivalentTo([seen, fresh]);
    }

    // Whole-page check: cases of a group the caller has no part in change nothing in any filter of the all-groups list (page,
    // total, group names). The system admin has no group of its own here: the home group's cases are not its own either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Member)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task AllGroups_EveryFilter_CasesOfGroupsThatAreNotTheCallersOwnChangeNothing(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var other = await _factory.CreateCommunityAsync(Ct, $"CL1 foreign {role}");
        var foreign = (await _factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, Ct)).Id;
        var notOwn = role == D1Role.SystemAdmin ? await scene.NewGroupAsync(_factory, Ct) : foreign;
        var queries = new[] { "", "&mine=true", "&unread=true", "&new=true", "&newComments=true", "&drafts=true", "&search=Foreign", "&sort=title" };

        async Task<string[]> SnapshotAsync()
        {
            var snapshot = new List<string>();
            foreach (var query in queries)
            {
                var page = await GetAsync(scene.Clients[role], AllUrl(query));
                snapshot.Add(JsonSerializer.Serialize(page));
            }

            return [.. snapshot];
        }

        var before = await SnapshotAsync();
        foreach (var group in new[] { foreign, notOwn })
        {
            await CaseAsync(scene, group, CaseState.Published, D1Role.Owner, "Foreign published");
            await CaseAsync(scene, group, CaseState.Draft, D1Role.Owner, "Foreign draft");
            var commented = await CaseAsync(scene, group, CaseState.Published, role == D1Role.SystemAdmin ? D1Role.Member : D1Role.Owner, "Foreign commented");
            await _factory.AddCommentAsync(commented, scene.Ids[D1Role.Owner], "A remark", _factory.Time.GetUtcNow(), Ct);
        }

        var after = await SnapshotAsync();

        after.Should().Equal(before);
    }

    // New comments and a hidden blind opinion: the case does not come up until the viewer has a locked opinion of their own.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCommentsFilter_HiddenBlindOpinion_DoesNotListTheCaseOnEitherListUntilTheViewerHasLockedOne()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var viewer = scene.Clients[D1Role.SecondMember];
        (await viewer.PostAsync($"/api/cases/{caseId}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "A locked opinion", _factory.Time.GetUtcNow(), Ct);

        (await GetAsync(viewer, GroupUrl(group, "&newComments=true"))).Items.Should().BeEmpty();
        (await GetAsync(viewer, AllUrl("&newComments=true"))).Items.Should().NotContain(c => c.Id == caseId);
        (await GetAsync(viewer, AllUrl("&unread=true"))).Items.Should().NotContain(c => c.Id == caseId);

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.SecondMember], "Mine, locked", _factory.Time.GetUtcNow(), Ct);

        (await GetAsync(viewer, GroupUrl(group, "&newComments=true"))).Items.Select(c => c.Id).Should().Equal(caseId);
        (await GetAsync(viewer, AllUrl("&newComments=true"))).Items.Should().Contain(c => c.Id == caseId);
    }

    // C4b: the New comments list shows each item's count (the `meta` slot), so the count itself must leave out a hidden blind
    // opinion; read on the all-groups list without a filter in the way.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AllGroups_NewCommentsCountOfAnItem_LeavesOutAHiddenBlindOpinionUntilTheViewerHasLockedOne()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var viewer = scene.Clients[D1Role.SecondMember];
        (await viewer.PostAsync($"/api/cases/{caseId}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "A locked opinion", _factory.Time.GetUtcNow(), Ct);

        (await GetAsync(viewer, AllUrl())).Items.Single(c => c.Id == caseId).NewComments.Should().Be(0, "the opinion is hidden from this viewer");

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.SecondMember], "Mine, locked", _factory.Time.GetUtcNow(), Ct);

        (await GetAsync(viewer, AllUrl())).Items.Single(c => c.Id == caseId).NewComments.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AllGroups_Keyset_WalksEveryCaseOfTheGroupsOnceInTheSortOrder()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var first = await scene.NewGroupAsync(_factory, Ct);
        var second = await scene.NewGroupAsync(_factory, Ct);
        var start = _factory.Time.GetUtcNow().AddYears(1);
        var expected = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var created = await _factory.CreateCaseAsync(i % 2 == 0 ? first : second, scene.Ids[D1Role.Owner], CaseState.Published, Ct, enteredOn: start.AddMinutes(-i));
            expected.Add(created.Id);
        }

        var seen = new List<Guid>();
        string? after = null;
        do
        {
            var page = await GetAsync(scene.Clients[D1Role.Member], $"/api/cases?pageSize=2{(after is null ? "" : $"&after={after}")}");
            seen.AddRange(page.Items.Where(c => c.GroupId == first || c.GroupId == second).Select(c => c.Id));
            after = page.NextCursor;
        }
        while (after is not null && seen.Count < expected.Count);

        seen.Should().Equal(expected);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseListDraftsTests(SqliteApiFactory factory) : CaseListDraftsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseListDraftsTests(PostgresApiFactory factory) : CaseListDraftsTests(factory), IClassFixture<PostgresApiFactory>;
