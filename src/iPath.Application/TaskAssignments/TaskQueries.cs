using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

public sealed record MyTasksDto(PagedResult<TaskRowDto> Page, TaskCountsDto Counts);

internal static class TaskLists
{
    public const int MaxPageSize = 100;

    public static bool ValidPage(int page, int pageSize) => page >= 1 && pageSize is >= 1 and <= MaxPageSize;

    // The case of each row: named only while the caller may view the case now (the notification list's rule); the ids stay.
    public static async Task<Dictionary<Guid, TaskCaseDto>> CasesAsync(IAppDbContext db, UserManager<User> users, Actor actor, IReadOnlyCollection<Guid> caseIds, CancellationToken ct)
    {
        var all = await db.Cases.AsNoTracking()
            .Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.GroupId, c.OwnerId, c.PublishedOn, c.Title, c.BodySiteCode })
            .ToListAsync(ct);
        var viewable = await ContentAccess.ViewableCases(db, actor).Where(c => caseIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
        var groupIds = all.Select(c => c.GroupId).Distinct().ToList();
        var groups = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var owners = await People.LoadAsync(users, db, all.Select(c => c.OwnerId).Distinct().ToList(), ct);
        return all.ToDictionary(c => c.Id, c => viewable.Contains(c.Id)
            ? new TaskCaseDto(c.Id, c.GroupId, c.Title, c.BodySiteCode, groups.GetValueOrDefault(c.GroupId), People.Of(owners, c.OwnerId), c.PublishedOn)
            : new TaskCaseDto(c.Id, c.GroupId, null, null, null, null, null));
    }
}

// My tasks (Tab: waiting = proposed to me, inProgress = accepted by me, done = my closed ones), newest first, paged. The first two list only tasks
// the person may still act on (an effective member, the case published); done lists every closed task of theirs. Counts: the three tabs.
public sealed record GetMyTasks(string? Tab, int Page = 1, int PageSize = 25) : IQuery<Result<MyTasksDto, Error>>;

public static class GetMyTasksHandler
{
    public static async Task<Result<MyTasksDto, Error>> Handle(
        GetMyTasks query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!TaskLists.ValidPage(query.Page, query.PageSize))
        {
            return ListErrors.InvalidPage;
        }

        var tab = (query.Tab ?? "waiting").Trim().ToLowerInvariant();
        if (tab is not ("waiting" or "inprogress" or "done"))
        {
            return TaskErrors.ViewInvalid;
        }

        var me = actor.Value.UserId;
        var actionable = TaskRules.ActionableOf(db, me).AsNoTracking();
        var waiting = actionable.Where(t => t.State == TaskState.Proposed);
        var inProgress = actionable.Where(t => t.State == TaskState.Accepted);
        var done = db.TaskAssignments.AsNoTracking().Where(t => t.AssigneeId == me && t.State != TaskState.Proposed && t.State != TaskState.Accepted);
        var counts = new TaskCountsDto(await waiting.CountAsync(ct), await inProgress.CountAsync(ct), await done.CountAsync(ct));

        var source = tab switch
        {
            "waiting" => waiting.OrderByDescending(t => t.CreatedOn).ThenBy(t => t.Id),
            "inprogress" => inProgress.OrderByDescending(t => t.CreatedOn).ThenBy(t => t.Id),
            _ => done.OrderByDescending(t => t.ClosedOn).ThenBy(t => t.Id),
        };
        var total = tab switch { "waiting" => counts.Waiting, "inprogress" => counts.InProgress, _ => counts.Done };
        var tasks = await source.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
        var people = await TaskViews.PeopleAsync(users, db, tasks, [], ct);
        var cases = await TaskLists.CasesAsync(db, users, actor.Value, tasks.Select(t => t.CaseId).Distinct().ToList(), ct);
        var rows = tasks.Select(t => new TaskRowDto(
            TaskViews.Dto(t, people, TaskRules.ActionsFor(t, me, tab != "done", false)),
            cases[t.CaseId])).ToList();
        return new MyTasksDto(new PagedResult<TaskRowDto>(rows, query.Page, query.PageSize, total), counts);
    }
}

// The number of tasks waiting for me (proposed to me, still mine to act on), for the bell menu's badge. A cheap count; the bell's own events
// (kind TaskProposed) are the cue to ask again.
public sealed record GetWaitingTaskCount : IQuery<Result<WaitingTasksDto, Error>>;

public sealed record WaitingTasksDto(int Waiting);

