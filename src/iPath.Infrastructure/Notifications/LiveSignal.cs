using iPath.Application.Live;

namespace iPath.Infrastructure.Notifications;

// What an open stream is told (LIVE1): the event name and the ids the client needs to refetch the right counts. The payload is
// built from these two ids and from nothing else, so no content can get into it.
public sealed record LiveSignal(string Name, Guid? GroupId, Guid? CaseId)
{
    public const string CasePosted = "case-posted";
    public const string CommentPosted = "comment-posted";
    public const string CaseVisited = "case-visited";
    public const string CountsReset = "counts-reset";
    public const string CaseFilesChanged = "case-files-changed";

    public static LiveSignal Of(LiveEvent liveEvent) => liveEvent.Kind switch
    {
        LiveEventKind.CasePosted => new LiveSignal(CasePosted, liveEvent.GroupId, liveEvent.CaseId),
        LiveEventKind.CommentPosted => new LiveSignal(CommentPosted, liveEvent.GroupId, liveEvent.CaseId),
        LiveEventKind.CaseFilesChanged => new LiveSignal(CaseFilesChanged, liveEvent.GroupId, liveEvent.CaseId),
        LiveEventKind.CaseVisited => new LiveSignal(CaseVisited, null, liveEvent.CaseId),
        _ => new LiveSignal(CountsReset, null, null),
    };

    public IReadOnlyDictionary<string, Guid> Payload()
    {
        var payload = new Dictionary<string, Guid>();
        if (GroupId is { } groupId)
        {
            payload["groupId"] = groupId;
        }

        if (CaseId is { } caseId)
        {
            payload["caseId"] = caseId;
        }

        return payload;
    }
}
