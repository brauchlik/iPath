using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace iPath.Application.TaskAssignments;

// TASK1b: the automatic assignment (strategy AutoAssign), one function for every trigger: the first publication, a decline, a return and an
// expiry. It reads, decides, and only then adds its rows (one proposal and the notifications) to the caller's unit of work, so a failure while
// it reads leaves nothing half done; the caller's own change (the publication, the decline) is saved with whatever it added. Rules in
// the TASK1b report (project archive). The type is not static only because the logger needs it as its category.
public sealed class AutoAssignment
{
    // A review task of the case as the ranking reads it.
    internal sealed record Earlier(Guid AssigneeId, TaskState State, int Attempt);

    private sealed record Plan(TaskAssignment? Proposal, IReadOnlyList<Notification> Notices);

    // Which tasks start the next candidate: the server's own and a moderator's proposal (a task a moderator decided on, or a person took, does not).
    public static bool Continues(TaskAssignment task) =>
        task.Type == TaskType.DiagnosticReview && task.Mode is TaskMode.Auto or TaskMode.Moderator;

    // `closing` is the task that has just been closed in this unit of work and not saved yet (null on the first publication): the database still
    // shows it open, so it is taken from the caller. Never throws (cancellation aside): a failure is logged and the caller's change stands.
    public static async Task TryRunAsync(
        IAppDbContext db,
        UserManager<User> users,
        TaskMailer mailer,
        ILogger<AutoAssignment> log,
        Case @case,
        EffectiveTaskSettings settings,
        TaskAssignment? closing,
        DateTimeOffset now,
        CancellationToken ct)
    {
        try
        {
            await RunAsync(db, users, mailer, @case, settings, closing, now, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Automatic assignment of case {CaseId} failed; the case stays as it is", @case.Id);
        }
    }

    // The first publication of a case: the group's settings are read here (the publish handler has no use for them), then the same step. Never throws.
    public static async Task OnFirstPublicationAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, ILogger<AutoAssignment> log, Case @case, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var found = await db.Groups.AsNoTracking()
                .Where(g => g.Id == @case.GroupId)
                .Join(db.Communities, g => g.CommunityId, m => m.Id, (g, m) => new { Group = g, Community = m })
                .SingleOrDefaultAsync(ct);
            if (found is not null)
            {
                await RunAsync(db, users, mailer, @case, EffectiveTaskSettings.Of(found.Group, found.Community), null, now, ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Automatic assignment of case {CaseId} failed; the case stays as it is", @case.Id);
        }
    }

    // The same, but a failure reaches the caller (the timeout job: the whole step is rolled back and the next run tries again).
    public static async Task RunAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Case @case, EffectiveTaskSettings settings, TaskAssignment? closing, DateTimeOffset now, CancellationToken ct)
    {
        var plan = await PlanAsync(db, users, @case, settings, closing, now, ct);
        if (plan is null)
        {
            return;
        }

        // The mailer reads first and adds the bell rows (and the mails) at its end; the proposal follows, so a failing read leaves nothing.
        await mailer.WriteAsync(db, users, @case.GroupId, plan.Notices, plan.Proposal?.DeadlineOn, ct);
        if (plan.Proposal is not null)
        {
            db.TaskAssignments.Add(plan.Proposal);
        }
    }

    private static async Task<Plan?> PlanAsync(IAppDbContext db, UserManager<User> users, Case @case, EffectiveTaskSettings settings, TaskAssignment? closing, DateTimeOffset now, CancellationToken ct)
    {
        if (settings.Strategy != AssignmentStrategy.AutoAssign || @case.State != CaseState.Published)
        {
            return null;
        }

        var closingId = closing?.Id;
        var history = await db.TaskAssignments.AsNoTracking()
            .Where(t => t.CaseId == @case.Id && t.Type == TaskType.DiagnosticReview && t.Id != closingId)
            .Select(t => new Earlier(t.AssigneeId, t.State, t.Attempt))
            .ToListAsync(ct);
        if (closing is not null)
        {
            history.Add(new Earlier(closing.AssigneeId, closing.State, closing.Attempt));
        }

        // A case somebody has (or already reviewed) needs no candidate; this also keeps a repeated trigger from making a second task.
        if (history.Any(h => TaskTransitions.IsOpen(h.State) || h.State == TaskState.Completed))
        {
            return null;
        }

        var attempt = NextAttempt(history);
        var closedBy = closing?.ClosedById;
        if (attempt > settings.MaxAttempts)
        {
            return await UnassignedAsync(db, users, @case, closedBy, now, ct);
        }

        // Earlier assignees who declined, gave the task back or let it lapse are out for this case.
        var excluded = Excluded(history);
        var pool = await CandidatePool.LoadAsync(db, users, @case.GroupId, ct);
        var ranked = pool.Rank(@case.BodySiteCode, @case.OwnerId, excluded);
        if (ranked.Count == 0)
        {
            return await UnassignedAsync(db, users, @case, closedBy, now, ct);
        }

        var proposal = TaskAssignment.ProposeAuto(Guid.CreateVersion7(now), @case.Id, ranked[0], attempt, now.AddHours(settings.TimeoutHours), now).Created();
        var notice = Notification.TaskEvent(Guid.CreateVersion7(now), NotificationKind.TaskProposed, proposal.AssigneeId, null, @case.Id, now);
        return new Plan(proposal, [notice]);
    }

