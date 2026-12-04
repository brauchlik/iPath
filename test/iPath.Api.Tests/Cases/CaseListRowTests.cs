using System.Net;
using System.Net.Http.Json;
using System.Text;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// ROW1 (mockup 24): the fields of a list row (accession no., case type, body site with its name, image and comment counts), the three
// "any case has it" flags of the whole filtered list, and the sorts sender, type, accession and bodysite (each also -desc, cases without
// the value last in both directions, stable by keyset). Counts and flags are computed inside the list's access filter.
// Proven here: CommentCount drops removed and hidden blind comments and equals the case view (CommentCount_...); the flags are over the whole
// filtered list, not the page (Flags_AreOverTheWholeFilteredList...); the draft, unpublished and removed cases of others, with comments and images,
// change neither flags, total nor counts of a member, a moderator or a system admin (Flags_AnotherUsersHiddenCases...), and a caller's own draft
// shows in the drafts list only; a group the caller does not see adds nothing to an all-groups list (Flags_AcrossGroups...); empty values sort last in
// both directions and the keyset visits every case once (NewSorts_..., KeysetPaging_...). Not proven: a CanOpen=false row (no scene produces one today).
public abstract class CaseListRowTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Url(Guid group, string query = "") => $"/api/groups/{group}/cases?pageSize=100{query}";

    private static async Task<CaseListPageDto> ReadAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseListPageDto>(JsonOptions, Ct))!;
    }

    private static Task<CaseListPageDto> ListAsync(HttpClient client, Guid group, string query = "") => ReadAsync(client, Url(group, query));

    private async Task<CaseListPageDto> ListAsync(D1Scene scene, Guid group, string query = "", D1Role role = D1Role.Member) =>
        await ListAsync(scene.Clients[role], group, query);

    private async Task<Guid> CaseAsync(
        Guid group,
        Guid owner,
        string? accession = null,
        string? type = null,
        string? site = null,
        string? title = null,
        DateTimeOffset? enteredOn = null,
        CaseState state = CaseState.Published)
    {
        var now = _factory.Time.GetUtcNow();
        var values = new CaseValues(title ?? $"Row {Guid.NewGuid():N}", accession, null, DescriptionFormat.Plain, type, site);
        var created = Case.Create(Guid.CreateVersion7(), group, owner, values, enteredOn ?? now, null, now).Value;
        switch (state)
        {
            case CaseState.Published:
                created.Publish(now);
                break;
            case CaseState.Unpublished:
                created.Publish(now);
                created.Unpublish(now);
                break;
            case CaseState.Removed:
                created.Remove("Test removal", now);
                break;
        }

        await _factory.SaveAsync(db => db.Cases.Add(created), Ct);
        return created.Id;
    }

    private static async Task<CommentDto> PostAsync(D1Scene scene, D1Role role, Guid caseId, string text)
    {
        var response = await scene.Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
    }

    private static async Task LockAsync(D1Scene scene, D1Role role, Guid caseId, Guid commentId) =>
        (await scene.Clients[role].PostAsync($"/api/cases/{caseId}/comments/{commentId}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

    private Task MakeBlindAsync(Guid caseId) =>
        _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_RowFields_AreThoseOfTheCase()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(group, scene.Ids[D1Role.Owner], "B26.0481", "Biopsy", "C92.0");

        var item = (await ListAsync(scene, group)).Items.Single();

        item.Id.Should().Be(caseId);
        item.AccessionNo.Should().Be("B26.0481");
        item.CaseType.Should().Be("Biopsy");
        item.BodySiteCode.Should().Be("C92.0");
        item.BodySiteTitle.Should().Be("Sample site two, part zero");
        item.GroupName.Should().NotBeNullOrEmpty();
        item.Owner.UserId.Should().Be(scene.Ids[D1Role.Owner]);
        item.ImageCount.Should().Be(0);
        item.CommentCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_BodySiteTitle_InTheLanguageAskedForAndNullForACodeTheSetDoesNotHold()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(group, scene.Ids[D1Role.Owner], site: "C92.0", enteredOn: _factory.Time.GetUtcNow());
        await CaseAsync(group, scene.Ids[D1Role.Owner], site: "C44.6", enteredOn: _factory.Time.GetUtcNow().AddDays(-1));

        var german = await ListAsync(scene, group, "&lang=de");

        german.Items.Select(i => i.BodySiteTitle).Should().Equal("Beispielort zwei, Teil null", null);
        german.Items.Select(i => i.BodySiteCode).Should().Equal("C92.0", "C44.6");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_ImageCount_EqualsWhatTheCaseViewCountsAsImagesIncludingStoredSlides()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(group, scene.Ids[D1Role.Owner]);
        var other = await CaseAsync(group, scene.Ids[D1Role.Owner]);
        await _factory.AddImageAsync(caseId, 0, "one.png", "image/png", TestContent.ZeroPng(8, 8), Ct);
        await _factory.AddImageAsync(caseId, 1, "two.png", "image/png", TestContent.ZeroPng(8, 8), Ct);
        await _factory.AddSlideAsync(caseId, [1, 2, 3], Ct);
        await _factory.AddFolderAsync(caseId, 3, "A folder", Ct);
        await _factory.AddImageAsync(other, 0, "other.png", "image/png", TestContent.ZeroPng(8, 8), Ct);
        await _factory.SaveAsync(db => db.CaseDocuments.Add(CaseDocument.ExternalSlide(Guid.CreateVersion7(), caseId, null, 4, "Elsewhere", "https://slides.example.org/s1", null).Value), Ct);

        var list = await ListAsync(scene, group);
        var details = await scene.DetailsAsync(D1Role.Member, caseId, Ct);

        var viewed = details.Images.Count + Flatten(details.Documents).Count(d => d.Kind == CaseDocumentKind.Wsi && d.File is not null);
        list.Items.Single(i => i.Id == caseId).ImageCount.Should().Be(3, "two images and a stored slide; a folder and an external slide are no images").And.Be(viewed);
        list.Items.Single(i => i.Id == other).ImageCount.Should().Be(1);
    }

    private static IEnumerable<CaseDocumentDto> Flatten(IEnumerable<CaseDocumentDto> nodes) =>
        nodes.SelectMany(n => Flatten(n.Children).Prepend(n));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentCount_ExcludesRemovedComments_AndEqualsTheCaseView()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(group, scene.Ids[D1Role.Owner]);
        var now = _factory.Time.GetUtcNow();
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Owner], "One", now, Ct);
        await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "Two", now, Ct);
        var removed = await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "Three", now, Ct);
        await _factory.SaveAsync(db => db.Comments.Single(m => m.Id == removed.Id).Remove(CommentRemover.Manager, now), Ct);

        var item = (await ListAsync(scene, group, role: D1Role.SecondMember)).Items.Single();

        item.CommentCount.Should().Be(2);
        item.CommentCount.Should().Be((await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).CommentCount);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Member, false)]
    [InlineData(D1Role.Member, true)]
    [InlineData(D1Role.SecondMember, false)]
    [InlineData(D1Role.SecondMember, true)]
    [InlineData(D1Role.Owner, false)]
    [InlineData(D1Role.Moderator, false)]
    [InlineData(D1Role.SystemAdmin, false)]
    public async Task CommentCount_BlindCase_NeverCountsWhatTheCaseViewHidesFromTheCaller(D1Role role, bool givesOwnLockedOpinion)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = await CaseAsync(group, scene.Ids[D1Role.Owner]);
        await MakeBlindAsync(caseId);
        var others = await PostAsync(scene, D1Role.Member == role ? D1Role.SecondMember : D1Role.Member, caseId, "The other's opinion.");
        await LockAsync(scene, D1Role.Member == role ? D1Role.SecondMember : D1Role.Member, caseId, others.Id);
        if (givesOwnLockedOpinion)
        {
            var own = await PostAsync(scene, role, caseId, "My opinion.");
            await LockAsync(scene, role, caseId, own.Id);
        }

        var item = (await ListAsync(scene, group, role: role)).Items.Single();
        var details = await scene.DetailsAsync(role, caseId, Ct);

        item.CommentCount.Should().Be(details.CommentCount, "the list says no more and no less than the case view");
        item.CommentCount.Should().Be(givesOwnLockedOpinion ? 2 : 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flags_AreOverTheWholeFilteredList_NotThePage()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var now = _factory.Time.GetUtcNow();
        var owner = scene.Ids[D1Role.Owner];
        await CaseAsync(group, owner, title: "Newest imported", enteredOn: now);
        await CaseAsync(group, owner, title: "Middle imported", enteredOn: now.AddDays(-1));
        await CaseAsync(group, owner, "B26.1", "Biopsy", null, "Oldest native", now.AddDays(-2));

        var firstPage = (await scene.Clients[D1Role.Member].GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=1&page=1", JsonOptions, Ct))!;

        firstPage.Items.Single().Title.Should().Be("Newest imported");
        firstPage.HasAccessionNo.Should().BeTrue("the oldest case, on page 3, has an accession no.");
        firstPage.HasCaseType.Should().BeTrue();
        firstPage.HasBodySite.Should().BeFalse("no case has a body site");
        firstPage.TotalCount.Should().Be(3);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flags_FollowTheSearchAndTheChips_NotTheGroup()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var now = _factory.Time.GetUtcNow();
        var owner = scene.Ids[D1Role.Owner];
        await CaseAsync(group, owner, title: "Femur old", enteredOn: now.AddDays(-90));
        await CaseAsync(group, owner, "B26.1", "Biopsy", "C92.0", "Rib native", now.AddDays(-91));

        var femur = await ListAsync(scene, group, "&search=femur");
        var rib = await ListAsync(scene, group, "&search=rib");
        var none = await ListAsync(scene, group, "&search=nothing-like-this");

        (femur.HasAccessionNo, femur.HasBodySite, femur.HasCaseType).Should().Be((false, false, false));
        (rib.HasAccessionNo, rib.HasBodySite, rib.HasCaseType).Should().Be((true, true, true));
        (none.TotalCount, none.HasAccessionNo, none.HasBodySite, none.HasCaseType).Should().Be((0, false, false, false));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Member)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task Flags_AnotherUsersHiddenCases_ChangeNeitherFlagsNorCounts(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = scene.Ids[D1Role.Owner];
        var visible = await CaseAsync(group, owner, title: "Visible, no values");
        await _factory.AddCommentAsync(visible, owner, "A visible comment", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddImageAsync(visible, 0, "visible.png", "image/png", TestContent.ZeroPng(8, 8), Ct);
        var before = await ListAsync(scene, group, role: role);
        var beforeDrafts = await ListAsync(scene, group, "&drafts=true", role);

        foreach (var state in new[] { CaseState.Draft, CaseState.Unpublished, CaseState.Removed })
        {
            var hidden = await CaseAsync(group, owner, "B26.1", "Biopsy", "C92.0", state: state);
            await _factory.AddCommentAsync(hidden, owner, "A hidden comment", _factory.Time.GetUtcNow(), Ct);
            await _factory.AddImageAsync(hidden, 0, "hidden.png", "image/png", TestContent.ZeroPng(8, 8), Ct);
        }

        var after = await ListAsync(scene, group, role: role);
        var afterDrafts = await ListAsync(scene, group, "&drafts=true", role);

        (before.HasAccessionNo, before.HasBodySite, before.HasCaseType).Should().Be((false, false, false));
        (before.Items.Single().CommentCount, before.Items.Single().ImageCount).Should().Be((1, 1), "the counts are not 0 == 0");
        after.Should().BeEquivalentTo(before);
        afterDrafts.Should().BeEquivalentTo(beforeDrafts);
        afterDrafts.TotalCount.Should().Be(0, "a draft of another user is never in a drafts list");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flags_CallersOwnDraftWithValues_ShowsInTheDraftsListOnly()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        await CaseAsync(group, scene.Ids[D1Role.Owner], title: "Published, no values");
        var before = await ListAsync(scene, group);
        var draft = await CaseAsync(group, scene.Ids[D1Role.Member], "B26.9", "Biopsy", "C92.0", state: CaseState.Draft);
        await _factory.AddCommentAsync(draft, scene.Ids[D1Role.Owner], "On the draft", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddImageAsync(draft, 0, "draft.png", "image/png", TestContent.ZeroPng(8, 8), Ct);

        var drafts = await ListAsync(scene, group, "&drafts=true");
        var after = await ListAsync(scene, group);

        (drafts.HasAccessionNo, drafts.HasBodySite, drafts.HasCaseType, drafts.TotalCount).Should().Be((true, true, true, 1));
        (drafts.Items.Single().ImageCount, drafts.Items.Single().CommentCount).Should().Be((1, 1));
        after.Should().BeEquivalentTo(before, "the published list does not know the draft");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flags_AcrossGroups_NeverCountACaseOfAGroupTheCallerDoesNotSee()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (client, account) = await _factory.SignedInClientAsync("rowacross", Ct);
        var mine = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Row across")).Id, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(mine.Id, account.Id, Ct);
        var foreign = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Row foreign")).Id, GroupMembershipMode.Own, Ct);
        var mineCase = await CaseAsync(mine.Id, scene.Ids[D1Role.Owner], title: "Mine, imported");
        var foreignCase = await CaseAsync(foreign.Id, scene.Ids[D1Role.Owner], "B26.1", "Biopsy", "C92.0", "Foreign");
        await _factory.AddCommentAsync(foreignCase, scene.Ids[D1Role.Owner], "Hidden from the caller", _factory.Time.GetUtcNow(), Ct);

        var page = (await client.GetFromJsonAsync<CaseListPageDto>("/api/cases?pageSize=100", JsonOptions, Ct))!;

        page.Items.Select(i => i.Id).Should().Equal(mineCase);
        (page.TotalCount, page.HasAccessionNo, page.HasBodySite, page.HasCaseType).Should().Be((1, false, false, false));
        page.Items.Single().GroupName.Should().Be(mine.Name);
    }

    // Distinct keys (case-insensitive), so the order is exact; the cases without the value are the rest, in any order among themselves.
    // Case numbers: 0 B-2/Resection/C92.1, 1 none, 2 a-1/Cytology/C91, 3 C-3/Second opinion/none, 4 none/Biopsy/C92.0
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("accession", "2,0,3", "1,4")]
    [InlineData("accession-desc", "3,0,2", "1,4")]
    [InlineData("type", "4,2,0,3", "1")]
    [InlineData("type-desc", "3,0,2,4", "1")]
    [InlineData("bodysite", "2,4,0", "1,3")]
    [InlineData("bodysite-desc", "0,4,2", "1,3")]
    public async Task NewSorts_OrderByTheValue_CasesWithoutItLastInBothDirections(string sort, string first, string last)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var ids = await FiveCasesAsync(group, scene.Ids[D1Role.Owner]);

        var all = (await ListAsync(scene, group, $"&sort={sort}")).Items.Select(i => i.Id).ToList();
        var paged = await PagedAsync(scene.Clients[D1Role.Member], group, sort, 2);

        var expectedFirst = first.Split(',').Select(n => ids[int.Parse(n)]).ToList();
        var expectedLast = last.Split(',').Select(n => ids[int.Parse(n)]).ToList();
        all.Take(expectedFirst.Count).Should().Equal(expectedFirst);
        all.Skip(expectedFirst.Count).Should().BeEquivalentTo(expectedLast);
        paged.Should().Equal(all, "the keyset follows the same order, nulls last");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sender", "a,b,c,d,address,nameless")]
    [InlineData("sender-desc", "address,d,c,b,a,nameless")]
    public async Task NewSorts_Sender_OrdersByTheNameTheListShows(string sort, string expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var cases = new Dictionary<string, Guid>();
        foreach (var letter in new[] { "c", "a", "d", "b" })
        {
            var account = await _factory.CreateAccountAsync("rowsender", Ct, userName: $"rowsort-{tag}-{letter}");
            await _factory.AddGroupMemberAsync(group, account.Id, Ct);
            cases[letter] = await CaseAsync(group, account.Id, title: $"By {letter}");
        }

        // A user name that is an address shows as first and family name (the account helper gives every profile "Test Person"), so it sorts as
        // TEST PERSON, after every rowsort name, not by its own text "aaa...". An address without any profile name has no name: last.
        var address = await _factory.CreateAccountAsync("rowaddr", Ct, userName: $"aaa-{tag}@example.org");
        await _factory.AddGroupMemberAsync(group, address.Id, Ct);
        cases["address"] = await CaseAsync(group, address.Id, title: "By address");
        var nameless = await _factory.CreateAccountAsync("rownone", Ct, userName: $"bbb-{tag}@example.org");
        await _factory.AddGroupMemberAsync(group, nameless.Id, Ct);
        await _factory.SaveAsync(db => db.UserProfiles.RemoveRange(db.UserProfiles.Where(p => p.Id == nameless.Id)), Ct);
        cases["nameless"] = await CaseAsync(group, nameless.Id, title: "By nameless");

        var all = (await ListAsync(scene, group, $"&sort={sort}")).Items.Select(i => i.Id).ToList();
        var paged = await PagedAsync(scene.Clients[D1Role.Member], group, sort, 3);

        all.Should().Equal(expected.Split(',').Select(l => cases[l]));
        paged.Should().Equal(all);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sender")]
    [InlineData("sender-desc")]
    [InlineData("type")]
    [InlineData("type-desc")]
    [InlineData("accession")]
    [InlineData("accession-desc")]
    [InlineData("bodysite")]
    [InlineData("bodysite-desc")]
    [InlineData("title")]
    [InlineData("newest")]
    public async Task KeysetPaging_WithManyEqualAndEmptyKeys_VisitsEveryCaseOnceInTheOrderOfOneBigPage(string sort)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = scene.Ids[D1Role.Owner];
        var now = _factory.Time.GetUtcNow();
        for (var i = 0; i < 9; i++)
        {
            var with = i % 3 != 0;
            await CaseAsync(group, owner, with ? "X-1" : null, with ? "Biopsy" : null, with ? "C92.0" : null, "Same title", now);
        }

        var all = (await ListAsync(scene, group, $"&sort={sort}")).Items.Select(i => i.Id).ToList();
        var paged = await PagedAsync(scene.Clients[D1Role.Member], group, sort, 2);

        all.Should().OnlyHaveUniqueItems().And.HaveCount(9);
        paged.Should().Equal(all);
        (await scene.Clients[D1Role.Member].GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=2&page=3&sort={sort}", JsonOptions, Ct))!
            .Items.Select(i => i.Id).Should().Equal(all.Skip(4).Take(2), "a position page agrees with the keyset");
    }

    // A cursor handed out before ROW1 (id + key, no marker) must still page the sorts that existed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OldCursors_OfTheExistingSorts_StillWork()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var owner = scene.Ids[D1Role.Owner];
        var now = _factory.Time.GetUtcNow();
        var first = await CaseAsync(group, owner, title: "Aaa", enteredOn: now);
        var second = await CaseAsync(group, owner, title: "Bbb", enteredOn: now.AddDays(-1));

        string Old(Guid id, string key) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{id:N}{key}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var byTitle = await ListAsync(scene, group, $"&sort=title&after={Old(first, "AAA")}");
        var byDate = await ListAsync(scene, group, $"&sort=newest&after={Old(first, now.UtcTicks.ToString())}");

        byTitle.Items.Select(i => i.Id).Should().Equal(second);
        byDate.Items.Select(i => i.Id).Should().Equal(second);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sender")]
    [InlineData("title")]
    [InlineData("newest")]
    public async Task List_CursorWithControlCharacters_400(string sort)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var key = sort == "newest" ? "638000000000000000\u0000" : "vA\u0000B";
        var cursor = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{Guid.NewGuid():N}{key}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/groups/{group}/cases?sort={sort}&after={cursor}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("sort=sideways")]
    [InlineData("sort=sender-up")]
    [InlineData("sort=type-desc-desc")]
    [InlineData("sort=-desc")]
    [InlineData("sort=title-desc")]
    [InlineData("lang=german")]
    [InlineData("sort=type&after=MDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDE5MjIzMzcyMDM2ODU0Nzc1ODA3")]
    public async Task List_InvalidSortLanguageOrCursorOfAnotherSort_400(string query)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/groups/{group}/cases?{query}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<List<Guid>> FiveCasesAsync(Guid group, Guid owner)
    {
        var now = _factory.Time.GetUtcNow();
        var rows = new (string? Accession, string? Type, string? Site)[]
        {
            ("B-2", "Resection", "C92.1"),
            (null, null, null),
            ("a-1", "Cytology", "C91"),
            ("C-3", "Second opinion", null),
            (null, "Biopsy", "C92.0"),
        };
        var ids = new List<Guid>();
        for (var i = 0; i < rows.Length; i++)
        {
            ids.Add(await CaseAsync(group, owner, rows[i].Accession, rows[i].Type, rows[i].Site, $"Five {i}", now.AddDays(-i)));
        }

        return ids;
    }

    private static async Task<List<Guid>> PagedAsync(HttpClient client, Guid group, string sort, int pageSize)
    {
        var ids = new List<Guid>();
        string? after = null;
        for (var guard = 0; guard < 50; guard++)
        {
            var url = $"/api/groups/{group}/cases?pageSize={pageSize}&sort={sort}" + (after is null ? string.Empty : $"&after={after}");
            var page = await ReadAsync(client, url);
            ids.AddRange(page.Items.Select(i => i.Id));
            after = page.NextCursor;
            if (after is null)
            {
                return ids;
            }
        }

        throw new InvalidOperationException("The cursor never ended.");
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseListRowTests(SqliteApiFactory factory) : CaseListRowTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseListRowTests(PostgresApiFactory factory) : CaseListRowTests(factory), IClassFixture<PostgresApiFactory>;
