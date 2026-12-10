using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Rooms;

// ROOMCHAT1 through the host: a message posted by a guest reaches the owner's stream as its own "chat" event with the sender set by the server,
// a late joiner's stream starts with the chat so far, refusals (no stream, stranger, empty), and no log line of the request carries the text.
// The rules themselves: RoomChatStoreTests.
public sealed class RoomChatTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ApiFactory _factory = Initialize(factory);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chat_ReachesEveryStream_ALateJoinerSeesIt_TheTextIsNeverLogged()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        await using var ownerStream = await RoomEventStream.OpenAsync(scene.Client, _factory, scene.Room);
        await using var guestStream = await RoomEventStream.OpenAsync(guest.Client, _factory, scene.Room);
        await ownerStream.NextSnapshotAsync();
        await guestStream.NextSnapshotAsync();

        const string Text = "chat-marker-5f1c <b>bold</b>\nsecond line";
        var logsBefore = _factory.Logs.Events.Count;
        var sent = await guest.Client.PostAsJsonAsync($"/api/rooms/{scene.Room}/chat", new { text = Text, memberId = scene.Member }, Ct);
        sent.StatusCode.Should().Be(HttpStatusCode.NoContent);

        foreach (var stream in new[] { ownerStream, guestStream })
        {
            var message = await NextChatAsync(stream);
            message.GetProperty("memberId").GetGuid().Should().Be(guest.Member, "the sender is the caller's member, whatever the body says");
            message.GetProperty("guestNo").GetInt32().Should().Be(1);
            message.GetProperty("text").GetString().Should().Be(Text);
            message.GetProperty("sentAt").ValueKind.Should().Be(JsonValueKind.String);
            message.GetProperty("replay").GetBoolean().Should().BeFalse("it was sent while the stream was open");
        }

        // A late joiner (another guest) gets the chat so far right after its first snapshot.
        var late = await GuestAsync(scene);
        await using var lateStream = await RoomEventStream.OpenAsync(late.Client, _factory, scene.Room);
        await lateStream.NextSnapshotAsync();
        var replayed = await NextChatAsync(lateStream);
        replayed.GetProperty("text").GetString().Should().Be(Text);
        replayed.GetProperty("replay").GetBoolean().Should().BeTrue("it was in the room before this stream opened");

        await _factory.Logs.WaitForAsync(logsBefore, e => LogCapture.FullText(e).Contains("/chat", StringComparison.Ordinal), Ct);
        _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).Should().NotContain(l => l.Contains("chat-marker-5f1c", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chat_Refusals_NoStream409_Empty400_Stranger404()
    {
        var scene = await StartAsync();
        var guest = await GuestAsync(scene);
        var url = $"/api/rooms/{scene.Room}/chat";

        var noStream = await guest.Client.PostAsJsonAsync(url, new { text = "hi" }, Ct);
        noStream.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await noStream.ProblemCodeAsync(Ct)).Should().Be("Room.NoStream");

        await using var stream = await RoomEventStream.OpenAsync(guest.Client, _factory, scene.Room);
        await stream.NextSnapshotAsync();
        var empty = await guest.Client.PostAsJsonAsync(url, new { text = "  " }, Ct);
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await empty.ProblemCodeAsync(Ct)).Should().Be("Room.InvalidChat");
        (await guest.Client.PostAsJsonAsync(url, new { text = new string('a', 1001) }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (stranger, _) = await _factory.SignedInClientAsync("chat-stranger", Ct);
        using var anonymous = _factory.CreateBrowser();
        foreach (var client in new[] { stranger, anonymous })
        {
            var refused = await client.PostAsJsonAsync(url, new { text = "hi" }, Ct);
            refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await refused.ProblemCodeAsync(Ct)).Should().Be("Room.NotFound");
        }
    }

    private static async Task<JsonElement> NextChatAsync(RoomEventStream stream)
    {
        while (true)
        {
            var next = await stream.NextAsync();
            next.Should().NotBeNull("the stream ended before the chat message");
            if (next!.Value.Event == "chat")
            {
                return JsonDocument.Parse(next.Value.Data).RootElement;
            }
        }
    }

    private sealed record Scene(HttpClient Client, Guid Room, Guid Member, string Token);

    private sealed record Guest(HttpClient Client, Guid Member);

    private async Task<Scene> StartAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "ROOMCHAT1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("chat-owner", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var started = await (await client.PostAsJsonAsync("/api/rooms", new { caseId = @case.Id }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var room = started.GetProperty("roomId").GetGuid();
        var invite = await (await client.PostAsync($"/api/rooms/{room}/invite", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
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
}
