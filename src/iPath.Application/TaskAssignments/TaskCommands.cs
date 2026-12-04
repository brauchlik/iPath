using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Application.TaskAssignments;

// TASK1a rule table (the TASK1a report (project archive), tables W and T). Every command asks the authorizer first (401 not signed in, 403 cannot act),
// then finds the case: a case the caller does not see answers 404 like one that does not exist. All checks come before the first change (a
// handler never fails after it has changed something). The endpoints run the commands of one case one after the other (AccountGate), so
// "one open task per case and type" is checked on settled data; the unique index is the last line.

// A moderator proposes (Direct false: the assignee accepts) or assigns directly (Direct true: it starts Accepted).
public sealed record AssignTask(Guid CaseId, string? Type, Guid? AssigneeId, bool Direct, string? Note, DateTimeOffset? Deadline);

public static class AssignTaskHandler
{
    public static async Task<Result<TaskDto, Error>> Handle(
        AssignTask command,
        IAuthorizer authorizer,
        UserManager<User> users,
        TaskMailer mailer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await TaskRules.SceneAsync(db, authorizer, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        if (!scene.Manages)
        {
            return AccessRules.Forbidden;
        }

        var type = TaskRules.ParseType(command.Type);
        if (type.IsFailure)
        {
            return type.Error;
        }

        if (command.AssigneeId is not { } assigneeId || assigneeId == Guid.Empty)
        {
            return TaskErrors.AssigneeRequired;
        }

        var note = TaskAssignment.CleanNote(command.Note);
        if (note.IsFailure)
        {
            return note.Error;
        }

        var now = clock.UtcNow;
        var deadline = TaskAssignment.CheckDeadline(command.Deadline, now);
        if (deadline.IsFailure)
        {
            return deadline.Error;
        }

        if (scene.Case.State != CaseState.Published)
        {
            return TaskErrors.CaseNotPublished;
        }

        if (!command.Direct && !TaskSettings.AllowsProposal(scene.Settings.Strategy))
        {
            return TaskErrors.StrategyDoesNotAllow;
        }

        if (await TaskRules.HasOpenAsync(db, scene.Case.Id, type.Value, ct))
        {
            return TaskErrors.AlreadyOpen;
        }

        if (!await TaskRules.IsEligibleAssigneeAsync(db, users, scene.Case, type.Value, assigneeId, ct))
        {
            return TaskErrors.AssigneeNotEligible;
        }

        var id = Guid.CreateVersion7(now);
        var task = (command.Direct
            ? TaskAssignment.Assign(id, scene.Case.Id, type.Value, assigneeId, actor.Value.UserId, note.Value, deadline.Value, now)
            : TaskAssignment.Propose(id, scene.Case.Id, type.Value, assigneeId, actor.Value.UserId, note.Value, deadline.Value, now)).Created();
        db.TaskAssignments.Add(task);
        await TaskNotifications.OnAssignedAsync(db, users, mailer, scene.Case, task, actor.Value.UserId, now, ct);
        var people = await TaskViews.PeopleAsync(users, db, [task], [], ct);
        return TaskViews.Dto(task, people, TaskRules.ActionsFor(task, actor.Value.UserId, assigneeId == actor.Value.UserId, true));
    }
}

// "Take this case": a consultant of the group takes an unassigned published case for review under SelfService or SelfOrModerated. It starts
// Accepted (mode Self). Who may: available as consultant in the group, not the case's owner.
public sealed record TakeCase(Guid CaseId);

public static class TakeCaseHandler
{
    public static async Task<Result<TaskDto, Error>> Handle(
        TakeCase command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await TaskRules.SceneAsync(db, authorizer, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        var me = actor.Value.UserId;
        if (scene.Case.OwnerId == me || !await Consultants.IsAsync(db, me, scene.Case.GroupId, ct))
        {
            return AccessRules.Forbidden;
        }

        if (!TaskSettings.AllowsSelfService(scene.Settings.Strategy))
        {
            return TaskErrors.StrategyDoesNotAllow;
        }

        if (scene.Case.State != CaseState.Published)
        {
            return TaskErrors.CaseNotPublished;
        }

        if (await TaskRules.HasOpenAsync(db, scene.Case.Id, TaskType.DiagnosticReview, ct))
        {
            return TaskErrors.AlreadyOpen;
        }

        // The person who declined, returned or let an earlier task of this case expire does not take it again (a moderator can assign them).
        if (await TaskRules.GaveBackAsync(db, scene.Case.Id, me, ct))
        {
            return TaskErrors.AssigneeNotEligible;
        }

        var now = clock.UtcNow;
        var task = TaskAssignment.Take(Guid.CreateVersion7(now), scene.Case.Id, TaskType.DiagnosticReview, me, null, now).Created();
        db.TaskAssignments.Add(task);
        var people = await TaskViews.PeopleAsync(users, db, [task], [], ct);
        return TaskViews.Dto(task, people, TaskRules.ActionsFor(task, me, true, scene.Manages));
    }
}

// The case owner asks for a follow-up on their own case: a FollowUp task for the owner (mode Self, starts Accepted), completed by the follow-up
// comment or "Done". The owner is the person who writes follow-ups (CommentTypes), so the task is theirs.
public sealed record RequestFollowUp(Guid CaseId, string? Note);

public static class RequestFollowUpHandler
{
    public static async Task<Result<TaskDto, Error>> Handle(
        RequestFollowUp command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await TaskRules.SceneAsync(db, authorizer, actor.Value, command.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        var me = actor.Value.UserId;
        if (scene.Case.OwnerId != me || !await EffectiveMembers.GroupIdsOf(db, me).ContainsAsync(scene.Case.GroupId, ct))
        {
            return AccessRules.Forbidden;
        }

        var note = TaskAssignment.CleanNote(command.Note);
        if (note.IsFailure)
        {
            return note.Error;
        }

        if (scene.Case.State != CaseState.Published)
        {
            return TaskErrors.CaseNotPublished;
        }

        if (await TaskRules.HasOpenAsync(db, scene.Case.Id, TaskType.FollowUp, ct))
        {
            return TaskErrors.AlreadyOpen;
        }

        // The person who declined, returned or let an earlier task of this case expire does not take it again (a moderator can assign them).
        if (await TaskRules.GaveBackAsync(db, scene.Case.Id, me, ct))
        {
            return TaskErrors.AssigneeNotEligible;
        }

        var now = clock.UtcNow;
        var task = TaskAssignment.Take(Guid.CreateVersion7(now), scene.Case.Id, TaskType.FollowUp, me, note.Value, now).Created();
        db.TaskAssignments.Add(task);
        var people = await TaskViews.PeopleAsync(users, db, [task], [], ct);
        return TaskViews.Dto(task, people, TaskRules.ActionsFor(task, me, true, scene.Manages));
    }
}

public sealed record AcceptTask(Guid TaskId);

public sealed record DeclineTask(Guid TaskId, string? Reason);

public sealed record ReturnTask(Guid TaskId, string? Reason);

public sealed record CompleteTask(Guid TaskId);

public sealed record CancelTask(Guid TaskId, string? Reason);

// The five actions on an existing task. Order of the checks: signed in and can act; the task exists and the caller sees its case (else 404,
// the same body as an unknown id); then the caller's right (an assignee who is still an effective member for accept, decline, return and complete;
// a moderator or system admin for cancel; anybody else who sees the case: 403); the reason (400); then the state table (409). The task changes
// last, then the notification.
internal static class TaskActions
{
    public static async Task<Result<TaskDto, Error>> RunAsync(
        Guid taskId,
        TaskAction action,
        string? rawReason,
        IAuthorizer authorizer,
        UserManager<User> users,
        TaskMailer mailer,
        IAppDbContext db,
        IOperationClock clock,
        ILogger<AutoAssignment> log,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var task = await db.TaskAssignments.SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return TaskErrors.NotFound;
        }

