using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using iPath.Domain.Common;

namespace iPath.Application.Rooms;

// The in-memory rooms (CR1; rule table in the CR1 report (project archive)): one process, no database. Everything that decides who
// may do what in a room is here and runs under one lock: membership, owner, presenter, the presented case, limits, the
// timeouts (TimeProvider). The database questions (may the owner present this case?) are asked by RoomService before and after;
// this class never reads a case. Nothing here is logged with a token, a secret or a name, nor any chat text (ROOMCHAT1).
public sealed class RoomStore(TimeProvider time, RoomOptions options)
{
    private readonly Dictionary<Guid, Room> _rooms = [];
    private readonly Lock _lock = new();
    private long _signalsQueued;
    private long _signalsDropped;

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

            // ROOMCHAT1: a new stream (a late joiner, a reload) gets the room's chat so far, after its first snapshot, marked as replayed.
            subscription.ReplayUpTo = room.Chat.Count > 0 ? room.Chat[^1].Seq : 0;
            if (member.Signals.Count > 0 || room.Chat.Count > 0)
            {
                subscription.SignalIncoming();
            }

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

                // Without a stream a member cannot be signalled: their audio ends (a reload or a lost connection joins again on request).
                EndAudio(room, member);
            }
        }
    }

    // ---- AUDIO1: who is in the room's audio, the signalling queues, the credentials ----

    // Signalling messages handed to a member's queue and dropped from a full queue (counts only; the content is never kept or logged).
    public long SignalsQueued => Interlocked.Read(ref _signalsQueued);

    public long SignalsDropped => Interlocked.Read(ref _signalsDropped);

    // Any member, a guest included. Joining again while in is allowed (a client that lost its connections asks again). The answer lists
    // the members that were in before: the newcomer offers to those and to nobody else.
    public Result<RoomAudioJoined, Error> AudioJoin(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!options.Audio.Available)
            {
                return RoomErrors.AudioUnavailable;
            }

            if (!room.AudioOn)
            {
                return RoomErrors.AudioOff;
            }

            // "In the audio" must always mean "reachable": a member without an open stream cannot be sent a message (a page that is gone, or not yet open).
            if (member.Streams.Count == 0)
            {
                return RoomErrors.NoStream;
            }

            if (!member.InAudio)
            {
                if (room.AudioCount >= options.Audio.MaxMembers)
                {
                    return RoomErrors.AudioFull;
                }

                member.InAudio = true;
                room.Touch(time.GetUtcNow());
                room.Changed();
            }

            return new RoomAudioJoined(room.Members.Where(m => m.InAudio && m.Id != member.Id).Select(m => m.Id).ToList());
        }
    }

    // AUDIO2: the owner's switch for the room's voice room (same owner check as switching the case or ending the room). A room opens with it off.
    // Off ends the audio of every member at once (as if each had left it: flags and queues go, the pages see it in the next snapshot and let
    // their microphones go). On lets people join; it joins nobody.
    public Result<Unit, Error> SetAudio(Guid roomId, RoomCaller caller, bool on)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!options.Audio.Available)
            {
                return RoomErrors.AudioUnavailable;
            }

            if (!member.IsOwner(room))
            {
                return RoomErrors.NotOwner;
            }

            if (room.AudioOn == on)
            {
                return Unit.Value;
            }

            room.AudioOn = on;
            if (!on)
            {
                foreach (var each in room.Members)
                {
                    EndAudio(room, each);
                }
            }

            room.Touch(time.GetUtcNow());
            room.Changed();
            return Unit.Value;
        }
    }

    public Result<Unit, Error> AudioLeave(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            EndAudio(room, member);
            return Unit.Value;
        }
    }

    // The ICE servers for a member of a live room: the configured STUN addresses as they are, the TURN addresses with short-lived credentials (coturn's REST scheme, valid CredentialMinutes).
    public Result<RoomAudioCredentials, Error> AudioCredentials(Guid roomId, RoomCaller caller)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            var audio = options.Audio;
            if (!audio.Available)
            {
                return RoomErrors.AudioUnavailable;
            }

            if (!room.AudioOn)
            {
                return RoomErrors.AudioOff;
            }

            // TURN credentials are valid for the configured minutes. Not capped by the room's remaining time: the room's timeout is inactivity, an active
            // room outlives a shorter credential and its relayed calls would drop; when the room ends the streams end and the page stops its audio.
            var now = time.GetUtcNow();
            var ttl = TimeSpan.FromMinutes(audio.CredentialMinutes);
            var expires = now + ttl;
            var username = $"{expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}:{member.Id}";
            var servers = new List<RoomIceServerDto>();
            foreach (var entry in audio.IceServers)
            {
                var stun = entry.Urls.Where(u => !RoomIceServer.IsTurn(u)).ToList();
                var turn = entry.Urls.Where(RoomIceServer.IsTurn).ToList();
                if (stun.Count > 0)
                {
                    servers.Add(new RoomIceServerDto(stun, null, null));
                }

                if (turn.Count > 0 && entry.Secret is { } secret)
                {
#pragma warning disable CA5350 // coturn's REST authentication is defined as HMAC-SHA1 (use-auth-secret); it is a keyed MAC, not a hash for integrity or signatures of ours.
                    var credential = Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(username)));
