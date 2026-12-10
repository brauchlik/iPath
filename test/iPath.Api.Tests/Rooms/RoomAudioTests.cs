using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Rooms;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Rooms;

// AUDIO1 through the host (a host of its own with a TURN server configured): the credentials route, audio membership, and a signalling
// message travelling from one member's POST to the other member's stream as its own event. The rules themselves: RoomAudioStoreTests.
public sealed class RoomAudioTests(RoomAudioTests.AudioFactory factory) : IClassFixture<RoomAudioTests.AudioFactory>
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ApiFactory _factory = Initialize(factory);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Credentials_ForAMemberAndAGuest_AreNotCached_AndNeverCarryTheSecret_AnyoneElseGetsTheOne404()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        var (stranger, _) = await _factory.SignedInClientAsync("audio-stranger", Ct);
        using var anonymous = _factory.CreateBrowser();

        foreach (var client in new[] { scene.Client, guest.Client })
        {
            var response = await client.PostAsync($"/api/rooms/{scene.Room}/audio/credentials", null, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Headers.CacheControl!.NoStore.Should().BeTrue();
            var body = await response.Content.ReadAsStringAsync(Ct);
            body.Should().NotContain(AudioFactory.Secret);
            var credentials = JsonDocument.Parse(body).RootElement;
            var servers = credentials.GetProperty("iceServers");
            servers.GetArrayLength().Should().Be(2);
            servers[0].GetProperty("urls")[0].GetString().Should().Be(AudioFactory.StunUrl);
            servers[0].GetProperty("username").ValueKind.Should().Be(JsonValueKind.Null);
            servers[1].GetProperty("urls")[0].GetString().Should().Be(AudioFactory.Url);
            servers[1].GetProperty("username").GetString().Should().MatchRegex(@"^\d+:[0-9a-f-]{36}$");
            servers[1].GetProperty("credential").GetString().Should().NotBeNullOrEmpty();
            credentials.GetProperty("expiresAt").ValueKind.Should().Be(JsonValueKind.String);
        }

        foreach (var client in new[] { stranger, anonymous })
        {
            var response = await client.PostAsync($"/api/rooms/{scene.Room}/audio/credentials", null, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await response.ProblemCodeAsync(Ct)).Should().Be("Room.NotFound");
        }

        (await scene.Client.PostAsync($"/api/rooms/{Guid.NewGuid()}/audio/credentials", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Audio_JoinSignalLeave_TheSnapshotShowsWhoIsIn_AndTheSignalArrivesAsItsOwnEvent_WithTheSenderSetByTheServer()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        await using var ownerStream = await RoomEventStream.OpenAsync(scene.Client, _factory, scene.Room);
        await using var guestStream = await RoomEventStream.OpenAsync(guest.Client, _factory, scene.Room);
        var first = await ownerStream.NextSnapshotAsync();
        first.AudioAvailable.Should().BeTrue();
        first.AudioFull.Should().BeFalse();

        var ownerJoin = await scene.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct);
        ownerJoin.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ownerJoin.Content.ReadFromJsonAsync<RoomAudioJoined>(Json, Ct))!.Peers.Should().BeEmpty();
        var guestJoin = await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct);
        (await guestJoin.Content.ReadFromJsonAsync<RoomAudioJoined>(Json, Ct))!.Peers.Should().Equal(scene.Member);
        (await ownerStream.SnapshotWhereAsync(s => s.Participants.Count(p => p.InAudio) == 2)).AudioFull.Should().BeFalse();

        var sent = await guest.Client.PostAsJsonAsync($"/api/rooms/{scene.Room}/audio/signal", new { to = scene.Member, kind = "offer", data = "v=0\r\no=- 1 2 IN IP4 203.0.113.7\r\n", from = Guid.NewGuid() }, Ct);
        sent.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (string Event, string Data)? signal;
        do
        {
            signal = await ownerStream.NextAsync();
        }
        while (signal is { Event: "snapshot" or "comment" });

        signal!.Value.Event.Should().Be("signal");
        var message = JsonDocument.Parse(signal.Value.Data).RootElement;
        message.GetProperty("from").GetGuid().Should().Be(guest.Member, "the sender is the caller's member, whatever the body says");
        message.GetProperty("kind").GetString().Should().Be("offer");
        message.GetProperty("data").GetString().Should().Be("v=0\r\no=- 1 2 IN IP4 203.0.113.7\r\n");

        (await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/leave", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ownerStream.SnapshotWhereAsync(s => s.Participants.Count(p => p.InAudio) == 1)).Participants.Single(p => p.InAudio).Id.Should().Be(scene.Member);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Signal_Refusals_NotInAudio_409_BadKindOrSize_400_Stranger_404()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        await using var ownerStream = await RoomEventStream.OpenAsync(scene.Client, _factory, scene.Room);
        await using var guestStream = await RoomEventStream.OpenAsync(guest.Client, _factory, scene.Room);
        (await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var url = $"/api/rooms/{scene.Room}/audio/signal";

        (await guest.Client.PostAsJsonAsync(url, new { to = scene.Member, kind = "hello", data = "x" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await guest.Client.PostAsJsonAsync(url, new { to = scene.Member, kind = "offer", data = new string('a', (16 * 1024) + 1) }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The host's body limit (1 MB) is Kestrel's; the test host does not enforce it, so a large body is refused here by the message limit.
        (await guest.Client.PostAsJsonAsync(url, new { to = scene.Member, kind = "offer", data = new string('a', 200 * 1024) }, Ct)).StatusCode.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge);
        (await guest.Client.PostAsJsonAsync(url, new { to = Guid.NewGuid(), kind = "offer", data = "x" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/leave", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var notIn = await guest.Client.PostAsJsonAsync(url, new { to = scene.Member, kind = "offer", data = "x" }, Ct);
        notIn.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await notIn.ProblemCodeAsync(Ct)).Should().Be("Room.NotInAudio");
        using var anonymous = _factory.CreateBrowser();
        (await anonymous.PostAsJsonAsync(url, new { to = scene.Member, kind = "offer", data = "x" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_WithoutAnOpenStream_409_AndAStrangerStillGetsThe404()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        using var anonymous = _factory.CreateBrowser();

        foreach (var client in new[] { scene.Client, guest.Client })
        {
            var refused = await client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct);
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await refused.ProblemCodeAsync(Ct)).Should().Be("Room.NoStream");
        }

        (await anonymous.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using var stream = await RoomEventStream.OpenAsync(scene.Client, _factory, scene.Room);
        (await scene.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // AUDIO2: the owner's switch through the route. A room opens with it off; a guest or another member is refused, a stranger gets the one 404;
    // switching off ends the audio of everybody, and every open page learns it from the next snapshot.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task VoiceRoom_Switch_OwnerOnly_StartsOff_AndOffEndsTheAudioForAll()
    {
        var scene = await StartAsync(audioOn: false);
        var guest = await GuestAsync(scene);
        var (stranger, _) = await _factory.SignedInClientAsync("audio-switch-stranger", Ct);
        await using var ownerStream = await RoomEventStream.OpenAsync(scene.Client, _factory, scene.Room);
        await using var guestStream = await RoomEventStream.OpenAsync(guest.Client, _factory, scene.Room);
        var url = $"/api/rooms/{scene.Room}/audio/switch";

        (await guestStream.NextSnapshotAsync()).AudioOn.Should().BeFalse();
        var off = await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct);
        off.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await off.ProblemCodeAsync(Ct)).Should().Be("Room.AudioOff");

        var byGuest = await guest.Client.PostAsJsonAsync(url, new { on = true }, Ct);
        byGuest.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await byGuest.ProblemCodeAsync(Ct)).Should().Be("Room.NotOwner");
        (await stranger.PostAsJsonAsync(url, new { on = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var anonymous = _factory.CreateBrowser();
        (await anonymous.PostAsJsonAsync(url, new { on = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await scene.Client.PostAsJsonAsync(url, new { on = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await guestStream.SnapshotWhereAsync(s => s.AudioOn);
        (await scene.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await guest.Client.PostAsync($"/api/rooms/{scene.Room}/audio/join", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await guestStream.SnapshotWhereAsync(s => s.Participants.Count(p => p.InAudio) == 2);

        (await scene.Client.PostAsJsonAsync(url, new { on = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var ended = await guestStream.SnapshotWhereAsync(s => !s.AudioOn);
        ended.Participants.Should().HaveCount(2).And.OnlyContain(p => !p.InAudio);
        (await ownerStream.SnapshotWhereAsync(s => !s.AudioOn)).Participants.Should().OnlyContain(p => !p.InAudio);
    }

    private sealed record Scene(HttpClient Client, Guid Room, Guid Member, string Token);

    private sealed record Guest(HttpClient Client, Guid Member);

    // The owner has switched the voice room on (AUDIO2) unless audioOn is false.
    private async Task<Scene> StartAsync(bool audioOn = true)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "AUDIO1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("audio-owner", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var started = await (await client.PostAsJsonAsync("/api/rooms", new { caseId = @case.Id }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var room = started.GetProperty("roomId").GetGuid();
        var invite = await (await client.PostAsync($"/api/rooms/{room}/invite", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        if (audioOn)
        {
            (await client.PostAsJsonAsync($"/api/rooms/{room}/audio/switch", new { on = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        return new Scene(client, room, started.GetProperty("memberId").GetGuid(), new Uri(invite.GetProperty("link").GetString()!).Fragment.Split("&token=")[1]);
    }

    private async Task<Guest> GuestAsync(Scene scene)
    {
        var browser = _factory.CreateBrowser();
        var response = await browser.PostAsJsonAsync($"/api/rooms/{scene.Room}/join", new { token = scene.Token }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return new Guest(browser, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("memberId").GetGuid());
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    public sealed class AudioFactory : ApiFactory
    {
        public const string Secret = "audio-test-secret-0123456789abcdef";
        public const string Url = "turn:turn.example.org:3478?transport=udp";
        public const string StunUrl = "stun:stun.example.org:3478";

        public AudioFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ExtraSettings = new Dictionary<string, string>
            {
                ["Rooms:Audio:IceServers:0:Urls:0"] = StunUrl,
                ["Rooms:Audio:IceServers:1:Urls"] = Url,
                ["Rooms:Audio:IceServers:1:Secret"] = Secret,
            };
        }
    }
}