        var scene = await TaskRules.SceneAsync(db, authorizer, actor.Value, task.CaseId, ct);
        if (scene is null)
        {
            return TaskErrors.NotFound;
        }

        var me = actor.Value.UserId;
        var mayAct = false;
        if (action == TaskAction.Cancel)
        {
            if (!scene.Manages)
            {
                return AccessRules.Forbidden;
            }
        }
        else
        {
            if (task.AssigneeId != me)
            {
                return AccessRules.Forbidden;
            }

            mayAct = await TaskRules.MayActAsync(db, me, scene.Case, ct);
            if (!mayAct)
            {
                return TaskErrors.NotAllowed;
            }
        }

        string? reason = null;
        if (action is TaskAction.Decline or TaskAction.Return or TaskAction.Cancel)
        {
            var cleaned = TaskAssignment.CleanReason(rawReason);
            if (cleaned.IsFailure)
            {
                return cleaned.Error;
            }

            if (action == TaskAction.Return && cleaned.Value is null)
            {
                return TaskErrors.ReasonRequired;
            }

            reason = cleaned.Value;
        }

        if (TaskTransitions.Next(task.State, action) is null)
        {
            return TaskErrors.NotInThisState;
        }

        var now = clock.UtcNow;
        var applied = task.Apply(action, me, reason, now);
        if (applied.IsFailure)
        {
            return applied.Error;
        }

        switch (action)
        {
            case TaskAction.Decline:
                await TaskNotifications.OnGivenBackAsync(db, users, mailer, scene.Case, task, NotificationKind.TaskDeclined, me, now, ct);
                await ContinueAsync(db, users, mailer, log, scene, task, now, ct);
                break;
            case TaskAction.Return:
                await TaskNotifications.OnGivenBackAsync(db, users, mailer, scene.Case, task, NotificationKind.TaskReturned, me, now, ct);
                await ContinueAsync(db, users, mailer, log, scene, task, now, ct);
                break;
            case TaskAction.Complete:
                await TaskNotifications.OnCompletedAsync(db, users, mailer, scene.Case, task, me, quiet: false, now, ct);
                break;
            case TaskAction.Cancel:
                await TaskNotifications.OnCancelledAsync(db, users, mailer, scene.Case, task, me, now, ct);
                break;
        }