#pragma warning restore CA5350
                    servers.Add(new RoomIceServerDto(turn, username, credential));
                }
            }

            return new RoomAudioCredentials(servers, audio.HasTurn ? expires : null);
        }
    }

    // From an audio member to another audio member of the same room. The sender is the caller's member (never taken from the request).
    // The message waits in the receiver's own queue and goes out as its own stream event, in order, never merged with a snapshot.
    public Result<Unit, Error> SendSignal(Guid roomId, RoomCaller caller, Guid to, string? kind, string? data)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (!room.AudioOn)
            {
                return RoomErrors.AudioOff;
            }

            if (!member.InAudio)
            {
                return RoomErrors.NotInAudio;
            }

            if (!RoomSignalKinds.IsValid(kind))
            {
                return RoomErrors.InvalidSignal("kind", "The kind must be offer, answer or candidate.");
            }

            if (string.IsNullOrEmpty(data) || data.Length > options.Audio.MaxSignalChars)
            {
                return RoomErrors.InvalidSignal("data", "The message is empty or too large.");
            }

            if (to == member.Id)
            {
                return RoomErrors.InvalidSignal("to", "A message goes to another member.");
            }

            if (room.Members.FirstOrDefault(m => m.Id == to) is not { InAudio: true } target)
            {
                return RoomErrors.AudioPeerGone;
            }

            if (target.Signals.Count >= options.Audio.MaxQueuedSignals)
            {
                // Full: the sender's own oldest message goes (else the oldest of all), counted; a sender cannot push out the others' messages first.
                var index = target.Signals.FindIndex(s => s.From == member.Id);
                target.Signals.RemoveAt(index < 0 ? 0 : index);
                Interlocked.Increment(ref _signalsDropped);
            }

            target.Signals.Add(new RoomSignal(member.Id, kind!, data));
            Interlocked.Increment(ref _signalsQueued);
            target.Streams.LastOrDefault()?.SignalIncoming();
            return Unit.Value;
        }
    }

    // The pending signalling messages of the subscription's member, once: only the member's newest open stream takes them (a second
    // tab of the same member does not split a conversation between two pages).
    internal IReadOnlyList<RoomSignal> TakeSignals(RoomSubscription subscription)
    {
        lock (_lock)
        {
            if (_rooms.TryGetValue(subscription.RoomId, out var room) && room.Members.FirstOrDefault(m => m.Id == subscription.MemberId) is { } member
                && member.Signals.Count > 0 && member.Streams.LastOrDefault() == subscription)
            {
                var taken = member.Signals.ToList();
                member.Signals.Clear();
                return taken;
            }

            return [];
        }
    }

    // ---- ROOMCHAT1: the room's chat, in memory only ----

    // Any member, a guest included, with an open stream (a page that can show the answer). The text is cleaned (RoomChatText) and kept in the
    // room's last ChatMaxMessages; every open stream of every member gets it as its own "chat" event. Never logged, never stored elsewhere:
    // it goes when the room ends.
    public Result<RoomChatMessage, Error> SendChat(Guid roomId, RoomCaller caller, string? text)
    {
        lock (_lock)
        {
            if (!FindMember(roomId, caller, out var room, out var member))
            {
                return RoomErrors.NotFound;
            }

            if (member.Streams.Count == 0)
            {
                return RoomErrors.ChatNoStream;
            }

            if (text is { Length: > RoomOptions.ChatMaxChars * 4 })
            {
                return RoomErrors.InvalidChat($"A message has at most {RoomOptions.ChatMaxChars} characters.");
            }

            var clean = RoomChatText.Clean(text);
            if (clean.Length == 0)
            {
                return RoomErrors.InvalidChat("The message is empty.");
            }

            if (clean.Length > RoomOptions.ChatMaxChars)
            {
                return RoomErrors.InvalidChat($"A message has at most {RoomOptions.ChatMaxChars} characters.");
            }

            var now = time.GetUtcNow();
            if (!member.TakeChatSlot(now))
            {
                return RoomErrors.ChatRateLimited;
            }

            var message = new RoomChatMessage(Guid.NewGuid(), member.Id, member.Name, member.GuestNo, clean, now);
            room.AddChat(message);
            room.Touch(now);
            foreach (var stream in room.Members.SelectMany(m => m.Streams))
            {
                stream.SignalIncoming();
            }

            return message;
        }
    }

    // The chat messages this stream has not written yet, in order (a member's every stream gets them, unlike the signalling messages). Replay:
    // the message was in the room before this stream opened (the history a new stream starts with), not one that arrived while it was open.
    internal IReadOnlyList<(RoomChatMessage Message, bool Replay)> TakeChat(RoomSubscription subscription)
    {
        lock (_lock)
        {
            if (!_rooms.TryGetValue(subscription.RoomId, out var room) || !room.Members.Any(m => m.Id == subscription.MemberId))
            {
                return [];
            }

            var fresh = room.Chat.Where(c => c.Seq > subscription.ChatSeen).ToList();
            if (fresh.Count == 0)
            {
                return [];
            }

            subscription.ChatSeen = fresh[^1].Seq;
            return fresh.Select(c => (c.Message, c.Seq <= subscription.ReplayUpTo)).ToList();
        }
    }

    // The member leaves the audio (or goes): their flag, their queue and every message of theirs still waiting for others.
    private static void EndAudio(Room room, Member member)
    {
        member.Signals.Clear();
        foreach (var other in room.Members)
        {
            other.Signals.RemoveAll(s => s.From == member.Id);
        }

        if (member.InAudio)
        {
            member.InAudio = false;
            room.Changed();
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
        EndAudio(room, member);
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
        room.Chat.Clear();
    }

    private RoomSnapshot SnapshotOf(Room room, Member me)
    {
        var participants = room.Members
            .Select(m => new RoomParticipant(m.Id, m.Name, m.GuestNo, m.IsOwner(room), room.PresenterId == m.Id, m.InAudio))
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
            participants,
            options.Audio.Available,
            room.AudioCount >= options.Audio.MaxMembers,
            options.Audio.Available && room.AudioOn);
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

        public int AudioCount => Members.Count(m => m.InAudio);

        // AUDIO2: the owner's voice-room switch; off when the room opens, kept only here (memory).
        public bool AudioOn { get; set; }

        public List<byte[]> Invites { get; } = [];

        // ROOMCHAT1: the last messages (oldest first), each with its number in the room; gone with the room.
        public List<ChatEntry> Chat { get; } = [];

        private long _chatSeq;

        public void AddChat(RoomChatMessage message)
        {
            Chat.Add(new ChatEntry(++_chatSeq, message));
            if (Chat.Count > RoomOptions.ChatMaxMessages)
            {
                Chat.RemoveAt(0);
            }
        }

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

    internal sealed record ChatEntry(long Seq, RoomChatMessage Message);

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

        public bool InAudio { get; set; }

        public List<RoomSignal> Signals { get; } = [];

        // ROOMCHAT1: when this member's last chat messages were sent (at most ChatBurst within ChatWindow).
        private readonly Queue<DateTimeOffset> _chatSent = new();

        public bool TakeChatSlot(DateTimeOffset now)
        {
            while (_chatSent.Count > 0 && now - _chatSent.Peek() >= RoomOptions.ChatWindow)
            {
                _chatSent.Dequeue();
            }

            if (_chatSent.Count >= RoomOptions.ChatBurst)
            {
                return false;
            }

            _chatSent.Enqueue(now);
            return true;
        }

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
    private readonly Channel<bool> _incoming = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    internal RoomSubscription(RoomStore store, Guid roomId, Guid memberId)
    {
        _store = store;
        RoomId = roomId;
        MemberId = memberId;
    }

    public Guid RoomId { get; }

    public Guid MemberId { get; }

    public string? Reason { get; private set; }

    // ROOMCHAT1: the number of the last chat message written to this stream (changed under the store's lock only).
    internal long ChatSeen { get; set; }

    // ROOMCHAT1: the number of the room's newest chat message when this stream opened (what it writes up to there is the replay).
    internal long ReplayUpTo { get; set; }

    public ChannelReader<bool> Signals => _channel.Reader;

    // AUDIO1: "signalling messages are waiting" (a wake-up of its own, so a snapshot is not written for every ICE candidate).
    public ChannelReader<bool> Incoming => _incoming.Reader;

    // The messages themselves, taken once (empty unless this is the member's newest stream).
    public IReadOnlyList<RoomSignal> TakeSignals() => _store.TakeSignals(this);

    // ROOMCHAT1: the chat messages this stream has not written yet (empty for a stream whose member is gone).
    public IReadOnlyList<(RoomChatMessage Message, bool Replay)> TakeChat() => _store.TakeChat(this);

    public void Dispose()
    {
        _store.Unsubscribe(this);
        _channel.Writer.TryComplete();
        _incoming.Writer.TryComplete();
    }

    internal void Signal() => _channel.Writer.TryWrite(true);

    internal void SignalIncoming() => _incoming.Writer.TryWrite(true);

    internal void End(string reason)
    {
        Reason = reason;
        _channel.Writer.TryComplete();
        _incoming.Writer.TryComplete();
    }
}
