using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.TaskAssignments;

// One consultant of a group as the ranking sees them: the default body-site filter of the profile (empty: a generalist), the open review tasks
// (Proposed or Accepted, in any group: the workload) and when they last got a review task (round robin; null: never).
// ModeratorOnly: a moderator of the group who is no consultant (loaded only for the assign dialog; the automatic assignment never proposes to them).
internal sealed record PoolMember(Guid UserId, string[] Filter, int OpenTasks, DateTimeOffset? LastAssignedOn, bool ModeratorOnly = false);

// How a person stands to one case in the candidate list: the match class (order of the ranking: Specialist, Generalist; then the people the
// automatic assignment never picks: Other = a consultant whose filter does not match, Moderator = a moderator who is no consultant).
internal enum PoolMatch { Specialist, Generalist, Other, Moderator }

// Why a person is not proposed: the case's owner, the assignee of the case's open review task, or someone who declined, returned or let an earlier
// task of this case expire.
internal enum PoolExclusion { Owner, OpenTask, GaveBack }

internal sealed record PoolRow(PoolMember Member, PoolMatch Match, PoolExclusion? Excluded);

// TASK1b ranking rule table (the TASK1b report (project archive)). The people the server may propose a case of a group to: effective members who are
// consultants in this group (Consultants: membership flag, profile opt-in, not banned) and can act. Loaded once per group in three reads
// whatever the number of people (the consultants, their profiles, their workload); the ranking of one case is then done in memory, so a list
// of many cases (the group's task desk) ranks them all on one load. Expertise is the profile's default body-site filter and nothing else (not the
// per-group notification filter): the matcher is the notification one (BodySiteFilter.Passes: the case's code equals a code or lies below it).
internal sealed class CandidatePool(IReadOnlyList<PoolMember> members)
{
    public int Count => members.Count;

    // moderators (the assign dialog's list only): the group's moderators; those who are no consultant join the pool as ModeratorOnly (the ranking never
    // picks them, so the automatic assignment does not pass them).
    public static async Task<CandidatePool> LoadAsync(IAppDbContext db, UserManager<User> users, Guid groupId, CancellationToken ct, IReadOnlyCollection<Guid>? moderators = null)
    {
        var consultants = Consultants.Of(db, groupId);
        var ids = await users.Users.Where(User.CanActWhere)
            .Where(u => consultants.Contains(u.Id))
            .Select(u => u.Id)
            .ToListAsync(ct);
        var moderatorOnly = new List<Guid>();
        if (moderators is { Count: > 0 })
        {
            moderatorOnly = await users.Users.Where(User.CanActWhere)
                .Where(u => moderators.Contains(u.Id) && !ids.Contains(u.Id))
                .Select(u => u.Id)
                .ToListAsync(ct);
        }

        if (ids.Count == 0 && moderatorOnly.Count == 0)
        {
            return new CandidatePool([]);
        }

        var everyone = ids.Concat(moderatorOnly).ToList();

        // The whole JSON object is read and the list taken from it (as for the notification filter): a list projected out of a profile that stores an
        // explicit null does not read on Postgres.
        var profiles = (await db.UserProfiles.AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .Select(p => new { p.Id, p.Data })
                .ToListAsync(ct))
            .ToDictionary(p => p.Id, p => p.Data.NotificationBodySites ?? []);
        var load = (await db.TaskAssignments.AsNoTracking()
                .Where(t => everyone.Contains(t.AssigneeId) && t.Type == TaskType.DiagnosticReview)
                .GroupBy(t => t.AssigneeId)
                .Select(g => new { Id = g.Key, Open = g.Count(t => t.State == TaskState.Proposed || t.State == TaskState.Accepted), Last = g.Max(t => t.CreatedOn) })
                .ToListAsync(ct))
            .ToDictionary(g => g.Id);
        return new CandidatePool(everyone.Select(id => new PoolMember(
            id,
            profiles.GetValueOrDefault(id) ?? [],
            load.TryGetValue(id, out var l) ? l.Open : 0,
            load.TryGetValue(id, out var seen) ? seen.Last : null,
            moderatorOnly.Contains(id))).ToList());
    }

    // Everybody of the pool for one case with the match class and, where there is one, the reason they are not proposed. Not excluded first, then the
    // class, then fewest open tasks, then least recently given a review (never first), then the user id (a stable order). A person with a filter
    // that does not match the case is Other; a person with no filter is a Generalist and comes after the matching specialists; a case without a body
    // site (or with one that is no topography code) matches nobody's filter, so only generalists are candidates for it. The owner is first of the reasons.
    public IReadOnlyList<PoolRow> Describe(string? caseBodySite, Guid ownerId, Guid? openAssignee, IReadOnlySet<Guid> gaveBack) =>
        members
            .Select(m => new PoolRow(
                m,
                m.ModeratorOnly ? PoolMatch.Moderator : m.Filter.Length == 0 ? PoolMatch.Generalist : BodySiteFilter.Passes(m.Filter, caseBodySite) ? PoolMatch.Specialist : PoolMatch.Other,
                m.UserId == ownerId ? PoolExclusion.Owner
                    : m.UserId == openAssignee ? PoolExclusion.OpenTask
                    : gaveBack.Contains(m.UserId) ? PoolExclusion.GaveBack : null))
            .OrderBy(r => r.Excluded is not null)
            .ThenBy(r => r.Match)
            .ThenBy(r => r.Member.OpenTasks)
            .ThenBy(r => r.Member.LastAssignedOn ?? DateTimeOffset.MinValue)
            .ThenBy(r => r.Member.UserId)
            .ToList();

    // The candidates of the automatic assignment for one case, best first: the people Describe leaves not excluded and matching or generalist.
    // `excluded` holds the people who have or had a task of this case and gave it back, let it expire or have it open.
    public IReadOnlyList<Guid> Rank(string? caseBodySite, Guid ownerId, IReadOnlySet<Guid> excluded) =>
        Describe(caseBodySite, ownerId, null, excluded)
            .Where(r => r.Excluded is null && r.Match is PoolMatch.Specialist or PoolMatch.Generalist)
            .Select(r => r.Member.UserId)
            .ToList();
}
