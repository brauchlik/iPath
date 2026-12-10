using System.Security.Cryptography;
using System.Text;
using iPath.Application.Rooms;
using iPath.Domain.Common;
using iPath.Infrastructure.Rooms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Rooms;

// AUDIO1, the audio part of the room store on its own (no host): who is in, the cap, the signalling rules and queues, the credentials.
public sealed class RoomAudioStoreTests
{
    private const string Secret = "test-secret-0123456789abcdef";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));

    private RoomStore NewStore(RoomAudioOptions? audio = null, RoomOptions? options = null) => new(
        _time,
        (options ?? new RoomOptions()) with { Audio = audio ?? Audio(Turn) });

    private const string TurnUrl = "turn:turn.example.org:3478?transport=udp";
    private const string StunUrl = "stun:stun.example.org:3478";

    private static readonly RoomIceServer Turn = new([TurnUrl], Secret);
    private static readonly RoomIceServer Stun = new([StunUrl], null);

    private static RoomAudioOptions Audio(params RoomIceServer[] servers) => new() { IceServers = servers };

    private static RoomCaller User(Guid id) => RoomCaller.User(id, "stamp");

    // The owner plus guests (one invitation, as many guests as asked); every one is a member in the room, with a stream open unless streams is false.
    // The owner has switched the voice room on (AUDIO2) unless audioOn is false.
    private static (Guid Room, RoomCaller Owner, Guid OwnerMember, List<(RoomCaller Caller, Guid Member)> Guests) Scene(RoomStore store, int guests, bool streams = true, bool audioOn = true)
    {
        var ownerId = Guid.NewGuid();
        var created = store.Create(ownerId, "stamp", "Owner", Guid.NewGuid(), Guid.NewGuid(), [], null).Value;
        var token = store.CreateInvite(created.RoomId, User(ownerId)).Value;
        var people = new List<(RoomCaller, Guid)>();
        for (var i = 0; i < guests; i++)
        {
            var joined = store.Join(created.RoomId, token, RoomCaller.None, null).Value;
            people.Add((RoomCaller.Guest(joined.GuestSecret), joined.MemberId));
        }

        if (streams)
        {
            // Audio needs a reachable member: everybody has the room's stream open (the store holds the subscriptions).
            store.Subscribe(created.RoomId, User(ownerId)).IsSuccess.Should().BeTrue();
            foreach (var (caller, _) in people)
            {
                store.Subscribe(created.RoomId, caller).IsSuccess.Should().BeTrue();
            }
        }

        if (audioOn && store.Options.Audio.Available)
        {
            store.SetAudio(created.RoomId, User(ownerId), true).IsSuccess.Should().BeTrue();
        }

        return (created.RoomId, User(ownerId), created.MemberId, people);
    }

    // ---- AUDIO2: the owner's voice-room switch ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public void VoiceRoom_StartsOff_AndWhileOff_JoinCredentialsAndSignalsAreRefused()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 1, audioOn: false);

        store.Snapshot(room, owner)!.AudioOn.Should().BeFalse();
        store.Snapshot(room, owner)!.AudioAvailable.Should().BeTrue();
        store.AudioJoin(room, owner).Error.Should().Be(RoomErrors.AudioOff);
        store.AudioJoin(room, guests[0].Caller).Error.Should().Be(RoomErrors.AudioOff);
        store.AudioCredentials(room, guests[0].Caller).Error.Should().Be(RoomErrors.AudioOff);
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "sdp").Error.Should().Be(RoomErrors.AudioOff);
        store.AudioJoin(room, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound, "a stranger still gets the one NotFound");

        store.SetAudio(room, owner, true).IsSuccess.Should().BeTrue();
        store.Snapshot(room, guests[0].Caller)!.AudioOn.Should().BeTrue("every member sees the switch");
        store.Snapshot(room, owner)!.Participants.Should().OnlyContain(p => !p.InAudio, "switching on joins nobody");
        store.AudioJoin(room, guests[0].Caller).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void VoiceRoom_OnlyTheOwnerSwitches_NotASignedInMember_NotTheGuestHoldingThePointer_NotAStranger()
    {
        var store = NewStore();
        var (room, owner, _, guests) = Scene(store, 1, audioOn: false);
        var token = store.CreateInvite(room, owner).Value;
        var memberUser = User(Guid.NewGuid());
        store.Join(room, token, memberUser, "Member").IsSuccess.Should().BeTrue();
        store.SetPresenter(room, guests[0].Caller, new RoomPresenterRequest(true, null)).IsSuccess.Should().BeTrue();

        store.SetAudio(room, memberUser, true).Error.Should().Be(RoomErrors.NotOwner);
        store.SetAudio(room, guests[0].Caller, true).Error.Should().Be(RoomErrors.NotOwner, "holding the pointer does not make the guest the owner");
        store.SetAudio(room, User(Guid.NewGuid()), true).Error.Should().Be(RoomErrors.NotFound);
        store.SetAudio(room, RoomCaller.None, true).Error.Should().Be(RoomErrors.NotFound);
        store.SetAudio(Guid.NewGuid(), owner, true).Error.Should().Be(RoomErrors.NotFound);
        store.Snapshot(room, owner)!.AudioOn.Should().BeFalse();

        store.SetAudio(room, owner, true).IsSuccess.Should().BeTrue();
        store.SetAudio(room, owner, true).IsSuccess.Should().BeTrue("switching to the state it has is harmless");
        store.Snapshot(room, owner)!.AudioOn.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void VoiceRoom_SwitchedOff_EndsTheAudioOfEveryMember_AndTheirQueuedMessages_AtOnce()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 2, streams: false);
        var ownerStream = store.Subscribe(room, owner).Value;
        var guestStreams = guests.Select(g => store.Subscribe(room, g.Caller).Value).ToList();
        store.AudioJoin(room, owner).IsSuccess.Should().BeTrue();
        foreach (var (caller, _) in guests)
        {
            store.AudioJoin(room, caller).IsSuccess.Should().BeTrue();
        }

        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "sdp").IsSuccess.Should().BeTrue();
        var before = store.Snapshot(room, owner)!.Version;

        store.SetAudio(room, owner, false).IsSuccess.Should().BeTrue();

        var snapshot = store.Snapshot(room, guests[1].Caller)!;
        snapshot.AudioOn.Should().BeFalse();
        snapshot.Version.Should().BeGreaterThan(before, "every open page is told");
        snapshot.Participants.Should().HaveCount(3).And.OnlyContain(p => !p.InAudio);
        ownerStream.TakeSignals().Should().BeEmpty("queued messages go with the audio");
        store.AudioJoin(room, guests[0].Caller).Error.Should().Be(RoomErrors.AudioOff);
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "sdp").Error.Should().Be(RoomErrors.AudioOff);
        snapshot.Participants.Should().HaveCount(3, "the room goes on: nobody left it");

        ownerStream.Dispose();
        guestStreams.ForEach(s => s.Dispose());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void VoiceRoom_ARoomOpenedAgain_StartsOff_AndWithoutIceServersItCannotBeSwitchedOn()
    {
        var store = NewStore();
        var ownerId = Guid.NewGuid();
        var first = store.Create(ownerId, "stamp", "Owner", Guid.NewGuid(), Guid.NewGuid(), [], null).Value;
        store.SetAudio(first.RoomId, User(ownerId), true).IsSuccess.Should().BeTrue();
        store.Close(first.RoomId, User(ownerId)).IsSuccess.Should().BeTrue();

        var again = store.Create(ownerId, "stamp", "Owner", Guid.NewGuid(), Guid.NewGuid(), [], null).Value;
        store.Snapshot(again.RoomId, User(ownerId))!.AudioOn.Should().BeFalse();

        var none = NewStore(new RoomAudioOptions());
        var (room, owner, _, _) = Scene(none, 0);
        none.SetAudio(room, owner, true).Error.Should().Be(RoomErrors.AudioUnavailable);
        none.Snapshot(room, owner)!.AudioOn.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Credentials_Turn_AMember_GetsTheCoturnRestScheme_WithTheSecretNowhereInTheAnswer()
    {
        var store = NewStore(options: new RoomOptions { Timeout = TimeSpan.FromHours(2) });
        var (room, owner, member, _) = Scene(store, 0);

        var credentials = store.AudioCredentials(room, owner).Value;

        var expires = _time.GetUtcNow().AddMinutes(60);
        credentials.ExpiresAt.Should().Be(expires);
        var server = credentials.IceServers.Should().ContainSingle().Which;
        server.Urls.Should().Equal(TurnUrl);
        server.Username.Should().Be($"{expires.ToUnixTimeSeconds()}:{member}");
        server.Credential.Should().Be(Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(server.Username!))));
        System.Text.Json.JsonSerializer.Serialize(credentials).Should().NotContain(Secret);
        credentials.ToString().Should().NotContain(Secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Credentials_StunOnly_HasNoCredentialsAndNoExpiry_AndAudioIsAvailable()
    {
        var store = NewStore(Audio(Stun));
        var (room, owner, _, _) = Scene(store, 0);

        var credentials = store.AudioCredentials(room, owner).Value;

        credentials.ExpiresAt.Should().BeNull();
        credentials.IceServers.Should().ContainSingle().Which.Should().BeEquivalentTo(new RoomIceServerDto([StunUrl], null, null));
        store.Snapshot(room, owner)!.AudioAvailable.Should().BeTrue("a STUN server alone is enough to offer audio");
        store.AudioJoin(room, owner).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Credentials_Mixed_StunAsItIs_TurnWithCredentials_AnEntryWithBothSplitsInTwo_EachTurnEntryWithItsOwnSecret()
    {
        var other = "another-secret-0123456789abcd";
        var store = NewStore(Audio(Stun, new RoomIceServer([StunUrl, TurnUrl], Secret), new RoomIceServer(["turns:turn2.example.org:5349"], other)), new RoomOptions { Timeout = TimeSpan.FromHours(2) });
        var (room, owner, _, _) = Scene(store, 0);

        var servers = store.AudioCredentials(room, owner).Value.IceServers;

        servers.Select(s => (string.Join(',', s.Urls), s.Username is not null)).Should().Equal(
            ((string, bool))(StunUrl, false), (StunUrl, false), (TurnUrl, true), ("turns:turn2.example.org:5349", true));
        servers[2].Credential.Should().NotBe(servers[3].Credential, "each TURN entry is signed with its own secret");
        servers[3].Credential.Should().Be(Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(other), Encoding.UTF8.GetBytes(servers[3].Username!))));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Credentials_LastTheConfiguredMinutes_EvenLateInTheRoomsInactivityWindow_AndStrangersAndClosedRoomsGetTheOneNotFound()
    {
        var store = NewStore(options: new RoomOptions { Timeout = TimeSpan.FromMinutes(30) });
        var (room, owner, _, _) = Scene(store, 0);
        _time.Advance(TimeSpan.FromMinutes(25));

        var credentials = store.AudioCredentials(room, owner).Value;

        credentials.ExpiresAt.Should().Be(_time.GetUtcNow().AddMinutes(60), "the room's own timeout is inactivity: an active room outlives a shorter credential");
        store.AudioCredentials(room, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        store.AudioCredentials(room, RoomCaller.None).Error.Should().Be(RoomErrors.NotFound);
        store.Close(room, owner).IsSuccess.Should().BeTrue();
        store.AudioCredentials(room, owner).Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_WithoutAnOpenStream_IsRefused_AStrangerStillGetsTheOneNotFound_AndAStreamMakesItWork()
    {
        var store = NewStore();
        var (room, owner, _, guests) = Scene(store, 1, streams: false);

        store.AudioJoin(room, owner).Error.Should().Be(RoomErrors.NoStream);
        store.AudioJoin(room, guests[0].Caller).Error.Should().Be(RoomErrors.NoStream);
        store.AudioJoin(room, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        store.AudioJoin(room, RoomCaller.None).Error.Should().Be(RoomErrors.NotFound);
        store.Snapshot(room, owner)!.Participants.Should().OnlyContain(p => !p.InAudio);

        using var stream = store.Subscribe(room, owner).Value;
        store.AudioJoin(room, owner).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Audio_WithNoIceServerListed_IsUnavailable_AndTheSnapshotSaysSo()
    {
        var store = NewStore(new RoomAudioOptions());
        var (room, owner, _, _) = Scene(store, 0);

        store.AudioCredentials(room, owner).Error.Should().Be(RoomErrors.AudioUnavailable);
        store.AudioJoin(room, owner).Error.Should().Be(RoomErrors.AudioUnavailable);
        store.Snapshot(room, owner)!.AudioAvailable.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_TheSeventhMember_IsRefused_AndTheRoomShowsFull_UntilSomeoneLeaves()
    {
        var store = NewStore();
        var (room, owner, _, guests) = Scene(store, 6);
        store.AudioJoin(room, owner).IsSuccess.Should().BeTrue();
        foreach (var (caller, _) in guests.Take(5))
        {
            store.AudioJoin(room, caller).IsSuccess.Should().BeTrue();
        }

        var snapshot = store.Snapshot(room, owner)!;
        snapshot.AudioFull.Should().BeTrue();
        snapshot.Participants.Count(p => p.InAudio).Should().Be(6);
        store.AudioJoin(room, guests[5].Caller).Error.Should().Be(RoomErrors.AudioFull);
        store.Snapshot(room, guests[5].Caller)!.Participants.Single(p => p.Id == guests[5].Member).InAudio.Should().BeFalse("the seventh still follows the room");

        store.AudioLeave(room, guests[0].Caller).IsSuccess.Should().BeTrue();
        store.Snapshot(room, owner)!.AudioFull.Should().BeFalse();
        store.AudioJoin(room, guests[5].Caller).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_ListsTheEarlierMembersOnly_SoOfTwoThereIsOneOfferer_AndJoiningAgainIsHarmless()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 2);

        var first = store.AudioJoin(room, owner).Value;
        var second = store.AudioJoin(room, guests[0].Caller).Value;
        var third = store.AudioJoin(room, guests[1].Caller).Value;
        var again = store.AudioJoin(room, guests[0].Caller).Value;

        first.Peers.Should().BeEmpty();
        second.Peers.Should().Equal(ownerMember);
        third.Peers.Should().BeEquivalentTo([ownerMember, guests[0].Member]);
        again.Peers.Should().BeEquivalentTo([ownerMember, guests[1].Member]);
        store.Snapshot(room, owner)!.Participants.Count(p => p.InAudio).Should().Be(3);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AudioState_EndsWithLeavingTheAudio_TheRoom_BeingRemoved_AndTheRoomClosing()
    {
        var store = NewStore();
        var (room, owner, _, guests) = Scene(store, 3);
        store.AudioJoin(room, owner);
        foreach (var (caller, _) in guests)
        {
            store.AudioJoin(room, caller);
        }

        store.AudioLeave(room, guests[0].Caller);
        store.Leave(room, guests[1].Caller);
        store.RemoveMember(room, guests[2].Member);

        var snapshot = store.Snapshot(room, owner)!;
        snapshot.Participants.Where(p => p.InAudio).Select(p => p.Id).Should().Equal(snapshot.You.MemberId);
        store.Close(room, owner);
        store.AudioJoin(room, owner).Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AudioState_EndsWhenTheMembersLastStreamEnds_AndQueuedMessagesOfTheirsGoWithIt()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 1, streams: false);
        var ownerStream = store.Subscribe(room, owner).Value;
        var guestStream = store.Subscribe(room, guests[0].Caller).Value;
        store.AudioJoin(room, owner);
        store.AudioJoin(room, guests[0].Caller);
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "sdp").IsSuccess.Should().BeTrue();

        guestStream.Dispose();

        store.Snapshot(room, owner)!.Participants.Single(p => p.Id == guests[0].Member).InAudio.Should().BeFalse();
        ownerStream.TakeSignals().Should().BeEmpty("the offer of a member who left the audio is not delivered");
        ownerStream.Dispose();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Signal_GoesFromAnAudioMemberToAnotherOfTheSameRoom_WithTheSenderSetByTheServer_InOrder()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 1);
        store.AudioJoin(room, owner);
        store.AudioJoin(room, guests[0].Caller);
        using var stream = store.Subscribe(room, owner).Value;

        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "sdp-1").IsSuccess.Should().BeTrue();
        store.SendSignal(room, guests[0].Caller, ownerMember, "candidate", "c-1").IsSuccess.Should().BeTrue();
        store.SendSignal(room, guests[0].Caller, ownerMember, "candidate", "c-2").IsSuccess.Should().BeTrue();

        stream.Incoming.TryRead(out _).Should().BeTrue();
        var taken = stream.TakeSignals();
        taken.Select(s => (s.From, s.Kind, s.Data)).Should().Equal(
            (guests[0].Member, "offer", "sdp-1"), (guests[0].Member, "candidate", "c-1"), (guests[0].Member, "candidate", "c-2"));
        stream.TakeSignals().Should().BeEmpty("a message is delivered once");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Signal_Refusals_NotInAudio_PeerGone_OtherRoom_BadKind_TooLarge_Self_Stranger()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 2);
        var (otherRoom, otherOwner, otherMember, _) = Scene(store, 0);
        store.AudioJoin(room, owner);
        store.AudioJoin(room, guests[0].Caller);
        store.AudioJoin(otherRoom, otherOwner);

        store.SendSignal(room, guests[1].Caller, ownerMember, "offer", "x").Error.Should().Be(RoomErrors.NotInAudio, "a member who is not in the audio cannot send");
        store.SendSignal(room, guests[0].Caller, guests[1].Member, "offer", "x").Error.Should().Be(RoomErrors.AudioPeerGone, "the receiver is not in the audio");
        store.SendSignal(room, guests[0].Caller, otherMember, "offer", "x").Error.Should().Be(RoomErrors.AudioPeerGone, "a member of another room is nobody here");
        store.SendSignal(room, guests[0].Caller, Guid.NewGuid(), "offer", "x").Error.Should().Be(RoomErrors.AudioPeerGone);
        store.SendSignal(room, guests[0].Caller, ownerMember, "hello", "x").Error.Code.Should().Be("Room.InvalidSignal");
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", new string('a', (16 * 1024) + 1)).Error.Code.Should().Be("Room.InvalidSignal");
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "").Error.Code.Should().Be("Room.InvalidSignal");
        store.SendSignal(room, guests[0].Caller, guests[0].Member, "offer", "x").Error.Code.Should().Be("Room.InvalidSignal");
        store.SendSignal(room, User(Guid.NewGuid()), ownerMember, "offer", "x").Error.Should().Be(RoomErrors.NotFound);
        store.SendSignal(room, otherOwner, ownerMember, "offer", "x").Error.Should().Be(RoomErrors.NotFound, "a member of another room is a stranger here");
        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", new string('a', 16 * 1024)).IsSuccess.Should().BeTrue("exactly the limit is allowed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Signal_AFullQueue_DropsTheSendersOwnOldest_AndCountsIt_NeverTheOthers()
    {
        var store = NewStore(Audio(Turn) with { MaxQueuedSignals = 3 });
        var (room, owner, ownerMember, guests) = Scene(store, 2);
        store.AudioJoin(room, owner);
        store.AudioJoin(room, guests[0].Caller);
        store.AudioJoin(room, guests[1].Caller);
        using var stream = store.Subscribe(room, owner).Value;

        store.SendSignal(room, guests[0].Caller, ownerMember, "candidate", "a1");
        store.SendSignal(room, guests[1].Caller, ownerMember, "candidate", "b1");
        store.SendSignal(room, guests[0].Caller, ownerMember, "candidate", "a2");
        store.SendSignal(room, guests[0].Caller, ownerMember, "candidate", "a3");

        stream.TakeSignals().Select(s => s.Data).Should().Equal("b1", "a2", "a3");
        store.SignalsDropped.Should().Be(1);
        store.SignalsQueued.Should().Be(4);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Signal_OnlyTheNewestStreamOfAMemberTakesTheMessages()
    {
        var store = NewStore();
        var (room, owner, ownerMember, guests) = Scene(store, 1, streams: false);
        using var older = store.Subscribe(room, owner).Value;
        using var newer = store.Subscribe(room, owner).Value;
        store.Subscribe(room, guests[0].Caller);
        store.AudioJoin(room, owner);
        store.AudioJoin(room, guests[0].Caller);

        store.SendSignal(room, guests[0].Caller, ownerMember, "offer", "x");

        older.TakeSignals().Should().BeEmpty();
        newer.TakeSignals().Should().ContainSingle();
    }

    private static RoomAudioOptions Configured(params (string Key, string Value)[] settings) => RoomSettings.FromConfiguration(
        new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(s => "Rooms:Audio:" + s.Key, s => (string?)s.Value)).Build()).Audio;

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Settings_NothingListed_IsNoAudio_AnEnvironmentStyleCommaListAndIndexedEntriesBothWork()
    {
        Configured().Available.Should().BeFalse("the repo default lists no server");
        Configured(("MaxMembers", "4")).IceServers.Should().BeEmpty();

        var fromEnvironment = Configured(("IceServers:0:Urls", StunUrl + ", stun:stun2.example.org:3478"), ("IceServers:1:Urls", TurnUrl), ("IceServers:1:Secret", Secret));
        fromEnvironment.IceServers.Select(e => e.Urls.Count).Should().Equal(2, 1);
        fromEnvironment.HasTurn.Should().BeTrue();
        Configured(("IceServers:0:Urls:0", StunUrl)).HasTurn.Should().BeFalse();
        Configured(("IceServers:0:Urls", ""), ("IceServers:0:Secret", ""), ("IceServers:1:Urls", ""), ("IceServers:1:Secret", "")).Available.Should().BeFalse("empty values passed through by a compose file are no entry");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://example.org", null)]
    [InlineData("turn:turn.example.org:3478", null)]
    [InlineData("turn:turn.example.org:3478", "short")]
    [InlineData("stun:stun.example.org:3478", "a-secret-that-has-no-turn-address")]
    [InlineData("", "a-secret-with-no-address-at-all")]
    public void Settings_AMalformedEntry_StopsTheHost(string urls, string? secret)
    {
        var settings = new List<(string, string)> { ("IceServers:0:Urls", urls) };
        if (secret is not null)
        {
            settings.Add(("IceServers:0:Secret", secret));
        }

        var configure = () => Configured([.. settings]);

        var message = configure.Should().Throw<InvalidOperationException>().Which.Message;
        message.Should().Contain("Rooms:Audio");
        if (secret is not null)
        {
            message.Should().NotContain(secret);
        }
    }
}
