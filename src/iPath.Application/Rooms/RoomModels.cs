using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Application.Rooms;

// The limits and the one timeout of the rooms (CR1 rule table T, R, J). Timeout: inactivity, and "no owner present".
public sealed record RoomOptions
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);

    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(20);

    // A member with no open stream for this long has left (a closed tab).
    public TimeSpan MemberGrace { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxRooms { get; init; } = 50;

    public int MaxRoomsPerUser { get; init; } = 2;

    public int MaxMembers { get; init; } = 12;

    public int MaxGuests { get; init; } = 8;

    public int MaxInvites { get; init; } = 5;

    public int MaxStreamsPerMember { get; init; } = 3;

    public int MaxStreams { get; init; } = 300;

    public int SyncPerSecond { get; init; } = 10;

    public int SyncBurst { get; init; } = 20;

    // AUDIO1: live audio in the room (WebRTC mesh between the members' browsers, TURN as the way through firewalls).
    public RoomAudioOptions Audio { get; init; } = new();

    // ROOMCHAT1: the room's chat (memory only, gone with the room): the last messages kept per room, the longest message, and at most
    // ChatBurst messages per member within ChatWindow.
    public const int ChatMaxMessages = 200;

    public const int ChatMaxChars = 1000;

    public const int ChatBurst = 5;

    public static readonly TimeSpan ChatWindow = TimeSpan.FromSeconds(10);

    // Plausible OSD coordinates: finite and within this range; zoom in (0, MaxZoom].
    public const double MaxCoordinate = 1000;

    public const double MaxZoom = 10_000;
}