    // The next attempt number: the highest of the case's review tasks + 1 (a moderator's proposal counts as an attempt, so the limit is per case).
    private static int NextAttempt(IReadOnlyList<Earlier> history) => (history.Count == 0 ? 0 : history.Max(h => h.Attempt)) + 1;

    // Earlier assignees who declined, gave the task back or let it lapse (TaskRules.GaveBack, the rule "Take this case" and the candidate list share).
    private static HashSet<Guid> Excluded(IReadOnlyList<Earlier> history) =>
        history.Where(h => TaskRules.GaveBack(h.State)).Select(h => h.AssigneeId).ToHashSet();

    // What the group's task desk says about a case nobody has (no open and no completed review task), without writing anything: under AutoAssign,
    // Exhausted when the attempts or the candidates ran out after at least one task, NoCandidate when the group has nobody for a case that never had a
    // task, None when a candidate is left (or the strategy is another). The pool is the group's, loaded once for all the cases of a list.
    internal static AutoStatus StatusOf(EffectiveTaskSettings settings, CandidatePool pool, string? bodySite, Guid ownerId, IReadOnlyList<Earlier> history)
    {
        if (settings.Strategy != AssignmentStrategy.AutoAssign)
        {
            return AutoStatus.None;
        }

        if (history.Count > 0 && NextAttempt(history) > settings.MaxAttempts)
        {
            return AutoStatus.Exhausted;
        }

        if (pool.Rank(bodySite, ownerId, Excluded(history)).Count > 0)
        {
            return AutoStatus.None;
        }

        return history.Count == 0 ? AutoStatus.NoCandidate : AutoStatus.Exhausted;
    }

    // Nobody to propose to (no candidate at all, the list used up, or the attempts used up): every moderator of the group who can act is told once. The
    // person who has just closed a task is not told again about their own act. (A moderator of the group sees every published case of it; the case may
    // still be unsaved here, on the first publication, so visibility is not read from the database.)
    private static async Task<Plan> UnassignedAsync(IAppDbContext db, UserManager<User> users, Case @case, Guid? closedBy, DateTimeOffset now, CancellationToken ct)
    {
        var moderators = (await TaskRules.ModeratorsAsync(db, @case.GroupId, ct)).Where(m => m != closedBy).ToList();
        var recipients = moderators.Count == 0
            ? []
            : await users.Users.Where(User.CanActWhere).Where(u => moderators.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
        return new Plan(null, recipients.Select(r => Notification.TaskEvent(Guid.CreateVersion7(now), NotificationKind.TaskUnassigned, r, null, @case.Id, now)).ToList());
    }

    // The tasks that passed their deadline, oldest deadline first (at most `take`). A task without a deadline (a moderator's proposal) never lapses.
    public static Task<List<Guid>> DueAsync(IAppDbContext db, DateTimeOffset now, int take, CancellationToken ct) =>
        db.TaskAssignments.AsNoTracking()
            .Where(t => t.State == TaskState.Proposed && t.DeadlineOn != null && t.DeadlineOn < now)
            .OrderBy(t => t.DeadlineOn).ThenBy(t => t.Id)
            .Select(t => t.Id)
            .Take(take)
            .ToListAsync(ct);

    // Expires one proposal past its deadline and moves on, all in the caller's unit of work (one save: the state change, the bell rows and the next
    // proposal stand or fall together). False when there is nothing to do any more (the task is gone, was accepted, declined or cancelled meanwhile,
    // or is not due): a second run, or a run after a crash, does nothing twice. The version token and the unique open-task index are the last guards
    // when something changes the task between the read and the save. A failure while moving on is not swallowed here: the caller does not save and
    // the next run tries again.
    public static async Task<bool> ExpireAsync(IAppDbContext db, UserManager<User> users, TaskMailer mailer, Guid taskId, DateTimeOffset now, CancellationToken ct)
    {
        var task = await db.TaskAssignments.SingleOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null || task.State != TaskState.Proposed || task.DeadlineOn is not { } deadline || deadline >= now)
        {
            return false;
        }

        var found = await db.Cases
            .Where(c => c.Id == task.CaseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { Case = c, Group = g })
            .Join(db.Communities, x => x.Group.CommunityId, m => m.Id, (x, m) => new { x.Case, x.Group, Community = m })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return false;
        }

        if (task.Apply(TaskAction.Expire, null, null, now).IsFailure)
        {
            return false;
        }

        await TaskNotifications.OnGivenBackAsync(db, users, mailer, found.Case, task, NotificationKind.TaskExpired, null, now, ct);
        if (Continues(task))
        {
            await RunAsync(db, users, mailer, found.Case, EffectiveTaskSettings.Of(found.Group, found.Community), task, now, ct);
        }

        return true;
    }
}
