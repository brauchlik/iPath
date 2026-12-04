using iPath.Application.Rooms;
using iPath.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace iPath.Api.Tests.Rooms;

// CR1, the room store on its own (no host, no database): rule tables C, J, I, S, T and the limits of R, driven with the fake clock. The
// host tests (RoomTests) check the same rules through the routes.
public sealed class RoomStoreTests
{
    private static readonly Guid CaseA = Guid.NewGuid();
    private static readonly Guid CaseB = Guid.NewGuid();
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly Guid Image1 = Guid.NewGuid();
    private static readonly Guid Image2 = Guid.NewGuid();

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero));

    private RoomStore NewStore(RoomOptions? options = null) => new(_time, options ?? new RoomOptions());

    private static RoomCaller User(Guid id) => RoomCaller.User(id, "stamp");

    private static (RoomJoined Room, Guid Owner) Start(RoomStore store, Guid? owner = null)
    {
        var id = owner ?? Guid.NewGuid();
        var created = store.Create(id, "stamp", "Owner", CaseA, Group, [Image1, Image2], Image1);
        created.IsSuccess.Should().BeTrue();
        return (created.Value, id);
    }

    private static (RoomJoined Joined, string Token) JoinAsGuest(RoomStore store, Guid room, Guid owner)
    {
        var token = store.CreateInvite(room, User(owner)).Value;
        return (store.Join(room, token, RoomCaller.None, null).Value, token);
    }

    private static Guid JoinMember(RoomStore store, Guid room, Guid owner)
    {
        var token = store.CreateInvite(room, User(owner)).Value;
        var user = Guid.NewGuid();
        store.Join(room, token, User(user), "Member").IsSuccess.Should().BeTrue();
        return user;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Create_Owner_IsOwnerAndPresenterAndTheCaseIsPresented()
    {
        var store = NewStore();

        var (room, owner) = Start(store);

        var snapshot = store.Snapshot(room.RoomId, User(owner))!;
        snapshot.You.Should().Be(new RoomYou(room.MemberId, true, true, false));
        snapshot.CaseId.Should().Be(CaseA);
        snapshot.ImageId.Should().Be(Image1);
        snapshot.OwnerPresent.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Create_BeyondTheRoomsOfOneUser_TooManyRooms()
    {
        var store = NewStore(new RoomOptions { MaxRoomsPerUser = 2 });
        var owner = Guid.NewGuid();
        Start(store, owner);
        Start(store, owner);

        var third = store.Create(owner, "stamp", "Owner", CaseA, Group, [], null);

        third.Error.Should().Be(RoomErrors.TooManyRooms);
        Start(store).Room.Should().NotBeNull("another user is not held back");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Create_BeyondTheRoomsOfTheServer_Full()
    {
        var store = NewStore(new RoomOptions { MaxRooms = 3 });
        for (var i = 0; i < 3; i++)
        {
            Start(store);
        }

        store.Create(Guid.NewGuid(), "stamp", "Owner", CaseA, Group, [], null).Error.Should().Be(RoomErrors.Full);
        store.RoomCount.Should().Be(3);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-the-token")]
    public void Join_MissingOrWrongToken_IsTheOneNotFound_ForAMemberAndAGuest(string? token)
    {
        var store = NewStore();
        var (room, _) = Start(store);

        store.Join(room.RoomId, token, User(Guid.NewGuid()), "X").Error.Should().Be(RoomErrors.NotFound);
        store.Join(room.RoomId, token, RoomCaller.None, null).Error.Should().Be(RoomErrors.NotFound);
        store.Join(Guid.NewGuid(), token, RoomCaller.None, null).Error.Should().Be(RoomErrors.NotFound, "an unknown room answers the same");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_GuestWithToken_GetsASecret_AndAReloadIsTheSameMember()
    {
        var store = NewStore();
        var (room, owner) = Start(store);

        var (guest, token) = JoinAsGuest(store, room.RoomId, owner);
        var again = store.Join(room.RoomId, null, RoomCaller.Guest(guest.GuestSecret), null).Value;

        guest.GuestSecret.Should().NotBeNullOrEmpty().And.NotBe(token);
        guest.GuestSecret!.Length.Should().BeGreaterThanOrEqualTo(43, "256 bits in base64url");
        again.MemberId.Should().Be(guest.MemberId);
        again.GuestSecret.Should().BeNull();
        store.Snapshot(room.RoomId, User(owner))!.Participants.Should().HaveCount(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_TheOwnerWithoutAToken_ComesBackAsTheOwner()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        JoinMember(store, room.RoomId, owner);
        store.Leave(room.RoomId, User(owner));

        var back = store.Join(room.RoomId, null, User(owner), "Owner");

        back.Value.IsOwner.Should().BeTrue();
        store.Snapshot(room.RoomId, User(owner))!.OwnerPresent.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_BeyondTheMembersOrTheGuests_MembersFull()
    {
        var store = NewStore(new RoomOptions { MaxMembers = 3, MaxGuests = 1 });
        var (room, owner) = Start(store);
        var token = store.CreateInvite(room.RoomId, User(owner)).Value;
        store.Join(room.RoomId, token, RoomCaller.None, null).IsSuccess.Should().BeTrue();

        store.Join(room.RoomId, token, RoomCaller.None, null).Error.Should().Be(RoomErrors.MembersFull, "one guest at most");
        store.Join(room.RoomId, token, User(Guid.NewGuid()), "A").IsSuccess.Should().BeTrue();
        store.Join(room.RoomId, token, User(Guid.NewGuid()), "B").Error.Should().Be(RoomErrors.MembersFull, "three members at most");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Join_TheOwnerComingBackAtTheMemberCap_IsNeverLockedOut()
    {
        var store = NewStore(new RoomOptions { MaxMembers = 2 });
        var (room, owner) = Start(store);
        var token = store.CreateInvite(room.RoomId, User(owner)).Value;
        store.Join(room.RoomId, token, User(Guid.NewGuid()), "A").IsSuccess.Should().BeTrue();
        store.Leave(room.RoomId, User(owner));
        store.Join(room.RoomId, token, User(Guid.NewGuid()), "B").IsSuccess.Should().BeTrue();

        store.Join(room.RoomId, token, User(Guid.NewGuid()), "C").Error.Should().Be(RoomErrors.MembersFull);
        var back = store.Join(room.RoomId, null, User(owner), "Owner");

        back.Value.IsOwner.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Close_OnlyTheOwner_TheRoomInvitationsAndStreamsAreGone()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        var (guest, token) = JoinAsGuest(store, room.RoomId, owner);
        using var stream = store.Subscribe(room.RoomId, User(member)).Value;

        store.Close(room.RoomId, User(member)).Error.Should().Be(RoomErrors.NotOwner);
        store.Close(room.RoomId, RoomCaller.Guest(guest.GuestSecret)).Error.Should().Be(RoomErrors.NotOwner);
        store.Close(room.RoomId, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        store.Close(room.RoomId, User(owner)).IsSuccess.Should().BeTrue();

        store.RoomCount.Should().Be(0);
        stream.Reason.Should().Be("closed:ownerClosed");
        store.Join(room.RoomId, token, RoomCaller.None, null).Error.Should().Be(RoomErrors.NotFound);
        store.Close(room.RoomId, User(owner)).Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presenter_BeyondTheMemberBucket_IsRefused()
    {
        var store = NewStore(new RoomOptions { SyncPerSecond = 1, SyncBurst = 3 });
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);

        var results = Enumerable.Range(0, 4).Select(_ => store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(true, null))).ToList();

        results.Take(3).Should().OnlyContain(r => r.IsSuccess);
        results[3].Error.Should().Be(RoomErrors.RateLimited);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ToString_OfTheRecordsThatCarryASecret_NeverShowsIt()
    {
        var id = Guid.NewGuid();
        var texts = new object[]
        {
            new JoinRoom(id, "token-secret-1", RoomCaller.Guest("cookie-secret-2")),
            RoomCaller.Guest("cookie-secret-2"),
            RoomCaller.User(id, "stamp-secret-3"),
            new RoomJoined(id, id, false, "cookie-secret-2"),
            new GetRoomImage(id, RoomCaller.Guest("cookie-secret-2"), id),
            new StartRoom(id, "stamp-secret-3"),
            new SwitchRoomCase(id, id, "stamp-secret-3"),
            new CloseRoom(id, "stamp-secret-3"),
            new GetRoomCandidates(id, "stamp-secret-3"),
            new CreateRoomInvite(id, "stamp-secret-3"),
            new RoomCheckMember(id, id, "stamp-secret-3"),
        }.Select(o => o.ToString()!).ToList();

        texts.Should().NotContain(t => t.Contains("secret"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Invite_OnlyTheOwner_AndAtMostSoMany()
    {
        var store = NewStore(new RoomOptions { MaxInvites = 2 });
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);

        store.CreateInvite(room.RoomId, User(member)).Error.Should().Be(RoomErrors.NotOwner);
        store.CreateInvite(room.RoomId, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        store.CreateInvite(room.RoomId, RoomCaller.None).Error.Should().Be(RoomErrors.NotFound);
        store.CreateInvite(room.RoomId, User(owner)).IsSuccess.Should().BeTrue();
        store.CreateInvite(room.RoomId, User(owner)).Error.Should().Be(RoomErrors.TooManyInvites, "one was already made by JoinMember");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sync_ByANonPresenter_IsRefusedAndChangesNothing()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        var before = store.Snapshot(room.RoomId, User(owner))!;

        var result = store.Sync(room.RoomId, User(member), new RoomSync(Image2, new RoomViewport(0.1, 0.2, 3), new RoomPointer(0.5, 0.5, true)));

        result.Error.Should().Be(RoomErrors.NotPresenter);
        var after = store.Snapshot(room.RoomId, User(owner))!;
        after.Version.Should().Be(before.Version);
        after.Viewport.Should().BeNull();
        after.ImageId.Should().Be(Image1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sync_ByThePresenter_ChangesTheSharedView_AndAnImageChangeResetsTheViewport()
    {
        var store = NewStore();
        var (room, owner) = Start(store);

        store.Sync(room.RoomId, User(owner), new RoomSync(null, new RoomViewport(0.1, 0.2, 3), new RoomPointer(0.4, 0.5, true))).IsSuccess.Should().BeTrue();
        var viewed = store.Snapshot(room.RoomId, User(owner))!;
        store.Sync(room.RoomId, User(owner), new RoomSync(Image2, null, null)).IsSuccess.Should().BeTrue();
        var next = store.Snapshot(room.RoomId, User(owner))!;

        viewed.Viewport.Should().Be(new RoomViewport(0.1, 0.2, 3));
        viewed.Pointer.Should().Be(new RoomPointer(0.4, 0.5, true));
        next.ImageId.Should().Be(Image2);
        next.Viewport.Should().BeNull();
        next.Version.Should().BeGreaterThan(viewed.Version);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("image", 0, 0, 1)]
    [InlineData("view", 0, 0, 0)]
    [InlineData("view", 0, 0, -1)]
    [InlineData("view", 0, 0, double.NaN)]
    [InlineData("view", 0, 0, double.PositiveInfinity)]
    [InlineData("view", 0, 0, 20_000)]
    [InlineData("view", 1_000_001, 0, 1)]
    [InlineData("view", 0, double.NegativeInfinity, 1)]
    [InlineData("pointer", double.NaN, 0, 1)]
    [InlineData("pointer", 0, 5_000, 1)]
    public void Sync_ImplausibleValues_AreRefused(string what, double x, double y, double zoom)
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var sync = what switch
        {
            "image" => new RoomSync(Guid.NewGuid(), null, null),
            "view" => new RoomSync(null, new RoomViewport(x, y, zoom), null),
            _ => new RoomSync(null, null, new RoomPointer(x, y, true)),
        };

        var result = store.Sync(room.RoomId, User(owner), sync);

        result.Error.Code.Should().Be("Room.InvalidSync");
        store.Snapshot(room.RoomId, User(owner))!.Viewport.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sync_BeyondTheRatePerSecond_IsRefused_AndTheBucketRefills()
    {
        var store = NewStore(new RoomOptions { SyncPerSecond = 2, SyncBurst = 3 });
        var (room, owner) = Start(store);
        RoomSync Move(double x) => new(null, new RoomViewport(x, 0, 1), null);

        var first = Enumerable.Range(0, 3).Select(i => store.Sync(room.RoomId, User(owner), Move(i)).IsSuccess).ToList();
        var fourth = store.Sync(room.RoomId, User(owner), Move(9));
        _time.Advance(TimeSpan.FromSeconds(1));
        var later = store.Sync(room.RoomId, User(owner), Move(10));

        first.Should().OnlyContain(ok => ok);
        fourth.Error.Should().Be(RoomErrors.RateLimited);
        later.IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presenter_AnySignedInMemberTakes_AndThePresenterHandsOver()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        var other = JoinMember(store, room.RoomId, owner);

        store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(true, null)).IsSuccess.Should().BeTrue();
        var memberId = store.Snapshot(room.RoomId, User(member))!.You.MemberId;
        var otherId = store.Snapshot(room.RoomId, User(other))!.You.MemberId;
        store.SetPresenter(room.RoomId, User(owner), new RoomPresenterRequest(null, otherId)).Error.Should().Be(RoomErrors.NotPresenter, "the owner no longer presents");
        store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(null, otherId)).IsSuccess.Should().BeTrue();

        var snapshot = store.Snapshot(room.RoomId, User(owner))!;
        snapshot.Participants.Single(p => p.IsPresenter).Id.Should().Be(otherId);
        snapshot.Participants.Count(p => p.IsPresenter).Should().Be(1, "one presenter at a time");
        memberId.Should().NotBe(otherId);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presenter_HandOverToAStranger_IsNotFound()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        JoinAsGuest(store, room.RoomId, owner);

        store.SetPresenter(room.RoomId, User(owner), new RoomPresenterRequest(null, Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        store.SetPresenter(room.RoomId, RoomCaller.None, new RoomPresenterRequest(true, null)).Error.Should().Be(RoomErrors.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presenter_HandOverToAGuest_Works_AndTheGuestSyncsButCannotSwitchOrClose()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var (guest, _) = JoinAsGuest(store, room.RoomId, owner);
        var caller = RoomCaller.Guest(guest.GuestSecret);

        store.SetPresenter(room.RoomId, User(owner), new RoomPresenterRequest(null, guest.MemberId)).IsSuccess.Should().BeTrue();

        store.Snapshot(room.RoomId, User(owner))!.Participants.Single(p => p.IsPresenter).Id.Should().Be(guest.MemberId);
        store.Sync(room.RoomId, caller, new RoomSync(null, new RoomViewport(0.1, 0.1, 2), null)).IsSuccess.Should().BeTrue();
        store.Switch(room.RoomId, caller, Guid.NewGuid(), [], null).Error.Should().Be(RoomErrors.NotOwner);
        store.Close(room.RoomId, caller).Error.Should().Be(RoomErrors.NotOwner);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presenter_AGuestTakesIt_FromTheOwner_AndSyncsTheView_ButCannotSwitchOrClose()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var (guest, _) = JoinAsGuest(store, room.RoomId, owner);
        var caller = RoomCaller.Guest(guest.GuestSecret);

        store.SetPresenter(room.RoomId, caller, new RoomPresenterRequest(true, null)).IsSuccess.Should().BeTrue();

        var snapshot = store.Snapshot(room.RoomId, User(owner))!;
        snapshot.Participants.Single(p => p.IsPresenter).Id.Should().Be(guest.MemberId);
        store.Sync(room.RoomId, caller, new RoomSync(null, new RoomViewport(0.1, 0.1, 2), null)).IsSuccess.Should().BeTrue();
        store.Switch(room.RoomId, caller, Guid.NewGuid(), [], null).Error.Should().Be(RoomErrors.NotOwner);
        store.Close(room.RoomId, caller).Error.Should().Be(RoomErrors.NotOwner);
        store.SetPresenter(room.RoomId, User(owner), new RoomPresenterRequest(true, null)).IsSuccess.Should().BeTrue("the owner takes it back like any member");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Switch_OnlyTheOwner_AndTheOldCaseIsNoLongerPresented()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(true, null));

        var byPresenter = store.Switch(room.RoomId, User(member), CaseB, [], null);
        var byOwner = store.Switch(room.RoomId, User(owner), CaseB, [Image2], Image2);

        byPresenter.Error.Should().Be(RoomErrors.NotOwner, "the presenter is not the owner");
        byOwner.IsSuccess.Should().BeTrue();
        store.PresentedCase(room.RoomId, User(member)).Should().Be(CaseB);
        var snapshot = store.Snapshot(room.RoomId, User(member))!;
        snapshot.ImageId.Should().Be(Image2);
        snapshot.Viewport.Should().BeNull();
        store.Sync(room.RoomId, User(member), new RoomSync(Image1, null, null)).Error.Code.Should().Be("Room.InvalidSync", "the old case's image is no longer the room's");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Switch_WhileTheOwnerIsAbsent_NobodyCan_AndTheOwnerComingBackCan()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        store.Leave(room.RoomId, User(owner));

        store.Switch(room.RoomId, User(member), CaseB, [], null).Error.Should().Be(RoomErrors.NotOwner);
        store.Snapshot(room.RoomId, User(member))!.OwnerPresent.Should().BeFalse();
        var token = store.CreateInvite(room.RoomId, User(owner)).Error;
        store.Join(room.RoomId, null, User(owner), "Owner").Value.IsOwner.Should().BeTrue();
        store.Switch(room.RoomId, User(owner), CaseB, [], null).IsSuccess.Should().BeTrue();
        token.Should().Be(RoomErrors.NotFound, "an owner who is not in the room cannot invite either");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presentation_Ended_NothingIsPresentedAndTheRoomStays()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);

        store.EndPresentation(room.RoomId, CaseA);

        store.PresentedCase(room.RoomId, User(member)).Should().BeNull();
        var snapshot = store.Snapshot(room.RoomId, User(member))!;
        snapshot.PresentationEnded.Should().BeTrue();
        snapshot.CaseId.Should().BeNull();
        store.Sync(room.RoomId, User(owner), new RoomSync(null, new RoomViewport(0, 0, 1), null)).Error.Code.Should().Be("Room.InvalidSync");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Presentation_EndedForAnotherCase_ChangesNothing()
    {
        var store = NewStore();
        var (room, owner) = Start(store);

        store.EndPresentation(room.RoomId, CaseB);

        store.PresentedCase(room.RoomId, User(owner)).Should().Be(CaseA);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Leave_TheLastMember_ClosesTheRoom_AndEveryInvitationIsDead()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var token = store.CreateInvite(room.RoomId, User(owner)).Value;
        var (guest, _) = JoinAsGuest(store, room.RoomId, owner);

        store.Leave(room.RoomId, RoomCaller.Guest(guest.GuestSecret)).IsSuccess.Should().BeTrue();
        store.Leave(room.RoomId, User(owner)).IsSuccess.Should().BeTrue();

        store.RoomCount.Should().Be(0);
        store.Join(room.RoomId, token, RoomCaller.None, null).Error.Should().Be(RoomErrors.NotFound);
        store.Join(room.RoomId, token, User(Guid.NewGuid()), "X").Error.Should().Be(RoomErrors.NotFound);
        store.PresentedCase(room.RoomId, User(owner)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Leave_APresenter_LeavesTheOwnerPresenting_AndALeftGuestIsNobody()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        var (guest, _) = JoinAsGuest(store, room.RoomId, owner);
        store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(true, null));

        store.Leave(room.RoomId, User(member));
        store.Leave(room.RoomId, RoomCaller.Guest(guest.GuestSecret));

        store.Snapshot(room.RoomId, User(owner))!.Participants.Should().ContainSingle().Which.IsPresenter.Should().BeTrue();
        store.Snapshot(room.RoomId, RoomCaller.Guest(guest.GuestSecret)).Should().BeNull();
        store.PresentedCase(room.RoomId, RoomCaller.Guest(guest.GuestSecret)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_NoActivityForTheTimeout_ClosesTheRoom_AnActivityMovesItOn()
    {
        var store = NewStore(new RoomOptions { Timeout = TimeSpan.FromMinutes(30) });
        var (room, owner) = Start(store);
        using var stream = store.Subscribe(room.RoomId, User(owner)).Value;
        var token = store.CreateInvite(room.RoomId, User(owner)).Value;

        _time.Advance(TimeSpan.FromMinutes(29));
        store.Sync(room.RoomId, User(owner), new RoomSync(null, new RoomViewport(0, 0, 1), null));
        _time.Advance(TimeSpan.FromMinutes(29));
        var early = store.Sweep();
        _time.Advance(TimeSpan.FromMinutes(2));
        var late = store.Sweep();

        early.Closed.Should().BeEmpty();
        late.Closed.Should().ContainSingle().Which.Reason.Should().Be("expired");
        store.RoomCount.Should().Be(0);
        store.Join(room.RoomId, token, RoomCaller.None, null).Error.Should().Be(RoomErrors.NotFound, "all invitations die with the room");
        stream.Reason.Should().Be("closed:expired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_TheTimeoutIsConfigurable()
    {
        var store = NewStore(new RoomOptions { Timeout = TimeSpan.FromMinutes(5) });
        var (room, owner) = Start(store);
        using var stream = store.Subscribe(room.RoomId, User(owner)).Value;

        _time.Advance(TimeSpan.FromMinutes(6));

        store.Sweep().Closed.Should().ContainSingle().Which.Reason.Should().Be("expired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_NoOwnerForTheTimeout_ClosesTheRoom_EvenWithActivity()
    {
        var store = NewStore(new RoomOptions { Timeout = TimeSpan.FromMinutes(30) });
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        using var stream = store.Subscribe(room.RoomId, User(member)).Value;
        store.SetPresenter(room.RoomId, User(member), new RoomPresenterRequest(true, null));
        store.Leave(room.RoomId, User(owner));

        _time.Advance(TimeSpan.FromMinutes(20));
        store.Sync(room.RoomId, User(member), new RoomSync(null, new RoomViewport(0, 0, 1), null));
        _time.Advance(TimeSpan.FromMinutes(11));
        store.Sync(room.RoomId, User(member), new RoomSync(null, new RoomViewport(1, 0, 1), null));
        var sweep = store.Sweep();

        sweep.Closed.Should().ContainSingle().Which.Reason.Should().Be("ownerGone");
        stream.Reason.Should().Be("closed:ownerGone");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_AMemberWithoutAStreamForTheGrace_HasLeft_AnOpenStreamKeepsTheMember()
    {
        var store = NewStore(new RoomOptions { MemberGrace = TimeSpan.FromSeconds(60) });
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        using var memberStream = store.Subscribe(room.RoomId, User(member)).Value;
        using var ownerStream = store.Subscribe(room.RoomId, User(owner)).Value;
        var (guest, _) = JoinAsGuest(store, room.RoomId, owner);

        _time.Advance(TimeSpan.FromSeconds(61));
        store.Sweep();

        var participants = store.Snapshot(room.RoomId, User(owner))!.Participants;
        participants.Should().HaveCount(2, "the guest never opened a stream and has left");
        store.Snapshot(room.RoomId, RoomCaller.Guest(guest.GuestSecret)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_AStreamThatEnded_StartsTheGrace()
    {
        var store = NewStore(new RoomOptions { MemberGrace = TimeSpan.FromSeconds(60) });
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        using var ownerStream = store.Subscribe(room.RoomId, User(owner)).Value;
        store.Subscribe(room.RoomId, User(member)).Value.Dispose();

        _time.Advance(TimeSpan.FromSeconds(30));
        store.Sweep();
        var stillThere = store.Snapshot(room.RoomId, User(owner))!.Participants.Count;
        _time.Advance(TimeSpan.FromSeconds(31));
        store.Sweep();

        stillThere.Should().Be(2);
        store.Snapshot(room.RoomId, User(owner))!.Participants.Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Subscribe_AFourthStreamOfOneMember_ReplacesTheOldest_AndTheCeilingHolds()
    {
        var store = NewStore(new RoomOptions { MaxStreamsPerMember = 3, MaxStreams = 4 });
        var (room, owner) = Start(store);
        var streams = Enumerable.Range(0, 3).Select(_ => store.Subscribe(room.RoomId, User(owner)).Value).ToList();

        var fourth = store.Subscribe(room.RoomId, User(owner)).Value;

        streams[0].Reason.Should().Be("replaced");
        store.StreamCount.Should().Be(3);
        var second = JoinMember(store, room.RoomId, owner);
        store.Subscribe(room.RoomId, User(second)).IsSuccess.Should().BeTrue();
        store.Subscribe(room.RoomId, User(second)).Error.Should().Be(RoomErrors.StreamsFull);
        store.Subscribe(room.RoomId, User(Guid.NewGuid())).Error.Should().Be(RoomErrors.NotFound);
        fourth.Dispose();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Subscribe_ManyChangesWithoutReading_LeaveOneSignal()
    {
        var store = NewStore(new RoomOptions { SyncBurst = 1000, SyncPerSecond = 1000 });
        var (room, owner) = Start(store);
        using var stream = store.Subscribe(room.RoomId, User(owner)).Value;

        for (var i = 0; i < 200; i++)
        {
            store.Sync(room.RoomId, User(owner), new RoomSync(null, new RoomViewport(i, 0, 1), null));
        }

        var signals = 0;
        while (stream.Signals.TryRead(out _))
        {
            signals++;
        }

        signals.Should().Be(1, "the buffer holds one signal; the stream builds the snapshot when it writes");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void RemoveUser_EndsTheirStreams_AndTheirMembership()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var member = JoinMember(store, room.RoomId, owner);
        using var stream = store.Subscribe(room.RoomId, User(member)).Value;

        store.RemoveUser(member);

        stream.Reason.Should().Be("removed");
        store.Snapshot(room.RoomId, User(member)).Should().BeNull();
        store.PresentedCase(room.RoomId, User(member)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Snapshot_CarriesNoUserId_NoSecretAndNoToken()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        var token = store.CreateInvite(room.RoomId, User(owner)).Value;
        var member = Guid.NewGuid();
        store.Join(room.RoomId, token, User(member), "Dr. Member");
        var guest = store.Join(room.RoomId, token, RoomCaller.None, null).Value;

        var json = System.Text.Json.JsonSerializer.Serialize(store.Snapshot(room.RoomId, User(owner)), System.Text.Json.JsonSerializerOptions.Web);

        json.Should().NotContain(owner.ToString()).And.NotContain(member.ToString()).And.NotContain(token).And.NotContain(guest.GuestSecret!);
        json.Should().Contain("Dr. Member").And.Contain("\"guestNo\":1");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Sweep_ReportsTheLiveRoomsForTheDatabaseChecks_AccountMembersOnly()
    {
        var store = NewStore();
        var (room, owner) = Start(store);
        JoinAsGuest(store, room.RoomId, owner);
        var member = JoinMember(store, room.RoomId, owner);
        using var keep = store.Subscribe(room.RoomId, User(owner)).Value;
        using var keepMember = store.Subscribe(room.RoomId, User(member)).Value;

        var live = store.Sweep().Live.Should().ContainSingle().Subject;

        live.OwnerUserId.Should().Be(owner);
        live.CaseId.Should().Be(CaseA);
        live.Members.Select(m => m.UserId).Should().BeEquivalentTo([owner, member]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Janitor_NoRooms_TheTickDoesNothing()
    {
        var store = NewStore();
        var scopes = Substitute.For<IServiceScopeFactory>();
        var janitor = new iPath.Infrastructure.Rooms.RoomJanitor(store, scopes, _time, Microsoft.Extensions.Logging.Abstractions.NullLogger<iPath.Infrastructure.Rooms.RoomJanitor>.Instance);

        await janitor.TickAsync(TestContext.Current.CancellationToken);

        scopes.ReceivedCalls().Should().BeEmpty("with no rooms the tick opens no scope and reads nothing");
    }
}
