using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ImageMagick;
using iPath.Application.Rooms;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Rooms;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Rooms;

// CR1, driven from the rule tables in the CR1 report (project archive): C (create), J (join), I (invite), R (reads, the stream), S (roles), E (access that
// ends), T (timeouts), G (the room grant, guest isolation), K (comments), L (logs). Each test makes its own accounts and cases. The pure state
// machine is also tested without a host (RoomStoreTests).
public abstract class RoomTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(21);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- C: create ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_Anonymous_401()
    {
        using var anonymous = _factory.CreateBrowser();

        (await anonymous.PostAsJsonAsync("/api/rooms", new { caseId = Guid.NewGuid() }, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task Create_CallerCannotAct_403(UnableToAct state)
    {
        var scene = await SceneAsync();
        await _factory.MakeUnableToActAsync(scene.Owner.Id, state);

        (await scene.Owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = scene.CaseA.Id }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_CaseNotSeenNotPublishedOrMissing_IsOneAnswer()
    {
        var scene = await SceneAsync();
        var draft = await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Draft, Ct);
        var unpublished = await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Unpublished, Ct);
        var removed = await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Removed, Ct);

        var answers = new List<(HttpStatusCode Status, string? Code)>();
        foreach (var (client, caseId) in new[] { (scene.Outsider.Client, scene.CaseA.Id), (scene.Owner.Client, draft.Id), (scene.Owner.Client, unpublished.Id), (scene.Owner.Client, removed.Id), (scene.Owner.Client, Guid.NewGuid()) })
        {
            var response = await client.PostAsJsonAsync("/api/rooms", new { caseId }, Ct);
            answers.Add((response.StatusCode, await response.ProblemCodeAsync(Ct)));
        }

        answers.Should().OnlyContain(a => a.Status == HttpStatusCode.NotFound && a.Code == "Case.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_APublishedCaseTheCallerSees_201_TheCallerIsTheOwner()
    {
        var scene = await SceneAsync();

        var response = await scene.Member.Client.PostAsJsonAsync("/api/rooms", new { caseId = scene.CaseA.Id }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var joined = (await response.Content.ReadFromJsonAsync<Joined>(Json, Ct))!;
        joined.IsOwner.Should().BeTrue();
        (await SnapshotAsync(scene.Member.Client, joined.RoomId)).You.IsPresenter.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_BeyondTheRoomsOfOneUser_429()
    {
        var scene = await SceneAsync();
        await StartAsync(scene.Owner, scene.CaseA.Id);
        await StartAsync(scene.Owner, scene.CaseA.Id);

        var third = await scene.Owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = scene.CaseA.Id }, Ct);

        third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await third.ProblemCodeAsync(Ct)).Should().Be("Room.TooManyRooms");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Mine_ListsTheCallersOwnRoomsOnly_AndAGuestGets401()
    {
        var scene = await SceneAsync();
        var mine = await StartAsync(scene.Owner, scene.CaseA.Id);
        await StartAsync(scene.Member, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, mine);

        var rooms = (await scene.Owner.Client.GetFromJsonAsync<JsonElement>("/api/rooms/mine", Json, Ct)).EnumerateArray().ToList();

        rooms.Should().ContainSingle().Which.GetProperty("roomId").GetGuid().Should().Be(mine);
        (await guest.GetAsync("/api/rooms/mine", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // AUDIO1: no TURN server configured (this host): the snapshot offers no audio, and joining the audio is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Audio_NoTurnConfigured_TheSnapshotSaysUnavailable_AndJoinAndCredentialsAreRefused()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);

        (await SnapshotAsync(scene.Owner.Client, room)).AudioAvailable.Should().BeFalse();
        var join = await scene.Owner.Client.PostAsync($"/api/rooms/{room}/audio/join", null, Ct);
        join.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await join.ProblemCodeAsync(Ct)).Should().Be("Room.AudioUnavailable");
        (await scene.Owner.Client.PostAsync($"/api/rooms/{room}/audio/credentials", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ---- J: join, I: invite ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_UnknownClosedWrongOrMissingToken_IsTheSameAnswerForEveryone()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        var closed = await StartAsync(scene.Owner, scene.CaseA.Id);
        var closedToken = await InviteAsync(scene.Owner, closed);
        (await scene.Owner.Client.PostAsync($"/api/rooms/{closed}/leave", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var anonymous = _factory.CreateBrowser();

        var answers = new List<(HttpStatusCode, string?, string?)>();
        foreach (var (client, id, tokenSent) in new (HttpClient, Guid, string?)[]
        {
            (anonymous, Guid.NewGuid(), token),
            (anonymous, room, "wrong"),
            (anonymous, room, null),
            (anonymous, closed, closedToken),
            (scene.Member.Client, Guid.NewGuid(), token),
            (scene.Member.Client, room, "wrong"),
            (scene.Member.Client, room, null),
            (scene.Member.Client, closed, closedToken),
        })
        {
            var response = await client.PostAsJsonAsync($"/api/rooms/{id}/join", new { token = tokenSent }, Ct);
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            answers.Add((response.StatusCode, body.GetProperty("code").GetString(), body.GetProperty("detail").GetString()));
        }

        answers.Distinct().Should().ContainSingle().Which.Item1.Should().Be(HttpStatusCode.NotFound);
        answers[0].Item2.Should().Be("Room.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_AGuestWithTheToken_GetsAScopedHttpOnlyCookie_NotTheToken()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        using var guest = _factory.CreateBrowser();

        var response = await guest.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(RoomCookieName(room), StringComparison.Ordinal));
        cookie.Should().ContainEquivalentOf("httponly").And.ContainEquivalentOf("secure").And.ContainEquivalentOf("samesite=strict").And.Contain($"path=/api/rooms/{room}");
        cookie.Should().NotContainEquivalentOf("expires").And.NotContainEquivalentOf("max-age", "a session cookie");
        var secret = cookie[(RoomCookieName(room).Length + 1)..].Split(';')[0];
        secret.Should().NotBe(token);
        secret.Length.Should().BeGreaterThanOrEqualTo(43);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(secret).And.NotContain(token);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_AGuestReloading_IsTheSameMember()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        using var guest = _factory.CreateBrowser();
        var first = (await (await guest.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct)).Content.ReadFromJsonAsync<Joined>(Json, Ct))!;

        var second = (await (await guest.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct)).Content.ReadFromJsonAsync<Joined>(Json, Ct))!;

        second.MemberId.Should().Be(first.MemberId);
        (await SnapshotAsync(scene.Owner.Client, room)).Participants.Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_ASignedInUserWithTheToken_IsAMemberAndTheOwnerComesBackWithoutOne()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);

        var joined = await scene.Outsider.Client.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct);
        await scene.Owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct);
        var back = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/join", new { token = (string?)null }, Ct);

        joined.StatusCode.Should().Be(HttpStatusCode.OK);
        (await joined.Content.ReadFromJsonAsync<Joined>(Json, Ct))!.IsOwner.Should().BeFalse();
        back.StatusCode.Should().Be(HttpStatusCode.OK);
        (await back.Content.ReadFromJsonAsync<Joined>(Json, Ct))!.IsOwner.Should().BeTrue();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    public async Task Join_ASignedInCallerWhoCannotAct_403_NotTheRoom(UnableToAct state)
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        await _factory.MakeUnableToActAsync(scene.Outsider.Id, state);

        (await scene.Outsider.Client.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Invite_OnlyTheOwner_TheLinkCarriesTheTokenInTheFragment()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        await JoinAsync(scene.Member, room, token);
        var (guest, _) = await GuestAsync(scene, room);

        var asMember = await scene.Member.Client.PostAsync($"/api/rooms/{room}/invite", null, Ct);
        var asOutsider = await scene.Outsider.Client.PostAsync($"/api/rooms/{room}/invite", null, Ct);
        var asGuest = await guest.PostAsync($"/api/rooms/{room}/invite", null, Ct);
        var link = (await (await scene.Owner.Client.PostAsync($"/api/rooms/{room}/invite", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Json, Ct)).GetProperty("link").GetString()!;

        asMember.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await asMember.ProblemCodeAsync(Ct)).Should().Be("Room.NotOwner");
        asOutsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        asGuest.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        new Uri(link).Fragment.Should().StartWith($"#room={room}&token=");
        new Uri(link).Query.Should().BeEmpty("the token never reaches a server log");
        new Uri(link).AbsolutePath.Should().Be("/rooms/join");
    }

    // ---- G: the room grant, guest isolation ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_ReadsThePresentedCasesImagesAndTheCaseView_AndNothingElse()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var view = await guest.GetAsync($"/api/rooms/{room}/case-view", Ct);
        var original = await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct);
        var thumbnail = await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}/thumbnails/small", Ct);
        var otherCaseImage = await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageB.Id}", Ct);
        var otherCaseThumb = await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageB.Id}/thumbnails/small", Ct);

        view.StatusCode.Should().Be(HttpStatusCode.OK);
        (await view.Content.ReadFromJsonAsync<RoomCaseView>(Json, Ct))!.Title.Should().Be("Case A");
        original.StatusCode.Should().Be(HttpStatusCode.OK);
        thumbnail.StatusCode.Should().Be(HttpStatusCode.OK);
        otherCaseImage.StatusCode.Should().Be(HttpStatusCode.NotFound);
        otherCaseThumb.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherCaseImage.ProblemCodeAsync(Ct)).Should().Be("Room.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_EveryOtherEndpoint_401()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);
        var gets = new[]
        {
            $"/api/cases/{scene.CaseA.Id}", $"/api/cases/{scene.CaseA.Id}/responses", "/api/cases", "/api/cases/counts", $"/api/images/{scene.ImageA.Id}", $"/api/images/{scene.ImageA.Id}/thumbnails/small",
            $"/api/files/{scene.ImageA.Id}", $"/api/files/{scene.ImageA.Id}/dzi", $"/api/groups/{scene.Group}", $"/api/groups/{scene.Group}/cases", $"/api/groups/{scene.Group}/cases/{scene.CaseA.Id}/neighbours",
            "/api/groups", "/api/communities", "/api/notifications", "/api/notifications/unread-count", "/api/account/me", "/api/account/profile", $"/api/users/{scene.Owner.Id}/card",
            "/api/rooms/mine", $"/api/rooms/{room}/cases",
        };
        var posts = new[] { $"/api/cases/{scene.CaseA.Id}/comments", $"/api/users/{scene.Owner.Id}/messages", "/api/feedback", "/api/rooms", $"/api/rooms/{room}/invite", $"/api/rooms/{room}/case" };

        var statuses = new List<(string, HttpStatusCode)>();
        foreach (var path in gets)
        {
            statuses.Add((path, (await guest.GetAsync(path, Ct)).StatusCode));
        }

        foreach (var path in posts)
        {
            statuses.Add((path, (await guest.PostAsJsonAsync(path, new { text = "x", caseId = scene.CaseB.Id }, Ct)).StatusCode));
        }

        statuses.Where(s => s.Item2 != HttpStatusCode.Unauthorized).Should().BeEmpty("a guest reaches nothing but the member routes of its own room");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_BeforeTakingThePointer_CannotSync_403()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var sync = await guest.PostAsJsonAsync($"/api/rooms/{room}/sync", new { viewport = new { x = 0.1, y = 0.1, zoom = 2 } }, Ct);

        sync.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await sync.ProblemCodeAsync(Ct)).Should().Be("Room.NotPresenter");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_TakesThePointer_SyncsTheView_StillCannotSwitchOrInvite_AndCanBeHandedIt()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, joined) = await GuestAsync(scene, room);

        var take = await guest.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);
        var sync = await guest.PostAsJsonAsync($"/api/rooms/{room}/sync", new { viewport = new { x = 0.1, y = 0.1, zoom = 2 }, pointer = new { x = 0.3, y = 0.3, visible = true } }, Ct);
        var switched = await guest.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);
        var closed = await guest.PostAsync($"/api/rooms/{room}/close", null, Ct);
        var seen = await SnapshotAsync(scene.Owner.Client, room);
        var ownerBack = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);
        var handed = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { to = joined.MemberId }, Ct);

        take.StatusCode.Should().Be(HttpStatusCode.NoContent);
        sync.StatusCode.Should().Be(HttpStatusCode.NoContent);
        seen.Participants.Single(p => p.IsPresenter).Id.Should().Be(joined.MemberId);
        seen.Viewport.Should().Be(new RoomViewport(0.1, 0.1, 2));
        switched.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        closed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ownerBack.StatusCode.Should().Be(HttpStatusCode.NoContent);
        handed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SnapshotAsync(scene.Owner.Client, room)).CaseId.Should().Be(scene.CaseA.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_ALeftGuestOrOneWithoutTheCookie_CannotTakeThePointer_404()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);
        await guest.PostAsync($"/api/rooms/{room}/leave", null, Ct);
        using var anonymous = _factory.CreateBrowser();

        var left = await guest.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);
        var noCookie = await anonymous.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);

        left.StatusCode.Should().Be(HttpStatusCode.NotFound);
        noCookie.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Participant_NotInTheGroup_SeesThePresentedCaseThroughTheRoom_NotThroughTheCasePage()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Outsider, room, await InviteAsync(scene.Owner, room));

        var view = await scene.Outsider.Client.GetAsync($"/api/rooms/{room}/case-view", Ct);
        var media = await scene.Outsider.Client.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct);
        var page = await scene.Outsider.Client.GetAsync($"/api/cases/{scene.CaseA.Id}", Ct);
        var image = await scene.Outsider.Client.GetAsync($"/api/images/{scene.ImageA.Id}", Ct);
        var other = await scene.Outsider.Client.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageB.Id}", Ct);

        view.StatusCode.Should().Be(HttpStatusCode.OK);
        media.StatusCode.Should().Be(HttpStatusCode.OK);
        page.StatusCode.Should().Be(HttpStatusCode.NotFound);
        image.StatusCode.Should().Be(HttpStatusCode.NotFound);
        other.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Slide_ThroughTheRoom_TheDescriptorPointsAtTheRoomsTiles()
    {
        var scene = await SceneAsync();
        var slide = await _factory.AddSlideAsync(scene.CaseA.Id, WsiContent.DziZip(), Ct);
        var otherSlide = await _factory.AddSlideAsync(scene.CaseB.Id, WsiContent.DziZip(), Ct);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var descriptor = await guest.GetAsync($"/api/rooms/{room}/media/files/{slide.Id}/dzi", Ct);
        var tile = await guest.GetAsync($"/api/rooms/{room}/media/files/{slide.Id}/dzi_files/10/0_0.jpeg", Ct);
        var otherDescriptor = await guest.GetAsync($"/api/rooms/{room}/media/files/{otherSlide.Id}/dzi", Ct);
        var otherTile = await guest.GetAsync($"/api/rooms/{room}/media/files/{otherSlide.Id}/dzi_files/10/0_0.jpeg", Ct);
        var download = await guest.GetAsync($"/api/files/{slide.Id}", Ct);

        descriptor.StatusCode.Should().Be(HttpStatusCode.OK);
        (await descriptor.Content.ReadAsStringAsync(Ct)).Should().Contain($"/api/rooms/{room}/media/files/{slide.Id}/dzi_files/");
        tile.StatusCode.Should().Be(HttpStatusCode.OK);
        tile.Headers.CacheControl!.NoCache.Should().BeTrue("the grant is asked again on every use");
        otherDescriptor.StatusCode.Should().Be(HttpStatusCode.NotFound);
        otherTile.StatusCode.Should().Be(HttpStatusCode.NotFound);
        download.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Grant_OnlyOfTheRoomTheCallerIsIn()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var other = await StartAsync(scene.Member, scene.CaseB.Id);
        var (guest, _) = await GuestAsync(scene, room);

        // The guest's cookie is for one room (its path); the other room's routes see nobody.
        var elsewhere = await guest.GetAsync($"/api/rooms/{other}/media/images/{scene.ImageB.Id}", Ct);
        var outsiderInMine = await scene.Outsider.Client.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct);
        using var anonymous = _factory.CreateBrowser();
        var nobody = await anonymous.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct);

        elsewhere.StatusCode.Should().Be(HttpStatusCode.NotFound);
        outsiderInMine.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nobody.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ---- S: switching and roles ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_TheOwnerSwitches_TheOldCaseEndsAtOnce_TheNewOneIsServed()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);
        (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var switched = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);

        switched.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}/thumbnails/small", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageB.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await guest.GetFromJsonAsync<RoomCaseView>($"/api/rooms/{room}/case-view", Json, Ct))!.Title.Should().Be("Case B");
        (await SnapshotAsync(guest, room)).CaseId.Should().Be(scene.CaseB.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_ByAnyoneButTheOwner_403_AndAGuest401()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);

        var byPresenter = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);
        var candidates = await scene.Member.Client.GetAsync($"/api/rooms/{room}/cases", Ct);
        var byOutsider = await scene.Outsider.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);

        byPresenter.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await byPresenter.ProblemCodeAsync(Ct)).Should().Be("Room.NotOwner");
        candidates.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        byOutsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SnapshotAsync(scene.Owner.Client, room)).CaseId.Should().Be(scene.CaseA.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_ToACaseTheOwnerCannotPresent_404_TheSameForAll()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var unpublished = await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Unpublished, Ct);
        var draft = await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Draft, Ct);
        var otherGroup = await _factory.CreateGroupAsync(scene.Community, GroupMembershipMode.Inherit, Ct);
        var inOtherGroup = await _factory.CreateCaseAsync(otherGroup.Id, scene.Owner.Id, CaseState.Published, Ct);
        var strangers = await _factory.CreateCommunityAsync(Ct, "CR1 strangers");
        var strangersGroup = await _factory.CreateGroupAsync(strangers.Id, GroupMembershipMode.Inherit, Ct);
        var unseen = await _factory.CreateCaseAsync(strangersGroup.Id, scene.Member.Id, CaseState.Published, Ct);

        var codes = new List<(HttpStatusCode, string?)>();
        foreach (var id in new[] { unpublished.Id, draft.Id, inOtherGroup.Id, unseen.Id, Guid.NewGuid() })
        {
            var response = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = id }, Ct);
            codes.Add((response.StatusCode, await response.ProblemCodeAsync(Ct)));
        }

        codes.Should().OnlyContain(c => c.Item1 == HttpStatusCode.NotFound && c.Item2 == "Case.NotFound");
        (await SnapshotAsync(scene.Owner.Client, room)).CaseId.Should().Be(scene.CaseA.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Candidates_TheGroupsFiftyLatestPublishedCasesTheOwnerSees_NewestFirst()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var start = _factory.Time.GetUtcNow();
        var made = new List<Case>();
        for (var i = 0; i < 52; i++)
        {
            made.Add(await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Published, Ct, enteredOn: start.AddMinutes(i + 1), title: $"Listed {i}"));
        }

        await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Unpublished, Ct, enteredOn: start.AddMinutes(100));
        await _factory.CreateCaseAsync(scene.Group, scene.Owner.Id, CaseState.Draft, Ct, enteredOn: start.AddMinutes(101));

        var list = (await scene.Owner.Client.GetFromJsonAsync<List<RoomCandidateDto>>($"/api/rooms/{room}/cases", Json, Ct))!;

        list.Should().HaveCount(50);
        list.Select(c => c.Id).Should().Equal(made.AsEnumerable().Reverse().Take(50).Select(c => c.Id));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Roles_OnlyThePresenterSyncs_AnyMemberTakes_ThePresenterHandsOver()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var member = await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        var move = new { viewport = new { x = 0.2, y = 0.3, zoom = 4 }, pointer = new { x = 0.5, y = 0.5, visible = true } };

        var byMember = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", move, Ct);
        var byOwner = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", move, Ct);
        var seen = await SnapshotAsync(scene.Member.Client, room);
        var taken = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);
        var ownerAfter = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", move, Ct);
        var handBack = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { to = (await SnapshotAsync(scene.Owner.Client, room)).Participants.Single(p => p.IsOwner).Id }, Ct);
        var handedByOutsider = await scene.Outsider.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);

        byMember.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await byMember.ProblemCodeAsync(Ct)).Should().Be("Room.NotPresenter");
        byOwner.StatusCode.Should().Be(HttpStatusCode.NoContent);
        seen.Viewport.Should().Be(new RoomViewport(0.2, 0.3, 4));
        seen.Pointer.Should().Be(new RoomPointer(0.5, 0.5, true));
        taken.StatusCode.Should().Be(HttpStatusCode.NoContent);
        ownerAfter.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        handBack.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SnapshotAsync(scene.Owner.Client, room)).You.IsPresenter.Should().BeTrue();
        handedByOutsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        member.IsOwner.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sync_ImplausibleOrForeignValues_400_AndTheViewStaysAsItWas()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var before = await SnapshotAsync(scene.Owner.Client, room);

        var statuses = new List<HttpStatusCode>();
        foreach (var body in new[]
        {
            $$"""{"imageId":"{{scene.ImageB.Id}}"}""",
            $$"""{"imageId":"{{Guid.NewGuid()}}"}""",
            """{"viewport":{"x":0,"y":0,"zoom":0}}""",
            """{"viewport":{"x":0,"y":0,"zoom":-3}}""",
            """{"viewport":{"x":1e9,"y":0,"zoom":1}}""",
            """{"viewport":{"x":NaN,"y":0,"zoom":1}}""",
            """{"viewport":{"x":1e999,"y":0,"zoom":1}}""",
            """{"pointer":{"x":0,"y":99999,"visible":true}}""",
            """{"viewport":"not an object"}""",
        })
        {
            statuses.Add((await scene.Owner.Client.PostAsync($"/api/rooms/{room}/sync", new StringContent(body, Encoding.UTF8, "application/json"), Ct)).StatusCode);
        }

        statuses.Should().OnlyContain(s => s == HttpStatusCode.BadRequest);
        var after = await SnapshotAsync(scene.Owner.Client, room);
        after.Version.Should().Be(before.Version);
        after.Viewport.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sync_AnImageOfThePresentedCase_ChangesTheSharedImage()
    {
        var scene = await SceneAsync();
        var second = await _factory.AddImageAsync(scene.CaseA.Id, 2, "a2.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);

        var response = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", new { imageId = second.Id }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SnapshotAsync(scene.Owner.Client, room)).ImageId.Should().Be(second.Id);
    }

    // ---- K: comments ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseView_ANormalCase_ShowsItsComments_TextOnly()
    {
        var scene = await SceneAsync();
        await _factory.AddCommentAsync(scene.CaseA.Id, scene.Member.Id, "<b>Looks like a naevus</b>", _factory.Time.GetUtcNow(), Ct);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var view = (await guest.GetFromJsonAsync<RoomCaseView>($"/api/rooms/{room}/case-view", Json, Ct))!;

        view.Comments.Should().ContainSingle().Which.Text.Should().Be("<b>Looks like a naevus</b>");
        view.Comments![0].Author.Should().NotBeNull();
    }

    // K1a: a removed comment (a tombstone, no text) is left out of the room's list.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseView_ARemovedComment_IsLeftOut()
    {
        var scene = await SceneAsync();
        var kept = await _factory.AddCommentAsync(scene.CaseA.Id, scene.Member.Id, "Stays.", _factory.Time.GetUtcNow(), Ct);
        var removed = await _factory.AddCommentAsync(scene.CaseA.Id, scene.Member.Id, "Goes.", _factory.Time.GetUtcNow(), Ct);
        await _factory.SaveAsync(db => db.Comments.Single(c => c.Id == removed.Id).Remove(iPath.Domain.Cases.CommentRemover.Manager, _factory.Time.GetUtcNow()), Ct);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var view = (await guest.GetFromJsonAsync<RoomCaseView>($"/api/rooms/{room}/case-view", Json, Ct))!;

        view.Comments!.Select(c => c.Id).Should().Equal(kept.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseView_ABlindCase_ShowsNoCommentsAndNoCount_AndAFlipHidesThemAtOnce()
    {
        const string Marker = "marker-cr1-blind-4f2a";
        var scene = await SceneAsync();
        await _factory.AddCommentAsync(scene.CaseA.Id, scene.Member.Id, Marker, _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(scene.CaseB.Id, scene.Member.Id, Marker, _factory.Time.GetUtcNow(), Ct);
        await MakeBlindAsync(scene.CaseB.Id);
        var room = await StartAsync(scene.Owner, scene.CaseB.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var blind = await guest.GetStringAsync($"/api/rooms/{room}/case-view", Ct);
        await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseA.Id }, Ct);
        var normal = await guest.GetStringAsync($"/api/rooms/{room}/case-view", Ct);
        await MakeBlindAsync(scene.CaseA.Id);
        var flipped = await guest.GetStringAsync($"/api/rooms/{room}/case-view", Ct);

        blind.Should().NotContain(Marker).And.Contain("\"comments\":null").And.NotContainEquivalentOf("count");
        normal.Should().Contain(Marker);
        flipped.Should().NotContain(Marker).And.Contain("\"comments\":null");
    }

    // ---- E and T: access that ends, timeouts ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Leave_TheGuestsAccessEndsAtOnce_TheCookieIsOfNoUse()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var session = await GuestAsync(scene, room);
        var guest = session.Client;
        var cookie = session.Secret;

        var left = await guest.PostAsync($"/api/rooms/{room}/leave", null, Ct);

        left.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var replay = _factory.CreateBrowser();
        replay.DefaultRequestHeaders.Add("Cookie", $"{RoomCookieName(room)}={cookie}");
        (await replay.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await replay.GetAsync($"/api/rooms/{room}/case-view", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SnapshotAsync(scene.Owner.Client, room)).Participants.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Close_EveryoneLeft_TheRoomIsGone_AllInvitationsDead_ANewRoomHasNewTokens()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        var (guest, _) = await GuestAsync(scene, room);
        await guest.PostAsync($"/api/rooms/{room}/leave", null, Ct);
        await scene.Owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct);

        var late = await _factory.CreateBrowser().PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct);
        var next = await StartAsync(scene.Owner, scene.CaseA.Id);
        var oldTokenInNewRoom = await _factory.CreateBrowser().PostAsJsonAsync($"/api/rooms/{next}/join", new { token }, Ct);

        late.StatusCode.Should().Be(HttpStatusCode.NotFound);
        oldTokenInNewRoom.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await scene.Owner.Client.GetAsync($"/api/rooms/{room}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Timeout_NoActivityForThirtyMinutes_TheRoomClosesAndInvitationsDie()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        var (guest, _) = await GuestAsync(scene, room);
        await using var ownerStream = await OpenStreamAsync(scene.Owner.Client, room);
        await using var guestStream = await OpenStreamAsync(guest, room);
        await ownerStream.NextSnapshotAsync();
        await guestStream.NextSnapshotAsync();

        _factory.Time.Advance(TimeSpan.FromMinutes(31));
        await TickAsync();

        (await guestStream.ReadToEndAsync()).Should().Contain(e => e.Event == "closed" && e.Data.Contains("expired"));
        (await ownerStream.ReadToEndAsync()).Should().Contain(e => e.Event == "closed");
        (await guest.GetAsync($"/api/rooms/{room}/case-view", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _factory.CreateBrowser().PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Timeout_TheOwnerLeftAndStaysAway_TheRoomClosesAfterTheTimeoutForTheOthers()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        await using var memberStream = await OpenStreamAsync(scene.Member.Client, room);
        await memberStream.NextSnapshotAsync();
        await scene.Owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct);
        var ownerless = await memberStream.SnapshotWhereAsync(s => !s.OwnerPresent);
        var switched = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);

        _factory.Time.Advance(TimeSpan.FromMinutes(31));
        await TickAsync();

        ownerless.CaseId.Should().Be(scene.CaseA.Id, "the room stays for the others");
        switched.StatusCode.Should().Be(HttpStatusCode.Forbidden, "nobody can switch without the owner");
        (await memberStream.ReadToEndAsync()).Should().Contain(e => e.Event == "closed");
        (await scene.Member.Client.GetAsync($"/api/rooms/{room}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("unpublish")]
    [InlineData("membership")]
    [InlineData("banned")]
    public async Task Presentation_TheOwnerLosesTheCase_EndsWithinAHeartbeat_NothingIsServedAnyMore(string how)
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);
        await using var stream = await OpenStreamAsync(guest, room);
        await stream.NextSnapshotAsync();

        switch (how)
        {
            case "unpublish":
                await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == scene.CaseA.Id).Unpublish(_factory.Time.GetUtcNow()), Ct);
                break;
            case "membership":
                await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == scene.Owner.Id)), Ct);
                break;
            default:
                await _factory.MakeUnableToActAsync(scene.Owner.Id, UnableToAct.Banned);
                break;
        }

        if (how == "unpublish")
        {
            (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "an unpublished case is not served at once");
        }

        await TickAsync();

        var ended = await stream.SnapshotWhereAsync(s => s.PresentationEnded);
        ended.CaseId.Should().BeNull();
        (await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await guest.GetAsync($"/api/rooms/{room}/case-view", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task Ban_AMemberWhoCannotActAnyMore_403AtOnce_AndLeavesTheRoomAtTheHeartbeat(UnableToAct state)
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        await using var stream = await OpenStreamAsync(scene.Member.Client, room);
        await stream.NextSnapshotAsync();

        await _factory.MakeUnableToActAsync(scene.Member.Id, state);
        var media = await scene.Member.Client.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct);
        var take = await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct);
        await TickAsync();

        media.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        take.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await stream.ReadToEndAsync()).Should().Contain(e => e.Event == "left");
        (await SnapshotAsync(scene.Owner.Client, room)).Participants.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Session_AMembersSecurityStampChanges_LeavesTheRoomAtTheHeartbeat()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        await using var stream = await OpenStreamAsync(scene.Member.Client, room);
        await stream.NextSnapshotAsync();

        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == scene.Member.Id).SecurityStamp = Guid.NewGuid().ToString(), Ct);

        await TickAsync();

        (await stream.ReadToEndAsync()).Should().Contain(e => e.Event == "left");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SignOut_EndsTheUsersStreamAndMembershipAtOnce_TheOwnerSigningOutLeavesTheRoomOwnerless()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await JoinAsync(scene.Member, room, await InviteAsync(scene.Owner, room));
        await using var memberStream = await OpenStreamAsync(scene.Member.Client, room);
        await using var ownerStream = await OpenStreamAsync(scene.Owner.Client, room);
        await memberStream.NextSnapshotAsync();
        await ownerStream.NextSnapshotAsync();

        (await scene.Owner.Client.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await ownerStream.ReadToEndAsync()).Should().Contain(e => e.Event == "left");
        (await memberStream.SnapshotWhereAsync(s => !s.OwnerPresent)).CaseId.Should().Be(scene.CaseA.Id);
    }

    // ---- R: the stream ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_NotAMember_404_TheSameForAnonymousAndOutsider()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        using var anonymous = _factory.CreateBrowser();

        var anonymousAnswer = await anonymous.GetAsync($"/api/rooms/{room}/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        var outsider = await scene.Outsider.Client.GetAsync($"/api/rooms/{room}/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        var unknown = await scene.Outsider.Client.GetAsync($"/api/rooms/{Guid.NewGuid()}/stream", HttpCompletionOption.ResponseHeadersRead, Ct);

        new[] { anonymousAnswer.StatusCode, outsider.StatusCode, unknown.StatusCode }.Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        static string Shape(string body) => JsonDocument.Parse(body).RootElement is var e ? $"{e.GetProperty("status")}|{e.GetProperty("code")}|{e.GetProperty("detail")}" : "";
        Shape(await anonymousAnswer.Content.ReadAsStringAsync(Ct)).Should().Be(Shape(await outsider.Content.ReadAsStringAsync(Ct)));
        Shape(await unknown.Content.ReadAsStringAsync(Ct)).Should().Be(Shape(await outsider.Content.ReadAsStringAsync(Ct)));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_StartsWithTheSnapshot_HasNoCacheHeaders_AndCarriesNoUserIdOrToken()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        await JoinAsync(scene.Member, room, token);
        var session = await GuestAsync(scene, room);
        var guest = session.Client;
        var secret = session.Secret;

        await using var stream = await OpenStreamAsync(guest, room);
        var first = await stream.NextSnapshotAsync();

        stream.Response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        stream.Response.Headers.CacheControl!.NoCache.Should().BeTrue();
        stream.Response.Headers.GetValues("X-Accel-Buffering").Should().Equal("no");
        first.CaseId.Should().Be(scene.CaseA.Id);
        first.You.IsGuest.Should().BeTrue();
        first.Participants.Should().HaveCount(3);
        stream.Raw.Should().NotContain(scene.Owner.Id.ToString()).And.NotContain(scene.Member.Id.ToString()).And.NotContain(token).And.NotContain(secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_APresentersMove_ReachesTheMembersOfThatRoomOnly()
    {
        var scene = await SceneAsync();
        var roomA = await StartAsync(scene.Owner, scene.CaseA.Id);
        var roomB = await StartAsync(scene.Member, scene.CaseB.Id);
        var (guestA, _) = await GuestAsync(scene, roomA);
        var (guestB, _) = await GuestAsync(scene, roomB, scene.Member);
        await using var streamA = await OpenStreamAsync(guestA, roomA);
        await using var streamB = await OpenStreamAsync(guestB, roomB);
        await streamA.NextSnapshotAsync();
        await streamB.NextSnapshotAsync();

        await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{roomA}/sync", new { viewport = new { x = 0.11, y = 0.22, zoom = 7 } }, Ct);
        var moved = await streamA.SnapshotWhereAsync(s => s.Viewport is not null);
        await scene.Member.Client.PostAsJsonAsync($"/api/rooms/{roomB}/sync", new { pointer = new { x = 0.33, y = 0.44, visible = true } }, Ct);
        var other = await streamB.NextSnapshotAsync();

        moved.Viewport.Should().Be(new RoomViewport(0.11, 0.22, 7));
        other.Viewport.Should().BeNull("another room's view never reaches this stream");
        other.Pointer.Should().Be(new RoomPointer(0.33, 0.44, true));
        streamB.Raw.Should().NotContain(roomA.ToString()).And.NotContain("0.11");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_Heartbeat_AComment_AndTheStreamStaysOpen()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await using var stream = await OpenStreamAsync(scene.Owner.Client, room);
        await stream.NextSnapshotAsync();

        var beat = await stream.NextAdvancingAsync(Heartbeat);

        beat.Should().NotBeNull();
        beat!.Value.Event.Should().Be("comment");
        (await scene.Owner.Client.GetAsync($"/api/rooms/{room}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Stream_TheClientGoesAway_TheMemberHasLeftAfterTheGrace()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);
        await using var ownerStream = await OpenStreamAsync(scene.Owner.Client, room);
        var stream = await OpenStreamAsync(guest, room);
        await stream.NextSnapshotAsync();
        await stream.DisposeAsync();
        var store = _factory.Services.GetRequiredService<RoomStore>();
        for (var i = 0; i < 200 && store.StreamCount > 0; i++)
        {
            await Task.Delay(25, Ct);
        }

        _factory.Time.Advance(TimeSpan.FromSeconds(61));
        await TickAsync();

        (await SnapshotAsync(scene.Owner.Client, room)).Participants.Should().ContainSingle("the guest's tab is gone");
    }

    // ---- L: logs ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Logs_NoTokenNoSecretNoCommentTextNoNames()
    {
        const string Marker = "marker-cr1-log-91bd";
        var scene = await SceneAsync();
        await _factory.AddCommentAsync(scene.CaseA.Id, scene.Member.Id, Marker, _factory.Time.GetUtcNow(), Ct);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var link = await LinkAsync(scene.Owner, room);
        var token = TokenOf(link);
        var session = await JoinWithLinkAsync(room, token);
        var guest = session.Client;
        var secret = session.Secret;
        await guest.GetAsync($"/api/rooms/{room}/case-view", Ct);
        await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", new { viewport = new { x = 0.1, y = 0.1, zoom = 2 } }, Ct);
        await _factory.CreateBrowser().PostAsJsonAsync($"/api/rooms/{room}/join", new { token = "a-wrong-token-1234" }, Ct);
        await scene.Owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(31));
        await TickAsync();
        await Task.Delay(300, Ct);

        var text = string.Join('\n', _factory.Logs.Events.Select(LogCapture.FullText));

        text.Should().NotContain(token).And.NotContain(secret).And.NotContain(Marker).And.NotContain("a-wrong-token-1234");
        text.Should().Contain(room.ToString(), "room events are logged by id");
    }


    // ---- Fix round 1 ----

    // B1, S7: the room serves exactly what the normal image view shows: a TIFF or BMP Image only as a thumbnail, a File attachment never.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Media_OnlyTheTypesTheViewerShows_AsAnOriginal_AndNeverAFileAttachment()
    {
        var scene = await SceneAsync();
        var tiff = await _factory.AddImageAsync(scene.CaseA.Id, 2, "t.tif", "image/tiff", TestContent.ImageBytes(MagickFormat.Tiff), Ct);
        var bmp = await _factory.AddImageAsync(scene.CaseA.Id, 3, "b.bmp", "image/bmp", TestContent.ImageBytes(MagickFormat.Bmp), Ct);
        var attachment = await AddAttachmentAsync(scene.CaseA.Id);
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var (guest, _) = await GuestAsync(scene, room);

        var statuses = new Dictionary<string, HttpStatusCode>();
        foreach (var (name, path) in new[]
        {
            ("png original", $"/media/images/{scene.ImageA.Id}"),
            ("tiff original", $"/media/images/{tiff.Id}"),
            ("tiff thumbnail", $"/media/images/{tiff.Id}/thumbnails/large"),
            ("bmp original", $"/media/images/{bmp.Id}"),
            ("file as image", $"/media/images/{attachment}"),
            ("file thumbnail", $"/media/images/{attachment}/thumbnails/small"),
            ("file as slide", $"/media/files/{attachment}/dzi"),
        })
        {
            statuses[name] = (await guest.GetAsync($"/api/rooms/{room}{path}", Ct)).StatusCode;
        }

        statuses["png original"].Should().Be(HttpStatusCode.OK);
        statuses["tiff thumbnail"].Should().Be(HttpStatusCode.OK);
        statuses.Where(s => s.Key is "tiff original" or "bmp original" or "file as image" or "file thumbnail" or "file as slide").Should().OnlyContain(s => s.Value == HttpStatusCode.NotFound);
    }

    // S1: only the owner ends the share; everything dies with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Close_OnlyTheOwner_EverythingEndsAndTheAnswerIsUniformAfterwards()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var token = await InviteAsync(scene.Owner, room);
        await JoinAsync(scene.Member, room, token);
        var session = await GuestAsync(scene, room);
        var guest = session.Client;
        await using var guestStream = await OpenStreamAsync(guest, room);
        await using var memberStream = await OpenStreamAsync(scene.Member.Client, room);
        await guestStream.NextSnapshotAsync();
        await memberStream.NextSnapshotAsync();

        var byMember = await scene.Member.Client.PostAsync($"/api/rooms/{room}/close", null, Ct);
        var byOutsider = await scene.Outsider.Client.PostAsync($"/api/rooms/{room}/close", null, Ct);
        var byGuest = await guest.PostAsync($"/api/rooms/{room}/close", null, Ct);
        (await SnapshotAsync(scene.Owner.Client, room)).Participants.Should().HaveCount(3, "nothing was closed yet");
        var closed = await scene.Owner.Client.PostAsync($"/api/rooms/{room}/close", null, Ct);

        byMember.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await byMember.ProblemCodeAsync(Ct)).Should().Be("Room.NotOwner");
        byOutsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
        byGuest.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        closed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await guestStream.ReadToEndAsync()).Should().Contain(e => e.Event == "closed" && e.Data.Contains("ownerClosed"));
        (await memberStream.ReadToEndAsync()).Should().Contain(e => e.Event == "closed");
        using var anonymous = _factory.CreateBrowser();
        var answers = new[]
        {
            await guest.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}", Ct),
            await guest.GetAsync($"/api/rooms/{room}/case-view", Ct),
            await anonymous.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct),
            await scene.Member.Client.GetAsync($"/api/rooms/{room}", Ct),
            await scene.Owner.Client.GetAsync($"/api/rooms/{room}", Ct),
            await scene.Owner.Client.PostAsync($"/api/rooms/{room}/close", null, Ct),
        };
        answers.Select(a => a.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        (await scene.Owner.Client.GetFromJsonAsync<JsonElement>("/api/rooms/mine", Json, Ct)).GetArrayLength().Should().Be(0);
    }

    // S4: starting rooms is limited per user (a host of its own: RoomLimitTests).

    // S5: the room cookie sent explicitly to every other endpoint: the room reads it, nothing else does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Guest_TheRoomCookieSentExplicitly_ReachesNothingElse()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var session = await GuestAsync(scene, room);
        using var client = _factory.CreateBrowser();
        var gets = new[]
        {
            $"/api/cases/{scene.CaseA.Id}", "/api/cases", "/api/cases/counts", $"/api/images/{scene.ImageA.Id}", $"/api/images/{scene.ImageA.Id}/thumbnails/small", $"/api/files/{scene.ImageA.Id}",
            $"/api/files/{scene.ImageA.Id}/dzi", $"/api/groups/{scene.Group}", $"/api/groups/{scene.Group}/cases", "/api/groups", "/api/communities", "/api/notifications", "/api/account/me",
            "/api/rooms/mine", $"/api/rooms/{room}/cases",
        };
        var posts = new[] { $"/api/cases/{scene.CaseA.Id}/comments", $"/api/users/{scene.Owner.Id}/messages", "/api/feedback", "/api/rooms", $"/api/rooms/{room}/invite", $"/api/rooms/{room}/case", $"/api/rooms/{room}/close" };

        var bad = new List<string>();
        foreach (var (method, path) in gets.Select(p => (HttpMethod.Get, p)).Concat(posts.Select(p => (HttpMethod.Post, p))))
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", $"{RoomCookieName(room)}={session.Secret}");
            if (method == HttpMethod.Post)
            {
                request.Content = JsonContent.Create(new { text = "x", caseId = scene.CaseB.Id });
            }

            var status = (await client.SendAsync(request, Ct)).StatusCode;
            if (status != HttpStatusCode.Unauthorized)
            {
                bad.Add($"{method} {path} {status}");
            }
        }

        bad.Should().BeEmpty();
        using var own = new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{room}/case-view");
        own.Headers.Add("Cookie", $"{RoomCookieName(room)}={session.Secret}");
        (await client.SendAsync(own, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the cookie does its own job");
    }

    // S6: the owner lost his group: he may no longer switch to (or start on) a case of it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_AnOwnerWhoNoLongerSeesTheGroup_404_AndCannotStartThere()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == scene.Owner.Id)), Ct);

        var switched = await scene.Owner.Client.PostAsJsonAsync($"/api/rooms/{room}/case", new { caseId = scene.CaseB.Id }, Ct);
        var started = await scene.Owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = scene.CaseB.Id }, Ct);
        var candidates = await scene.Owner.Client.GetFromJsonAsync<List<RoomCandidateDto>>($"/api/rooms/{room}/cases", Json, Ct);

        switched.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await switched.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
        started.StatusCode.Should().Be(HttpStatusCode.NotFound);
        candidates.Should().BeEmpty();
        (await SnapshotAsync(scene.Owner.Client, room)).CaseId.Should().Be(scene.CaseA.Id);
    }

    // N11: a signed-in outsider of a live room gets the same 404 on every member route.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MemberRoutes_ASignedInOutsiderOfALiveRoom_AlwaysTheSame404()
    {
        var scene = await SceneAsync();
        var room = await StartAsync(scene.Owner, scene.CaseA.Id);
        var c = scene.Outsider.Client;

        var answers = new[]
        {
            await c.GetAsync($"/api/rooms/{room}", Ct),
            await c.GetAsync($"/api/rooms/{room}/case-view", Ct),
            await c.PostAsync($"/api/rooms/{room}/leave", null, Ct),
            await c.PostAsJsonAsync($"/api/rooms/{room}/sync", new { viewport = new { x = 0, y = 0, zoom = 1 } }, Ct),
            await c.PostAsJsonAsync($"/api/rooms/{room}/presenter", new { take = true }, Ct),
            await c.GetAsync($"/api/rooms/{room}/media/images/{scene.ImageA.Id}/thumbnails/small", Ct),
        };

        answers.Select(a => a.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        foreach (var answer in answers)
        {
            (await answer.ProblemCodeAsync(Ct)).Should().Be("Room.NotFound");
        }
    }

    private async Task<Guid> AddAttachmentAsync(Guid caseId)
    {
        var bytes = WsiContent.PlainZip();
        var document = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.CreateVersion7(), caseId, null, 9, null).Value;
        var key = CaseImage.BlobKeyFor(caseId, document.Id);
        var storage = _factory.Services.GetRequiredService<iPath.Application.Files.IBlobStorage>();
        await storage.WriteAsync(key, new MemoryStream(bytes), Ct);
        var file = CaseImage.CreateFile(document.Id, caseId, "report.zip", "application/zip", bytes.Length, storage.DefaultProfileId, key, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes))).Value;
        await _factory.SaveAsync(db =>
        {
            db.CaseDocuments.Add(document);
            db.CaseImages.Add(file);
        }, Ct);
        return document.Id;
    }

    // ---- scene and helpers ----

    private sealed record Joined(Guid RoomId, Guid MemberId, bool IsOwner);

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record GuestSession(HttpClient Client, Joined Joined, string Secret)
    {
        public void Deconstruct(out HttpClient client, out Joined joined)
        {
            client = Client;
            joined = Joined;
        }
    }

    private sealed record Scene(Guid Community, Guid Group, Person Owner, Person Member, Person Outsider, Case CaseA, CaseImage ImageA, Case CaseB, CaseImage ImageB);

    private async Task<Scene> SceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "CR1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var owner = await PersonAsync("room-owner");
        var member = await PersonAsync("room-member");
        var outsider = await PersonAsync("room-outsider");
        await _factory.AddMembershipAsync(community.Id, owner.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        var a = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct, title: "Case A");
        var imageA = await _factory.AddImageAsync(a.Id, 1, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        var b = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct, title: "Case B");
        var imageB = await _factory.AddImageAsync(b.Id, 1, "b.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        return new Scene(community.Id, group.Id, owner, member, outsider, a, imageA, b, imageB);
    }

    private async Task<Person> PersonAsync(string prefix)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Person(client, account.Id);
    }

    private async Task<Guid> StartAsync(Person owner, Guid caseId)
    {
        var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { caseId }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<Joined>(Json, Ct))!.RoomId;
    }

    private async Task<string> LinkAsync(Person owner, Guid room)
    {
        var response = await owner.Client.PostAsync($"/api/rooms/{room}/invite", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct)).GetProperty("link").GetString()!;
    }

    private static string TokenOf(string link) => new Uri(link).Fragment.Split("&token=")[1];

    private async Task<string> InviteAsync(Person owner, Guid room) => TokenOf(await LinkAsync(owner, room));

    private async Task<Joined> JoinAsync(Person person, Guid room, string token)
    {
        var response = await person.Client.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<Joined>(Json, Ct))!;
    }

    private async Task<GuestSession> JoinWithLinkAsync(Guid room, string token)
    {
        var guest = _factory.CreateBrowser();
        var response = await guest.PostAsJsonAsync($"/api/rooms/{room}/join", new { token }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(RoomCookieName(room), StringComparison.Ordinal));
        return new GuestSession(guest, (await response.Content.ReadFromJsonAsync<Joined>(Json, Ct))!, cookie[(RoomCookieName(room).Length + 1)..].Split(';')[0]);
    }

    private async Task<GuestSession> GuestAsync(Scene scene, Guid room, Person? owner = null) =>
        await JoinWithLinkAsync(room, await InviteAsync(owner ?? scene.Owner, room));

    private async Task<RoomSnapshot> SnapshotAsync(HttpClient client, Guid room)
    {
        var response = await client.GetAsync($"/api/rooms/{room}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<RoomSnapshot>(Json, Ct))!;
    }

    private Task<RoomEventStream> OpenStreamAsync(HttpClient client, Guid room) => RoomEventStream.OpenAsync(client, _factory, room);

    private async Task TickAsync() => await _factory.Services.GetRequiredService<RoomJanitor>().TickAsync(Ct);

    private Task MakeBlindAsync(Guid caseId) => _factory.SaveAsync(
        db =>
        {
            var row = db.Cases.Single(c => c.Id == caseId);
            db.Entry(row).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true;
        },
        Ct);

    private static string RoomCookieName(Guid room) => $"iPath.Room.{room:N}";

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteRoomTests(SqliteApiFactory factory) : RoomTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresRoomTests(PostgresApiFactory factory) : RoomTests(factory), IClassFixture<PostgresApiFactory>;