// AUDIO1 settings (Rooms:Audio:*). iPath names no external server itself: the admin lists ICE servers, and an empty list (the default) is
// no audio in any room. An entry is STUN (stun: addresses, no secret) and/or TURN (turn: addresses with the shared secret of the admin's own
// coturn, use-auth-secret). The secrets never leave the server: not in a response, a log or an error, and not in ToString.
public sealed record RoomIceServer(IReadOnlyList<string> Urls, string? Secret)
{
    public static bool IsTurn(string url) => url.StartsWith("turn:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("turns:", StringComparison.OrdinalIgnoreCase);

    public static bool IsStun(string url) => url.StartsWith("stun:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("stuns:", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => nameof(RoomIceServer);
}

public sealed record RoomAudioOptions
{
    public IReadOnlyList<RoomIceServer> IceServers { get; init; } = [];

    public int CredentialMinutes { get; init; } = 60;

    public int MaxMembers { get; init; } = 6;

    // Signalling messages waiting for one member (not yet written to their stream).
    public int MaxQueuedSignals { get; init; } = 128;

    // The largest signalling payload (an SDP or one ICE candidate, as text).
    public int MaxSignalChars { get; init; } = 16 * 1024;

    // STUN alone is enough to offer audio; TURN adds a relay for networks that block direct connections.
    public bool Available => IceServers.Count > 0;

    public bool HasTurn => IceServers.Any(e => e.Urls.Any(RoomIceServer.IsTurn));

    public override string ToString() => nameof(RoomAudioOptions);
}

public static class RoomErrors
{
    public static readonly Error NotFound = Error.NotFound("Room.NotFound", "This room does not exist or has ended.");

    public static readonly Error NotOwner = Error.Forbidden("Room.NotOwner", "Only the owner of the room can do this.");

    public static readonly Error NotPresenter = Error.Forbidden("Room.NotPresenter", "Only the presenter can do this.");

    public static readonly Error TooManyRooms = Error.TooManyRequests("Room.TooManyRooms", "You already have the most rooms you may keep open.");

    public static readonly Error Full = Error.Unavailable("Room.Full", "No more rooms can be opened right now.");

    public static readonly Error MembersFull = Error.Conflict("Room.MembersFull", "This room is full.");

    public static readonly Error TooManyInvites = Error.Conflict("Room.TooManyInvites", "This room has the most invitations it may have.");

    public static readonly Error RateLimited = Error.TooManyRequests("Room.RateLimited", "Too many updates; slow down.");

    public static readonly Error StreamsFull = Error.TooManyRequests("Room.StreamsFull", "Too many open streams.");

    public static readonly Error AudioUnavailable = Error.Conflict("Room.AudioUnavailable", "Audio is not available on this server.");

    public static readonly Error AudioFull = Error.Conflict("Room.AudioFull", "Audio is full.");

    public static readonly Error AudioOff = Error.Conflict("Room.AudioOff", "The owner has not switched on the voice room.");

    public static readonly Error NoStream = Error.Conflict("Room.NoStream", "Open the room first: audio needs the room's stream.");

    public static readonly Error NotInAudio = Error.Conflict("Room.NotInAudio", "Join the audio first.");

    public static readonly Error AudioPeerGone = Error.NotFound("Room.AudioPeerGone", "That member is no longer in the audio.");

    public static readonly Error ChatNoStream = Error.Conflict("Room.NoStream", "Open the room first: the chat needs the room's stream.");

    public static readonly Error ChatRateLimited = Error.TooManyRequests("Room.ChatRateLimited", "Too many messages; wait a few seconds.");

    public static Error InvalidChat(string description) => Error.Validation("Room.InvalidChat", "text", description);

    public static Error InvalidSignal(string field, string description) => Error.Validation("Room.InvalidSignal", field, description);

    public static Error InvalidSync(string field, string description) => Error.Validation("Room.InvalidSync", field, description);
}

// Who asks. A signed-in user (the account's id and the session's security stamp) or a guest (the room cookie's secret); None
// is a caller with neither, who is never a member.
public sealed record RoomCaller(Guid? UserId, string? Stamp, string? GuestSecret)
{
    public static readonly RoomCaller None = new(null, null, null);

    public static RoomCaller User(Guid userId, string? stamp) => new(userId, stamp, null);

    public static RoomCaller Guest(string? secret) => string.IsNullOrEmpty(secret) ? None : new(null, null, secret);

    public override string ToString() => nameof(RoomCaller);
}

public sealed record RoomViewport(double X, double Y, double Zoom);

public sealed record RoomPointer(double X, double Y, bool Visible);

public sealed record RoomSync(Guid? ImageId, RoomViewport? Viewport, RoomPointer? Pointer);

public sealed record RoomPresenterRequest(bool? Take, Guid? To);

// GuestSecret: only for a guest, set once as the room cookie (the store keeps its hash).
public sealed record RoomJoined(Guid RoomId, Guid MemberId, bool IsOwner, string? GuestSecret)
{
    public override string ToString() => nameof(RoomJoined);
}

public sealed record RoomYou(Guid MemberId, bool IsOwner, bool IsPresenter, bool IsGuest);

// Name: the shown name (never address-shaped), null for a guest or an account without one (the UI says "iPath user").
public sealed record RoomParticipant(Guid Id, string? Name, int? GuestNo, bool IsOwner, bool IsPresenter, bool InAudio);

// What a stream and the status carry: ids of the room's own members (random per room), shown names, the presented case and
// image, the shared view. No user id, no email, no token, no comment text, no case title.
public sealed record RoomSnapshot(
    Guid RoomId,
    long Version,
    Guid? CaseId,
    Guid? ImageId,
    RoomViewport? Viewport,
    RoomPointer? Pointer,
    bool PresentationEnded,
    bool OwnerPresent,
    int TimeoutMinutes,
    RoomYou You,
    IReadOnlyList<RoomParticipant> Participants,
    bool AudioAvailable,
    bool AudioFull,
    bool AudioOn);

// AUDIO1. Peers: the members already in the audio when this one joined (decided under the store's lock, so of two who join at once only
// the later one has the earlier in its list: the newcomer offers, the others answer, and the two never offer to each other).
public sealed record RoomAudioJoined(IReadOnlyList<Guid> Peers);

// AUDIO2: the owner switches the room's voice room on or off (off ends everybody's audio).
public sealed record RoomAudioSwitchRequest(bool On);

// What the browser needs for its ICE servers: the entries as RTCIceServer objects. STUN entries carry no credentials. TURN entries carry
// coturn's REST credentials (username "<unix expiry>:<member id>", credential = base64 of HMAC-SHA1 of the username with the entry's secret).
// ExpiresAt: when the TURN credentials stop working; null when nothing configured needs any.
public sealed record RoomIceServerDto(IReadOnlyList<string> Urls, string? Username, string? Credential)
{
    public override string ToString() => nameof(RoomIceServerDto);
}

public sealed record RoomAudioCredentials(IReadOnlyList<RoomIceServerDto> IceServers, DateTimeOffset? ExpiresAt)
{
    public override string ToString() => nameof(RoomAudioCredentials);
}

public static class RoomSignalKinds
{
    public const string Offer = "offer";
    public const string Answer = "answer";
    public const string Candidate = "candidate";

    public static bool IsValid(string? kind) => kind is Offer or Answer or Candidate;
}

// One signalling message on its way to one member. Data is opaque text (an SDP or a candidate as JSON): never parsed, stored or logged.
public sealed record RoomSignal(Guid From, string Kind, string Data)
{
    public override string ToString() => nameof(RoomSignal);
}

// ROOMCHAT1: one chat message as the stream carries it ("event: chat"). MemberId, Name and GuestNo are the sender as the room shows them (the
// caller's own member, never taken from the request). The text is plain text, never stored outside the room's memory and never logged:
// ToString leaves it out.
public sealed record RoomChatMessage(Guid Id, Guid MemberId, string? Name, int? GuestNo, string Text, DateTimeOffset SentAt)
{
    public override string ToString() => nameof(RoomChatMessage);
}

// ROOMCHAT1: what a member posts. The sender is the caller.
public sealed record RoomChatRequest(string? Text)
{
    public override string ToString() => nameof(RoomChatRequest);
}

public static partial class RoomChatText
{
    // Line breaks become "\n"; every other control character goes, and so do the invisible ones that could hide or reorder text: the bidi
    // embeddings, overrides and isolates (U+202A-202E, U+2066-2069), zero-width space and BOM (U+200B, U+FEFF), the line and paragraph separators
    // (U+2028, U+2029). The zero-width joiner and variation selectors stay (emoji). More than two line breaks in a row become two; the text is trimmed.
    // Length and emptiness are checked on the result, so a message of invisible characters only is empty.
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var kept = new System.Text.StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (c == '\n' || !(char.IsControl(c) || IsInvisible(c)))
            {
                kept.Append(c);
            }
        }

        return ExtraLineBreaks().Replace(kept.ToString(), "\n\n").Trim();
    }

