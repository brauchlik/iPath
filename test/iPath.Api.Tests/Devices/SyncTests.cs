using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Devices;

// MOB3: the phone's sync (POST /api/sync). The design and the table of visibility events are in the MOB3 design note (project archive); each row of that
// table has a test here. The phone is the account "Reader" (a member of the group); "Owner" is another member.
public abstract class SyncTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    public enum Loss
    {
        LeftCommunity,
        BannedInCommunity,
        BannedInGroup,
    }

    public enum Ending
    {
        Unpublished,
        Removed,
        RowDeleted,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FirstSync_ScopeIsOwnCommentedAndNewGroupCases_AndNothingElse()
    {
        var s = await SceneAsync("scope");
        var plainOld = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var commentedOld = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var mineOld = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromDays(70));
        await _factory.AddCommentAsync(commentedOld.Id, s.Reader.Id, "I answered long ago", _factory.Time.GetUtcNow(), Ct);
        var fresh = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var mineRecent = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Published, Ct);
        var draft = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Draft, Ct);
        var hidden = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Unpublished, Ct);
        var foreign = await _factory.CreateCaseAsync((await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Other")).Id, GroupMembershipMode.Inherit, Ct)).Id, s.Owner.Id, CaseState.Published, Ct);

        var all = await SyncAllAsync(s);

        all.Cases.Select(c => c.Id).Should().BeEquivalentTo([commentedOld.Id, fresh.Id, mineRecent.Id]);
        all.Visible!.Ids.Should().BeEquivalentTo([commentedOld.Id, fresh.Id, mineRecent.Id]);
        all.Cases.Single(c => c.Id == commentedOld.Id).Comments.Should().ContainSingle().Which.Text.Should().Be("I answered long ago");
        all.Position.Should().NotBeNullOrEmpty();
        new[] { plainOld.Id, mineOld.Id, draft.Id, hidden.Id, foreign.Id }.Should().NotIntersectWith(all.Cases.Select(c => c.Id));
    }

    // VIEW1: the comment travels whole, so its view comes with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SyncedComment_CarriesItsView()
    {
        var s = await SceneAsync("view");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var slide = await _factory.AddSlideAsync(@case.Id, WsiContent.PlainZip(), Ct);
        var response = await s.ReaderBrowser.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "Here", documentId = slide.Id, viewRegion = new { x = 0.25, y = 0.5, width = 0.125, height = 0.25 } }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));

        var synced = (await SyncAllAsync(s)).Cases.Single(c => c.Id == @case.Id).Comments.Single();

        synced.ViewRegion.Should().BeEquivalentTo(new { X = 0.25, Y = 0.5, Width = 0.125, Height = 0.25 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SyncedCase_IsTheCaseThePageShows()
    {
        var s = await SceneAsync("same");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct, description: "Text of the case");
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "First", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(@case.Id, s.Reader.Id, "Second", _factory.Time.GetUtcNow(), Ct);

        var synced = (await SyncAllAsync(s)).Cases.Single();
        var page = (await s.Phone.GetFromJsonAsync<CaseDto>($"/api/cases/{@case.Id}", JsonOptions, Ct))!;

        synced.Should().BeEquivalentTo(page, o => o.Excluding(c => c.CommentForms).Excluding(c => c.ValueSets).Excluding(c => c.WritableCommentTypes).Excluding(c => c.CommentMorphology).Excluding(c => c.Tasks));
        synced.Tasks.Should().BeNull("the task state is for the page: five more reads per case would weigh on every sync");
        synced.CommentForms.Should().BeNull();
        synced.ValueSets.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SecondSync_NothingChanged_SendsNoCaseAndNoVisibleList()
    {
        var s = await SceneAsync("quiet");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().BeEmpty();
        second.Visible!.Ids.Should().BeNull("the phone's hash is current");
        second.Visible.Hash.Should().Be(first.Visible.Hash);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Position_RowStampedExactlyAtThePosition_IsReadAgain()
    {
        var s = await SceneAsync("edge");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var stamped = _factory.Time.GetUtcNow();
        _factory.Time.Advance(TimeSpan.FromSeconds(300));
        var first = await SyncAllAsync(s);
        first.Position.Should().Be("p" + stamped.UtcTicks, "the position is the sync's start minus the overlap");

        var second = await SyncAllAsync(s, first.Position);

        second.Cases.Select(c => c.Id).Should().Equal(@case.Id);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await SyncAllAsync(s, "p" + (stamped + TimeSpan.FromSeconds(1)).UtcTicks)).Cases.Should().BeEmpty("a second later it is no longer at or after the position");
    }

    // A transaction stamps ModifiedOn when its clock is first read and commits later: the next sync still finds it inside the overlap.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Position_RowCommittedAfterTheSyncThatFollowedItsStamp_IsStillDelivered()
    {
        var s = await SceneAsync("late");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(10));
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stamp = scope.ServiceProvider.GetRequiredService<IOperationClock>().UtcNow;
        db.Comments.Add(Comment.Post(Guid.CreateVersion7(), @case.Id, null, s.Owner.Id, "Slow transaction", stamp, TimeSpan.Zero).Value);
        _factory.Time.Advance(TimeSpan.FromSeconds(200));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().BeEmpty("not committed yet");

        await db.SaveChangesAsync(Ct);

        var second = await SyncAllAsync(s, first.Position);
        second.Cases.Should().ContainSingle().Which.Comments.Should().ContainSingle(c => c.Text == "Slow transaction");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewComment_SendsTheCaseAgainWithTheComment()
    {
        var s = await SceneAsync("comment");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "A new answer", _factory.Time.GetUtcNow(), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.Comments.Should().ContainSingle(c => c.Text == "A new answer");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CommentRemover.Author)]
    [InlineData(CommentRemover.Manager)]
    [InlineData(CommentRemover.Import)]
    public async Task CommentRemoved_PhoneGetsTheTombstone_NotTheText(CommentRemover by)
    {
        var s = await SceneAsync("removed");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var comment = await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Secret text to be removed", _factory.Time.GetUtcNow(), Ct);
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().ContainSingle(c => c.Text == "Secret text to be removed");
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Comments.Single(c => c.Id == comment.Id);
                if (by == CommentRemover.Import)
                {
                    row.RemoveByImport(_factory.Time.GetUtcNow());
                }
                else
                {
                    row.Remove(by, _factory.Time.GetUtcNow());
                }
            },
            Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        var sent = second.Cases.Should().ContainSingle().Which.Comments.Should().ContainSingle().Subject;
        sent.Should().BeEquivalentTo(new { sent.Id, Text = string.Empty, Removed = true, RemovedBy = (CommentRemover?)by });
    }

    // Blind lock: locking the reader's own opinion shows the locked opinions of the others, and the row that moved is the reader's comment.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blind_ReadersOwnLock_RevealsTheOthersOpinions()
    {
        var s = await SceneAsync("blindlock");
        var @case = await BlindCaseAsync(s);
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "The owner's old opinion", _factory.Time.GetUtcNow(), Ct);
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().BeEmpty("the others' opinions are hidden until the reader has given their own");
        var mine = await PostAsReaderAsync(s, @case.Id, "My opinion"); // CGRACE1: a draft counts as an opinion given, and a lock publishes it
        _factory.Time.Advance(TimeSpan.FromSeconds(30));
        (await s.ReaderBrowser.PostAsync($"/api/cases/{@case.Id}/comments/{mine}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.Comments.Select(c => c.Text).Should().BeEquivalentTo(["The owner's old opinion", "My opinion"]);
    }

    // Blind reveal by time: nothing is written when a grace time ends, so no ModifiedOn moves; the sync's blind rule finds it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blind_GraceTimeEnds_NoRowMoves_YetThePhoneGetsTheRevealedOpinion()
    {
        var s = await SceneAsync("blindtime");
        var @case = await BlindCaseAsync(s);
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Locked by age", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(@case.Id, s.Reader.Id, "Mine, still in its grace time", _factory.Time.GetUtcNow(), Ct, TimeSpan.FromMinutes(20));
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().ContainSingle(c => c.Text == "Mine, still in its grace time");
        var movedBefore = await LastMovedAsync(@case.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(11));

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        (await LastMovedAsync(@case.Id)).Should().Be(movedBefore, "no row was written");
        second.Cases.Should().ContainSingle().Which.Comments.Select(c => c.Text).Should().BeEquivalentTo(["Locked by age", "Mine, still in its grace time"]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blind_CaseSwitchedToBlind_PhoneLosesTheCommentsItMayNotSeeAnyMore()
    {
        var s = await SceneAsync("blindon");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Open at first", _factory.Time.GetUtcNow(), Ct);
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().HaveCount(1);
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        var sent = second.Cases.Should().ContainSingle().Subject;
        sent.BlindOpinions.Should().BeTrue();
        sent.Comments.Should().BeEmpty("a reader without a locked opinion of their own sees none");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Loss.LeftCommunity)]
    [InlineData(Loss.BannedInCommunity)]
    [InlineData(Loss.BannedInGroup)]
    public async Task LossOfAccess_CaseLeavesTheVisibleList_AndAViewedIdIsGone(Loss loss)
    {
        var s = await SceneAsync("loss");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var first = await SyncAllAsync(s, viewed: [@case.Id]);
        first.Visible!.Ids.Should().Contain(@case.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        switch (loss)
        {
            case Loss.LeftCommunity:
                await _factory.SaveAsync(db => db.CommunityMemberships.Remove(db.CommunityMemberships.Single(m => m.CommunityId == s.Community && m.UserId == s.Reader.Id)), Ct);
                break;
            case Loss.BannedInCommunity:
                await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == s.Community && m.UserId == s.Reader.Id).ChangeRole(CommunityRole.Banned, "Spam", _factory.Time.GetUtcNow()), Ct);
                break;
            case Loss.BannedInGroup:
                await _factory.BanGroupMemberAsync(s.Group, s.Reader.Id, "Spam", Ct);
                break;
        }

        var second = await SyncAllAsync(s, first.Position, first.Visible.Hash, [@case.Id]);

        second.Visible!.Ids.Should().NotBeNull().And.NotContain(@case.Id);
        second.Visible.Hash.Should().NotBe(first.Visible.Hash);
        second.Gone.Should().Equal(@case.Id);
        second.Cases.Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Ending.Unpublished)]
    [InlineData(Ending.Removed)]
    [InlineData(Ending.RowDeleted)]
    public async Task CaseEnds_PhoneIsToldByTheVisibleList(Ending ending)
    {
        var s = await SceneAsync("ends");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var first = await SyncAllAsync(s);
        first.Visible!.Ids.Should().Contain(@case.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.Id == @case.Id);
                switch (ending)
                {
                    case Ending.Unpublished:
                        row.Unpublish(_factory.Time.GetUtcNow());
                        break;
                    case Ending.Removed:
                        row.Remove("Test", _factory.Time.GetUtcNow());
                        break;
                    default:
                        db.Cases.Remove(row);
                        break;
                }
            },
            Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible.Hash);

        second.Visible!.Ids.Should().NotBeNull().And.NotContain(@case.Id);
        second.Cases.Should().BeEmpty("a case that left the scope is not sent again");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Joining_CasesEnterTheScopeWithNoRowChanged_AndAreFetchedByIds()
    {
        var s = await SceneAsync("join");
        var other = await _factory.CreateGroupAsync(s.Community, GroupMembershipMode.Own, Ct);
        var @case = await _factory.CreateCaseAsync(other.Id, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Should().BeEmpty();
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.AddGroupMemberAsync(other.Id, s.Reader.Id, Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().BeEmpty("the case row did not change");
        second.Visible!.Ids.Should().Contain(@case.Id);
        var fetched = await SyncAsync(s, new { ids = new[] { @case.Id } });
        fetched.Cases.Should().ContainSingle().Which.Id.Should().Be(@case.Id);
        fetched.Gone.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewWindow_CaseOfAnotherLeavesTheScope_ButStaysWhileViewed()
    {
        var s = await SceneAsync("window");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var first = await SyncAllAsync(s);
        first.Visible!.Ids.Should().Contain(@case.Id);
        _factory.Time.Advance(TimeSpan.FromDays(31));

        var plain = await SyncAllAsync(s, first.Position, first.Visible.Hash);
        var viewed = await SyncAllAsync(s, first.Position, first.Visible.Hash, [@case.Id]);

        plain.Visible!.Ids.Should().NotContain(@case.Id);
        viewed.Gone.Should().BeEmpty("the case is still visible, only not new any more");
        viewed.Visible!.Ids.Should().NotContain(@case.Id, "the visible list is the scope; a viewed case is the phone's own business");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Viewed_OutOfScopeCase_IsRefreshed_AndAnInvisibleOneIsGoneLikeAnUnknownOne()
    {
        var s = await SceneAsync("viewed");
        var old = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromDays(70));
        var foreign = await _factory.CreateCaseAsync((await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Elsewhere")).Id, GroupMembershipMode.Inherit, Ct)).Id, s.Owner.Id, CaseState.Published, Ct);
        var unknown = Guid.NewGuid();

        var all = await SyncAllAsync(s, viewed: [old.Id, foreign.Id, unknown]);

        all.Cases.Select(c => c.Id).Should().Equal(old.Id);
        all.Visible!.Ids.Should().BeEmpty();
        all.Gone.Should().BeEquivalentTo([foreign.Id, unknown]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Paging_CursorWalksTheChangedCases_PositionOnlyOnTheLastPage()
    {
        var s = await SceneAsync("pages");
        var made = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            made.Add((await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id);
        }

        var pages = new List<SyncDto>();
        string? cursor = null;
        do
        {
            var page = await SyncAsync(s, new { limit = 2, cursor });
            pages.Add(page);
            cursor = page.Cursor;
        }
        while (cursor is not null && pages.Count < 10);

        pages.Should().HaveCount(3);
        pages.SelectMany(p => p.Cases).Select(c => c.Id).Should().BeEquivalentTo(made).And.OnlyHaveUniqueItems();
        pages.Take(2).Should().OnlyContain(p => p.Position == null && p.Cursor != null);
        pages[2].Position.Should().NotBeNull();
        pages[0].Visible.Should().NotBeNull();
        pages[1].Visible.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Fetch_ReturnsOnlyWhatTheAccountMaySee_TheRestIsGone_AndTheLimitsHold()
    {
        var s = await SceneAsync("fetch");
        var visible = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var unpublished = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Unpublished, Ct);
        var foreign = await _factory.CreateCaseAsync((await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Away")).Id, GroupMembershipMode.Inherit, Ct)).Id, s.Owner.Id, CaseState.Published, Ct);

        var fetched = await SyncAsync(s, new { ids = new[] { visible.Id, unpublished.Id, foreign.Id } });

        fetched.Cases.Select(c => c.Id).Should().Equal(visible.Id);
        fetched.Gone.Should().BeEquivalentTo([unpublished.Id, foreign.Id]);
        fetched.Visible.Should().BeNull();
        var tooMany = await s.Phone.PostAsJsonAsync("/api/sync", new { ids = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToArray() }, Ct);
        (await tooMany.ProblemCodeAsync(Ct)).Should().Be("Sync.TooManyIds");
        var tooManyViewed = await s.Phone.PostAsJsonAsync("/api/sync", new { viewed = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray() }, Ct);
        (await tooManyViewed.ProblemCodeAsync(Ct)).Should().Be("Sync.TooManyIds");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("position", "garbage", "Sync.InvalidPosition")]
    [InlineData("position", "p99999999999999999999", "Sync.InvalidPosition")]
    [InlineData("position", "p9223372036854775807", "Sync.InvalidPosition")]
    [InlineData("cursor", "garbage", "Sync.InvalidCursor")]
    [InlineData("cursor", "MTIzLjQ1Ng", "Sync.InvalidCursor")]
    public async Task InvalidPositionOrCursor_IsAValidationProblem(string field, string value, string code)
    {
        var s = await SceneAsync("invalid");

        var response = await s.Phone.PostAsJsonAsync("/api/sync", field == "position" ? new { position = value } : (object)new { cursor = value }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Answer_IsNeverStored_AndOnlyTheBearerAnswerIsCompressed()
    {
        var s = await SceneAsync("zip");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct, description: new string('x', 4000));

        using var bearer = WithGzip(HttpMethod.Post, "/api/sync");
        var compressed = await s.Phone.SendAsync(bearer, Ct);
        using var cookie = WithGzip(HttpMethod.Post, "/api/sync");
        var plain = await s.ReaderBrowser.SendAsync(cookie, Ct);
        using var list = WithGzip(HttpMethod.Get, "/api/cases");
        var otherBearer = await s.Phone.SendAsync(list, Ct);
        using var groups = WithGzip(HttpMethod.Get, "/api/groups");
        var otherCookie = await s.ReaderBrowser.SendAsync(groups, Ct);

        compressed.StatusCode.Should().Be(HttpStatusCode.OK);
        compressed.Content.Headers.ContentEncoding.Should().Equal("gzip");
        compressed.Headers.CacheControl!.ToString().Should().Be("no-store, private");
        await using var unzipped = new GZipStream(await compressed.Content.ReadAsStreamAsync(Ct), CompressionMode.Decompress);
        (await new StreamReader(unzipped).ReadToEndAsync(Ct)).Should().Contain("xxxxxxxx");
        plain.Content.Headers.ContentEncoding.Should().BeEmpty("a cookie answer is never compressed");
        plain.Headers.CacheControl!.ToString().Should().Be("no-store, private");
        otherBearer.Content.Headers.ContentEncoding.Should().BeEmpty("compression is off everywhere else");
        otherCookie.Content.Headers.ContentEncoding.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AccountThatCannotAct_DeviceIsRefusedBeforeTheEndpoint()
    {
        var s = await SceneAsync("banned");
        await _factory.MakeUnableToActAsync(s.Reader.Id, UnableToAct.Banned);

        var response = await s.Phone.PostAsJsonAsync("/api/sync", new { }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Item 5, the client-chosen comment id.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_ChosenByTheClient_IsUsed_AndARetryReturnsTheSameCommentOnce()
    {
        var s = await SceneAsync("cid");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var id = Guid.NewGuid();

        var first = await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "From the outbox" }, Ct);
        var retry = await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "A different text on the retry" }, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        retry.StatusCode.Should().Be(HttpStatusCode.Created);
        (await first.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.Id.Should().Be(id);
        (await retry.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { Id = id, Text = "From the outbox" });
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().Where(c => c.CaseId == @case.Id).ToListAsync(Ct))).Should().ContainSingle().Which.Id.Should().Be(id);
        var posted = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectId == @case.Id.ToString() && e.Action == "CommentPosted").CountAsync(Ct));
        posted.Should().Be(1, "a retry has no side effects");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_RetryAfterTheCaseWasUnpublished_AnswersLikeAnUnknownCase()
    {
        var s = await SceneAsync("cid-late");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var id = Guid.NewGuid();
        (await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "Stored" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == @case.Id).Unpublish(_factory.Time.GetUtcNow()), Ct);

        var retry = await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "Stored" }, Ct);

        retry.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await retry.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_OfAnotherAuthor_AnswersLikeAnUnknownCommentAndNeverShowsIt()
    {
        var s = await SceneAsync("cid-author");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var theirs = await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Somebody else's secret words", _factory.Time.GetUtcNow(), Ct);

        var response = await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id = theirs.Id, text = "Mine" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Comment.NotFound");
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("secret words");
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == theirs.Id, Ct))).Text.Should().Be("Somebody else's secret words");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_OfTheSameAuthorOnAnotherCase_AnswersLikeAnUnknownComment()
    {
        var s = await SceneAsync("cid-case");
        var one = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var two = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var mine = await _factory.AddCommentAsync(one.Id, s.Reader.Id, "Mine, on the first case", _factory.Time.GetUtcNow(), Ct);

        var response = await s.Phone.PostAsJsonAsync($"/api/cases/{two.Id}/comments", new { id = mine.Id, text = "Again" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Comment.NotFound");
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("first case");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_OnACaseTheAccountMayNotSee_AnswersLikeAnUnknownCase()
    {
        var s = await SceneAsync("cid-hidden");
        var group = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct, "Closed")).Id, GroupMembershipMode.Inherit, Ct);
        var hiddenCase = await _factory.CreateCaseAsync(group.Id, s.Owner.Id, CaseState.Published, Ct);
        var theirs = await _factory.AddCommentAsync(hiddenCase.Id, s.Owner.Id, "Closed words", _factory.Time.GetUtcNow(), Ct);

        var response = await s.Phone.PostAsJsonAsync($"/api/cases/{hiddenCase.Id}/comments", new { id = theirs.Id, text = "Probe" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("Closed words");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_Empty_IsAValidationProblem()
    {
        var s = await SceneAsync("cid-empty");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);

        var response = await s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id = Guid.Empty, text = "x" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Comment.IdInvalid");
    }

    public enum OwnLoss
    {
        RemovedFromOwnGroup,
        ModeratorRowRemoved,
        CommunityAdminDemoted,
        MembershipModeChanged,
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(OwnLoss.RemovedFromOwnGroup)]
    [InlineData(OwnLoss.ModeratorRowRemoved)]
    [InlineData(OwnLoss.CommunityAdminDemoted)]
    [InlineData(OwnLoss.MembershipModeChanged)]
    public async Task RoleOrMembershipLoss_CaseLeavesTheVisibleList(OwnLoss loss)
    {
        var s = await SceneAsync("ownloss");
        var group = loss == OwnLoss.MembershipModeChanged ? s.Group : (await _factory.CreateGroupAsync(s.Community, GroupMembershipMode.Own, Ct)).Id;
        switch (loss)
        {
            case OwnLoss.RemovedFromOwnGroup:
                await _factory.AddGroupMemberAsync(group, s.Reader.Id, Ct);
                break;
            case OwnLoss.ModeratorRowRemoved:
                await _factory.AssignModeratorAsync(group, s.Reader.Id, Ct);
                break;
            case OwnLoss.CommunityAdminDemoted:
                await _factory.SaveAsync(db => db.CommunityMemberships.Single(m => m.CommunityId == s.Community && m.UserId == s.Reader.Id).ChangeRole(CommunityRole.Admin, null, _factory.Time.GetUtcNow()), Ct);
                break;
        }

        var @case = await _factory.CreateCaseAsync(group, s.Owner.Id, CaseState.Published, Ct);
        var first = await SyncAllAsync(s);
        first.Visible!.Ids.Should().Contain(@case.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(20));
        await _factory.SaveAsync(
            db =>
            {
                switch (loss)
                {
                    case OwnLoss.RemovedFromOwnGroup:
                    case OwnLoss.ModeratorRowRemoved:
                        db.GroupMembers.Remove(db.GroupMembers.Single(m => m.GroupId == group && m.UserId == s.Reader.Id));
                        break;
                    case OwnLoss.CommunityAdminDemoted:
                        db.CommunityMemberships.Single(m => m.CommunityId == s.Community && m.UserId == s.Reader.Id).ChangeRole(CommunityRole.Member, null, _factory.Time.GetUtcNow());
                        break;
                    default:
                        db.Entry(db.Groups.Single(g => g.Id == group)).Property(g => g.MembershipMode).CurrentValue = GroupMembershipMode.Own;
                        break;
                }
            },
            Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible.Hash);

        second.Visible!.Ids.Should().NotBeNull().And.NotContain(@case.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentEdited_PhoneGetsTheNewText()
    {
        var s = await SceneAsync("edited");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var comment = await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Before", _factory.Time.GetUtcNow(), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.Id == comment.Id).Edit("After", _factory.Time.GetUtcNow()), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.Comments.Should().ContainSingle().Which.Text.Should().Be("After");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blind_CaseSwitchedOff_PhoneGetsTheCommentsItWasHiding()
    {
        var s = await SceneAsync("blindoff");
        var @case = await BlindCaseAsync(s);
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "Was hidden", _factory.Time.GetUtcNow(), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().BeEmpty();
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = false, Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.Comments.Should().ContainSingle(c => c.Text == "Was hidden");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blind_ReadersOwnOpinionRemoved_PhoneLosesTheOthersOpinions()
    {
        var s = await SceneAsync("blindown");
        var @case = await BlindCaseAsync(s);
        await _factory.AddCommentAsync(@case.Id, s.Owner.Id, "The other opinion", _factory.Time.GetUtcNow(), Ct);
        var mine = await _factory.AddCommentAsync(@case.Id, s.Reader.Id, "Mine", _factory.Time.GetUtcNow(), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Comments.Should().HaveCount(2);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.Id == mine.Id).Remove(CommentRemover.Author, _factory.Time.GetUtcNow()), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        var comments = second.Cases.Should().ContainSingle().Which.Comments;
        comments.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = mine.Id, Removed = true });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseChangedAndRepublished_PhoneGetsTheNewTextAndTheCaseIsVisibleAgain()
    {
        var s = await SceneAsync("republish");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == @case.Id).Unpublish(_factory.Time.GetUtcNow()), Ct);
        var hidden = await SyncAllAsync(s, first.Position, first.Visible!.Hash);
        hidden.Visible!.Ids.Should().NotContain(@case.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.Id == @case.Id);
                row.SetBodySite("C77.3", _factory.Time.GetUtcNow());
                row.Publish(_factory.Time.GetUtcNow());
            },
            Ct);

        var again = await SyncAllAsync(s, hidden.Position, hidden.Visible.Hash);

        again.Visible!.Ids.Should().Contain(@case.Id);
        again.Cases.Should().ContainSingle().Which.BodySiteCode.Should().Be("C77.3");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupRenamed_PhoneGetsTheNewNameWithTheCase()
    {
        var s = await SceneAsync("renamed");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Groups.Single(g => g.Id == s.Group).Rename("A new group name", _factory.Time.GetUtcNow()), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.GroupName.Should().Be("A new group name");
    }

    // Review finding 1: the upload streams for minutes; the stamp of the case must be taken at the save, after the stream, or a sync in between moves on past it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_SlowStream_StampsTheCaseAtTheSave_NotAtTheStart()
    {
        var s = await SceneAsync("slowup");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var before = _factory.Time.GetUtcNow();
        using var form = new MultipartFormDataContent();
        var file = new AdvancingContent(TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 320, 240), () => _factory.Time.Advance(TimeSpan.FromSeconds(400)));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "slow.png");

        var response = await s.OwnerBrowser.PostAsync($"/api/cases/{@case.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var stamped = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == @case.Id).Select(c => c.ModifiedOn).SingleAsync(Ct));
        stamped.Should().BeOnOrAfter(before.AddSeconds(400), "the clock is first read at the save");
    }

    // Review finding 2: the import writes documents and files without touching the case row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DocumentOrFileAdded_WithoutTheCaseRowMoving_PhoneGetsTheCaseAgain()
    {
        var s = await SceneAsync("docs");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Images.Should().BeEmpty();
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.AddImageAsync(@case.Id, 1, "late.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        (await LastMovedOfCaseRowAsync(@case.Id)).Should().BeBefore(second.ServerTime.AddMinutes(-10), "the case row did not move");
        second.Cases.Should().ContainSingle().Which.Images.Should().ContainSingle(i => i.OriginalFileName == "late.png");
    }

    // SYNCIMP1: the import's removal of a document leaves the case row's own values alone; the touch moves ModifiedOn so the phone gets the case without it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DocumentRemovedByTheImport_CaseIsTouched_PhoneGetsTheCaseWithoutIt()
    {
        var s = await SceneAsync("imprm");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var kept = await _factory.AddImageAsync(@case.Id, 1, "kept.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), Ct);
        var gone = await _factory.AddImageAsync(@case.Id, 2, "gone.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Cases.Single().Images.Should().HaveCount(2);
        var version = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == @case.Id).Select(c => c.Version).SingleAsync(Ct));
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.Id == gone.Id));
                db.MarkCaseChanged(db.Cases.Single(c => c.Id == @case.Id), _factory.Time.GetUtcNow());
            },
            Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.Images.Should().ContainSingle(i => i.OriginalFileName == "kept.png");
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == @case.Id).Select(c => c.Version).SingleAsync(Ct))).Should().Be(version);
    }

    // Review finding 3: position, viewed and limit are bound into the cursor.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("viewed")]
    [InlineData("position")]
    [InlineData("limit")]
    public async Task Cursor_PageWithAnotherPositionViewedOrLimit_IsRefused(string changed)
    {
        var s = await SceneAsync("bound");
        var viewed = new[] { (await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct)).Id };
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var page = await SyncAsync(s, new { limit = 1, viewed });
        page.Cursor.Should().NotBeNull();

        var response = await s.Phone.PostAsJsonAsync(
            "/api/sync",
            new { cursor = page.Cursor, limit = changed == "limit" ? 2 : 1, viewed = changed == "viewed" ? Array.Empty<Guid>() : viewed, position = changed == "position" ? "p1" : null },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Sync.InvalidCursor");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Paging_CaseChangedBehindTheCursorBetweenPages_ArrivesAtTheNextSync()
    {
        var s = await SceneAsync("between");
        var made = new List<Case>();
        for (var i = 0; i < 3; i++)
        {
            made.Add(await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct));
        }

        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        foreach (var c in made)
        {
            await _factory.AddCommentAsync(c.Id, s.Owner.Id, "Changed", _factory.Time.GetUtcNow(), Ct);
        }

        var pageOne = await SyncAsync(s, new { position = first.Position, limit = 1, visibleHash = first.Visible!.Hash });
        var behind = pageOne.Cases.Single();
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.AddCommentAsync(behind.Id, s.Owner.Id, "Changed behind the cursor", _factory.Time.GetUtcNow(), Ct);
        var seen = new List<Guid> { behind.Id };
        var cursor = pageOne.Cursor;
        var last = pageOne;
        while (cursor is not null)
        {
            last = await SyncAsync(s, new { position = first.Position, limit = 1, cursor, visibleHash = first.Visible.Hash });
            seen.AddRange(last.Cases.Select(c => c.Id));
            cursor = last.Cursor;
        }

        seen.Should().BeEquivalentTo(made.Select(c => c.Id));
        var next = await SyncAllAsync(s, last.Position, first.Visible.Hash);
        next.Cases.Should().Contain(c => c.Id == behind.Id).Which.Comments.Select(c => c.Text).Should().Contain("Changed behind the cursor");
    }

    // Review finding 4: only what an attacker cannot trigger is compressed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Compression_FirstSyncAndFetchYes_IncrementalSyncAndBearerWithCookieNo()
    {
        var s = await SceneAsync("zip2");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct, description: new string('y', 4000));
        var first = await SyncAllAsync(s);
        var requests = new Dictionary<string, (HttpClient Client, object Body, bool Token)>
        {
            ["first"] = (s.Phone, new { }, false),
            ["fetch"] = (s.Phone, new { ids = new[] { @case.Id } }, false),
            ["incremental"] = (s.Phone, new { position = first.Position }, false),
            ["both"] = (s.ReaderBrowser, new { }, true),
        };

        var encodings = new Dictionary<string, string>();
        foreach (var (name, (client, body, token)) in requests)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync") { Content = JsonContent.Create(body) };
            request.Headers.AcceptEncoding.ParseAdd("gzip");
            if (token)
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", s.Token);
            }

            using var response = await client.SendAsync(request, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK, name);
            encodings[name] = string.Join(",", response.Content.Headers.ContentEncoding);
        }

        encodings.Should().BeEquivalentTo(new Dictionary<string, string> { ["first"] = "gzip", ["fetch"] = "gzip", ["incremental"] = string.Empty, ["both"] = string.Empty });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TermsNotAccepted_SyncIs403_AndNothingIsSent()
    {
        var s = await SceneAsync("terms");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(
            db =>
            {
                if (!db.TermsVersions.Any(t => t.ScopeKey == iPath.Domain.Communities.TermsVersion.GeneralScope))
                {
                    db.TermsVersions.Add(iPath.Domain.Communities.TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# General terms", _factory.Time.GetUtcNow()).Value);
                }

                db.Entry(db.Users.Single(u => u.Id == s.Reader.Id)).Property(u => u.MustAcceptTerms).CurrentValue = true;
            },
            Ct);

        var response = await s.Phone.PostAsJsonAsync("/api/sync", new { }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Account.TermsRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityRenamed_PhoneGetsTheNewNameWithTheCase()
    {
        var s = await SceneAsync("commren");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == s.Community).Edit(TestCommunities.Values("Renamed community"), _factory.Time.GetUtcNow()), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle().Which.CommunityName.Should().Be("Renamed community");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnerProfileChanged_PhoneGetsTheCaseAgain()
    {
        var s = await SceneAsync("profren");
        await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var version = (await s.OwnerBrowser.GetFromJsonAsync<iPath.Application.Accounts.ProfileDto>("/api/account/profile", JsonOptions, Ct))!.Version;
        (await s.OwnerBrowser.PutAsJsonAsync("/api/account/profile", new { version, firstName = "Renamed", familyName = "Owner" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var second = await SyncAllAsync(s, first.Position, first.Visible!.Hash);

        second.Cases.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ManagerRemovesTheCallersOnlyComment_TheCaseLeavesTheCommentedScope()
    {
        var s = await SceneAsync("mgrremove");
        var old = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        _factory.Time.Advance(TimeSpan.FromDays(70));
        var mine = await _factory.AddCommentAsync(old.Id, s.Reader.Id, "My only comment", _factory.Time.GetUtcNow(), Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        var first = await SyncAllAsync(s);
        first.Visible!.Ids.Should().Contain(old.Id);
        _factory.Time.Advance(TimeSpan.FromMinutes(10));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.Id == mine.Id).Remove(CommentRemover.Manager, _factory.Time.GetUtcNow()), Ct);

        var second = await SyncAllAsync(s, first.Position, first.Visible.Hash);

        second.Visible!.Ids.Should().NotBeNull().And.NotContain(old.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Viewed_OwnUnpublishedCase_IsGone()
    {
        var s = await SceneAsync("viewedhidden");
        var hidden = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Unpublished, Ct);

        var all = await SyncAllAsync(s, viewed: [hidden.Id]);

        all.Cases.Should().BeEmpty();
        all.Gone.Should().Equal(hidden.Id);
    }

    // Review finding 7: a foreign id is told only where the comment would be inserted, so the rules answer first and a probe creates nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_ForeignIdOnACaseTheCallerCannotCommentOn_AnswersLikeAnUnusedId()
    {
        var s = await SceneAsync("cid-probe");
        var mine = await _factory.CreateCaseAsync(s.Group, s.Reader.Id, CaseState.Unpublished, Ct);
        var other = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var theirs = await _factory.AddCommentAsync(other.Id, s.Owner.Id, "Foreign words", _factory.Time.GetUtcNow(), Ct);

        var foreign = await s.Phone.PostAsJsonAsync($"/api/cases/{mine.Id}/comments", new { id = theirs.Id, text = "Probe" }, Ct);
        var unused = await s.Phone.PostAsJsonAsync($"/api/cases/{mine.Id}/comments", new { id = Guid.NewGuid(), text = "Probe" }, Ct);

        foreign.StatusCode.Should().Be(unused.StatusCode);
        (await foreign.ProblemCodeAsync(Ct)).Should().Be(await unused.ProblemCodeAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(c => c.CaseId == mine.Id, Ct))).Should().Be(0);
    }

    // Review finding 8: two accounts, one id, at once: one comment, the other answer is content-free (409 from the primary key, or 404 when it saw the first).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentId_TwoAccountsAtOnce_OneCommentAndNoLeak()
    {
        var s = await SceneAsync("cid-race");
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        var id = Guid.NewGuid();

        var both = await Task.WhenAll(
            s.Phone.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "Reader text" }, Ct),
            s.OwnerBrowser.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { id, text = "Owner text" }, Ct));

        both.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.Created);
        loser.StatusCode.Should().BeOneOf(HttpStatusCode.Conflict, HttpStatusCode.NotFound);
        var body = await loser.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain("Reader text").And.NotContain("Owner text");
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(c => c.Id == id, Ct))).Should().Be(1);
    }

    private Task<DateTimeOffset> LastMovedOfCaseRowAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.ModifiedOn).SingleAsync(Ct));

    private sealed class AdvancingContent(byte[] bytes, Action midway) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var half = bytes.Length / 2;
            await stream.WriteAsync(bytes.AsMemory(0, half));
            await stream.FlushAsync();
            await Task.Delay(500);
            midway();
            await stream.WriteAsync(bytes.AsMemory(half));
        }

        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return true;
        }
    }

    private static HttpRequestMessage WithGzip(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        if (method == HttpMethod.Post)
        {
            request.Content = JsonContent.Create(new { });
        }

        return request;
    }

    private async Task<Scene> SceneAsync(string name)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Sync");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (ownerBrowser, owner) = await _factory.SignedInClientAsync($"{name}-owner", Ct);
        var (readerBrowser, reader) = await _factory.SignedInClientAsync($"{name}-reader", Ct);
        await _factory.AddMembershipAsync(community.Id, owner.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, reader.Id, CommunityRole.Member, Ct);
        var phone = await _factory.PairAsync(readerBrowser, "Sync phone", Ct);
        return new Scene(community.Id, group.Id, owner, reader, readerBrowser, phone.Client, ownerBrowser, phone.Token);
    }

    private async Task<Case> BlindCaseAsync(Scene s)
    {
        var @case = await _factory.CreateCaseAsync(s.Group, s.Owner.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        return @case;
    }

    private static async Task<Guid> PostAsReaderAsync(Scene s, Guid caseId, string text)
    {
        var response = await s.ReaderBrowser.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.Id;
    }

    private Task<DateTimeOffset> LastMovedAsync(Guid caseId) =>
        _factory.WithDbContextAsync(async db =>
        {
            var moved = await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.ModifiedOn).SingleAsync(Ct);
            var comments = await db.Comments.AsNoTracking().Where(c => c.CaseId == caseId).Select(c => c.ModifiedOn).ToListAsync(Ct);
            return comments.Append(moved).Max();
        });

    private static async Task<SyncDto> SyncAsync(Scene s, object body)
    {
        var response = await s.Phone.PostAsJsonAsync("/api/sync", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SyncDto>(JsonOptions, Ct))!;
    }

    // What the app does: pages until the last, the cases of all pages, the visible list of the first, the position of the last.
    private static async Task<SyncDto> SyncAllAsync(Scene s, string? position = null, string? visibleHash = null, Guid[]? viewed = null)
    {
        var cases = new List<CaseDto>();
        SyncDto? first = null;
        SyncDto last;
        string? cursor = null;
        var guard = 0;
        do
        {
            last = await SyncAsync(s, new { position, cursor, limit = 50, visibleHash, viewed });
            first ??= last;
            cases.AddRange(last.Cases);
            cursor = last.Cursor;
        }
        while (cursor is not null && ++guard < 20);

        return last with { Cases = cases, Visible = first.Visible, Gone = first.Gone };
    }

    private sealed record Scene(Guid Community, Guid Group, TestAccount Owner, TestAccount Reader, HttpClient ReaderBrowser, HttpClient Phone, HttpClient OwnerBrowser, string Token);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSyncTests(SqliteApiFactory factory) : SyncTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresSyncTests(PostgresApiFactory factory) : SyncTests(factory), IClassFixture<PostgresApiFactory>;
