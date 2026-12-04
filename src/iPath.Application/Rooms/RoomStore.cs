using System.Security.Cryptography;
using System.Threading.Channels;
using iPath.Domain.Common;

namespace iPath.Application.Rooms;

// The in-memory rooms (CR1; rule table in the CR1 report (project archive)): one process, no database. Everything that decides who
// may do what in a room is here and runs under one lock: membership, owner, presenter, the presented case, limits, the
// timeouts (TimeProvider). The database questions (may the owner present this case?) are asked by RoomService before and after;
// this class never reads a case. Nothing here is logged with a token, a secret or a name.
public sealed class RoomStore(TimeProvider time, RoomOptions options)
{
    private readonly Dictionary<Guid, Room> _rooms = [];
    private readonly Lock _lock = new();

    public RoomOptions Options => options;

    public int StreamCount
    {
        get
        {
            lock (_lock)
            {
                return _rooms.Values.Sum(r => r.Members.Sum(m => m.Streams.Count));
            }
        }
    }

    public int RoomCount
    {
        get
        {
            lock (_lock)
            {
                return _rooms.Count;
            }
        }
    }

    public Result<RoomJoined, Error> Create(Guid ownerUserId, string? stamp, string? ownerName, Guid caseId, Guid groupId, IReadOnlyCollection<Guid> imageIds, Guid? firstImage)
    {
        lock (_lock)
        {
            if (_rooms.Values.Count(r => r.OwnerUserId == ownerUserId) >= options.MaxRoomsPerUser)
            {
                return RoomErrors.TooManyRooms;
            }

            if (_rooms.Count >= options.MaxRooms)
            {
                return RoomErrors.Full;
            }

            var now = time.GetUtcNow();
            var room = new Room(Guid.NewGuid(), ownerUserId, groupId, now);
            room.Present(caseId, imageIds, firstImage);
            var owner = room.AddMember(ownerUserId, stamp, ownerName, null, now);
            room.PresenterId = owner.Id;
            _rooms[room.Id] = room;
            return new RoomJoined(room.Id, owner.Id, true, null);
        }
    }