    private static bool IsInvisible(char c) => c is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200B' or '\uFEFF' or '\u2028' or '\u2029';

    [System.Text.RegularExpressions.GeneratedRegex("\n{3,}")]
    private static partial System.Text.RegularExpressions.Regex ExtraLineBreaks();
}

public sealed record MyRoomDto(Guid RoomId, Guid? CaseId, DateTimeOffset CreatedOn);

public sealed record RoomInviteDto(string Link, int TimeoutMinutes);

public sealed record RoomCandidateDto(Guid Id, string Title, DateTimeOffset? PublishedOn);

// Mode: how the room shows the file: "image", "dzi" (a .dzi.zip slide) or "thumbnail" (a pyramid TIFF is not served in CR1).
public sealed record RoomImageDto(Guid Id, string Mode, string? Title, string ContentType, bool Available);

public sealed record RoomCommentDto(Guid Id, string? Author, string Text, DateTimeOffset PostedOn, Guid? ImageId);

// Comments: null for a blind case (rule K2); never a count.
public sealed record RoomCaseView(Guid CaseId, string Title, IReadOnlyList<RoomImageDto> Images, IReadOnlyList<RoomCommentDto>? Comments);

// What the heartbeat checks against the database (rule table E): the owner's right to the presented case and every account member.
public sealed record RoomCheck(Guid RoomId, Guid OwnerUserId, Guid? CaseId, IReadOnlyList<RoomCheckMember> Members);

public sealed record RoomCheckMember(Guid MemberId, Guid UserId, string? Stamp)
{
    public override string ToString() => nameof(RoomCheckMember);
}

public sealed record RoomClosed(Guid RoomId, string Reason, int Members);

public sealed record RoomSweep(IReadOnlyList<RoomClosed> Closed, IReadOnlyList<RoomCheck> Live);

public static class RoomImageModes
{
    public static string Of(CaseDocumentKind kind, string contentType) => kind == CaseDocumentKind.Image
        ? "image"
        : contentType == "image/tiff" ? "thumbnail" : "dzi";
}
