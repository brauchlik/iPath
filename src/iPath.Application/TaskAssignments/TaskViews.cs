using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

// A task as the people who work with it see it (the assignee, the assigner, the group's moderators): ids, names, the state, the note and the
// reason. Actions: what the caller may do with it now. The case page shows the shorter CaseTaskDto.
public sealed record TaskDto(
    Guid Id,
    Guid CaseId,
    TaskType Type,
    TaskMode Mode,
    TaskState State,
    PersonDto Assignee,
    PersonDto? Assigner,
    string? Note,
    string? Reason,
    DateTimeOffset? Deadline,
    int Attempt,
    DateTimeOffset CreatedOn,
    DateTimeOffset? AcceptedOn,
    DateTimeOffset? ClosedOn,
    IReadOnlyList<TaskAction> Actions);

// The case of a task row. Title, body site, group name and owner only while the caller sees the case now (a closed task of a case the person
// left names nothing); the ids stay.
public sealed record TaskCaseDto(Guid CaseId, Guid GroupId, string? Title, string? BodySiteCode, string? GroupName, PersonDto? Owner, DateTimeOffset? PublishedOn);

// One row of a list. Task is null for a case that has none (the group's "unassigned" list); LastState and Attempts then say what happened before
// (the last closed review task and how many there were). AutoStatus (the group's task desk only; TASK1b): what the automatic assignment says about the
// case: Waiting (the server proposed it and waits for the assignee), Exhausted (attempts or candidates used up), NoCandidate (nobody to propose to), else None.
public sealed record TaskRowDto(TaskDto? Task, TaskCaseDto Case, TaskState? LastState = null, int Attempts = 0, AutoStatus AutoStatus = AutoStatus.None);

public sealed record TaskCountsDto(int Waiting, int InProgress, int Done);

// The state on the case page, for everyone who sees the case: who has which open task and in which state; no note, no reason, no comment.
// MyActions: what the caller may do with it (the assignee's actions, Cancel for a moderator).
public sealed record CaseTaskDto(Guid Id, TaskType Type, TaskMode Mode, TaskState State, PersonDto Assignee, int Attempt, DateTimeOffset CreatedOn, DateTimeOffset? Deadline, IReadOnlyList<TaskAction> MyActions);

// What the caller may start on this case now: a moderator assigns or proposes (Assign), a consultant takes it (Take), the owner asks for the follow-up
// (RequestFollowUp). Each is false while the case is not published or an open task of that type exists.
public sealed record CaseTaskRightsDto(bool Assign, bool Take, bool RequestFollowUp);

public sealed record CaseTasksDto(IReadOnlyList<CaseTaskDto> Open, CaseTaskRightsDto Can);

internal static class TaskViews
{
    public static TaskDto Dto(TaskAssignment t, Dictionary<Guid, PersonDto> people, IReadOnlyList<TaskAction> actions) => new(
        t.Id,
        t.CaseId,
        t.Type,
        t.Mode,
        t.State,
        People.Of(people, t.AssigneeId),
        t.AssignerId is { } assigner ? People.Of(people, assigner) : null,
        t.Note,
        t.Reason,
        t.DeadlineOn,
        t.Attempt,
        t.CreatedOn,
        t.AcceptedOn,
        t.ClosedOn,
        actions);

    public static async Task<Dictionary<Guid, PersonDto>> PeopleAsync(UserManager<User> users, IAppDbContext db, IEnumerable<TaskAssignment> tasks, IEnumerable<Guid> more, CancellationToken ct)
    {
        var ids = tasks.SelectMany(t => new Guid?[] { t.AssigneeId, t.AssignerId }).Where(i => i is not null).Select(i => i!.Value).Concat(more).Distinct().ToList();
        return await People.LoadAsync(users, db, ids, ct);
    }

    // The task state of one case, for the case page (not for the phone's sync). Nothing is read for a case that is not published.
    public static async Task<CaseTasksDto> OfCaseAsync(IAppDbContext db, UserManager<User> users, Actor actor, Case @case, EffectiveTaskSettings settings, bool inGroup, CancellationToken ct)
    {
        if (@case.State != CaseState.Published)
        {
            return new CaseTasksDto([], new CaseTaskRightsDto(false, false, false));
        }

        var manages = await TaskRules.ManagesAsync(db, actor, @case.GroupId, ct);
        var open = await db.TaskAssignments.AsNoTracking()
            .Where(t => t.CaseId == @case.Id && (t.State == TaskState.Proposed || t.State == TaskState.Accepted))
            .OrderBy(t => t.CreatedOn).ThenBy(t => t.Id)
            .ToListAsync(ct);
        var people = await PeopleAsync(users, db, open, [], ct);
        var mayAct = open.Any(t => t.AssigneeId == actor.UserId) && await TaskRules.MayActAsync(db, actor.UserId, @case, ct);
        var items = open.Select(t => new CaseTaskDto(t.Id, t.Type, t.Mode, t.State, People.Of(people, t.AssigneeId), t.Attempt, t.CreatedOn, t.DeadlineOn, TaskRules.ActionsFor(t, actor.UserId, mayAct, manages))).ToList();

        var reviewOpen = open.Any(t => t.Type == TaskType.DiagnosticReview);
        var followUpOpen = open.Any(t => t.Type == TaskType.FollowUp);
        var assign = manages && (!reviewOpen || !followUpOpen);
        var take = inGroup && !reviewOpen && TaskSettings.AllowsSelfService(settings.Strategy) && @case.OwnerId != actor.UserId
            && await Consultants.IsAsync(db, actor.UserId, @case.GroupId, ct)
            && !await TaskRules.GaveBackAsync(db, @case.Id, actor.UserId, ct);
        var followUp = inGroup && !followUpOpen && @case.OwnerId == actor.UserId && await EffectiveMembers.GroupIdsOf(db, actor.UserId).ContainsAsync(@case.GroupId, ct);
        return new CaseTasksDto(items, new CaseTaskRightsDto(assign, take, followUp));
    }
}
