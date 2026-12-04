using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using iPath.Application.Accounts;
using iPath.Application.Notifications;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Notifications;

// N1b, driven from the rule table in the N1b report (project archive): S (the live stream), L (paging), C (the card's member-since and
// canMessage). Each test makes its own accounts.
public abstract class NotificationStreamTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(21);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- S: the stream ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_Anonymous_401()
    {
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.SendAsync(new HttpRequestMessage(HttpMethod.Get, StreamPath), HttpCompletionOption.ResponseHeadersRead, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task Stream_CallerCannotAct_403AndNothingSubscribed(UnableToAct state)
    {
        var (client, me) = await SignedInAsync("s-cannot");
        await _factory.MakeUnableToActAsync(me, state);

        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, StreamPath), HttpCompletionOption.ResponseHeadersRead, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Broadcaster.StreamCount(me).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_StartsWithTheOwnersCounts_NoCacheAndNoProxyBuffering()
    {
        var (client, me) = await SignedInAsync("s-open");
        var (_, other) = await SignedInAsync("s-open-o");
        await AddMessageAsync(me, other, "unread");

        await using var stream = await OpenStreamAsync(client);

        stream.Response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        stream.Response.Headers.CacheControl!.NoCache.Should().BeTrue();
        stream.Response.Headers.GetValues("X-Accel-Buffering").Should().Equal("no");
        var first = await stream.NextAsync();
        first.Should().Be(("count", """{"total":1,"messages":1,"cases":0}"""));
    }

    // N2: the count the stream opens with leaves out the case events of an owner banned in the group.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_BannedOwner_OpeningCountLeavesOutTheirCaseEvents()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Owner.Id, CaseState.Published, Ct)).Id;
        await _factory.SaveAsync(db => db.Notifications.Add(Notification.CaseComment(Guid.CreateVersion7(), world.Owner.Id, world.Member.Id, caseId, _factory.Time.GetUtcNow())), Ct);
        await using (var before = await OpenStreamAsync(world.Owner.Client))
        {
            (await before.NextAsync()).Should().Be(("count", """{"total":1,"messages":0,"cases":1}"""));
        }

        await _factory.BanGroupMemberAsync(world.Group, world.Owner.Id, "Test ban", Ct);

        await using var stream = await OpenStreamAsync(world.Owner.Client);
        (await stream.NextAsync()).Should().Be(("count", """{"total":0,"messages":0,"cases":0}"""));
    }

    // S5 (the brief's break "SSE receives another owner's event"): A's stream gets A's row, B's stream gets B's row; B's first event
    // after the opening counts is B's own, so A's never reached it. No text of the message is in either stream.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_DeliversOnlyTheOwnersNotifications_IdsAndKindOnly()
    {
        const string Marker = "marker-n1b-stream-7c1d";
        var (a, aId) = await SignedInAsync("s-a");
        var (b, bId) = await SignedInAsync("s-b");
        var (sender, _) = await SignedInAsync("s-sender", [Roles.Admin]);
        await using var aStream = await OpenStreamAsync(a);
        // S6 (fix round): B names A in the query; the owner is the signed-in principal only.
        await using var bStream = await OpenStreamAsync(b, $"?userId={aId}&ownerId={aId}");
        (await aStream.NextAsync())!.Value.Event.Should().Be("count");
        (await bStream.NextAsync())!.Value.Event.Should().Be("count");

        (await SendAsync(sender, aId, Marker + " for A")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(sender, bId, Marker + " for B")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var aRow = (await ListAsync(a)).Single().Id;
        var bRow = (await ListAsync(b)).Single().Id;
        var bEvents = await bStream.UntilAsync("count");
        var aEvents = await aStream.UntilAsync("count");
        bEvents.Should().Equal(("notification", $$"""{"id":"{{bRow}}","kind":"Message"}"""), ("count", """{"total":1,"messages":1,"cases":0}"""));
        aEvents.Should().Equal(("notification", $$"""{"id":"{{aRow}}","kind":"Message"}"""), ("count", """{"total":1,"messages":1,"cases":0}"""));
        (aStream.Raw + bStream.Raw).Should().NotContain(Marker).And.NotContain(aId.ToString()).And.NotContain(bId.ToString());
    }

    // A case event (the first publication's fan-out) reaches every member's stream, the publisher's never.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_FirstPublication_ReachesTheMembersStreams_NotThePublishers()
    {
        var world = await WorldAsync();
        await using var memberStream = await OpenStreamAsync(world.Member.Client);
        await using var ownerStream = await OpenStreamAsync(world.Owner.Client);
        await memberStream.NextAsync();
        await ownerStream.NextAsync();

        var created = await world.Owner.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = "Live case" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version = draft.Version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(world.Member.Client, world.Owner.Id, "after the publication")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var memberRow = (await ListAsync(world.Member.Client)).Single();
        (await memberStream.UntilAsync("count")).Should().Equal(
            ("notification", $$"""{"id":"{{memberRow.Id}}","kind":"CaseNew"}"""), ("count", """{"total":1,"messages":0,"cases":1}"""));
        var ownerRow = (await ListAsync(world.Owner.Client)).Single();
        ownerRow.Kind.Should().Be(NotificationKind.Message);
        (await ownerStream.UntilAsync("count")).Should().StartWith(("notification", $$"""{"id":"{{ownerRow.Id}}","kind":"Message"}"""), "the publisher's first event is the later message");
    }

    // LIVE1: on the wire the live events are the name and the ids, nothing else: not the title, the text or a count.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_LiveEvents_CarryIdsOnly()
    {
        const string Marker = "marker-live1-wire-5e2a";
        var world = await WorldAsync();
        await using var memberStream = await OpenStreamAsync(world.Member.Client);
        await memberStream.NextAsync();

        var created = await world.Owner.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = Marker + " title" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version = draft.Version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/comments", new { text = Marker + " text" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the others are told at the end of the grace time

        var events = new List<(string Event, string Data)>();
        while (events.Count(e => e.Event == "comment-posted") == 0)
        {
            events.Add((await memberStream.NextAsync())!.Value);
        }

        events.Where(e => e.Event is "case-posted" or "comment-posted").Should().Equal(
            ("case-posted", $$"""{"groupId":"{{world.Group}}","caseId":"{{draft.Id}}"}"""),
            ("comment-posted", $$"""{"groupId":"{{world.Group}}","caseId":"{{draft.Id}}"}"""));
        memberStream.Raw.Should().NotContain(Marker);
    }

    // E1 live: a member's comment on the owner's case reaches the owner's stream (the comment path commits like the others).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_CommentOnTheOwnersCase_ReachesTheOwnersStream()
    {
        var world = await WorldAsync();
        var created = await world.Owner.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = "Commented live" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version = draft.Version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await using var ownerStream = await OpenStreamAsync(world.Owner.Client);
        await ownerStream.NextAsync();

        // CGRACE1: the others are told when the comment is published. A grace time of 0 does it in the post itself, so the fake clock (and the stream's heartbeat) stands still.
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == world.Community).SetCommentGraceMinutes(0, _factory.Time.GetUtcNow()), Ct);
        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/comments", new { text = "A live comment" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        var row = (await ListAsync(world.Owner.Client)).Single();
        row.Kind.Should().Be(NotificationKind.CaseComment);
        (await ownerStream.UntilAsync("count")).Should().StartWith(("notification", $$"""{"id":"{{row.Id}}","kind":"CaseComment"}"""));
        ownerStream.Raw.Should().NotContain("A live comment");
    }

    // X4 (H1 rule B): the live bell signals nothing for a blind case. The grace time is 0 (every opinion locked at once) and the owner
    // has a locked opinion, so the owner would see each new one. Comments by two members, a system admin's reveal and the sender's
    // switch-off: the owner's and a member's first events are the later message each, not a case event.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_BlindCase_PostRevealAndSwitchOff_SignalNothing()
    {
        var world = await WorldAsync();
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == world.Community).SetCommentGraceMinutes(0, _factory.Time.GetUtcNow()), Ct);
        var (other, otherId) = await SignedInAsync("s-blind-other");
        await _factory.AddMembershipAsync(world.Community, otherId, CommunityRole.Member, Ct);
        var (admin, _) = await SignedInAsync("s-blind-admin", [Roles.Admin]);
        var @case = await _factory.CreateCaseAsync(world.Group, world.Owner.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        (await world.Owner.Client.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "The sender's opinion" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await using var ownerStream = await OpenStreamAsync(world.Owner.Client);
        await using var memberStream = await OpenStreamAsync(world.Member.Client);
        await ownerStream.NextAsync();
        await memberStream.NextAsync();

        (await world.Member.Client.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "A blind opinion" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await other.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "Another blind opinion" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PostAsync($"/api/cases/{@case.Id}/hidden-opinions", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var stored = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == @case.Id, Ct));
        (await world.Owner.Client.PutAsJsonAsync(
                $"/api/cases/{@case.Id}",
                new { version = stored.Version, title = stored.Title, accessionNo = stored.AccessionNo, caseType = stored.CaseType, description = stored.Description, blindOpinions = false },
                Ct))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(world.Member.Client, world.Owner.Id, "after the blind case")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SendAsync(world.Owner.Client, world.Member.Id, "after the blind case")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The live events (LIVE1) are separate from the notification rows: the first notification of each stream is the later message. The
        // blind comments of the other two (locked at once) were visible to the owner, who has an opinion of their own, so the owner is told
        // of both; the member, who also has one, only of the other member's. Admin reveal and the switch-off raise nothing.
        var expectedLive = ("comment-posted", $$"""{"groupId":"{{world.Group}}","caseId":"{{@case.Id}}"}""");
        var ownerEvents = await ownerStream.UntilAsync("count");
        var memberEvents = await memberStream.UntilAsync("count");
        ownerEvents.Where(e => e.Event != "comment-posted").Should().StartWith(("notification", $$"""{"id":"{{(await ListAsync(world.Owner.Client)).Single().Id}}","kind":"Message"}"""));
        memberEvents.Where(e => e.Event != "comment-posted").Should().StartWith(("notification", $$"""{"id":"{{(await ListAsync(world.Member.Client)).Single().Id}}","kind":"Message"}"""));
        await ReadLiveAsync(ownerStream, ownerEvents, 2);
        await ReadLiveAsync(memberStream, memberEvents, 1);
        ownerEvents.Where(e => e.Event == "comment-posted").Should().Equal(expectedLive, expectedLive);
        memberEvents.Where(e => e.Event == "comment-posted").Should().Equal(expectedLive);
        (await _factory.WithDbContextAsync(db => db.Notifications.CountAsync(n => n.CaseId == @case.Id, Ct))).Should().Be(0);
    }

    // The live events are sent after the response, so they may arrive after the count: read on until the expected number is in.
    private static async Task ReadLiveAsync(EventStream stream, List<(string Event, string Data)> events, int expected)
    {
        while (events.Count(e => e.Event == "comment-posted") < expected)
        {
            events.Add((await stream.NextAsync())!.Value);
        }
    }

    // S6: a save that fails signals nothing; the next one that commits is the first event.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_SaveFails_NothingSignalled()
    {
        var (a, aId) = await SignedInAsync("s-fail");
        var (sender, _) = await SignedInAsync("s-fail-sender", [Roles.Admin]);
        await using var stream = await OpenStreamAsync(a);
        await stream.NextAsync();
        _factory.Faults.BeforeNotificationSave(aId, () => throw new InvalidOperationException("Simulated save failure"));

        (await SendAsync(sender, aId, "lost")).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await SendAsync(sender, aId, "kept")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var row = (await ListAsync(a)).Single();
        (await stream.UntilAsync("count")).Should().Equal(("notification", $$"""{"id":"{{row.Id}}","kind":"Message"}"""), ("count", """{"total":1,"messages":1,"cases":0}"""));
    }

    // S8 (the brief's "a stream stays open after sign-out"): the sign-out ends the stream at once, and a new one is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_SignOut_EndsTheStreamAtOnce()
    {
        var (client, me) = await SignedInAsync("s-out");
        await using var stream = await OpenStreamAsync(client);
        await stream.NextAsync();

        (await client.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await stream.ReadToEndAsync(advance: null);
        await WaitForAsync(() => Broadcaster.StreamCount(me) == 0);
        (await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, StreamPath), HttpCompletionOption.ResponseHeadersRead, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // S9: an account that can no longer act, or a session whose stamp was rotated, loses its stream within one heartbeat, and gets no
    // event in between.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Banned")]
    [InlineData("Locked")]
    [InlineData("Disabled")]
    [InlineData("StampRotated")]
    public async Task Stream_AccountCannotActOrSessionEnded_EndsWithinAHeartbeat(string change)
    {
        var (client, me) = await SignedInAsync("s-ban");
        await using var stream = await OpenStreamAsync(client);
        await stream.NextAsync();

        if (change == "StampRotated")
        {
            await _factory.SaveAsync(db => db.Users.Single(u => u.Id == me).SecurityStamp = Guid.NewGuid().ToString(), Ct);
        }
        else
        {
            await _factory.MakeUnableToActAsync(me, Enum.Parse<UnableToAct>(change));
        }

        await AddMessageAsync(me, me, "after the change");
        var rest = await stream.ReadToEndAsync(advance: Heartbeat);

        rest.Should().NotContain(e => e.Event == "notification" || e.Event == "count");
        await WaitForAsync(() => Broadcaster.StreamCount(me) == 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_Heartbeat_AComment_AndTheStreamStaysOpen()
    {
        var (client, _) = await SignedInAsync("s-beat");
        await using var stream = await OpenStreamAsync(client);
        await stream.NextAsync();

        var beat = await stream.NextAdvancingAsync(Heartbeat);

        beat.Should().Be(("comment", ": ping"));
    }

    // S11: at most five streams per account; a sixth ends the oldest.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_SixthOfOneAccount_EndsTheOldest()
    {
        var (client, me) = await SignedInAsync("s-six");
        var streams = new List<EventStream>();
        try
        {
            for (var i = 0; i < NotificationBroadcaster.MaxStreamsPerOwner + 1; i++)
            {
                streams.Add(await OpenStreamAsync(client));
                await streams[^1].NextAsync();
            }

            (await streams[0].ReadToEndAsync(advance: null)).Should().Equal([("replaced", "{}")], "the oldest is told, so it does not reconnect");
            Broadcaster.StreamCount(me).Should().Be(NotificationBroadcaster.MaxStreamsPerOwner);
        }
        finally
        {
            foreach (var stream in streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_ClientGoesAway_Unsubscribed()
    {
        var (client, me) = await SignedInAsync("s-away");
        var stream = await OpenStreamAsync(client);
        await stream.NextAsync();
        Broadcaster.StreamCount(me).Should().Be(1);

        await stream.DisposeAsync();

        await WaitForAsync(() => Broadcaster.StreamCount(me) == 0);
    }

    // S3 (fix round): the sign-out closes every stream of the account, also the one of another browser.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_SignOut_EndsEveryStreamOfTheAccount()
    {
        var (first, account) = await _factory.SignedInClientAsync("s-out-all", Ct);
        var second = await _factory.SignInAsync(account, Ct);
        await using var a = await OpenStreamAsync(first);
        await using var b = await OpenStreamAsync(second);
        await using var c = await OpenStreamAsync(first);
        await a.NextAsync();
        await b.NextAsync();
        await c.NextAsync();
        Broadcaster.StreamCount(account.Id).Should().Be(3);

        (await first.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await a.ReadToEndAsync(advance: null);
        await b.ReadToEndAsync(advance: null);
        await c.ReadToEndAsync(advance: null);
        Broadcaster.StreamCount(account.Id).Should().Be(0);
    }

    // S2 (fix round): an idle stream (no new row) of an account that can no longer act, or whose session ended, ends at the next
    // heartbeat, and sends nothing first.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Banned")]
    [InlineData("Locked")]
    [InlineData("Disabled")]
    [InlineData("StampRotated")]
    public async Task Stream_IdleAccountCannotActOrSessionEnded_EndsAtTheHeartbeat_SendsNothing(string change)
    {
        var (client, me) = await SignedInAsync("s-idle");
        await using var stream = await OpenStreamAsync(client);
        await stream.NextAsync();

        if (change == "StampRotated")
        {
            await _factory.SaveAsync(db => db.Users.Single(u => u.Id == me).SecurityStamp = Guid.NewGuid().ToString(), Ct);
        }
        else
        {
            await _factory.MakeUnableToActAsync(me, Enum.Parse<UnableToAct>(change));
        }

        var rest = await stream.ReadToEndAsync(advance: Heartbeat);

        rest.Should().BeEmpty();
        await WaitForAsync(() => Broadcaster.StreamCount(me) == 0);
    }

    // N1 (fix round): a row saved inside a transaction that is rolled back is never signalled; the next committed row is the first event.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_RowInARolledBackTransaction_NothingSignalled()
    {
        var (client, me) = await SignedInAsync("s-tx");
        await using var stream = await OpenStreamAsync(client);
        await stream.NextAsync();
        var lost = Notification.Message(Guid.CreateVersion7(), me, me, "rolled back", null, _factory.Time.GetUtcNow());
        await _factory.WithDbContextAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            db.Notifications.Add(lost);
            await db.SaveChangesAsync(Ct);
            await transaction.RollbackAsync(Ct);
            return 0;
        });

        var kept = await AddMessageAsync(me, me, "committed");

        (await stream.UntilAsync("count")).Should().StartWith(("notification", $$"""{"id":"{{kept}}","kind":"Message"}"""));
    }

    // N3 (fix round): the per-account cap evicts only that account's streams; another account's stays open and keeps receiving.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_SixOfOneAccount_AnotherAccountsStreamStaysOpen()
    {
        var (b, bId) = await SignedInAsync("s-other-b");
        var (a, aId) = await SignedInAsync("s-other-a");
        await using var bStream = await OpenStreamAsync(b);
        await bStream.NextAsync();
        var streams = new List<EventStream>();
        try
        {
            for (var i = 0; i < NotificationBroadcaster.MaxStreamsPerOwner + 1; i++)
            {
                streams.Add(await OpenStreamAsync(a));
                await streams[^1].NextAsync();
            }

            Broadcaster.StreamCount(bId).Should().Be(1);
            var row = await AddMessageAsync(bId, aId, "still here");
            (await bStream.UntilAsync("count")).Should().StartWith(("notification", $$"""{"id":"{{row}}","kind":"Message"}"""));
        }
        finally
        {
            foreach (var stream in streams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    // S4 (fix round): the per-stream buffer holds the newest 16 signals, never more.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Broadcaster_TwentySignalsUnread_TheNewestSixteenRemain()
    {
        var broadcaster = new NotificationBroadcaster();
        var owner = Guid.CreateVersion7();
        using var subscription = broadcaster.Subscribe(owner, 10)!;
        var ids = Enumerable.Range(0, 20).Select(_ => Guid.CreateVersion7()).ToList();

        broadcaster.Publish(ids.Select(id => (owner, new NotificationSignal(id, NotificationKind.Message))).ToList());

        var read = new List<Guid>();
        while (subscription.Signals.TryRead(out var signal))
        {
            read.Add(signal.Id);
        }

        read.Should().Equal(ids.Skip(4));
    }

    // ---- L: paging ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Paging_FiftyThenTheRest_NewestFirstWithTies()
    {
        var (mine, me) = await SignedInAsync("l-page");
        var (_, other) = await SignedInAsync("l-page-o");
        var now = _factory.Time.GetUtcNow();
        for (var i = 0; i < 55; i++)
        {
            await AddMessageAsync(me, other, $"m{i}", at: now.AddSeconds(i / 2));
        }

        await AddMessageAsync(other, me, "theirs");

        var first = await PageAsync(mine);
        var second = await PageAsync(mine, cursor: first.NextCursor);

        first.Items.Should().HaveCount(50);
        first.NextCursor.Should().NotBeNull();
        second.Items.Should().HaveCount(5);
        second.NextCursor.Should().BeNull();
        var all = first.Items.Concat(second.Items).ToList();
        all.Select(n => n.Id).Should().OnlyHaveUniqueItems().And.HaveCount(55);
        all.Should().BeInDescendingOrder(n => n.CreatedOn);
        all.Select(n => n.Text).Should().NotContain("theirs");
    }

    // L2 (the brief's break "paging leaks another owner's rows"): a cursor made from another owner's row selects only the caller's own
    // rows older than that point.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_CursorFromAnotherOwnersRow_OnlyTheCallersOwnRows()
    {
        var (mine, me) = await SignedInAsync("l-idor");
        var (theirs, other) = await SignedInAsync("l-idor-o");
        var now = _factory.Time.GetUtcNow();
        var old = await AddMessageAsync(me, other, "mine, old", at: now.AddMinutes(-5));
        await AddMessageAsync(other, me, "theirs, older", at: now.AddMinutes(-10));
        await AddMessageAsync(other, me, "theirs, the anchor", at: now);
        var anchor = (await PageAsync(theirs)).Items.First();

        var page = await PageAsync(mine, cursor: $"{anchor.CreatedOn.UtcTicks}.{anchor.Id:N}");

        page.Items.Select(n => n.Id).Should().Equal(old);
        page.NextCursor.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("nonsense")]
    [InlineData("123")]
    [InlineData("-5.0123456789abcdef0123456789abcdef")]
    [InlineData("99999999999999999999.0123456789abcdef0123456789abcdef")]
    [InlineData("638000000000000000.not-a-guid")]
    public async Task List_BadCursor_400(string cursor)
    {
        var (mine, _) = await SignedInAsync("l-bad");

        var response = await mine.GetAsync($"/api/notifications?cursor={Uri.EscapeDataString(cursor)}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Notification.InvalidCursor");
    }

    // ---- C: the card ----

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Card_MemberSince_TheYearOnly_LegacyDateElseCreated(bool legacy)
    {
        var world = await WorldAsync();
        if (legacy)
        {
            await _factory.SaveAsync(db =>
            {
                var profile = db.UserProfiles.Single(p => p.Id == world.Owner.Id);
                var extras = new ProfileExtras(null, null, null, new DateTimeOffset(2009, 3, 4, 23, 30, 0, TimeSpan.Zero));
                profile.Update(profile.ToValues() with { Extras = extras }).IsSuccess.Should().BeTrue();
            }, Ct);
        }

        var body = await world.Member.Client.GetStringAsync($"/api/users/{world.Owner.Id}/card", Ct);
        var card = JsonSerializer.Deserialize<PersonCardDto>(body, JsonOptions)!;

        card.MemberSince.Should().Be(legacy ? 2009 : ApiFactory.StartTime.Year);
        body.Should().NotContain("2009-").And.NotContain("03-04").And.NotContain($"{ApiFactory.StartTime.Year}-").And.NotContain("T23:30");
    }

    // R-S2: the card offers "Send message" exactly when the message endpoint would accept one, across the recipient's states.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("accepting", true)]
    [InlineData("blocked", false)]
    [InlineData("self", false)]
    [InlineData(nameof(UnableToAct.Banned), false)]
    [InlineData(nameof(UnableToAct.Disabled), false)]
    [InlineData(nameof(UnableToAct.Unconfirmed), false)]
    [InlineData(nameof(UnableToAct.Locked), false)]
    [InlineData(nameof(UnableToAct.AwaitingTakeover), false)]
    public async Task Card_CanMessage_IsExactlyWhetherAMessageIsAccepted(string state, bool accepted)
    {
        var (admin, adminId) = await SignedInAsync("c-can", [Roles.Admin]);
        var (person, personId) = await SignedInAsync("c-can-p");
        var target = state == "self" ? adminId : personId;
        if (state == "blocked")
        {
            (await person.PutProfileAsync("/api/account/profile", new { firstName = "Test", familyName = "Person", allowInAppMessages = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else if (Enum.TryParse<UnableToAct>(state, out var unable))
        {
            await _factory.MakeUnableToActAsync(personId, unable);
        }

        var card = (await admin.GetFromJsonAsync<PersonCardDto>($"/api/users/{target}/card", JsonOptions, Ct))!;
        var post = await SendAsync(admin, target, "Hello");

        card.CanMessage.Should().Be(accepted);
        (post.StatusCode == HttpStatusCode.NoContent).Should().Be(card.CanMessage);
    }

    // ---- MOB1: the stream of a paired device (bearer token) ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_Opens_AndGetsTheOwnersEvents()
    {
        var (browser, me) = await SignedInAsync("d-open");
        var (sender, _) = await SignedInAsync("d-open-sender", [Roles.Admin]);
        var device = await _factory.PairAsync(browser, "Phone", Ct);
        await using var stream = await OpenStreamAsync(device.Client);
        (await stream.NextAsync()).Should().Be(("count", """{"total":0,"messages":0,"cases":0}"""));

        (await SendAsync(sender, me, "to the phone")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await stream.UntilAsync("count")).Should().StartWith(("notification", $$"""{"id":"{{(await ListAsync(browser)).Single().Id}}","kind":"Message"}"""));
        stream.Raw.Should().NotContain("to the phone");
    }

    // The phone and the browser of one account both keep their stream (the code does not replace a stream of another kind).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_PhoneAndBrowser_BothKeepTheirStream()
    {
        var (browser, me) = await SignedInAsync("d-both");
        var (sender, _) = await SignedInAsync("d-both-sender", [Roles.Admin]);
        var device = await _factory.PairAsync(browser, "Phone", Ct);
        await using var browserStream = await OpenStreamAsync(browser);
        await using var phoneStream = await OpenStreamAsync(device.Client);
        await browserStream.NextAsync();
        await phoneStream.NextAsync();

        (await SendAsync(sender, me, "to both")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        Broadcaster.StreamCount(me).Should().Be(2);
        (await browserStream.UntilAsync("count")).Should().Contain(e => e.Event == "notification");
        (await phoneStream.UntilAsync("count")).Should().Contain(e => e.Event == "notification");
    }

    // A phone on a flaky link opens again and again while the server still holds the old ones: one stream per device, so the browser's
    // is never pushed out (five of the phone's would have evicted it).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_PhoneReopensTenTimes_KeepsTheBrowsersStream()
    {
        var (browser, me) = await SignedInAsync("d-reopen");
        var (sender, _) = await SignedInAsync("d-reopen-sender", [Roles.Admin]);
        var device = await _factory.PairAsync(browser, "Flaky phone", Ct);
        await using var browserStream = await OpenStreamAsync(browser);
        await browserStream.NextAsync();
        var phoneStreams = new List<EventStream>();
        try
        {
            for (var i = 0; i < 10; i++)
            {
                phoneStreams.Add(await OpenStreamAsync(device.Client));
                await phoneStreams[^1].NextAsync();
            }

            Broadcaster.StreamCount(me).Should().Be(2, "the browser's and the phone's latest");
            for (var i = 0; i < 9; i++)
            {
                (await phoneStreams[i].ReadToEndAsync(advance: null)).Should().Equal([("replaced", "{}")]);
            }

            (await SendAsync(sender, me, "still there")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await browserStream.UntilAsync("count")).Should().Contain(e => e.Event == "notification");
            (await phoneStreams[^1].UntilAsync("count")).Should().Contain(e => e.Event == "notification");
        }
        finally
        {
            foreach (var stream in phoneStreams)
            {
                await stream.DisposeAsync();
            }
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_TwoDevices_KeepBoth()
    {
        var (browser, me) = await SignedInAsync("d-two");
        var first = await _factory.PairAsync(browser, "First", Ct);
        var second = await _factory.PairAsync(browser, "Second", Ct);
        await using var a = await OpenStreamAsync(first.Client);
        await using var b = await OpenStreamAsync(second.Client);
        await a.NextAsync();
        await b.NextAsync();

        Broadcaster.StreamCount(me).Should().Be(2);
        (await a.NextAdvancingAsync(Heartbeat)).Should().Be(("comment", ": ping"));
        (await b.NextAdvancingAsync(Heartbeat)).Should().Be(("comment", ": ping"));
    }

    // The required test of the import owner: an account blocked after pairing loses its open device stream within one heartbeat, and is
    // refused a new one.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task DeviceStream_AccountBlockedAfterPairing_EndsWithinAHeartbeat(UnableToAct state)
    {
        var (browser, me) = await SignedInAsync("d-ban");
        var device = await _factory.PairAsync(browser, "Blocked phone", Ct);
        await using var stream = await OpenStreamAsync(device.Client);
        await stream.NextAsync();

        await _factory.MakeUnableToActAsync(me, state);
        await AddMessageAsync(me, me, "after the change");
        var rest = await stream.ReadToEndAsync(advance: Heartbeat);

        rest.Should().NotContain(e => e.Event == "notification" || e.Event == "count");
        await WaitForAsync(() => Broadcaster.StreamCount(me) == 0);
        (await device.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, StreamPath), HttpCompletionOption.ResponseHeadersRead, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Removing the device ends its stream at once; the browser's stream is not touched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_DeviceRemoved_EndsAtOnce_BrowserStreamStays()
    {
        var (browser, me) = await SignedInAsync("d-remove");
        var device = await _factory.PairAsync(browser, "Removed phone", Ct);
        await using var browserStream = await OpenStreamAsync(browser);
        await using var phoneStream = await OpenStreamAsync(device.Client);
        await browserStream.NextAsync();
        await phoneStream.NextAsync();

        (await browser.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await phoneStream.ReadToEndAsync(advance: null);
        Broadcaster.StreamCount(me).Should().Be(1);
        (await browserStream.NextAdvancingAsync(Heartbeat)).Should().Be(("comment", ": ping"));
    }

    // MOB2: the app's own "unpair" (DELETE /api/devices/self) ends the stream of that device at once, from the device's own token; the browser's stream stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_UnpairedByTheDeviceItself_EndsAtOnce_BrowserStreamStays()
    {
        var (browser, me) = await SignedInAsync("d-unpair");
        var device = await _factory.PairAsync(browser, "Unpaired phone", Ct);
        await using var browserStream = await OpenStreamAsync(browser);
        await using var phoneStream = await OpenStreamAsync(device.Client);
        await browserStream.NextAsync();
        await phoneStream.NextAsync();

        (await device.Client.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await phoneStream.ReadToEndAsync(advance: null);
        Broadcaster.StreamCount(me).Should().Be(1);
        (await browserStream.NextAdvancingAsync(Heartbeat)).Should().Be(("comment", ": ping"));
    }

    // The browser's sign-out ends the browser's streams, not the phone's; a rotated security stamp (a new password) ends the browser's
    // stream at the next heartbeat but not the phone's.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeviceStream_BrowserSignOutAndNewPassword_DoNotEndTheDevicesStream()
    {
        var (browser, me) = await SignedInAsync("d-session");
        var device = await _factory.PairAsync(browser, "Phone", Ct);
        await using var browserStream = await OpenStreamAsync(browser);
        await using var phoneStream = await OpenStreamAsync(device.Client);
        await browserStream.NextAsync();
        await phoneStream.NextAsync();

        (await browser.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == me).SecurityStamp = Guid.NewGuid().ToString(), Ct);

        await browserStream.ReadToEndAsync(advance: null);
        Broadcaster.StreamCount(me).Should().Be(1);
        (await phoneStream.NextAdvancingAsync(Heartbeat)).Should().Be(("comment", ": ping"));
    }

    // ---- helpers ----

    private const string StreamPath = "/api/notifications/stream";

    private NotificationBroadcaster Broadcaster => _factory.Services.GetRequiredService<NotificationBroadcaster>();

    private sealed record Created(Guid Id, int Version);

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record World(Guid Community, Guid Group, Person Owner, Person Member);

    private async Task<World> WorldAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "N1b");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, ownerId) = await SignedInAsync("w-owner");
        var (member, memberId) = await SignedInAsync("w-member");
        await _factory.AddMembershipAsync(community.Id, ownerId, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, memberId, CommunityRole.Member, Ct);
        return new World(community.Id, group.Id, new Person(owner, ownerId), new Person(member, memberId));
    }

    private async Task<(HttpClient Client, Guid Id)> SignedInAsync(string prefix, string[]? roles = null)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles ?? []);
        return (client, account.Id);
    }

    // Written past the handlers, but through the host's context, so the save hook signals it like any other row.
    private async Task<Guid> AddMessageAsync(Guid ownerId, Guid senderId, string text, DateTimeOffset? at = null)
    {
        var row = Notification.Message(Guid.CreateVersion7(), ownerId, senderId, text, null, at ?? _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.Notifications.Add(row), Ct);
        return row.Id;
    }

    private Task<EventStream> OpenStreamAsync(HttpClient client, string query = "") => EventStream.OpenAsync(client, _factory, query);

    private async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, Ct);
        }

        condition().Should().BeTrue();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, Guid recipient, string text) =>
        client.PostAsJsonAsync($"/api/users/{recipient}/messages", new { text }, Ct);

    private static async Task<IReadOnlyList<NotificationDto>> ListAsync(HttpClient client) => (await PageAsync(client)).Items;

    private static async Task<NotificationPageDto> PageAsync(HttpClient client, string? cursor = null) =>
        (await client.GetFromJsonAsync<NotificationPageDto>(
            cursor is null ? "/api/notifications" : $"/api/notifications?cursor={Uri.EscapeDataString(cursor)}", JsonOptions, Ct))!;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    // A reader of one server-sent-event response: events as (name, data), comments as ("comment", line).
    private sealed class EventStream(HttpResponseMessage response, StreamReader reader, ApiFactory clock) : IAsyncDisposable
    {
        private readonly StringBuilder _raw = new();

        public HttpResponseMessage Response => response;

        public string Raw => _raw.ToString();

        public static async Task<EventStream> OpenAsync(HttpClient client, ApiFactory clock, string query = "")
        {
            var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, StreamPath + query), HttpCompletionOption.ResponseHeadersRead, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return new EventStream(response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)), clock);
        }

        public async Task<(string Event, string Data)?> NextAsync(TimeSpan? timeout = null)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
            return await ReadEventAsync(cts.Token);
        }

        // Events up to and including the first of the given name.
        public async Task<List<(string Event, string Data)>> UntilAsync(string name)
        {
            var events = new List<(string Event, string Data)>();
            while (true)
            {
                var next = await NextAsync();
                next.Should().NotBeNull("the stream ended before a '{0}' event", name);
                events.Add(next!.Value);
                if (next.Value.Event == name)
                {
                    return events;
                }
            }
        }

        // The fake clock moves on in steps until the next event arrives (the server may not have armed its heartbeat yet).
        public async Task<(string Event, string Data)?> NextAdvancingAsync(TimeSpan step)
        {
            var pending = NextAsync(TimeSpan.FromSeconds(30));
            for (var i = 0; i < 100 && !pending.IsCompleted; i++)
            {
                clock.Time.Advance(step);
                await Task.WhenAny(pending, Task.Delay(100, Ct));
            }

            return await pending;
        }

        // Reads until the server ends the response; advance: moves the fake clock in steps meanwhile.
        public async Task<List<(string Event, string Data)>> ReadToEndAsync(TimeSpan? advance)
        {
            var events = new List<(string Event, string Data)>();
            while (true)
            {
                var next = advance is { } step ? await NextAdvancingAsync(step) : await NextAsync();
                if (next is null)
                {
                    return events;
                }

                events.Add(next.Value);
            }
        }

        public ValueTask DisposeAsync()
        {
            reader.Dispose();
            response.Dispose();
            return ValueTask.CompletedTask;
        }

        private async Task<(string Event, string Data)?> ReadEventAsync(CancellationToken ct)
        {
            string? name = null;
            var data = new StringBuilder();
            while (true)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line is null)
                {
                    return null;
                }

                _raw.Append(line).Append('\n');
                if (line.Length == 0)
                {
                    if (name is not null || data.Length > 0)
                    {
                        return (name ?? "message", data.ToString());
                    }

                    continue;
                }

                if (line.StartsWith(':'))
                {
                    return ("comment", line);
                }

                if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    name = line["event: ".Length..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data.Append(line["data: ".Length..]);
                }
            }
        }
    }
}

public sealed class SqliteNotificationStreamTests(SqliteApiFactory factory) : NotificationStreamTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresNotificationStreamTests(PostgresApiFactory factory) : NotificationStreamTests(factory), IClassFixture<PostgresApiFactory>;

// S4 (fix round): opening a stream is limited per account (429), and the server holds at most so many streams across accounts (503,
// the bell stays on its poll). A host of its own with small limits.
public sealed class NotificationStreamLimitTests(NotificationStreamLimitTests.LimitedApiFactory factory) : IClassFixture<NotificationStreamLimitTests.LimitedApiFactory>
{
    private const int Opens = 3;
    private const int Ceiling = 2;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private NotificationBroadcaster Broadcaster => factory.Services.GetRequiredService<NotificationBroadcaster>();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Open_MoreThanTheLimitByOneAccount_429ForThatAccountOnly()
    {
        factory.SkipIfUnavailable();
        await WaitForNoStreamsAsync();
        var (client, _) = await factory.SignedInClientAsync("sl-open", Ct);
        var (other, _) = await factory.SignedInClientAsync("sl-other", Ct);
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Opens; i++)
        {
            using var response = await OpenAsync(client);
            answers.Add(response.StatusCode);
        }

        var theirs = await OpenAsync(other);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.OK, Opens), HttpStatusCode.TooManyRequests]);
        theirs.StatusCode.Should().Be(HttpStatusCode.OK, "another account has a budget of its own");
        theirs.Dispose();
        await WaitForNoStreamsAsync();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Open_BeyondTheCeilingAcrossAccounts_503StreamsFull_ThenFreeAgain()
    {
        factory.SkipIfUnavailable();
        await WaitForNoStreamsAsync();
        var (a, _) = await factory.SignedInClientAsync("sl-a", Ct);
        var (b, _) = await factory.SignedInClientAsync("sl-b", Ct);
        var (c, _) = await factory.SignedInClientAsync("sl-c", Ct);
        var first = await OpenAsync(a);
        using var second = await OpenAsync(b);

        using var refused = await OpenAsync(c);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Notification.StreamsFull");
        first.Dispose();
        for (var i = 0; i < 200 && Broadcaster.TotalStreams >= Ceiling; i++)
        {
            await Task.Delay(25, Ct);
        }

        using var later = await OpenAsync(c);
        later.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static Task<HttpResponseMessage> OpenAsync(HttpClient client) =>
        client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/notifications/stream"), HttpCompletionOption.ResponseHeadersRead, Ct);

    private async Task WaitForNoStreamsAsync()
    {
        for (var i = 0; i < 200 && Broadcaster.TotalStreams > 0; i++)
        {
            await Task.Delay(25, Ct);
        }

        Broadcaster.TotalStreams.Should().Be(0);
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            StreamOpenPermits = Opens;
            MaxNotificationStreams = Ceiling;
        }
    }
}
