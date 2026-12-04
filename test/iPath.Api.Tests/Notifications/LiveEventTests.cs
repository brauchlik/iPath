using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Tests.Cases;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Live;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Notifications;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace iPath.Api.Tests.Notifications;

// LIVE1: the content-free live events and who receives them. The streams are read at the broadcaster (what the stream endpoint
// would write), each test with its own accounts and subscriptions; the wire format is in NotificationStreamTests.
public abstract class LiveEventTests(ApiFactory factory) : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);
    private readonly List<NotificationSubscription> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var subscription in _open)
        {
            subscription.Dispose();
        }
    }

    private NotificationBroadcaster Broadcaster => _factory.Services.GetRequiredService<NotificationBroadcaster>();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FirstPublication_Recipients_MembersOnly_NeverTheAuthorOrOutsiders()
    {
        var world = await WorldAsync();
        var author = world.Author;
        var streams = Watch(world.Member, author, world.Outsider, world.Banned, world.OtherGroup, world.Admin);

        var caseId = await PublishNewCaseAsync(author, world.Group);

        (await DrainAsync(streams[world.Member.Id])).Should().ContainSingle().Which.Should().Be(new LiveSignal(LiveSignal.CasePosted, world.Group, caseId));
        foreach (var other in new[] { author, world.Outsider, world.Banned, world.OtherGroup, world.Admin })
        {
            (await DrainAsync(streams[other.Id])).Should().BeEmpty($"{other.Name} must not be told");
        }
    }

    // Someone else's publication (not reachable through the handlers today: only a draft's owner publishes it) never tells the owner.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CasePosted_PublishedBySomeoneElse_TheCaseOwnerGetsNothing()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var streams = Watch(world.Member, world.Author);
        var raised = LiveEvent.CasePosted(world.Group, caseId, world.Other.Id, _factory.Time.GetUtcNow());

        await _factory.WithDbContextAsync(async db => await Dispatcher.DispatchAsync(db, [raised], Ct));

        (await DrainAsync(streams[world.Author.Id])).Should().BeEmpty("the owner knows their case");
        (await DrainAsync(streams[world.Member.Id])).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryPayload_CarriesIdsOnly()
    {
        var world = await WorldAsync();
        var streams = Watch(world.Member);
        var caseId = await PublishNewCaseAsync(world.Author, world.Group, "Marker title c0ffee");
        await PostCommentAsync(world.Author, caseId, "Marker text c0ffee");
        await VisitAsync(world.Member, caseId);

        var signals = await DrainAsync(streams[world.Member.Id]);

        signals.Select(s => s.Name).Should().Equal(LiveSignal.CasePosted, LiveSignal.CommentPosted, LiveSignal.CaseVisited);
        signals.Select(s => string.Join(",", s.Payload().Keys.Order())).Should().Equal("caseId,groupId", "caseId,groupId", "caseId");
        JsonSerializer.Serialize(signals.Select(s => s.Payload()), JsonSerializerOptions.Web).Should().NotContain("c0ffee");
        new LiveSignal(LiveSignal.CountsReset, null, null).Payload().Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SecondPublication_UnpublishDraftAndTrash_RaiseNothing()
    {
        var world = await WorldAsync();
        var created = await world.Author.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = "Quiet case" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        var streams = Watch(world.Member);
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("a draft is nobody's");

        var published = await world.Author.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version = draft.Version }, Ct);
        published.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DrainAsync(streams[world.Member.Id])).Should().ContainSingle();

        var unpublished = await world.Author.Client.PostAsync($"/api/cases/{draft.Id}/unpublish", null, Ct);
        unpublished.StatusCode.Should().Be(HttpStatusCode.OK);
        var version = (await unpublished.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!.Version;
        (await world.Author.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("unpublish and a later publication are not a new case");

        var another = await world.Author.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = "Trashed draft" }, Ct);
        var trashed = (await another.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await world.Author.Client.DeleteAsync($"/api/cases/{trashed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("a discarded draft goes to the trash and is nobody's");
    }

    // UPLOAD2: files stored in or removed from a case tell everyone who sees the case, the actor's own stream included (a browser upload raises it for the uploader's other tabs and sessions, an upload
    // from another program for the owner's page); a draft only its owner; nobody who cannot see the case. Ids only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseFilesChanged_UploadAndRemoval_TellEveryoneWhoSeesTheCase_TheActorsStreamToo_NeverOutsiders()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var streams = Watch(world.Author, world.Member, world.Outsider, world.OtherGroup);

        var upload = await CaseEntryTests.UploadAsync(world.Author.Client, caseId, ImagePng(), "files.png");
        upload.StatusCode.Should().Be(HttpStatusCode.Created, await upload.Content.ReadAsStringAsync(Ct));
        var image = (await upload.Content.ReadFromJsonAsync<ImageBody>(JsonOptions, Ct))!;

        var expected = new LiveSignal(LiveSignal.CaseFilesChanged, world.Group, caseId);
        (await DrainAsync(streams[world.Author.Id])).Should().ContainSingle().Which.Should().Be(expected, "the uploader's own stream is told too");
        var seen = await DrainAsync(streams[world.Member.Id]);
        seen.Should().ContainSingle().Which.Should().Be(expected);
        seen[0].Payload().Keys.Order().Should().Equal("caseId", "groupId");
        (await DrainAsync(streams[world.Outsider.Id])).Should().BeEmpty();
        (await DrainAsync(streams[world.OtherGroup.Id])).Should().BeEmpty();

        (await world.Author.Client.DeleteAsync($"/api/cases/{caseId}/images/{image.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DrainAsync(streams[world.Author.Id])).Should().ContainSingle().Which.Should().Be(expected);
        (await DrainAsync(streams[world.Member.Id])).Should().ContainSingle().Which.Should().Be(expected);

        var created = await world.Author.Client.PostAsJsonAsync($"/api/groups/{world.Group}/cases", new { title = "A draft with files" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await DrainAsync(streams[world.Author.Id])).Should().BeEmpty();
        (await CaseEntryTests.UploadAsync(world.Author.Client, draft.Id, ImagePng(), "draft.png")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await DrainAsync(streams[world.Author.Id])).Should().ContainSingle().Which.Should().Be(new LiveSignal(LiveSignal.CaseFilesChanged, world.Group, draft.Id), "the owner of a draft is told");
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("a draft is nobody else's");
    }

    // UPLOAD2: many file events for one case while one is queued are one delivery (a wizard upload of 40 photos must not be 40 recipient computations on the queue that comments also wait in);
    // another case is not merged into it, and a later event after the queue has run is delivered again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseFilesChanged_ManyEventsForOneCase_AreCoalesced_OtherCasesAndLaterEventsStayDistinct()
    {
        var world = await WorldAsync();
        var one = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var two = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var streams = Watch(world.Member);
        var now = _factory.Time.GetUtcNow();

        Dispatcher.Enqueue([.. Enumerable.Repeat(LiveEvent.CaseFilesChanged(world.Group, one, now), 40), LiveEvent.CaseFilesChanged(world.Group, two, now)]);
        var first = await DrainAsync(streams[world.Member.Id]);

        first.Where(x => x.CaseId == one).Should().ContainSingle("forty events for one case are one delivery");
        first.Where(x => x.CaseId == two).Should().ContainSingle("another case is not merged away");

        for (var i = 0; i < 30; i++)
        {
            Dispatcher.Enqueue([LiveEvent.CaseFilesChanged(world.Group, one, now)]);
        }

        var burst = await DrainAsync(streams[world.Member.Id]);
        burst.Should().NotBeEmpty("an event after the queue ran is delivered");
        burst.Count.Should().BeLessThan(10, "thirty calls while the queue is busy are a few deliveries, not thirty");
    }

    private sealed record ImageBody(Guid Id);

    private static byte[] ImagePng() => TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 32, 24);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_Recipients_ThoseWhoSeeTheCase_NeverTheAuthor()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var streams = Watch(world.Member, world.Author, world.Outsider, world.Banned, world.OtherGroup, world.Admin);

        await PostCommentAsync(world.Member, caseId, "An opinion");

        var expected = new LiveSignal(LiveSignal.CommentPosted, world.Group, caseId);
        (await DrainAsync(streams[world.Author.Id])).Should().ContainSingle().Which.Should().Be(expected);
        foreach (var other in new[] { world.Member, world.Outsider, world.Banned, world.OtherGroup, world.Admin })
        {
            (await DrainAsync(streams[other.Id])).Should().BeEmpty($"{other.Name} must not be told");
        }
    }

    // A blind comment reaches only those it is visible to at that moment: before the recipient has a locked opinion of their own there is no
    // event (so the arrival reveals nothing), after it there is.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_InABlindCase_GoesOnlyToThoseWhoMaySeeIt()
    {
        var world = await WorldAsync();
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == world.Community).SetCommentGraceMinutes(0, _factory.Time.GetUtcNow()), Ct);
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var streams = Watch(world.Member, world.Author, world.Other);

        await PostCommentAsync(world.Author, caseId, "First opinion");
        foreach (var person in new[] { world.Member, world.Other, world.Author })
        {
            (await DrainAsync(streams[person.Id])).Should().BeEmpty($"{person.Name} has no locked opinion yet, and the author is never told");
        }

        await PostCommentAsync(world.Member, caseId, "Second opinion");

        (await DrainAsync(streams[world.Author.Id])).Should().ContainSingle("the author has a locked opinion, so the member's is visible to them");
        (await DrainAsync(streams[world.Other.Id])).Should().BeEmpty("this member has not given an opinion yet");
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RowsWrittenPastTheHandlers_Imports_RaiseNothing()
    {
        var world = await WorldAsync();
        var streams = Watch(world.Member, world.Author);

        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        await _factory.AddCommentAsync(caseId, world.Member.Id, "Imported opinion", _factory.Time.GetUtcNow(), Ct);

        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty();
        (await DrainAsync(streams[world.Author.Id])).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FailedSave_And_UncommittedTransaction_RaiseNothing()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var existing = await _factory.AddCommentAsync(caseId, world.Author.Id, "Taken id", _factory.Time.GetUtcNow(), Ct);
        var streams = Watch(world.Member);
        var now = _factory.Time.GetUtcNow();

        var failed = async () => await _factory.WithDbContextAsync(async db =>
        {
            db.RaiseLive(LiveEvent.CasePosted(world.Group, caseId, world.Author.Id, now));
            db.Comments.Add(iPath.Domain.Cases.Comment.Post(existing.Id, caseId, null, world.Author.Id, "Same id", now, TimeSpan.Zero).Value);
            await db.SaveChangesAsync(Ct);
            return 0;
        });
        await failed.Should().ThrowAsync<DbUpdateException>();
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("the change did not commit");

        await _factory.WithDbContextAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            db.RaiseLive(LiveEvent.CasePosted(world.Group, caseId, world.Author.Id, now));
            await db.SaveChangesAsync(Ct);
            (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty("inside someone else's transaction nothing is committed yet");
            await transaction.RollbackAsync(Ct);
            return 0;
        });
        (await DrainAsync(streams[world.Member.Id])).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Dispatcher_NoOpenStream_DoesNotTouchTheDatabase()
    {
        var broadcaster = new NotificationBroadcaster();
        var dispatcher = new LiveEventDispatcher(broadcaster, Substitute.For<IServiceScopeFactory>(), NullLogger<LiveEventDispatcher>.Instance);
        var db = Substitute.For<IAppDbContext>();
        var now = DateTimeOffset.UnixEpoch;
        var author = Guid.NewGuid();

        await dispatcher.DispatchAsync(db, [LiveEvent.CasePosted(Guid.NewGuid(), Guid.NewGuid(), author, now), LiveEvent.CountsReset(Guid.NewGuid(), now)], Ct);
        using (broadcaster.Subscribe(author, 10))
        {
            await dispatcher.DispatchAsync(db, [LiveEvent.CommentPosted(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), author, now)], Ct);
        }

        db.ReceivedCalls().Should().BeEmpty("only users with an open stream are looked at, and the author never");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CountsReset_MembershipChange_OnlyTheAffectedUserWithAStream()
    {
        var world = await WorldAsync();
        var (admin, _) = await _factory.SignedInClientAsync("live-sysadmin", Ct, [Roles.Admin]);
        var joiner = await NewPersonAsync("live-joiner");
        var bystander = await NewPersonAsync("live-bystander");
        var streams = Watch(joiner, bystander);

        (await admin.PostAsJsonAsync($"/api/communities/{world.Community}/members", new { userId = joiner.Id }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await DrainAsync(streams[joiner.Id])).Should().ContainSingle().Which.Should().Be(new LiveSignal(LiveSignal.CountsReset, null, null));
        (await DrainAsync(streams[bystander.Id])).Should().BeEmpty();

        streams.Values.Single(s => s.OwnerId == joiner.Id).Dispose();
        Broadcaster.StreamCount(joiner.Id).Should().Be(0);
        (await admin.DeleteAsync($"/api/communities/{world.Community}/members/{joiner.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DrainAsync(streams[bystander.Id])).Should().BeEmpty("a user without a stream is not told, and nobody else is");

        var again = Watch(joiner);
        await _factory.AddMembershipAsync(world.Community, joiner.Id, CommunityRole.Member, Ct);
        (await DrainAsync(again[joiner.Id])).Should().BeEmpty("a row written past the handlers raises nothing");
        (await admin.PutAsJsonAsync($"/api/communities/{world.Community}/members/{joiner.Id}/role", new { role = "Admin" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DrainAsync(again[joiner.Id])).Should().ContainSingle().Which.Name.Should().Be(LiveSignal.CountsReset);
    }

    // LIVE2: a new group that takes its members from the community has members without a membership row; those who have a stream open are told
    // (the same counts-reset, no group in it). A group of its own has no members yet, so nobody is told. Outsiders and people banned from the community
    // never are (a brand-new group has no group rows yet, so the community ban is the only ban that can matter for it).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Inherit", true)]
    [InlineData("InheritDelta", true)]
    [InlineData("Own", false)]
    public async Task CountsReset_NewGroup_OnlyTheCommunityMembersWithAStream_AndNotForAGroupOfItsOwn(string mode, bool told)
    {
        var world = await WorldAsync();
        var (admin, _) = await _factory.SignedInClientAsync("live-sysadmin", Ct, [Roles.Admin]);
        var communityBanned = await NewPersonAsync("live-communityban");
        await _factory.AddMembershipAsync(world.Community, communityBanned.Id, CommunityRole.Banned, Ct);
        var streams = Watch(world.Member, world.Outsider, world.OtherGroup, communityBanned);

        var created = await admin.PostAsJsonAsync($"/api/communities/{world.Community}/groups", new { name = $"Live2 new {mode}", membershipMode = mode }, Ct);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var member = await DrainAsync(streams[world.Member.Id]);
        if (told)
        {
            member.Should().ContainSingle().Which.Should().Be(new LiveSignal(LiveSignal.CountsReset, null, null));
        }
        else
        {
            member.Should().BeEmpty();
        }

        (await DrainAsync(streams[world.Outsider.Id])).Should().BeEmpty("not a member of the community");
        (await DrainAsync(streams[world.OtherGroup.Id])).Should().BeEmpty("a member of another community");
        (await DrainAsync(streams[communityBanned.Id])).Should().BeEmpty("banned from the community");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseVisited_GoesToTheVisitorsOwnStreamsOnly()
    {
        var world = await WorldAsync();
        var caseId = (await _factory.CreateCaseAsync(world.Group, world.Author.Id, CaseState.Published, Ct)).Id;
        var streams = Watch(world.Member, world.Author);

        await VisitAsync(world.Member, caseId);

        (await DrainAsync(streams[world.Member.Id])).Should().ContainSingle().Which.Should().Be(new LiveSignal(LiveSignal.CaseVisited, null, caseId));
        (await DrainAsync(streams[world.Author.Id])).Should().BeEmpty();
    }

    // The counts a live event makes the client refetch: the group's row of "my groups" (same filter) and the two sidebar badges, and
    // nothing for a group the caller does not see.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCounts_Member_AgreeWithTheGroupsRow_OutsiderGets404()
    {
        var world = await WorldAsync();
        await PublishNewCaseAsync(world.Author, world.Group);
        await PublishNewCaseAsync(world.Author, world.Group);

        var counts = (await world.Member.Client.GetFromJsonAsync<GroupCountsBody>($"/api/groups/{world.Group}/counts", JsonOptions, Ct))!;

        var row = (await world.Member.Client.GetFromJsonAsync<List<GroupRowBody>>("/api/groups", JsonOptions, Ct))!.Single(g => g.Id == world.Group);
        counts.UnreadCount.Should().Be(2).And.Be(row.UnreadCount);
        counts.TotalCount.Should().Be(2).And.Be(row.TotalCount);
        counts.Totals.NewCases.Should().Be(2);
        (await world.Outsider.Client.GetAsync($"/api/groups/{world.Group}/counts", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await world.Banned.Client.GetAsync($"/api/groups/{world.Group}/counts", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Subscription_ManyUnreadLiveSignals_DropTheOldestAndAskForAReset()
    {
        var broadcaster = new NotificationBroadcaster();
        var owner = Guid.NewGuid();
        using var subscription = broadcaster.Subscribe(owner, 10)!;

        for (var i = 0; i <= NotificationBroadcaster.LiveBufferSize; i++)
        {
            broadcaster.PublishLive(owner, new LiveSignal(LiveSignal.CasePosted, Guid.NewGuid(), Guid.NewGuid()));
        }

        subscription.TakeOverflow().Should().BeTrue();
        subscription.TakeOverflow().Should().BeFalse();
        subscription.Live.Count.Should().Be(NotificationBroadcaster.LiveBufferSize);
    }

    // ---- helpers ----

    private sealed record Created(Guid Id, int Version);

    private sealed record GroupCountsBody(Guid GroupId, int UnreadCount, int TotalCount, TotalsBody Totals);

    private sealed record TotalsBody(int NewCases, int NewComments);

    private sealed record GroupRowBody(Guid Id, int UnreadCount, int TotalCount);

    private sealed record Person(HttpClient Client, Guid Id, string Name);

    private sealed record World(Guid Community, Guid Group, Person Author, Person Member, Person Other, Person Outsider, Person Banned, Person OtherGroup, Person Admin);

    private async Task<World> WorldAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Live1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var elsewhere = await _factory.CreateCommunityAsync(Ct, "Live1 other");
        await _factory.CreateGroupAsync(elsewhere.Id, GroupMembershipMode.Inherit, Ct);
        var author = await NewPersonAsync("live-author");
        var member = await NewPersonAsync("live-member");
        var other = await NewPersonAsync("live-other");
        var outsider = await NewPersonAsync("live-outsider");
        var banned = await NewPersonAsync("live-banned");
        var otherGroup = await NewPersonAsync("live-elsewhere");
        var admin = await NewPersonAsync("live-admin", [Roles.Admin]);
        foreach (var person in new[] { author, member, other, banned })
        {
            await _factory.AddMembershipAsync(community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await _factory.AddMembershipAsync(elsewhere.Id, otherGroup.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(group.Id, banned.Id, "Test ban", Ct);
        return new World(community.Id, group.Id, author, member, other, outsider, banned, otherGroup, admin);
    }

    private async Task<Person> NewPersonAsync(string prefix, string[]? roles = null)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles ?? []);
        return new Person(client, account.Id, prefix);
    }

    private Dictionary<Guid, NotificationSubscription> Watch(params Person[] people)
    {
        var streams = new Dictionary<Guid, NotificationSubscription>();
        foreach (var person in people)
        {
            var subscription = Broadcaster.Subscribe(person.Id, 1000) ?? throw new InvalidOperationException("No stream available.");
            _open.Add(subscription);
            streams[person.Id] = subscription;
        }

        return streams;
    }

    private LiveEventDispatcher Dispatcher => _factory.Services.GetRequiredService<LiveEventDispatcher>();

    // The dispatch runs after the response: wait for it, then read what reached the subscription.
    private async Task<List<LiveSignal>> DrainAsync(NotificationSubscription subscription)
    {
        await Dispatcher.IdleAsync();
        var signals = new List<LiveSignal>();
        while (subscription.Live.TryRead(out var signal))
        {
            signals.Add(signal);
        }

        return signals;
    }

    private static async Task<Guid> PublishNewCaseAsync(Person author, Guid group, string title = "Live case")
    {
        var created = await author.Client.PostAsJsonAsync($"/api/groups/{group}/cases", new { title }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<Created>(JsonOptions, Ct))!;
        (await author.Client.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version = draft.Version }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        return draft.Id;
    }

    private static async Task VisitAsync(Person person, Guid caseId) =>
        (await person.Client.PostAsync($"/api/cases/{caseId}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

    private async Task PostCommentAsync(Person author, Guid caseId, string text)
    {
        (await author.Client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: the comment is published (and the live signal raised) at the end of the grace time
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteLiveEventTests(SqliteApiFactory factory) : LiveEventTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresLiveEventTests(PostgresApiFactory factory) : LiveEventTests(factory), IClassFixture<PostgresApiFactory>;
