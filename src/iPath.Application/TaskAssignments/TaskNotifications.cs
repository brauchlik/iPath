using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Groups;
using iPath.Application.Notifications;
using iPath.Domain.Cases;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

// The task events of the bell (TASK1a, rule table N), written in the handler's own save. The N1a rules apply to every recipient: never the
// actor, only people who can act and see the case now (and for the case's owner: not banned). A row carries ids and a fixed subject only; no
// case text, note or reason ever. For a person with "Email me about tasks" on, TaskMailer queues one mail per row in the same unit of work (TASKMAIL1).
internal static class TaskNotifications
{
    // Propose or assign: the assignee, unless they are the actor.
    public static async Task OnAssignedAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, TaskAssignment task, Guid actorId, DateTimeOffset now, CancellationToken ct)
    {
        if (task.AssigneeId == actorId || !await TaskRules.MayBeToldAsync(db, users, @case, task.AssigneeId, ct))
        {
            return;
        }

        var kind = task.State == TaskState.Proposed ? NotificationKind.TaskProposed : NotificationKind.TaskAssigned;
        await mailer.WriteAsync(db, users, @case.GroupId, [Notification.TaskEvent(Guid.CreateVersion7(now), kind, task.AssigneeId, actorId, @case.Id, now)], task.DeadlineOn, ct);
    }

    // Decline, return or expiry (actor null: nobody acted): the assigner when a moderator or an admin other than the assignee assigned it and still may manage the group; otherwise (an
    // automatic proposal, a person who took it themself, an assigner who left or lost the right) every moderator of the group.
    public static async Task OnGivenBackAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, TaskAssignment task, NotificationKind kind, Guid? actorId, DateTimeOffset now, CancellationToken ct)
    {
        var recipients = new List<Guid>();
        Guid? assigner = task.AssignerId is { } someone && someone != task.AssigneeId ? someone : null;
        if (assigner is { } named && await IsManagerAsync(db, named, @case.GroupId, ct) && await TaskRules.MayBeToldAsync(db, users, @case, named, ct))
        {
            recipients.Add(named);
        }
        else
        {
            foreach (var moderator in await TaskRules.ModeratorsAsync(db, @case.GroupId, ct))
            {
                if (moderator != actorId && await TaskRules.MayBeToldAsync(db, users, @case, moderator, ct))
                {
                    recipients.Add(moderator);
                }
            }
        }

        await AddAsync(db, users, mailer, recipients, kind, actorId, @case, now, ct);
    }

    // Done: the assigner when it is somebody else than the assignee; otherwise, for a review, the case's owner. A review completed by a comment in a blind
    // case (the caller passes quiet) tells nobody: no notification of any kind says that an opinion was given.
    public static async Task OnCompletedAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, TaskAssignment task, Guid actorId, bool quiet, DateTimeOffset now, CancellationToken ct)
    {
        if (quiet)
        {
            return;
        }

        var recipients = new List<Guid>();
        if (task.AssignerId is { } assigner && assigner != task.AssigneeId)
        {
            if (assigner != actorId && await TaskRules.MayBeToldAsync(db, users, @case, assigner, ct))
            {
                recipients.Add(assigner);
            }
        }
        else if (task.Type == TaskType.DiagnosticReview && @case.OwnerId != actorId
            && await TaskRules.MayBeToldAsync(db, users, @case, @case.OwnerId, ct)
            && !await BannedRecipients.IsBannedAsync(db, @case.OwnerId, @case.Id, ct))
        {
            recipients.Add(@case.OwnerId);
        }

        await AddAsync(db, users, mailer, recipients, NotificationKind.TaskCompleted, actorId, @case, now, ct);
    }

    // A moderator cancelled a proposed or accepted task: the assignee is told (a person who cancels their own task, as a moderator, is the actor and is not).
    public static async Task OnCancelledAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, TaskAssignment task, Guid actorId, DateTimeOffset now, CancellationToken ct)
    {
        if (task.AssigneeId == actorId || !await TaskRules.MayBeToldAsync(db, users, @case, task.AssigneeId, ct))
        {
            return;
        }

        await AddAsync(db, users, mailer, [task.AssigneeId], NotificationKind.TaskCancelled, actorId, @case, now, ct);
    }

    private static Task AddAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, IEnumerable<Guid> recipients, NotificationKind kind, Guid? actorId, Case @case, DateTimeOffset now, CancellationToken ct) =>
        mailer.WriteAsync(
            db,
            users,
            @case.GroupId,
            recipients.Distinct().Where(r => r != actorId).Select(r => Notification.TaskEvent(Guid.CreateVersion7(now), kind, r, actorId, @case.Id, now)).ToList(),
            null,
            ct);

    // A moderator of the group (still an effective member) or a system admin.
    private static async Task<bool> IsManagerAsync(IAppDbContext db, Guid userId, Guid groupId, CancellationToken ct) =>
        await EffectiveMembers.ModeratedGroupIdsOf(db, userId).ContainsAsync(groupId, ct)
        || await db.UserRoles.AnyAsync(r => r.UserId == userId && db.Roles.Any(role => role.Id == r.RoleId && role.Name == Roles.Admin), ct);
}
