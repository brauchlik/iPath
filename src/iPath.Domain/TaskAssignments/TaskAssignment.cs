using iPath.Domain.Common;

namespace iPath.Domain.TaskAssignments;

// TASK1a: a task asks one person to do something on a case: review it (DiagnosticReview) or add the follow-up (FollowUp). The rule
// table is in the TASK1a report (project archive); the state table is TaskTransitions below and nothing else changes a state.
public enum TaskType
{
    DiagnosticReview,
    FollowUp,
}

// How the task came about. Self: the person took it (or, for a follow-up, the case owner asked for it). Auto: the server proposed it
// (TASK1b, no assigner). Moderator: a moderator proposed it and the assignee still has to accept. Direct: a moderator decided; it starts Accepted.
public enum TaskMode
{
    Self,
    Auto,
    Moderator,
    Direct,
}

public enum TaskState
{
    Proposed,
    Accepted,
    Completed,
    Declined,
    Expired,
    Returned,
    Cancelled,
}

// What the group's task desk says about the automatic assignment of a case (TASK1b). None: nothing to say. Waiting: the server proposed the
// case and waits for the assignee. Exhausted: the attempts or the candidates ran out; a moderator has to assign. NoCandidate: the group has
// nobody the server may propose the case to.
public enum AutoStatus
{
    None,
    Waiting,
    Exhausted,
    NoCandidate,
}

public enum TaskAction
{
    Accept,
    Decline,
    Expire,
    Complete,
    Return,
    Cancel,
}

// A group's way of handing out diagnostic reviews. None: no tasks except a moderator's direct assignment. AutoAssign (TASK1b): the server
// proposes a case to the best consultant when it is published, and to the next one when a proposal is declined, returned or expires.
public enum AssignmentStrategy
{
    None,
    SelfService,
    AutoAssign,
    Moderated,
    SelfOrModerated,
}

public static class TaskErrors
{
    public static readonly Error NotFound = Error.NotFound("Task.NotFound", "The task was not found.");

    // The action is not one the task's state allows (an accepted task cannot be declined, a closed one cannot be cancelled).
    public static readonly Error NotInThisState = Error.Conflict("Task.NotInThisState", "The task is not in a state that allows this.");

    public static readonly Error AlreadyOpen = Error.Conflict("Task.AlreadyOpen", "The case already has an open task of this type.");

    public static readonly Error StrategyDoesNotAllow = Error.Conflict("Task.StrategyDoesNotAllow", "The group's task strategy does not allow this.");

    public static readonly Error CaseNotPublished = Error.Conflict("Task.CaseNotPublished", "Tasks are for published cases.");

    public static readonly Error AssigneeNotEligible = Error.Conflict("Task.AssigneeNotEligible", "This person cannot take this task.");

    public static readonly Error NotAllowed = Error.Forbidden("Task.NotAllowed", "You cannot act on this task now.");

    public static readonly Error TypeInvalid = Error.Validation("Task.TypeInvalid", "type", "The task type is not known.");

    public static readonly Error AssigneeRequired = Error.Validation("Task.AssigneeRequired", "assigneeId", "A person is needed.");

    public static readonly Error ReasonRequired = Error.Validation("Task.ReasonRequired", "reason", "A reason is needed.");

    public static readonly Error ReasonInvalid = Error.Validation("Task.ReasonInvalid", "reason", $"The reason must not be longer than {TaskAssignment.TextMaxLength} characters.");

    public static readonly Error NoteInvalid = Error.Validation("Task.NoteInvalid", "note", $"The note must not be longer than {TaskAssignment.TextMaxLength} characters.");

    public static readonly Error DeadlineInvalid = Error.Validation("Task.DeadlineInvalid", "deadline", $"The deadline must lie in the future, at most {TaskAssignment.DeadlineMaxDays} days ahead.");

    public static readonly Error StrategyInvalid = Error.Validation("Task.StrategyInvalid", "strategy", "The strategy is not known.");

    public static readonly Error TimeoutInvalid = Error.Validation("Task.TimeoutInvalid", "timeoutHours", $"The timeout must be between {TaskSettings.TimeoutMinHours} and {TaskSettings.TimeoutMaxHours} hours.");

    public static readonly Error MaxAttemptsInvalid = Error.Validation("Task.MaxAttemptsInvalid", "maxAttempts", $"The number of attempts must be between {TaskSettings.MaxAttemptsMin} and {TaskSettings.MaxAttemptsMax}.");

    public static readonly Error ViewInvalid = Error.Validation("Task.ViewInvalid", "view", "The list is not known.");
}

