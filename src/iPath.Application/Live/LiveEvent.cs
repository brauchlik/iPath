namespace iPath.Application.Live;

public enum LiveEventKind
{
    CasePosted,
    CommentPosted,
    CaseVisited,
    CountsReset,
    CaseFilesChanged,
}

// What a handler tells the live stream after its change is committed (LIVE1). Ids and a kind only, never a title, name, text or
// count: what reaches a stream is built from GroupId and CaseId alone. ActorId (the author, who never gets the event; not set for CaseFilesChanged, UPLOAD2), CommentId
// and At are inputs of the recipient rule and are not sent. UserId names the one recipient of CaseVisited and CountsReset.
public sealed record LiveEvent(LiveEventKind Kind, Guid? GroupId, Guid? CaseId, Guid? CommentId, Guid? ActorId, Guid? UserId, DateTimeOffset At)
{
    public static LiveEvent CasePosted(Guid groupId, Guid caseId, Guid authorId, DateTimeOffset at) =>
        new(LiveEventKind.CasePosted, groupId, caseId, null, authorId, null, at);

    public static LiveEvent CommentPosted(Guid groupId, Guid caseId, Guid commentId, Guid authorId, DateTimeOffset at) =>
        new(LiveEventKind.CommentPosted, groupId, caseId, commentId, authorId, null, at);

    // UPLOAD2: a file or folder was stored in or removed from a case, by any route (browser, chunked upload, upload link, token, e-mail import, delete). No actor: the owner's open page must
    // learn about an upload that came from another program, so the actor is not excluded (a page that made the change refetches twice at worst, which is harmless).
    public static LiveEvent CaseFilesChanged(Guid groupId, Guid caseId, DateTimeOffset at) =>
        new(LiveEventKind.CaseFilesChanged, groupId, caseId, null, null, null, at);

    public static LiveEvent CaseVisited(Guid userId, Guid caseId, DateTimeOffset at) =>
        new(LiveEventKind.CaseVisited, null, caseId, null, null, userId, at);

    public static LiveEvent CountsReset(Guid userId, DateTimeOffset at) =>
        new(LiveEventKind.CountsReset, null, null, null, null, userId, at);

    // LIVE2: the members of one group changed without a membership row (a new group that takes its members from the community). The signal on
    // the wire is the same plain counts-reset: GroupId only decides the recipients (the open streams of the people who are members now) and is not sent.
    public static LiveEvent CountsResetForGroup(Guid groupId, DateTimeOffset at) =>
        new(LiveEventKind.CountsReset, groupId, null, null, null, null, at);
}
