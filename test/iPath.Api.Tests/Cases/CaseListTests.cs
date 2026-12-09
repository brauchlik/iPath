using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// Case list P2: the group's list (published cases only, search, chips, sort, keyset paging), the unread state from visits,
// mark all as read, the sidebar counts and "My drafts & unpublished". Break checks (each turns a test red): list another
// user's unpublished case in HiddenCases (HiddenList_OthersCases...); count a hidden blind opinion as a new comment
// (NewComments_HiddenBlindOpinion...); concatenate the search term into SQL (Search_SqlInjection...).
// R38 breaks: count a draft in TotalCount (MyGroups_TotalCount_CountsOnlyPublishedCases); show the total as the unread number (..._UnchangedByReadingWhileUnreadDrops);
// drop the 0 for an empty group (..._ZeroForGroupWithoutCases...).
public abstract class CaseListTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(Guid group, string query = "") => $"/api/groups/{group}/cases?pageSize=100{query}";

    private async Task<CaseListPageDto> ListAsync(D1Scene scene, D1Role role, Guid group, string query = "") =>
        (await scene.Clients[role].GetFromJsonAsync<CaseListPageDto>(Url(group, query), JsonOptions, Ct))!;

    private async Task<Guid> CaseAsync(D1Scene scene, Guid group, CaseState state, D1Role owner = D1Role.Owner, string? title = null, string? description = null, DateTimeOffset? enteredOn = null, string? subtitle = null) =>
        (await _factory.CreateCaseAsync(group, scene.Ids[owner], state, Ct, description, enteredOn: enteredOn, title: title, subtitle: subtitle)).Id;

    private async Task VisitAsync(D1Scene scene, D1Role role, Guid caseId) =>
        (await scene.Clients[role].PostAsync($"/api/cases/{caseId}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, true)]
    [InlineData(D1Role.Member, true)]
    [InlineData(D1Role.SecondMember, true)]
    [InlineData(D1Role.Moderator, true)]
    [InlineData(D1Role.CommunityAdmin, true)]
    [InlineData(D1Role.SystemAdmin, true)]
    [InlineData(D1Role.NonMember, false)]
    [InlineData(D1Role.OtherCommunityAdmin, false)]
    public async Task List_ByRole_OnlyPublishedCasesAndNeverAnotherUsersDraftOrUnpublished(D1Role role, bool seesGroup)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var published = await CaseAsync(scene, group, CaseState.Published, D1Role.Member);
        await CaseAsync(scene, group, CaseState.Draft, D1Role.Member);
        await CaseAsync(scene, group, CaseState.Unpublished, D1Role.Member);
        await CaseAsync(scene, group, CaseState.Removed, D1Role.Member);

        var response = await scene.Clients[role].GetAsync(Url(group), Ct);

        if (!seesGroup)
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            return;
        }

        var page = (await response.Content.ReadFromJsonAsync<CaseListPageDto>(JsonOptions, Ct))!;
        page.Items.Select(c => c.Id).Should().Equal(published);
        page.TotalCount.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_MemberWhoLeftTheGroup_NoLongerSeesTheGroupOrItsCases()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "List own");
        var group = await _factory.CreateGroupAsync(community.Id, iPath.Domain.Groups.GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("listleaver", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        await _factory.CreateCaseAsync(group.Id, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        (await client.GetAsync(Url(group.Id), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == account.Id)), Ct);

        (await client.GetAsync(Url(group.Id), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task IsNew_UntilTheCaseIsOpened_ThenReadAndOwnCasesAreNeverNew()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var theirs = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        var mine = await CaseAsync(scene, group, CaseState.Published, D1Role.Member);

        var before = await ListAsync(scene, D1Role.Member, group);
        await VisitAsync(scene, D1Role.Member, theirs);
        var after = await ListAsync(scene, D1Role.Member, group);

        before.Items.Single(c => c.Id == theirs).IsNew.Should().BeTrue();
        before.Items.Single(c => c.Id == mine).IsNew.Should().BeFalse();
        before.UnreadCount.Should().Be(1);
        after.Items.Single(c => c.Id == theirs).IsNew.Should().BeFalse();
        after.UnreadCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewComments_OfOthersAfterTheLastVisit_AreCountedOwnOnesAreNot()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published);
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Owner], "Before the visit", _factory.Time.GetUtcNow(), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await VisitAsync(scene, D1Role.Member, caseId);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Owner], "After the visit", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "My own", _factory.Time.GetUtcNow(), Ct);

        var list = await ListAsync(scene, D1Role.Member, group, "&unread=true");

        var item = list.Items.Should().ContainSingle().Which;
        item.NewComments.Should().Be(1);
        item.IsNew.Should().BeFalse();
        list.UnreadCount.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task VisitAgain_AfterNewComments_ClearsThem()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published);
        await VisitAsync(scene, D1Role.Member, caseId);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Owner], "New", _factory.Time.GetUtcNow(), Ct);
        (await ListAsync(scene, D1Role.Member, group)).Items.Single().NewComments.Should().Be(1);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        await VisitAsync(scene, D1Role.Member, caseId);

        (await ListAsync(scene, D1Role.Member, group)).Items.Single().NewComments.Should().Be(0);
    }

    // A hidden blind opinion is not a new comment for that viewer: no count, no unread mark, no sidebar number, and the
    // "Unread only" chip does not list the case. Once the viewer has a locked opinion of their own, the other's counts (it is newer than the visit).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewComments_HiddenBlindOpinion_NeverCountsForThatViewer()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        await VisitAsync(scene, D1Role.SecondMember, caseId);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var opinion = await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "A locked opinion", _factory.Time.GetUtcNow(), Ct);

        var hidden = await ListAsync(scene, D1Role.SecondMember, group, "&unread=true");
        var groups = (await scene.Clients[D1Role.SecondMember].GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;

        hidden.Items.Should().BeEmpty();
        hidden.UnreadCount.Should().Be(0);
        groups.Single(g => g.Id == group).UnreadCount.Should().Be(0);

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.SecondMember], "Mine, locked", _factory.Time.GetUtcNow(), Ct);
        (await ListAsync(scene, D1Role.SecondMember, group)).Items.Single().NewComments.Should().Be(1, "the other opinion shows now, and it is newer than the visit");
        opinion.Id.Should().NotBeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewComments_BlindOpinionAfterTheViewersOwnLockedOne_Counts()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.SecondMember], "Mine, locked", _factory.Time.GetUtcNow(), Ct);
        await VisitAsync(scene, D1Role.SecondMember, caseId);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "Theirs, locked", _factory.Time.GetUtcNow(), Ct);

        (await ListAsync(scene, D1Role.SecondMember, group)).Items.Single().NewComments.Should().Be(1);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("femur", 1)]
    [InlineData("FEMUR", 1)]
    [InlineData("Osteo", 2)]
    [InlineData("zebra stripes", 1)]
    [InlineData("nothing like it", 0)]
    public async Task Search_TitleAndDescription_CaseInsensitive(string term, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, group, CaseState.Published, title: "Distal femur lesion", description: "Osteosarcoma?");
        await CaseAsync(scene, group, CaseState.Published, title: "Rib", description: "Osteochondroma, zebra stripes in the matrix");
        await CaseAsync(scene, group, CaseState.Draft, title: "Femur draft is never listed");

        var page = await ListAsync(scene, D1Role.Member, group, $"&search={Uri.EscapeDataString(term)}");

        page.Items.Should().HaveCount(expected);
        page.TotalCount.Should().Be(expected);
    }

    // SUB1 (R47 fields): the list item carries accession no., case type and body site code from the content json.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Item_CarriesAccessionNoCaseTypeAndBodySiteCode()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var id = await CaseAsync(scene, group, CaseState.Published, title: "With codes");

        var item = (await ListAsync(scene, D1Role.Member, group)).Items.Single(i => i.Id == id);

        (item.AccessionNo, item.CaseType, item.BodySiteCode).Should().Be(("T-1", "Histology", "C44.6"));
    }

    // SUB1: the subtitle sits in the content json beside the description, and the search reads it there on both providers.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("kolon", 1)]
    [InlineData("SERIE 12", 1)]
    [InlineData("Längsschnitt", 1)]
    [InlineData("unbekannt", 0)]
    public async Task Search_Subtitle_FindsTheCaseBySubtitleTextOnly(string term, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var found = await CaseAsync(scene, group, CaseState.Published, title: "Befund A", description: "Text eins", subtitle: "Kolon, Serie 12, Längsschnitt");
        await CaseAsync(scene, group, CaseState.Published, title: "Befund B", description: "Text zwei", subtitle: null);

        var page = await ListAsync(scene, D1Role.Member, group, $"&search={Uri.EscapeDataString(term)}");

        page.Items.Select(i => i.Id).Should().BeEquivalentTo(expected == 1 ? [found] : Array.Empty<Guid>());
        page.TotalCount.Should().Be(expected);
        page.Items.Select(i => i.Subtitle).Should().AllBe("Kolon, Serie 12, Längsschnitt");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("ärzt", 2)]
    [InlineData("ÄRZT", 2)]
    [InlineData("Ärzt", 2)]
    [InlineData("straße", 1)]
    [InlineData("STRAßE", 1)]
    [InlineData("öl", 1)]
    [InlineData("arzt", 0)]
    public async Task Search_Unicode_FindsUmlautsAndEszettInTitleAndDescription(string term, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, group, CaseState.Published, title: "Ärztlicher Befund", description: "Straße gesperrt");
        await CaseAsync(scene, group, CaseState.Published, title: "Kontrolle", description: "Ärztliche Rückfrage, ÖL im Gewebe");

        var page = await ListAsync(scene, D1Role.Member, group, $"&search={Uri.EscapeDataString(term)}");

        page.Items.Should().HaveCount(expected);
        page.TotalCount.Should().Be(expected);
    }

    // The term is a parameter, never SQL text: a quote is just a character, and a SQL fragment finds nothing.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("O'Brien", 1)]
    [InlineData("x' OR '1'='1", 0)]
    [InlineData("'; DROP TABLE Cases; --", 0)]
    [InlineData("100%", 1)]
    [InlineData("%%", 0)]
    [InlineData("a_c", 0)]
    public async Task Search_SqlInjectionAndWildcards_AreOnlyText(string term, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, group, CaseState.Published, title: "O'Brien case, 100% sure");
        await CaseAsync(scene, group, CaseState.Published, title: "Plain abc case");

        var response = await scene.Clients[D1Role.Member].GetAsync(Url(group, $"&search={Uri.EscapeDataString(term)}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<CaseListPageDto>(JsonOptions, Ct))!.Items.Should().HaveCount(expected);
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(Ct))).Should().BeGreaterThan(1, "the table is still there");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a")]
    [InlineData("%20%20")]
    public async Task Search_TooShort_400(string term)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await scene.Clients[D1Role.Member].GetAsync(Url(group, $"&search={term}"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.InvalidSearch");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chips_MineAndUnread_FilterOnTheServer()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var mine = await CaseAsync(scene, group, CaseState.Published, D1Role.Member);
        var read = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        var unread = await CaseAsync(scene, group, CaseState.Published, D1Role.Owner);
        await VisitAsync(scene, D1Role.Member, read);

        (await ListAsync(scene, D1Role.Member, group, "&mine=true")).Items.Select(c => c.Id).Should().Equal(mine);
        (await ListAsync(scene, D1Role.Member, group, "&unread=true")).Items.Select(c => c.Id).Should().Equal(unread);
    }

    // Keyset paging: following NextCursor walks every case exactly once, in the same order as one big page, also when
    // many cases share one entry time (the Id breaks the tie), for every sort.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("newest")]
    [InlineData("oldest")]
    [InlineData("activity")]
    [InlineData("title")]
    public async Task Keyset_FollowingTheCursor_WalksEveryCaseOnceInTheSortOrder(string sort)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var tied = _factory.Time.GetUtcNow().AddDays(-1);
        for (var i = 0; i < 5; i++)
        {
            await CaseAsync(scene, group, CaseState.Published, title: i % 2 == 0 ? $"Same title {i / 2}" : "Same title", enteredOn: tied);
        }

        var last = await CaseAsync(scene, group, CaseState.Published, title: "Zeta", enteredOn: tied.AddDays(-3));
        await _factory.AddCommentAsync(last, scene.Ids[D1Role.Owner], "Latest activity", _factory.Time.GetUtcNow(), Ct);
        var all = await ListAsync(scene, D1Role.Member, group, $"&sort={sort}");

        var walked = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = (await scene.Clients[D1Role.Member].GetFromJsonAsync<CaseListPageDto>(
                $"/api/groups/{group}/cases?sort={sort}&pageSize=2" + (cursor is null ? "" : $"&after={Uri.EscapeDataString(cursor)}"), JsonOptions, Ct))!;
            page.Items.Should().HaveCountLessThanOrEqualTo(2);
            walked.AddRange(page.Items.Select(c => c.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null && walked.Count < 20);

        all.Items.Should().HaveCount(6);
        walked.Should().Equal(all.Items.Select(c => c.Id));
        if (sort == "activity")
        {
            all.Items[0].Id.Should().Be(last, "the case with the newest comment comes first");
        }

        if (sort == "oldest")
        {
            all.Items[0].Id.Should().Be(last);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Paging_ByPage_MatchesTheKeysetOrder()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var tied = _factory.Time.GetUtcNow().AddDays(-1);
        for (var i = 0; i < 5; i++)
        {
            await CaseAsync(scene, group, CaseState.Published, enteredOn: tied);
        }

        var all = await ListAsync(scene, D1Role.Member, group);
        var byPage = new List<Guid>();
        foreach (var page in new[] { 1, 2, 3 })
        {
            byPage.AddRange((await scene.Clients[D1Role.Member].GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=2&page={page}", JsonOptions, Ct))!.Items.Select(c => c.Id));
        }

        byPage.Should().Equal(all.Items.Select(c => c.Id));
        all.TotalCount.Should().Be(5);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sort=sideways")]
    [InlineData("after=not-a-cursor")]
    [InlineData("after=MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDE5MjIzMzcyMDM2ODU0Nzc1ODA3")]
    public async Task List_InvalidSortOrCursor_400(string query)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/groups/{group}/cases?{query}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MarkAllRead_ClearsTheUnreadCasesOfThisGroupOnly()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var other = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, group, CaseState.Published);
        var withComment = await CaseAsync(scene, group, CaseState.Published);
        await VisitAsync(scene, D1Role.Member, withComment);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(withComment, scene.Ids[D1Role.Owner], "New", _factory.Time.GetUtcNow(), Ct);
        await CaseAsync(scene, group, CaseState.Draft);
        await CaseAsync(scene, other, CaseState.Published);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var response = await scene.Clients[D1Role.Member].PostAsync($"/api/groups/{group}/cases/read", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<MarkedReadDto>(JsonOptions, Ct))!.Count.Should().Be(2);
        (await ListAsync(scene, D1Role.Member, group)).UnreadCount.Should().Be(0);
        (await ListAsync(scene, D1Role.Member, other)).UnreadCount.Should().Be(1);
    }

    // Cases the caller cannot see (another's unpublished, a removed one, another's draft) are never marked: no visit rows for them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MarkAllRead_CasesTheCallerCannotSee_WriteNoVisits()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var visible = await CaseAsync(scene, group, CaseState.Published);
        var unpublished = await CaseAsync(scene, group, CaseState.Unpublished);
        var removed = await CaseAsync(scene, group, CaseState.Removed);
        var draft = await CaseAsync(scene, group, CaseState.Draft);

        await scene.Clients[D1Role.Member].PostAsync($"/api/groups/{group}/cases/read", null, Ct);

        var visited = await _factory.WithDbContextAsync(db => db.CaseVisits.AsNoTracking().Where(v => v.UserId == scene.Ids[D1Role.Member]).Select(v => v.CaseId).ToListAsync(Ct));
        visited.Should().Contain(visible).And.NotContain([unpublished, removed, draft]);
    }

    // A person who left the group still finds their own drafts and unpublished cases on their page, to read and discard only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task HiddenList_FormerMember_ListsOwnCasesReadOnly()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Former");
        var group = await _factory.CreateGroupAsync(community.Id, iPath.Domain.Groups.GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("formermember", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        var draft = (await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct)).Id;
        var unpublished = (await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Unpublished, Ct)).Id;
        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == account.Id)), Ct);

        var list = (await client.GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;
        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{unpublished}", JsonOptions, Ct))!;

        list.Select(c => c.Id).Should().BeEquivalentTo([draft, unpublished]);
        details.Can.Edit.Should().BeFalse();
        details.Can.Publish.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MarkAllRead_AGroupTheCallerDoesNotSee_404()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await scene.Clients[D1Role.NonMember].PostAsync($"/api/groups/{group}/cases/read", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Visit_ADraftOrAnInvisibleCase_404()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var draft = await CaseAsync(scene, group, CaseState.Draft);

        (await scene.Clients[D1Role.Owner].PostAsync($"/api/cases/{draft}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{draft}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SidebarCounts_PerGroupInOneAnswer()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var first = await scene.NewGroupAsync(_factory, Ct);
        var second = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, first, CaseState.Published);
        await CaseAsync(scene, first, CaseState.Published);
        var seen = await CaseAsync(scene, second, CaseState.Published);
        await CaseAsync(scene, second, CaseState.Unpublished);
        await VisitAsync(scene, D1Role.Member, seen);

        var groups = (await scene.Clients[D1Role.Member].GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;

        groups.Single(g => g.Id == first).UnreadCount.Should().Be(2);
        groups.Single(g => g.Id == second).UnreadCount.Should().Be(0);
    }

    private async Task<IReadOnlyList<GroupListItemDto>> MyGroupsAsync(D1Scene scene, D1Role role) =>
        (await scene.Clients[role].GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_TotalCount_CountsOnlyPublishedCases()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, group, CaseState.Published);
        await CaseAsync(scene, group, CaseState.Published);
        await CaseAsync(scene, group, CaseState.Draft, D1Role.Member);
        await CaseAsync(scene, group, CaseState.Removed);
        await CaseAsync(scene, group, CaseState.Unpublished, D1Role.Member);

        var item = (await MyGroupsAsync(scene, D1Role.Member)).Single(g => g.Id == group);

        item.TotalCount.Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_TotalCount_ZeroForGroupWithoutCasesAndIndependentPerGroup()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var empty = await scene.NewGroupAsync(_factory, Ct);
        var one = await scene.NewGroupAsync(_factory, Ct);
        var three = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, one, CaseState.Published);
        await CaseAsync(scene, three, CaseState.Published);
        await CaseAsync(scene, three, CaseState.Published);
        await CaseAsync(scene, three, CaseState.Published);

        var groups = await MyGroupsAsync(scene, D1Role.Member);

        groups.Single(g => g.Id == empty).TotalCount.Should().Be(0);
        groups.Single(g => g.Id == one).TotalCount.Should().Be(1);
        groups.Single(g => g.Id == three).TotalCount.Should().Be(3);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_TotalCount_UnchangedByReadingWhileUnreadDrops()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var first = await CaseAsync(scene, group, CaseState.Published);
        await CaseAsync(scene, group, CaseState.Published);
        var before = (await MyGroupsAsync(scene, D1Role.Member)).Single(g => g.Id == group);

        await VisitAsync(scene, D1Role.Member, first);
        var after = (await MyGroupsAsync(scene, D1Role.Member)).Single(g => g.Id == group);

        before.Should().Match<GroupListItemDto>(g => g.TotalCount == 2 && g.UnreadCount == 2);
        after.Should().Match<GroupListItemDto>(g => g.TotalCount == 2 && g.UnreadCount == 1);
    }

    // UIMOB3 (R43): the two reasons behind UnreadCount, counted apart per group (My groups shows one symbol for each). Break checks: count a draft or an
    // unpublished case (group E turns red); count both reasons in one number (groups A and B turn red); take the sidebar totals instead of the group's own numbers.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MyGroups_NewCasesAndNewComments_AreCountedApartPerGroup()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var onlyNew = await scene.NewGroupAsync(_factory, Ct);
        var onlyComment = await scene.NewGroupAsync(_factory, Ct);
        var both = await scene.NewGroupAsync(_factory, Ct);
        var none = await scene.NewGroupAsync(_factory, Ct);
        var hidden = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(scene, onlyNew, CaseState.Published);
        await CaseAsync(scene, onlyNew, CaseState.Published);
        var read = await CaseAsync(scene, onlyComment, CaseState.Published);
        var commented = await CaseAsync(scene, both, CaseState.Published);
        var seen = await CaseAsync(scene, none, CaseState.Published);
        await VisitAsync(scene, D1Role.Member, read);
        await VisitAsync(scene, D1Role.Member, seen);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(read, scene.Ids[D1Role.Owner], "Comment on a case that was opened", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(commented, scene.Ids[D1Role.Owner], "Comment on a case that was never opened", _factory.Time.GetUtcNow(), Ct);
        var draft = await CaseAsync(scene, hidden, CaseState.Draft);
        var unpublished = await CaseAsync(scene, hidden, CaseState.Unpublished);
        await _factory.AddCommentAsync(draft, scene.Ids[D1Role.Owner], "On a draft", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(unpublished, scene.Ids[D1Role.Owner], "On an unpublished case", _factory.Time.GetUtcNow(), Ct);

        var groups = await MyGroupsAsync(scene, D1Role.Member);

        groups.Single(g => g.Id == onlyNew).Should().Match<GroupListItemDto>(g => g.NewCasesCount == 2 && g.NewCommentsCount == 0 && g.UnreadCount == 2);
        groups.Single(g => g.Id == onlyComment).Should().Match<GroupListItemDto>(g => g.NewCasesCount == 0 && g.NewCommentsCount == 1 && g.UnreadCount == 1);
        groups.Single(g => g.Id == both).Should().Match<GroupListItemDto>(g => g.NewCasesCount == 1 && g.NewCommentsCount == 1 && g.UnreadCount == 1, "one case is in both");
        groups.Single(g => g.Id == none).Should().Match<GroupListItemDto>(g => g.NewCasesCount == 0 && g.NewCommentsCount == 0 && g.UnreadCount == 0);
        groups.Single(g => g.Id == hidden).Should().Match<GroupListItemDto>(g => g.NewCasesCount == 0 && g.NewCommentsCount == 0 && g.TotalCount == 0, "drafts and unpublished cases are not counted");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCounts_NewCasesAndNewComments_AgreeWithTheGroupsRow()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var other = await scene.NewGroupAsync(_factory, Ct);
        var opened = await CaseAsync(scene, group, CaseState.Published);
        await CaseAsync(scene, group, CaseState.Published);
        await CaseAsync(scene, other, CaseState.Published);
        await VisitAsync(scene, D1Role.Member, opened);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.AddCommentAsync(opened, scene.Ids[D1Role.Owner], "New", _factory.Time.GetUtcNow(), Ct);

        var counts = (await scene.Clients[D1Role.Member].GetFromJsonAsync<GroupCountsDto>($"/api/groups/{group}/counts", JsonOptions, Ct))!;

        var row = (await MyGroupsAsync(scene, D1Role.Member)).Single(g => g.Id == group);
        counts.NewCasesCount.Should().Be(1).And.Be(row.NewCasesCount);
        counts.NewCommentsCount.Should().Be(1).And.Be(row.NewCommentsCount);
        counts.UnreadCount.Should().Be(2);
    }

    // The caller's own drafts and unpublished cases, in all groups, and nothing of anyone else's: not for a moderator,
    // community admin or system admin either.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, 2)]
    [InlineData(D1Role.Member, 1)]
    [InlineData(D1Role.Moderator, 0)]
    [InlineData(D1Role.CommunityAdmin, 0)]
    [InlineData(D1Role.SystemAdmin, 0)]
    [InlineData(D1Role.NonMember, 0)]
    public async Task HiddenList_OthersCasesAreNeverListed_OnlyTheCallersOwn(D1Role role, int expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var first = await scene.NewGroupAsync(_factory, Ct);
        var second = await scene.NewGroupAsync(_factory, Ct);
        await _factory.SaveAsync(db => db.Cases.RemoveRange(db.Cases.Where(c => c.State == CaseState.Draft || c.State == CaseState.Unpublished)), Ct);
        var ownerDraft = await CaseAsync(scene, first, CaseState.Draft, D1Role.Owner);
        var ownerUnpublished = await CaseAsync(scene, second, CaseState.Unpublished, D1Role.Owner);
        await CaseAsync(scene, first, CaseState.Published, D1Role.Owner);
        await CaseAsync(scene, second, CaseState.Removed, D1Role.Owner);
        var memberUnpublished = await CaseAsync(scene, first, CaseState.Unpublished, D1Role.Member);

        var list = (await scene.Clients[role].GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!;

        list.Should().HaveCount(expected);
        if (role == D1Role.Owner)
        {
            list.Select(c => c.Id).Should().BeEquivalentTo([ownerDraft, ownerUnpublished]);
            list.Single(c => c.Id == ownerDraft).GroupId.Should().Be(first);
        }

        if (role == D1Role.Member)
        {
            list.Select(c => c.Id).Should().Equal(memberUnpublished);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task HiddenList_AfterUnpublish_TheCaseMovesFromTheGroupListToTheOwnersPage()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(scene, group, CaseState.Published);

        var unpublished = await scene.Clients[D1Role.Owner].PostAsync($"/api/cases/{caseId}/unpublish", null, Ct);

        unpublished.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ListAsync(scene, D1Role.Owner, group)).Items.Should().BeEmpty();
        (await scene.Clients[D1Role.Owner].GetFromJsonAsync<IReadOnlyList<HiddenCaseDto>>("/api/cases/hidden", JsonOptions, Ct))!
            .Should().Contain(c => c.Id == caseId && c.State == CaseState.Unpublished);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseListTests(SqliteApiFactory factory) : CaseListTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseListTests(PostgresApiFactory factory) : CaseListTests(factory), IClassFixture<PostgresApiFactory>;