// THE state table: (state, action) -> new state. A pair that is not here is refused. The entity asks it for every change; no other
// code sets a state.
public static class TaskTransitions
{
    private static readonly Dictionary<(TaskState State, TaskAction Action), TaskState> Table = new()
    {
        [(TaskState.Proposed, TaskAction.Accept)] = TaskState.Accepted,
        [(TaskState.Proposed, TaskAction.Decline)] = TaskState.Declined,
        [(TaskState.Proposed, TaskAction.Expire)] = TaskState.Expired,
        [(TaskState.Proposed, TaskAction.Cancel)] = TaskState.Cancelled,
        [(TaskState.Accepted, TaskAction.Complete)] = TaskState.Completed,
        [(TaskState.Accepted, TaskAction.Return)] = TaskState.Returned,
        [(TaskState.Accepted, TaskAction.Cancel)] = TaskState.Cancelled,
    };

    // The state after the action, or null when the table does not allow it.
    public static TaskState? Next(TaskState state, TaskAction action) => Table.TryGetValue((state, action), out var next) ? next : null;

    // Open: the case is taken (Proposed waits for the assignee, Accepted is being worked on). Everything else is closed and final.
    public static bool IsOpen(TaskState state) => state is TaskState.Proposed or TaskState.Accepted;

    public static IReadOnlyList<TaskAction> Allowed(TaskState state) =>
        Enum.GetValues<TaskAction>().Where(a => Table.ContainsKey((state, a))).ToList();
}

// The three group settings, inherited from the community unless the group sets its own (like the comment types). Null is "inherit".
public static class TaskSettings
{
    public const AssignmentStrategy DefaultStrategy = AssignmentStrategy.None;
    public const int DefaultTimeoutHours = 24;
    public const int DefaultMaxAttempts = 3;
    public const int TimeoutMinHours = 1;
    public const int TimeoutMaxHours = 720;
    public const int MaxAttemptsMin = 1;
    public const int MaxAttemptsMax = 20;

    public static AssignmentStrategy Strategy(AssignmentStrategy? group, AssignmentStrategy? community) => group ?? community ?? DefaultStrategy;

    public static int TimeoutHours(int? group, int? community) => group ?? community ?? DefaultTimeoutHours;

    public static int MaxAttempts(int? group, int? community) => group ?? community ?? DefaultMaxAttempts;

    // Whether a moderator may propose (the assignee still accepts): the strategies that name moderators or the server. A direct
    // assignment is always allowed.
    public static bool AllowsProposal(AssignmentStrategy strategy) =>
        strategy is AssignmentStrategy.Moderated or AssignmentStrategy.SelfOrModerated or AssignmentStrategy.AutoAssign;

    public static bool AllowsSelfService(AssignmentStrategy strategy) =>
        strategy is AssignmentStrategy.SelfService or AssignmentStrategy.SelfOrModerated;

    // The request's values as they will be stored, or why they cannot be. Null strategy, hours or attempts: inherit.
    public static Result<(AssignmentStrategy? Strategy, int? TimeoutHours, int? MaxAttempts), Error> Check(string? strategy, int? timeoutHours, int? maxAttempts)
    {
        AssignmentStrategy? parsed = null;
        if (!string.IsNullOrWhiteSpace(strategy) && !string.Equals(strategy.Trim(), "inherit", StringComparison.OrdinalIgnoreCase))
        {
            AssignmentStrategy? found = null;
            foreach (var candidate in Enum.GetValues<AssignmentStrategy>())
            {
                if (string.Equals(candidate.ToString(), strategy.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    found = candidate;
                }
            }

            if (found is null)
            {
                return TaskErrors.StrategyInvalid;
            }

            parsed = found;
        }

        if (timeoutHours is < TimeoutMinHours or > TimeoutMaxHours)
        {
            return TaskErrors.TimeoutInvalid;
        }

        if (maxAttempts is < MaxAttemptsMin or > MaxAttemptsMax)
        {
            return TaskErrors.MaxAttemptsInvalid;
        }

        return (parsed, timeoutHours, maxAttempts);
    }
}

// One row per task. Ids, states and stamps only; the note and the reason are short plain texts of the people involved (never case text).
// The state changes through Apply only (the transition table); a row is never deleted by a user (a closed task is history).
public sealed class TaskAssignment : Entity
{
    public const int TextMaxLength = 500;
    public const int DeadlineMaxDays = 365;

    private TaskAssignment(Guid id, Guid caseId, Guid assigneeId, Guid? assignerId, TaskType type, TaskMode mode, TaskState state, string? note, DateTimeOffset? deadlineOn, int attempt, DateTimeOffset createdOn)
        : base(id)
    {
        CaseId = caseId;
        AssigneeId = assigneeId;
        AssignerId = assignerId;
        Type = type;
        Mode = mode;
        State = state;
        Note = note;
        DeadlineOn = deadlineOn;
        Attempt = attempt;
        CreatedOn = createdOn;
        AcceptedOn = state == TaskState.Accepted ? createdOn : null;
    }

    public Guid CaseId { get; private set; }

    public Guid AssigneeId { get; private set; }

    // Null for an automatic proposal; the moderator for Moderator and Direct; the person themself for Self.
    public Guid? AssignerId { get; private set; }

    public TaskType Type { get; private set; }

    public TaskMode Mode { get; private set; }

    public TaskState State { get; private set; }

