using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

// "Available as consultant in this group": the one definition, also behind the FinalAssessment comment right (CommentTypes). The person's
// own membership row of this group carries the Consultant flag (a person who is an effective member through the community only, with no
// row, is not a consultant: the flag lives on the row), the profile's opt-in is on, and the person is still an effective member (not
// banned in the group or its community). A person who cannot act is excluded by the callers (the account, not the group).
public static class Consultants
{
    public static Task<bool> IsAsync(IAppDbContext db, Guid userId, Guid groupId, CancellationToken ct) =>
        Of(db, groupId).AnyAsync(id => id == userId, ct);

    public static IQueryable<Guid> Of(IAppDbContext db, Guid groupId) =>
        db.GroupMembers
            .Where(m => m.GroupId == groupId && m.Consultant && m.Role != GroupRole.Banned)
            .Where(m => db.UserProfiles.Any(p => p.Id == m.UserId && p.Data.IsConsultant))
            .Where(m => EffectiveMembers.Pairs(db).Any(p => p.GroupId == groupId && p.UserId == m.UserId))
            .Select(m => m.UserId);
}

// The group's effective task settings: the group's own value, else the community's, else the default.
public sealed record EffectiveTaskSettings(AssignmentStrategy Strategy, int TimeoutHours, int MaxAttempts)
{
    public static EffectiveTaskSettings Of(Group group, iPath.Domain.Communities.Community community) => new(
        TaskSettings.Strategy(group.TaskStrategy, community.TaskStrategy),
        TaskSettings.TimeoutHours(group.TaskTimeoutHours, community.TaskTimeoutHours),
        TaskSettings.MaxAttempts(group.TaskMaxAttempts, community.TaskMaxAttempts));
}

// The case, its group and the caller's standing, read once for a task command.
internal sealed record TaskScene(Actor Actor, Case Case, Group Group, EffectiveTaskSettings Settings, bool Manages);

internal static class TaskRules
{
    // The people who may be told something about a case: the account can act and sees the case now (the N1a rule for every recipient).
    // Never the actor: the caller removes the actor first.
    public static async Task<bool> MayBeToldAsync(IAppDbContext db, UserManager<User> users, Case @case, Guid userId, CancellationToken ct)
    {
        if (!await users.Users.Where(User.CanActWhere).AnyAsync(u => u.Id == userId, ct))
        {
            return false;
        }

        var admin = await db.UserRoles.AnyAsync(r => r.UserId == userId && db.Roles.Any(role => role.Id == r.RoleId && role.Name == Roles.Admin), ct);
        return await ContentAccess.VisibleCases(db, new Actor(userId, admin, false, null)).AnyAsync(c => c.Id == @case.Id, ct);
    }

    // The group's assigned moderators who are still effective members (EffectiveMembers.ModeratorRows).
    public static Task<List<Guid>> ModeratorsAsync(IAppDbContext db, Guid groupId, CancellationToken ct) =>
        EffectiveMembers.ModeratorRows(db).Where(m => m.GroupId == groupId).Select(m => m.UserId).Distinct().ToListAsync(ct);

    // Whether a moderator of the group, or a system admin, is who the caller is: ManageTasks (Authorizer.AuthorizeGroupAsync) says so too;
    // this is the same rule as a query for lists and flags, without the 403.
    public static async Task<bool> ManagesAsync(IAppDbContext db, Actor actor, Guid groupId, CancellationToken ct) =>
        actor.IsSystemAdmin || await EffectiveMembers.ModeratedGroupIdsOf(db, actor.UserId).ContainsAsync(groupId, ct);

    // Acting rights of an assignee: still an effective member of the case's group and the case is still published. (That the account can act is
    // the authorizer's.) A person who left, was removed or banned keeps the row and loses these.
    public static async Task<bool> MayActAsync(IAppDbContext db, Guid userId, Case @case, CancellationToken ct) =>
        @case.State == CaseState.Published && await EffectiveMembers.GroupIdsOf(db, userId).ContainsAsync(@case.GroupId, ct);

