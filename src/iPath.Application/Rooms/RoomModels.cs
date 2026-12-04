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

    // Plausible OSD coordinates: finite and within this range; zoom in (0, MaxZoom].
    public const double MaxCoordinate = 1000;

    public const double MaxZoom = 10_000;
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
public sealed record RoomParticipant(Guid Id, string? Name, int? GuestNo, bool IsOwner, bool IsPresenter);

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
    IReadOnlyList<RoomParticipant> Participants);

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