public static class GetWaitingTaskCountHandler
{
    public static async Task<Result<WaitingTasksDto, Error>> Handle(GetWaitingTaskCount query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return new WaitingTasksDto(await TaskRules.ActionableOf(db, actor.Value.UserId).CountAsync(t => t.State == TaskState.Proposed, ct));
    }
}

// The group's task desk for its moderators (and system admins). View: open (proposed or accepted), unassigned (published cases with no open and
// no completed review task: nobody has them), history (closed tasks, newest first). A group the caller does not see: 404; a member: 403.
public sealed record GetGroupTasks(Guid GroupId, string? View, int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<TaskRowDto>, Error>>;

public static class GetGroupTasksHandler
{
    public static async Task<Result<PagedResult<TaskRowDto>, Error>> Handle(
        GetGroupTasks query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).AsNoTracking().SingleOrDefaultAsync(g => g.Id == query.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.ManageTasks, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        if (!TaskLists.ValidPage(query.Page, query.PageSize))
        {
            return ListErrors.InvalidPage;
        }

        var view = (query.View ?? "open").Trim().ToLowerInvariant();
        if (view is not ("open" or "unassigned" or "history"))
        {
            return TaskErrors.ViewInvalid;
        }

        var me = actor.Value.UserId;
        var community = await db.Communities.AsNoTracking().SingleAsync(m => m.Id == group.CommunityId, ct);
        var settings = EffectiveTaskSettings.Of(group, community);
        var inGroup = db.TaskAssignments.AsNoTracking().Where(t => db.Cases.Any(c => c.Id == t.CaseId && c.GroupId == group.Id));
        var skip = (query.Page - 1) * query.PageSize;
        if (view == "unassigned")
        {
            var unassigned = db.Cases.AsNoTracking()
                .Where(c => c.GroupId == group.Id && c.State == CaseState.Published
                    && !db.TaskAssignments.Any(t => t.CaseId == c.Id && t.Type == TaskType.DiagnosticReview
                        && (t.State == TaskState.Proposed || t.State == TaskState.Accepted || t.State == TaskState.Completed)));
            var count = await unassigned.CountAsync(ct);
            var paged = await unassigned.OrderBy(c => c.PublishedOn).ThenBy(c => c.Id).Skip(skip).Take(query.PageSize)
                .Select(c => new { c.Id, c.OwnerId, c.BodySiteCode })
                .ToListAsync(ct);
            var page = paged.Select(c => c.Id).ToList();
            var cases = await TaskLists.CasesAsync(db, users, actor.Value, page, ct);
            var past = await db.TaskAssignments.AsNoTracking()
                .Where(t => page.Contains(t.CaseId) && t.Type == TaskType.DiagnosticReview)
                .Select(t => new { t.CaseId, t.AssigneeId, t.State, t.Attempt, t.ClosedOn })
                .ToListAsync(ct);
            // The group's consultants are read once for the whole page, and only where the automatic assignment is on.
            var pool = settings.Strategy == AssignmentStrategy.AutoAssign && paged.Count > 0 ? await CandidatePool.LoadAsync(db, users, group.Id, ct) : null;
            var rows = paged.Select(c =>
            {
                var mine = past.Where(t => t.CaseId == c.Id).ToList();
                var closed = mine.OrderByDescending(t => t.ClosedOn).ToList();
                var earlier = mine.Select(t => new AutoAssignment.Earlier(t.AssigneeId, t.State, t.Attempt)).ToList();
                var auto = pool is null ? AutoStatus.None : AutoAssignment.StatusOf(settings, pool, c.BodySiteCode, c.OwnerId, earlier);
                return new TaskRowDto(null, cases[c.Id], closed.Count > 0 ? closed[0].State : null, closed.Count, auto);
            }).ToList();
            return new PagedResult<TaskRowDto>(rows, query.Page, query.PageSize, count);
        }

        var source = view == "open"
            ? inGroup.Where(t => t.State == TaskState.Proposed || t.State == TaskState.Accepted)
            : inGroup.Where(t => t.State != TaskState.Proposed && t.State != TaskState.Accepted);
        var total = await source.CountAsync(ct);
        var ordered = view == "open"
            ? source.OrderByDescending(t => t.CreatedOn).ThenBy(t => t.Id)
            : source.OrderByDescending(t => t.ClosedOn).ThenBy(t => t.Id);
        var tasks = await ordered.Skip(skip).Take(query.PageSize).ToListAsync(ct);
        var people = await TaskViews.PeopleAsync(users, db, tasks, [], ct);
        var caseInfo = await TaskLists.CasesAsync(db, users, actor.Value, tasks.Select(t => t.CaseId).Distinct().ToList(), ct);
        var items = tasks.Select(t => new TaskRowDto(
            TaskViews.Dto(t, people, TaskRules.ActionsFor(t, me, true, true)),
            caseInfo[t.CaseId],
            AutoStatus: t is { State: TaskState.Proposed, Mode: TaskMode.Auto } ? AutoStatus.Waiting : AutoStatus.None)).ToList();
        return new PagedResult<TaskRowDto>(items, query.Page, query.PageSize, total);
    }
}

// One row of the assign dialog's list. Match: specialist (the profile's body-site filter holds the case's site or one above it), generalist (no
// filter), other (a consultant whose filter does not match the case: the automatic assignment skips them, a moderator may still pick them),
// moderator (a moderator who is no consultant). OpenReviewTasks and LastGivenOn are the ranking's workload and round-robin values. Excluded: null, or why
// the person is not proposed: owner, openTask (the assignee of the case's open review task), declined (declined, returned or let an earlier task of
// this case expire; a moderator may still assign them). IsModerator: also a moderator of the group.
public sealed record TaskCandidateDto(
    Guid UserId,
    string Name,
    string? Organisation,
    string Match,
    int OpenReviewTasks,
    DateTimeOffset? LastGivenOn,
    string? Excluded,
    bool IsModerator);

public sealed record TaskCandidatesDto(IReadOnlyList<TaskCandidateDto> Candidates);

// The people a moderator can give a review of this case to, in the order of the automatic assignment (CandidatePool.Describe, the code the ranking
// itself uses): not excluded first (specialists, generalists, others, moderators), then the excluded ones with their reason. A manager of the case's
// group and the system admin; 404 for someone who does not see the case, 403 for a member.
public sealed record GetTaskCandidates(Guid CaseId) : IQuery<Result<TaskCandidatesDto, Error>>;

public static class GetTaskCandidatesHandler
{
    public static async Task<Result<TaskCandidatesDto, Error>> Handle(
        GetTaskCandidates query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var scene = await TaskRules.SceneAsync(db, authorizer, actor.Value, query.CaseId, ct);
        if (scene is null)
        {
            return CaseErrors.NotFound;
        }

        if (!scene.Manages)
        {
            return AccessRules.Forbidden;
        }

        if (scene.Case.State != CaseState.Published)
        {
            return TaskErrors.CaseNotPublished;
        }

        var moderators = await TaskRules.ModeratorsAsync(db, scene.Case.GroupId, ct);
        var pool = await CandidatePool.LoadAsync(db, users, scene.Case.GroupId, ct, moderators);
        var tasks = await db.TaskAssignments.AsNoTracking()
            .Where(t => t.CaseId == scene.Case.Id && t.Type == TaskType.DiagnosticReview)
            .Select(t => new { t.AssigneeId, t.State })
            .ToListAsync(ct);
        var openAssignee = tasks.Where(t => TaskTransitions.IsOpen(t.State)).Select(t => (Guid?)t.AssigneeId).FirstOrDefault();
        var gaveBack = tasks.Where(t => TaskRules.GaveBack(t.State)).Select(t => t.AssigneeId).ToHashSet();
        var rows = pool.Describe(scene.Case.BodySiteCode, scene.Case.OwnerId, openAssignee, gaveBack);

        var ids = rows.Select(r => r.Member.UserId).ToList();
        var accounts = await People.LoadAsync(users, db, ids, ct);
        var profiles = await db.UserProfiles.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Data.FirstName, p.Data.FamilyName, p.Data.Organisation })
            .ToDictionaryAsync(p => p.Id, ct);
        var items = rows.Select(r =>
        {
            var profile = profiles.GetValueOrDefault(r.Member.UserId);
            var full = string.Join(' ', new[] { profile?.FirstName, profile?.FamilyName }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));
            return new TaskCandidateDto(
                r.Member.UserId,
                full.Length > 0 ? full : People.Of(accounts, r.Member.UserId).UserName ?? string.Empty,
                profile?.Organisation,
                r.Match switch { PoolMatch.Specialist => "specialist", PoolMatch.Generalist => "generalist", PoolMatch.Other => "other", _ => "moderator" },
                r.Member.OpenTasks,
                r.Member.LastAssignedOn,
                r.Excluded switch { PoolExclusion.Owner => "owner", PoolExclusion.OpenTask => "openTask", PoolExclusion.GaveBack => "declined", _ => null },
                moderators.Contains(r.Member.UserId));
        }).ToList();
        return new TaskCandidatesDto(items);
    }
}