        var people = await TaskViews.PeopleAsync(users, db, [task], [], ct);
        return TaskViews.Dto(task, people, TaskRules.ActionsFor(task, me, mayAct, scene.Manages));
    }

    // TASK1b: a declined or returned proposal (the server's or a moderator's) hands the case to the next candidate when the group's strategy is
    // AutoAssign; under any other strategy nothing is proposed. A failure here never undoes the decline or the return.
    private static Task ContinueAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, ILogger<AutoAssignment> log, TaskScene scene, TaskAssignment task, DateTimeOffset now, CancellationToken ct) =>
        AutoAssignment.Continues(task) ? AutoAssignment.TryRunAsync(db, users, mailer, log, scene.Case, scene.Settings, task, now, ct) : Task.CompletedTask;
}

public static class AcceptTaskHandler
{
    public static Task<Result<TaskDto, Error>> Handle(AcceptTask command, IAuthorizer authorizer, UserManager<User> users, TaskMailer mailer, IAppDbContext db, IOperationClock clock, ILogger<AutoAssignment> log, CancellationToken ct) =>
        TaskActions.RunAsync(command.TaskId, TaskAction.Accept, null, authorizer, users, mailer, db, clock, log, ct);
}

// A decline carries an optional reason, costs the person nothing and is not counted.
public static class DeclineTaskHandler
{
    public static Task<Result<TaskDto, Error>> Handle(DeclineTask command, IAuthorizer authorizer, UserManager<User> users, TaskMailer mailer, IAppDbContext db, IOperationClock clock, ILogger<AutoAssignment> log, CancellationToken ct) =>
        TaskActions.RunAsync(command.TaskId, TaskAction.Decline, command.Reason, authorizer, users, mailer, db, clock, log, ct);
}

public static class ReturnTaskHandler
{
    public static Task<Result<TaskDto, Error>> Handle(ReturnTask command, IAuthorizer authorizer, UserManager<User> users, TaskMailer mailer, IAppDbContext db, IOperationClock clock, ILogger<AutoAssignment> log, CancellationToken ct) =>
        TaskActions.RunAsync(command.TaskId, TaskAction.Return, command.Reason, authorizer, users, mailer, db, clock, log, ct);
}

public static class CompleteTaskHandler
{
    public static Task<Result<TaskDto, Error>> Handle(CompleteTask command, IAuthorizer authorizer, UserManager<User> users, TaskMailer mailer, IAppDbContext db, IOperationClock clock, ILogger<AutoAssignment> log, CancellationToken ct) =>
        TaskActions.RunAsync(command.TaskId, TaskAction.Complete, null, authorizer, users, mailer, db, clock, log, ct);
}

public static class CancelTaskHandler
{
    public static Task<Result<TaskDto, Error>> Handle(CancelTask command, IAuthorizer authorizer, UserManager<User> users, TaskMailer mailer, IAppDbContext db, IOperationClock clock, ILogger<AutoAssignment> log, CancellationToken ct) =>
        TaskActions.RunAsync(command.TaskId, TaskAction.Cancel, command.Reason, authorizer, users, mailer, db, clock, log, ct);
}

// A comment completes the matching open task of its author, in the comment's own save: a FinalAssessment completes the DiagnosticReview task, a
// FollowUp the FollowUp task. A task still Proposed is accepted first (through the transition table: writing the assessment is accepting the
// task). Nothing else completes by comment. In a blind case the completion tells nobody (no TaskCompleted row): it must not announce that an
// opinion was given. The comment itself has been checked and added by the caller.
internal static class TaskCompletion
{
    public static async Task OnCommentAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, Guid authorId, CommentType type, DateTimeOffset now, CancellationToken ct)
    {
        TaskType? matching = type switch
        {
            CommentType.FinalAssessment => TaskType.DiagnosticReview,
            CommentType.FollowUp => TaskType.FollowUp,
            _ => null,
        };
        if (matching is not { } taskType)
        {
            return;
        }

        var task = await db.TaskAssignments
            .SingleOrDefaultAsync(t => t.CaseId == @case.Id && t.Type == taskType && t.AssigneeId == authorId && (t.State == TaskState.Proposed || t.State == TaskState.Accepted), ct);
        if (task is null)
        {
            return;
        }

        if (task.State == TaskState.Proposed)
        {
            task.Apply(TaskAction.Accept, authorId, null, now);
        }

        task.Apply(TaskAction.Complete, authorId, null, now);
        await TaskNotifications.OnCompletedAsync(db, users, mailer, @case, task, authorId, quiet: @case.CommentsHiddenUntilOwnComment, now, ct);
    }
}