    // The room's own state for the owner's checks (group of the presented case); null for a stranger.
    public (Guid? CaseId, Guid GroupId)? OwnerView(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            return FindMember(roomId, caller, out var room, out var member) && member.IsOwner(room) ? (room.CaseId, room.GroupId) : null;
        }
    }

    // A signed-in user with the invitation token joins as a member; so does the owner without one; an anonymous caller with the
    // token joins as a guest. Everything else, whatever the reason, is the one NotFound.
    public Result<RoomJoined, Error> Join(Guid roomId, string? token, RoomCaller caller, string? name)
    {
        lock (_lock)
        {
            if (!_rooms.TryGetValue(roomId, out var room))
            {
                return RoomErrors.NotFound;
            }

            var now = time.GetUtcNow();
            if (caller.UserId is { } userId)
            {
                var existing = room.Members.FirstOrDefault(m => m.UserId == userId);
                if (existing is not null)
                {
                    existing.Stamp = caller.Stamp;
                    return new RoomJoined(room.Id, existing.Id, existing.IsOwner(room), null);
                }

                var asOwner = userId == room.OwnerUserId;
                if (!asOwner && !room.InviteMatches(token))
                {
                    return RoomErrors.NotFound;
                }

                // The owner is never locked out of his own room by the cap (at most one over it).
                if (!asOwner && room.Members.Count >= options.MaxMembers)
                {
                    return RoomErrors.MembersFull;
                }

                var member = room.AddMember(userId, caller.Stamp, name, null, now);
                if (asOwner)
                {
                    room.OwnerAbsentSince = null;
                }

                room.Touch(now);
                room.Changed();
                return new RoomJoined(room.Id, member.Id, asOwner, null);
            }

            // A reload joins again with the same cookie: the same member, not a second guest.
            if (FindMember(roomId, caller, out _, out var again))
            {
                return new RoomJoined(room.Id, again.Id, false, null);
            }

            if (!room.InviteMatches(token))
            {
                return RoomErrors.NotFound;
            }

            if (room.Members.Count >= options.MaxMembers || room.Members.Count(m => m.UserId is null) >= options.MaxGuests)
            {
                return RoomErrors.MembersFull;
            }

            var secret = NewSecret();
            var guest = room.AddMember(null, null, null, Hash(secret), now);
            room.Touch(now);
            room.Changed();
            return new RoomJoined(room.Id, guest.Id, false, secret);
        }
    }

    // Only the owner invites. The token is returned once; the room keeps its hash and drops it when the room ends.
    public Result<string, Error> CreateInvite(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!member.IsOwner(room))
            {
                return RoomErrors.NotOwner;
            }

            if (room.Invites.Count >= options.MaxInvites)
            {
                return RoomErrors.TooManyInvites;
            }

            var token = NewSecret();
            room.Invites.Add(Hash(token));
            return token;
        }
    }

    // The member behind a caller, for the endpoints that only need to know whether there is one.
    public Guid? MemberId(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            return FindMember(roomId, caller, out _, out var member) ? member.Id : null;
        }
    }

    public RoomSnapshot? Snapshot(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            return FindMember(roomId, caller, out var room, out var member) ? SnapshotOf(room, member) : null;
        }
    }

    // The room grant's room half (rule G1): the presented case, for a member of a live room; null for anyone else.
    public Guid? PresentedCase(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            return FindMember(roomId, caller, out var room, out _) ? room.CaseId : null;
        }
    }

    public Result<Unit, Error> Sync(Guid roomId, RoomCaller caller, RoomSync sync)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (room.PresenterId != member.Id)
            {
                return RoomErrors.NotPresenter;
            }

            if (!member.TakeToken(time.GetTimestamp(), time.TimestampFrequency, options))
            {
                return RoomErrors.RateLimited;
            }

            if (room.CaseId is null)
            {
                return RoomErrors.InvalidSync("imageId", "Nothing is presented.");
            }

            if (sync.ImageId is { } image && !room.ImageIds.Contains(image))
            {
                return RoomErrors.InvalidSync("imageId", "This is not an image of the presented case.");
            }

            if (sync.Viewport is { } view && !(Plausible(view.X) && Plausible(view.Y) && double.IsFinite(view.Zoom) && view.Zoom > 0 && view.Zoom <= RoomOptions.MaxZoom))
            {
                return RoomErrors.InvalidSync("viewport", "The view is not plausible.");
            }

            if (sync.Pointer is { } pointer && !(Plausible(pointer.X) && Plausible(pointer.Y)))
            {
                return RoomErrors.InvalidSync("pointer", "The pointer is not plausible.");
            }

            if (sync.ImageId is { } changed && changed != room.ImageId)
            {
                room.ImageId = changed;
                room.Viewport = null;
            }

            room.Viewport = sync.Viewport ?? room.Viewport;
            room.Pointer = sync.Pointer ?? room.Pointer;
            room.Touch(time.GetUtcNow());
            room.Changed();
            return Unit.Value;
        }
    }

    // Take: any member, a guest included. Hand over: the presenter, to another member of this room, a guest included.
    public Result<Unit, Error> SetPresenter(Guid roomId, RoomCaller caller, RoomPresenterRequest request)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!member.TakeToken(time.GetTimestamp(), time.TimestampFrequency, options))
            {
                return RoomErrors.RateLimited;
            }

            if (request.Take == true)
            {
                room.PresenterId = member.Id;
            }
            else if (request.To is { } to)
            {
                if (room.PresenterId != member.Id)
                {
                    return RoomErrors.NotPresenter;
                }

                if (room.Members.FirstOrDefault(m => m.Id == to) is not { } target)
                {
                    return RoomErrors.NotFound;
                }

                room.PresenterId = to;
            }
            else
            {
                return RoomErrors.InvalidSync("to", "Say whom to hand over to, or take.");
            }

            room.Touch(time.GetUtcNow());
            room.Changed();
            return Unit.Value;
        }
    }

    // The owner's switch; the case was checked against the database by the caller (RoomService), the image list comes from there.
    public Result<Unit, Error> Switch(Guid roomId, RoomCaller caller, Guid caseId, IReadOnlyCollection<Guid> imageIds, Guid? firstImage)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!member.IsOwner(room))
            {
                return RoomErrors.NotOwner;
            }

            room.Present(caseId, imageIds, firstImage);
            room.Touch(time.GetUtcNow());
            room.Changed();
            return Unit.Value;
        }
    }

    // Only the owner ends the share: the room closes now, every invitation, secret and stream with it.
    public Result<Unit, Error> Close(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!member.IsOwner(room))
            {
                return RoomErrors.NotOwner;
            }

            CloseRoom(room, "ownerClosed");
            return Unit.Value;
        }
    }

    public Result<Unit, Error> Leave(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            room.Touch(time.GetUtcNow());
            RemoveMember(room, member, "left");
            return Unit.Value;
        }
    }

    // Sign-out, a ban: the user's member rows in every room go.
    public void RemoveUser(Guid userId)
    {
        lock (_lock)
        {
            foreach (var room in _rooms.Values.ToList())
            {
                if (room.Members.FirstOrDefault(m => m.UserId == userId) is { } member)
                {
                    RemoveMember(room, member, "removed");
                }
            }
        }
    }

    public void RemoveMember(Guid roomId, Guid memberId)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(roomId, out var room) && room.Members.FirstOrDefault(m => m.Id == memberId) is { } member)
            {
                RemoveMember(room, member, "removed");
            }
        }
    }

    // The owner no longer has the presented case: it is no longer presented (rule E3).
    public void EndPresentation(Guid roomId, Guid caseId)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(roomId, out var room) && room.CaseId == caseId)
            {
                room.EndPresentation();
                room.Changed();
            }
        }
    }

    // A fourth stream of one member closes that member's oldest; across all rooms at most MaxStreams are open (then StreamsFull).
    public Result<RoomSubscription, Error> Subscribe(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            var subscription = new RoomSubscription(this, room.Id, member.Id);
            if (member.Streams.Count >= options.MaxStreamsPerMember)
            {
                var oldest = member.Streams[0];
                member.Streams.RemoveAt(0);
                oldest.End("replaced");
            }
            else if (_rooms.Values.Sum(r => r.Members.Sum(m => m.Streams.Count)) >= options.MaxStreams)
            {
                return RoomErrors.StreamsFull;
            }

            member.Streams.Add(subscription);
            member.NoStreamSince = null;
            subscription.Signal();
            return subscription;
        }
    }

    internal void Unsubscribe(RoomSubscription subscription)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(subscription.RoomId, out var room) && room.Members.FirstOrDefault(m => m.Id == subscription.MemberId) is { } member
                && member.Streams.Remove(subscription) && member.Streams.Count == 0)
            {
                member.NoStreamSince = time.GetUtcNow();
            }
        }
    }

    // The heartbeat's housekeeping (rule table T and D6): members without a stream for too long leave, empty rooms close, a room with
    // no activity or no owner for the timeout closes. Returns what closed and the live rooms for the database checks.
    public RoomSweep Sweep()
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            var closed = new List<RoomClosed>();
            foreach (var room in _rooms.Values.ToList())
            {
                foreach (var member in room.Members.Where(m => m.NoStreamSince is { } since && now - since > options.MemberGrace).ToList())
                {
                    RemoveMember(room, member, "gone");
                }

                if (!_rooms.ContainsKey(room.Id))
                {
                    closed.Add(new RoomClosed(room.Id, "empty", 0));
                    continue;
                }

                var reason = now - room.LastActivity > options.Timeout ? "expired"
                    : room.OwnerAbsentSince is { } absent && now - absent > options.Timeout ? "ownerGone"
                    : null;
                if (reason is not null)
                {
                    closed.Add(new RoomClosed(room.Id, reason, room.Members.Count));
                    CloseRoom(room, reason);
                }
            }

            var live = _rooms.Values
                .Select(r => new RoomCheck(
                    r.Id,
                    r.OwnerUserId,
                    r.CaseId,
                    r.Members.Where(m => m.UserId is not null).Select(m => new RoomCheckMember(m.Id, m.UserId!.Value, m.Stamp)).ToList()))
                .ToList();
            return new RoomSweep(closed, live);
        }
    }

    public IReadOnlyList<MyRoomDto> RoomsOf(Guid userId)
    {
        lock (_lock)
        {
            return _rooms.Values.Where(r => r.OwnerUserId == userId).OrderBy(r => r.CreatedOn).Select(r => new MyRoomDto(r.Id, r.CaseId, r.CreatedOn)).ToList();
        }
    }

    private static bool Plausible(double value) => double.IsFinite(value) && Math.Abs(value) <= RoomOptions.MaxCoordinate;

    private bool FindMember(Guid roomId, RoomCaller caller, out Room room, out Member member)
    {
        member = null!;
        if (!_rooms.TryGetValue(roomId, out room!))
        {
            return false;
        }

        if (caller.UserId is { } userId)
        {
            member = room.Members.FirstOrDefault(m => m.UserId == userId)!;
        }
        else if (caller.GuestSecret is { Length: > 0 } secret)
        {
            var hash = Hash(secret);
            member = room.Members.FirstOrDefault(m => m.SecretHash is not null && CryptographicOperations.FixedTimeEquals(m.SecretHash, hash))!;
        }

        return member is not null;
    }

    private void RemoveMember(Room room, Member member, string reason)
    {
        room.Members.Remove(member);
        foreach (var stream in member.Streams.ToList())
        {
            stream.End(reason);
        }

        member.Streams.Clear();
        if (member.UserId == room.OwnerUserId)
        {
            room.OwnerAbsentSince = time.GetUtcNow();
        }

        if (room.PresenterId == member.Id)
        {
            room.PresenterId = room.Members.FirstOrDefault(m => m.IsOwner(room))?.Id;
        }

        if (room.Members.Count == 0)
        {
            CloseRoom(room, "empty");
            return;
        }

        room.Changed();
    }

    private void CloseRoom(Room room, string reason)
    {
        _rooms.Remove(room.Id);
        foreach (var member in room.Members)
        {
            foreach (var stream in member.Streams)
            {
                stream.End("closed:" + reason);
            }

            member.Streams.Clear();
        }

        room.Members.Clear();
        room.Invites.Clear();
    }

    private RoomSnapshot SnapshotOf(Room room, Member me)
    {
        var participants = room.Members
            .Select(m => new RoomParticipant(m.Id, m.Name, m.GuestNo, m.IsOwner(room), room.PresenterId == m.Id))
            .ToList();
        return new RoomSnapshot(
            room.Id,
            room.Version,
            room.CaseId,
            room.ImageId,
            room.Viewport,
            room.Pointer,
            room.PresentationEnded,
            room.Members.Any(m => m.IsOwner(room)),
            (int)options.Timeout.TotalMinutes,
            new RoomYou(me.Id, me.IsOwner(room), room.PresenterId == me.Id, me.UserId is null),
            participants);
    }

    private static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] Hash(string secret) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret));

    internal sealed class Room(Guid id, Guid ownerUserId, Guid groupId, DateTimeOffset now)
    {
        private int _guests;

        public Guid Id { get; } = id;

        public Guid OwnerUserId { get; } = ownerUserId;

        public Guid GroupId { get; } = groupId;

        public DateTimeOffset CreatedOn { get; } = now;

        public DateTimeOffset LastActivity { get; private set; } = now;

        public DateTimeOffset? OwnerAbsentSince { get; set; }

        public long Version { get; private set; } = 1;

        public Guid? CaseId { get; private set; }

        public HashSet<Guid> ImageIds { get; } = [];

        public Guid? ImageId { get; set; }

        public RoomViewport? Viewport { get; set; }

        public RoomPointer? Pointer { get; set; }

        public bool PresentationEnded { get; private set; }

        public Guid? PresenterId { get; set; }

        public List<Member> Members { get; } = [];

        public List<byte[]> Invites { get; } = [];

        public void Touch(DateTimeOffset at) => LastActivity = at;

        public void Present(Guid caseId, IReadOnlyCollection<Guid> imageIds, Guid? firstImage)
        {
            CaseId = caseId;
            ImageIds.Clear();
            ImageIds.UnionWith(imageIds);
            ImageId = firstImage;
            Viewport = null;
            Pointer = null;
            PresentationEnded = false;
        }

        public void EndPresentation()
        {
            CaseId = null;
            ImageIds.Clear();
            ImageId = null;
            Viewport = null;
            Pointer = null;
            PresentationEnded = true;
        }

        public Member AddMember(Guid? userId, string? stamp, string? name, byte[]? secretHash, DateTimeOffset at)
        {
            var member = new Member(Guid.NewGuid(), userId, stamp, name, secretHash, userId is null ? ++_guests : null) { NoStreamSince = at };
            Members.Add(member);
            return member;
        }

        public bool InviteMatches(string? token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            var hash = Hash(token);
            var found = false;
            foreach (var invite in Invites)
            {
                found |= CryptographicOperations.FixedTimeEquals(invite, hash);
            }

            return found;
        }

        // A change every stream is told about; the streams build the snapshot themselves when they write.
        public void Changed()
        {
            Version++;
            foreach (var stream in Members.SelectMany(m => m.Streams))
            {
                stream.Signal();
            }
        }
    }

    internal sealed class Member(Guid id, Guid? userId, string? stamp, string? name, byte[]? secretHash, int? guestNo)
    {
        private double _tokens = -1;
        private long _last;

        public Guid Id { get; } = id;

        public Guid? UserId { get; } = userId;

        public string? Stamp { get; set; } = stamp;

        public string? Name { get; } = name;

        public int? GuestNo { get; } = guestNo;

        public byte[]? SecretHash { get; } = secretHash;

        public List<RoomSubscription> Streams { get; } = [];

        public DateTimeOffset? NoStreamSince { get; set; }

        public bool IsOwner(Room room) => UserId is not null && UserId == room.OwnerUserId;

        public bool TakeToken(long now, long frequency, RoomOptions options)
        {
            if (_tokens < 0)
            {
                _tokens = options.SyncBurst;
                _last = now;
            }

            var elapsed = (double)(now - _last) / frequency;
            _last = now;
            _tokens = Math.Min(options.SyncBurst, _tokens + (elapsed * options.SyncPerSecond));
            if (_tokens < 1)
            {
                return false;
            }

            _tokens--;
            return true;
        }
    }
}

// One open stream of a member. The buffer holds one signal: "something changed"; the stream builds the snapshot when it writes,
// so a chatty presenter costs one write per tick and nothing grows. Reason: why the stream ended ("replaced", "removed",
// "left", "gone", "closed:expired", ...).
public sealed class RoomSubscription : IDisposable
{
    private readonly RoomStore _store;
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    internal RoomSubscription(RoomStore store, Guid roomId, Guid memberId)
    {
        _store = store;
        RoomId = roomId;
        MemberId = memberId;
    }

    public Guid RoomId { get; }

    public Guid MemberId { get; }

    public string? Reason { get; private set; }

    public ChannelReader<bool> Signals => _channel.Reader;

    public void Dispose()
    {
        _store.Unsubscribe(this);
        _channel.Writer.TryComplete();
    }

    internal void Signal() => _channel.Writer.TryWrite(true);

    internal void End(string reason)
    {
        Reason = reason;
        _channel.Writer.TryComplete();
    }
}
