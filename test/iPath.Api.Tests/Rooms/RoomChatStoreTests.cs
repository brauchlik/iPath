using iPath.Application.Rooms;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Rooms;

// ROOMCHAT1, the chat part of the room store on its own (no host): who may write, the limits, the 200 cap, late joiners, the end of the room.
public sealed class RoomChatStoreTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));

    private static RoomCaller User(Guid id) => RoomCaller.User(id, "stamp");

    // The owner and one guest, both with a stream open (the store holds the subscriptions) unless streams is false.
    private (RoomStore Store, Guid Room, RoomCaller Owner, RoomCaller Guest, Guid GuestMember, string Token) Scene(bool streams = true)
    {
        var store = new RoomStore(_time, new RoomOptions());
        var ownerId = Guid.NewGuid();
        var created = store.Create(ownerId, "stamp", "Owner", Guid.NewGuid(), Guid.NewGuid(), [], null).Value;
        var token = store.CreateInvite(created.RoomId, User(ownerId)).Value;
        var joined = store.Join(created.RoomId, token, RoomCaller.None, null).Value;
        var guest = RoomCaller.Guest(joined.GuestSecret);
        if (streams)
        {
            store.Subscribe(created.RoomId, User(ownerId)).IsSuccess.Should().BeTrue();
            store.Subscribe(created.RoomId, guest).IsSuccess.Should().BeTrue();
        }

        return (store, created.RoomId, User(ownerId), guest, joined.MemberId, token);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Send_EveryMemberMayWrite_TheTextIsCleaned_AndTheSenderIsTheCallersMember()
    {
        var (store, room, owner, guest, guestMember, _) = Scene();
        var stream = store.Subscribe(room, owner).Value;

        var sent = store.SendChat(room, guest, "  hello\r\nthere\u0007\t!  ").Value;
        sent.MemberId.Should().Be(guestMember);
        sent.Name.Should().BeNull();
        sent.GuestNo.Should().Be(1);
        sent.Text.Should().Be("hello\nthere!", "line breaks stay, other control characters go, the text is trimmed");
        store.SendChat(room, owner, "<b>hi</b>").Value.Name.Should().Be("Owner");

        stream.TakeChat().Select(m => m.Text).Should().Equal("hello\nthere!", "<b>hi</b>");
        stream.TakeChat().Should().BeEmpty("a stream gets each message once");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Send_EmptyTooLongRateAndStrangers_AreRefused()
    {
        var (store, room, owner, guest, _, _) = Scene();

        store.SendChat(room, owner, null).Error.Code.Should().Be("Room.InvalidChat");
        store.SendChat(room, owner, " \r\n\u0001 ").Error.Code.Should().Be("Room.InvalidChat");
        store.SendChat(room, owner, new string('a', RoomOptions.ChatMaxChars + 1)).Error.Code.Should().Be("Room.InvalidChat");
        store.SendChat(room, owner, new string('a', RoomOptions.ChatMaxChars)).IsSuccess.Should().BeTrue();

        for (var i = 1; i < RoomOptions.ChatBurst; i++)
        {
            store.SendChat(room, owner, $"m{i}").IsSuccess.Should().BeTrue();
        }

        store.SendChat(room, owner, "one too many").Error.Should().Be(RoomErrors.ChatRateLimited);
        store.SendChat(room, guest, "the guest has its own budget").IsSuccess.Should().BeTrue();
        _time.Advance(RoomOptions.ChatWindow);
        store.SendChat(room, owner, "again").IsSuccess.Should().BeTrue();

        store.SendChat(room, User(Guid.NewGuid()), "stranger").Error.Should().Be(RoomErrors.NotFound);
        store.SendChat(room, RoomCaller.None, "anonymous").Error.Should().Be(RoomErrors.NotFound);
        store.SendChat(room, RoomCaller.Guest("not-a-secret"), "wrong cookie").Error.Should().Be(RoomErrors.NotFound);
        store.SendChat(Guid.NewGuid(), owner, "no room").Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Send_AMemberWithoutAnOpenStream_IsRefused()
    {
        var (store, room, owner, guest, _, _) = Scene(streams: false);

        store.SendChat(room, owner, "hi").Error.Should().Be(RoomErrors.ChatNoStream);
        store.SendChat(room, guest, "hi").Error.Should().Be(RoomErrors.ChatNoStream);
        using var stream = store.Subscribe(room, guest).Value;
        store.SendChat(room, guest, "hi").IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Chat_KeepsTheLast200_ALateJoinerGetsThem_AndTheyGoWithTheRoom()
    {
        var (store, room, owner, _, _, token) = Scene();
        var total = RoomOptions.ChatMaxMessages + 3;
        for (var i = 0; i < total; i++)
        {
            store.SendChat(room, owner, $"m{i}").IsSuccess.Should().BeTrue();
            _time.Advance(TimeSpan.FromSeconds(3));
        }

        var lateId = Guid.NewGuid();
        store.Join(room, token, User(lateId), "Late").IsSuccess.Should().BeTrue();
        var late = store.Subscribe(room, User(lateId)).Value;
        var seen = late.TakeChat();
        seen.Should().HaveCount(RoomOptions.ChatMaxMessages);
        seen[0].Text.Should().Be("m3", "the oldest go first");
        seen[^1].Text.Should().Be($"m{total - 1}");

        store.Close(room, owner).IsSuccess.Should().BeTrue();
        late.TakeChat().Should().BeEmpty();
        store.Join(room, token, User(lateId), "Late").Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Chat_AMemberWhoLeft_GetsNothingMore_FromAStreamStillHeld()
    {
        var (store, room, owner, guest, _, _) = Scene();
        var guestStream = store.Subscribe(room, guest).Value;
        store.Leave(room, guest).IsSuccess.Should().BeTrue();

        store.SendChat(room, owner, "after you left").IsSuccess.Should().BeTrue();
        guestStream.TakeChat().Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Message_ToString_NeverCarriesTheText()
    {
        new RoomChatMessage(Guid.NewGuid(), Guid.NewGuid(), "Name", null, "secret text", _time.GetUtcNow()).ToString().Should().NotContain("secret text").And.NotContain("Name");
        new RoomChatRequest("secret text").ToString().Should().NotContain("secret text");
    }
}
