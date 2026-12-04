using iPath.Domain.Common;

namespace iPath.Domain.Notifications;

public enum NotificationKind
{
    Message,
    CaseComment,
    CaseNew,

    // TASK1a: task events. Ids and a fixed subject only (the case and the actor); never a note, a reason or case text.
    TaskProposed,
    TaskAssigned,
    TaskDeclined,
    TaskReturned,
    TaskExpired,
    TaskCompleted,

    // TASK1b: a moderator cancelled a proposed or accepted task (to the assignee), and the server found nobody for a case, or ran out of
    // attempts (to the moderators of the group).
    TaskCancelled,
    TaskUnassigned,
}

public static class NotificationErrors
{
    public static readonly Error NotFound = Error.NotFound("Notification.NotFound", "The notification was not found.");

    public static readonly Error NotAMessage = Error.Conflict("Notification.NotAMessage", "Only a message can be deleted.");

    public static readonly Error InvalidCursor = Error.Validation("Notification.InvalidCursor", "cursor", "The cursor is not valid.");

    // The live stream's session is no longer the account's (signed out elsewhere, locked, banned, password changed): it ends.
    // The server holds as many live streams as it allows; the bell stays on its poll (N1b fix round, S4).
    public static readonly Error StreamsFull = Error.Unavailable("Notification.StreamsFull", "Live notifications are not available right now.");

    public static readonly Error SessionEnded = Error.Unauthorized("Notification.SessionEnded", "The session has ended.");

    // One answer for an unknown person, a person the sender shares no group with, one who cannot act, one who turned messages
    // off, and the sender themself: the sender cannot tell them apart.
    public static readonly Error NotAllowed = Error.Forbidden("Message.NotAllowed", "This person does not receive in-app messages from you.");

    public static readonly Error TextRequired = Error.Validation("Message.TextRequired", "text", "The message needs a text.");

    public static readonly Error TextLength = Error.Validation("Message.TextLength", "text", $"The message must not be longer than {Notification.MessageMaxLength} characters.");
}

// One row per recipient (N1a). Subject: the message text for a Message, a fixed code for a case event; a case event never
// carries case or comment text. ActorId: who caused it (the sender, the commenter, the publisher). Append-only apart from
// ReadOn, so it carries its own when instead of the audit fields.
public sealed class Notification : Entity
{
    public const int MessageMaxLength = 2000;
    public const int SubjectMaxLength = MessageMaxLength;
    public const string CaseCommentSubject = "case.comment";
    public const string CaseNewSubject = "case.new";

    private Notification(Guid id, Guid ownerId, NotificationKind kind, string subject, Guid? actorId, Guid? caseId, DateTimeOffset createdOn) : base(id)
    {
        OwnerId = ownerId;
        Kind = kind;
        Subject = subject;
        ActorId = actorId;
        CaseId = caseId;
        CreatedOn = createdOn;
    }

    public Guid OwnerId { get; private set; }

    public NotificationKind Kind { get; private set; }

    public string Subject { get; private set; }

    public Guid? ActorId { get; private set; }

    public Guid? CaseId { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public DateTimeOffset? ReadOn { get; private set; }

    // Plain text: control and format characters out, line breaks kept. Validated before anything else is written.
    public static Result<string, Error> MessageText(string? text)
    {
        var cleaned = DisplayText.CleanLines(text);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return NotificationErrors.TextRequired;
        }

        return cleaned.Length > MessageMaxLength ? NotificationErrors.TextLength : cleaned;
    }

    public static Notification Message(Guid id, Guid ownerId, Guid senderId, string cleanedText, Guid? caseId, DateTimeOffset now) =>
        new(id, ownerId, NotificationKind.Message, cleanedText, senderId, caseId, now);

    public static Notification CaseComment(Guid id, Guid ownerId, Guid authorId, Guid caseId, DateTimeOffset now) =>
        new(id, ownerId, NotificationKind.CaseComment, CaseCommentSubject, authorId, caseId, now);

    public static Notification CaseNew(Guid id, Guid ownerId, Guid senderId, Guid caseId, DateTimeOffset now) =>
        new(id, ownerId, NotificationKind.CaseNew, CaseNewSubject, senderId, caseId, now);

    // The fixed subject of a task event: "task.proposed" ... "task.unassigned".
    public static string TaskSubject(NotificationKind kind) => kind switch
    {
        NotificationKind.TaskProposed => "task.proposed",
        NotificationKind.TaskAssigned => "task.assigned",
        NotificationKind.TaskDeclined => "task.declined",
        NotificationKind.TaskReturned => "task.returned",
        NotificationKind.TaskExpired => "task.expired",
        NotificationKind.TaskCompleted => "task.completed",
        NotificationKind.TaskCancelled => "task.cancelled",
        NotificationKind.TaskUnassigned => "task.unassigned",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a task kind."),
    };

    public static bool IsTaskKind(NotificationKind kind) => kind is >= NotificationKind.TaskProposed and <= NotificationKind.TaskUnassigned;

    // ActorId is null for an expiry (the server, no person).
    public static Notification TaskEvent(Guid id, NotificationKind kind, Guid ownerId, Guid? actorId, Guid caseId, DateTimeOffset now) =>
        new(id, ownerId, kind, TaskSubject(kind), actorId, caseId, now);

    public void MarkRead(DateTimeOffset now) => ReadOn ??= now;
}