    // The same rule as a query: the tasks of this person that they may still act on.
    public static IQueryable<TaskAssignment> ActionableOf(IAppDbContext db, Guid userId)
    {
        var groups = EffectiveMembers.GroupIdsOf(db, userId);
        return db.TaskAssignments.Where(t => t.AssigneeId == userId
            && db.Cases.Any(c => c.Id == t.CaseId && c.State == CaseState.Published && groups.Contains(c.GroupId)));
    }

    // May this person be the assignee of a task of this type on this case (a manual proposal or a direct assignment)? They can act, are an
    // effective member of the group (so neither banned nor outside), and:
    //   DiagnosticReview: not the case's owner, and available as consultant in the group or a moderator of it (both may write the final assessment);
    //   FollowUp: the case's owner (the one who writes follow-ups).
    public static async Task<bool> IsEligibleAssigneeAsync(IAppDbContext db, UserManager<User> users, Case @case, TaskType type, Guid userId, CancellationToken ct)
    {
        if (!await users.Users.Where(User.CanActWhere).AnyAsync(u => u.Id == userId, ct)
            || !await EffectiveMembers.GroupIdsOf(db, userId).ContainsAsync(@case.GroupId, ct))
        {
            return false;
        }

        if (type == TaskType.FollowUp)
        {
            return @case.OwnerId == userId;
        }

        return @case.OwnerId != userId
            && (await Consultants.IsAsync(db, userId, @case.GroupId, ct) || await EffectiveMembers.ModeratedGroupIdsOf(db, userId).ContainsAsync(@case.GroupId, ct));
    }

    // The one exclusion rule of a case's review: a person who declined, returned or let an earlier review task of this case expire is not asked (or
    // offered "Take this case") again; a moderator can still assign them by hand.
    private static readonly TaskState[] GaveBackStates = [TaskState.Declined, TaskState.Returned, TaskState.Expired];

    public static bool GaveBack(TaskState state) => GaveBackStates.Contains(state);

    public static Task<bool> GaveBackAsync(IAppDbContext db, Guid caseId, Guid userId, CancellationToken ct) =>
        db.TaskAssignments.AnyAsync(t => t.CaseId == caseId && t.Type == TaskType.DiagnosticReview && t.AssigneeId == userId
            && GaveBackStates.Contains(t.State), ct);

    public static Task<bool> HasOpenAsync(IAppDbContext db, Guid caseId, TaskType type, CancellationToken ct) =>
        db.TaskAssignments.AnyAsync(t => t.CaseId == caseId && t.Type == type && (t.State == TaskState.Proposed || t.State == TaskState.Accepted), ct);

    // The case the caller sees (VisibleCases), its group and the effective settings; null when the caller does not see it.
    public static async Task<TaskScene?> SceneAsync(IAppDbContext db, IAuthorizer authorizer, Actor actor, Guid caseId, CancellationToken ct)
    {
        var found = await ContentAccess.VisibleCases(db, actor)
            .AsNoTracking()
            .Where(c => c.Id == caseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { Case = c, Group = g })
            .Join(db.Communities, x => x.Group.CommunityId, m => m.Id, (x, m) => new { x.Case, x.Group, Community = m })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return null;
        }

        var manages = (await authorizer.AuthorizeGroupAsync(Permission.ManageTasks, found.Group, ct)).IsSuccess;
        return new TaskScene(actor, found.Case, found.Group, EffectiveTaskSettings.Of(found.Group, found.Community), manages);
    }

    public static Result<TaskType, Error> ParseType(string? type)
    {
        foreach (var candidate in Enum.GetValues<TaskType>())
        {
            if (string.Equals(candidate.ToString(), type?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return TaskErrors.TypeInvalid;
    }

    // The actions of a task the caller may take now: the assignee's four while their acting rights hold, and Cancel for a manager. A closed task has none.
    public static IReadOnlyList<TaskAction> ActionsFor(TaskAssignment task, Guid callerId, bool mayAct, bool manages)
    {
        var allowed = TaskTransitions.Allowed(task.State);
        return allowed.Where(a => a switch
        {
            TaskAction.Cancel => manages,
            TaskAction.Expire => false,
            _ => task.AssigneeId == callerId && mayAct,
        }).ToList();
    }
}