    public string? Note { get; private set; }

    public DateTimeOffset? DeadlineOn { get; private set; }

    // 1 for the first task of a case and type; the automatic assignment counts the next candidates up (the highest attempt of the case + 1).
    public int Attempt { get; private set; }

    public DateTimeOffset CreatedOn { get; private set; }

    public DateTimeOffset? AcceptedOn { get; private set; }

    // When the task reached a closed state (completed, declined, expired, returned or cancelled).
    public DateTimeOffset? ClosedOn { get; private set; }

    // Who closed it (the assignee for decline, return and complete; a moderator for cancel); null for an expiry.
    public Guid? ClosedById { get; private set; }

    // The reason given for a decline, a return or a cancel.
    public string? Reason { get; private set; }

    // Optimistic concurrency: two actions on one task at once meet here, one fails with 409 Conflict.Concurrency.
    public int Version { get; private set; }

    public bool IsOpen => TaskTransitions.IsOpen(State);

    // Plain text, control characters out, line breaks kept; blank is none. Null result: too long or not text.
    public static Result<string?, Error> CleanNote(string? text) => Clean(text, TaskErrors.NoteInvalid);

    public static Result<string?, Error> CleanReason(string? text) => Clean(text, TaskErrors.ReasonInvalid);

    private static Result<string?, Error> Clean(string? text, Error tooLong)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (string?)null;
        }

        var cleaned = DisplayText.CleanLines(text);
        if (cleaned is null)
        {
            return tooLong;
        }

        return cleaned.Length == 0 ? (string?)null : cleaned.Length > TextMaxLength ? tooLong : cleaned;
    }

    // A deadline lies in the future and not further than a year.
    public static Result<DateTimeOffset?, Error> CheckDeadline(DateTimeOffset? deadline, DateTimeOffset now) =>
        deadline is { } at && (at <= now || at > now.AddDays(DeadlineMaxDays)) ? TaskErrors.DeadlineInvalid : deadline;

    // A moderator's proposal: the assignee still has to accept.
    public static TaskAssignment Propose(Guid id, Guid caseId, TaskType type, Guid assigneeId, Guid moderatorId, string? note, DateTimeOffset? deadline, DateTimeOffset now) =>
        new(id, caseId, assigneeId, moderatorId, type, TaskMode.Moderator, TaskState.Proposed, note, deadline, 1, now);

    // The server's proposal (TASK1b): no assigner, the deadline is now + the group's timeout, the attempt counts the candidates tried.
    public static TaskAssignment ProposeAuto(Guid id, Guid caseId, Guid assigneeId, int attempt, DateTimeOffset deadline, DateTimeOffset now) =>
        new(id, caseId, assigneeId, null, TaskType.DiagnosticReview, TaskMode.Auto, TaskState.Proposed, null, deadline, attempt, now);

    // A moderator's decision: starts Accepted.
    public static TaskAssignment Assign(Guid id, Guid caseId, TaskType type, Guid assigneeId, Guid moderatorId, string? note, DateTimeOffset? deadline, DateTimeOffset now) =>
        new(id, caseId, assigneeId, moderatorId, type, TaskMode.Direct, TaskState.Accepted, note, deadline, 1, now);

    // The person takes it themself (a consultant taking a case, the case owner asking for a follow-up): starts Accepted.
    public static TaskAssignment Take(Guid id, Guid caseId, TaskType type, Guid personId, string? note, DateTimeOffset now) =>
        new(id, caseId, personId, personId, type, TaskMode.Self, TaskState.Accepted, note, null, 1, now);

    // The one way a state changes. A pair the table does not hold is refused and nothing changes. A decline and a cancel may carry a reason,
    // a return must (the caller has checked it).
    public Result<Unit, Error> Apply(TaskAction action, Guid? actorId, string? reason, DateTimeOffset now)
    {
        if (TaskTransitions.Next(State, action) is not { } next)
        {
            return TaskErrors.NotInThisState;
        }

        State = next;
        if (action == TaskAction.Accept)
        {
            AcceptedOn = now;
        }
        else
        {
            ClosedOn = now;
            ClosedById = actorId;
            Reason = reason;
        }

        Version++;
        Raise(new TaskStateChanged(Id, CaseId, action, next, actorId, now));
        return Unit.Value;
    }

    // Raised once, after the row is built, so the audit has the start (the factories are static and cannot raise).
    public TaskAssignment Created()
    {
        Raise(new TaskCreated(Id, CaseId, Type, Mode, State, AssigneeId, AssignerId, CreatedOn));
        return this;
    }
}

// Audit: ids and states only, never a note or a reason.
public sealed record TaskCreated(Guid TaskId, Guid CaseId, TaskType Type, TaskMode Mode, TaskState State, Guid AssigneeId, Guid? AssignerId, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record TaskStateChanged(Guid TaskId, Guid CaseId, TaskAction Action, TaskState State, Guid? ActorId, DateTimeOffset OccurredOn) : IDomainEvent;
