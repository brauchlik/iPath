using System.Globalization;
using System.Text;
using iPath.Application.LegacyImport;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

// Groups: the legacy group ids to take; null takes "LegacyImport:Structure:Groups", and when that is empty every group
// with at least one case that is not deleted. The admin group 1 is never taken. DryRun: only the user import, as a dry
// run (no account written; its own audit entry as today); no group is read and nothing else is written (with Since, the
// selection is read from the legacy database first, for the users). Since (SINCE1, test
// imports only): the groups with activity on or after it and their users; a later run with an earlier date or none extends.
public sealed record LegacyStructureRequest(string StartedBy, IReadOnlyList<int>? Groups = null, bool DryRun = false, DateTimeOffset? Since = null);

public static class LegacyStructureReasons
{
    public const string NotFound = "NotFound";
    public const string HomeCommunityNotDecided = "HomeCommunityNotDecided";

    // An import of the group started from /dev is queued or running; the next structure run takes the group.
    public const string ImportRunning = "ImportRunning";

    // The group's run failed (the exception's type name only); the next structure run resumes it.
    public const string Failed = "Failed";
}

// SINCE1: what the date selected, in counts: groups and cases of the candidates (selected of total).
public sealed record LegacySinceCounts(string Date, int GroupsSelected, int GroupsTotal, int CasesSelected, int CasesTotal);

public sealed record LegacyStructureGroupSkip(int LegacyGroupId, string Reason);

// Extra: memberships of the rebuilt communities whose user is in none of the community's imported groups (counted only;
// this sprint removes nothing).
public sealed record LegacyCommunityRebuild(int Communities, int Added, int AlreadyMember, int AlreadyAdmin, int ExtraMembers, int ExtraAdmins, int KeptBanned = 0);

// Counts and legacy ids only, never a name: the report goes to the console, a file and (its counts) the audit entry.
public sealed record LegacyStructureReport(
    Guid RunId,
    string StartedBy,
    TimeSpan Duration,
    LegacyImportReport Users,
    int GroupsSelected,
    int GroupsFinished,
    int GroupsResumed,
    IReadOnlyList<LegacyStructureGroupSkip> GroupsSkipped,
    IReadOnlyDictionary<string, int> GroupRows,
    LegacyCommunityRebuild Communities,
    LegacySinceCounts? Since = null)
{
    // False when a group still waits for a later run (failed, or a /dev import was running).
    public bool Complete => GroupsSkipped.All(s => !s.Reason.StartsWith(LegacyStructureReasons.Failed, StringComparison.Ordinal) && s.Reason != LegacyStructureReasons.ImportRunning);

    public IReadOnlyDictionary<string, int> Counts()
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["Groups.Selected"] = GroupsSelected,
            ["Groups.Finished"] = GroupsFinished,
            ["Groups.Resumed"] = GroupsResumed,
            ["Communities.Rebuilt"] = Communities.Communities,
            ["CommunityMember.Added"] = Communities.Added,
            ["CommunityMember.AlreadyMember"] = Communities.AlreadyMember,
            ["CommunityMember.AlreadyAdmin"] = Communities.AlreadyAdmin,
            ["CommunityMember.ExtraMembers"] = Communities.ExtraMembers,
            ["CommunityMember.ExtraAdmins"] = Communities.ExtraAdmins,
        };
        foreach (var skip in GroupsSkipped.GroupBy(s => s.Reason))
        {
            counts[$"Groups.Skipped.{skip.Key}"] = skip.Count();
        }

        if (Since is { } since)
        {
            counts["Since.Groups.Selected"] = since.GroupsSelected;
            counts["Since.Groups.Total"] = since.GroupsTotal;
            counts["Since.Cases.Selected"] = since.CasesSelected;
            counts["Since.Cases.Total"] = since.CasesTotal;
        }

        foreach (var (key, value) in Users.Counts())
        {
            counts[$"Users.{key}"] = value;
        }

        foreach (var (key, value) in GroupRows)
        {
            counts[$"Rows.{key}"] = value;
        }

        return counts;
    }

    public string ToText()
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine(inv, $"Legacy structure import {RunId}: started by {StartedBy}, {Duration.TotalSeconds:F1} s");
        if (Since is { } since)
        {
            text.AppendLine(inv, $"Partial test import, since {since.Date} (the final import runs without --since): {since.GroupsSelected} of {since.GroupsTotal} groups, {since.CasesSelected} of {since.CasesTotal} cases, {Users.SourceRows - Users.SkippedTotal} of {Users.SourceRows - Users.SkippedTotal + Users.Skipped.GetValueOrDefault(LegacySkipReasons.OutsideSince)} users");
        }

        text.AppendLine().AppendLine("Users");
        foreach (var (key, value) in Users.Counts())
        {
            text.AppendLine(inv, $"  {key}: {value}");
        }

        text.AppendLine().AppendLine(inv, $"Groups: {GroupsSelected} selected, {GroupsFinished} finished (of which resumed: {GroupsResumed}), {GroupsSkipped.Count} skipped");
        foreach (var skip in GroupsSkipped)
        {
            text.AppendLine(inv, $"  legacy group {skip.LegacyGroupId}: {skip.Reason}");
        }

        text.AppendLine().AppendLine("Group rows (kind.outcome[.reason]: count, over the group runs of this import)");
        foreach (var (key, value) in GroupRows)
        {
            text.AppendLine(inv, $"  {key}: {value}");
        }

        text.AppendLine().AppendLine(inv, $"Community memberships ({Communities.Communities} home communities): {Communities.Added} added, {Communities.AlreadyMember} already member, {Communities.AlreadyAdmin} already admin");
        text.AppendLine(inv, $"  Extra (in none of the community's imported groups; not removed): {Communities.ExtraMembers} members, {Communities.ExtraAdmins} admins");
        return text.ToString();
    }
}

// I1, the structure mode of the legacy import, in one process: (a) the user import; (b) for every selected group the
// Communities, Group and Members phases of a group run (the code of the /dev import, LegacyGroupImport), which then ends
// as Done; (c) the community membership rebuild: every member of an imported group (its imported member rows; a moderator
// always has one) becomes a plain Member of the group's home community. The rebuild never changes or removes a row and
// never adds an Admin; secondary community links add nothing. Re-runnable: everything is keyed on legacy ids, and a group
// run interrupted half-way is resumed by the next structure run. Runs started here have no job and no starting user
// (Guid.Empty); the operator's name is in the user import's and this run's audit entries.
public sealed class LegacyStructureImport(
    AppDbContext db,
    LegacyUserImport users,
    LegacyContentSource source,
    LegacyImportOptions options,
    LegacyStructureSettings settings,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<LegacyStructureImport> logger)
{
    public const int BatchSize = 500;
    private const int MaxConflictRetries = 3;

    public async Task<LegacyStructureReport> RunAsync(LegacyStructureRequest request, CancellationToken ct, Action<string>? progress = null)
    {
        var started = time.GetTimestamp();
        var runId = Guid.CreateVersion7(time.GetUtcNow());
        logger.LogInformation("Legacy structure import {RunId} started", runId);

        progress?.Invoke(LegacyProgress.Reading);
        var candidates = (request.Groups ?? (settings.Groups.Count > 0 ? settings.Groups : await source.ReadGroupsWithCasesAsync(ct)))
            .Where(id => id != LegacyUserSource.AdminGroupId)
            .Distinct()
            .Order()
            .ToList();
        if (request.Since is not null)
        {
            progress?.Invoke(LegacyProgress.ReadingSince);
        }

        var selection = request.Since is { } since ? await source.ReadSinceSelectionAsync(since, candidates, ct) : null;
        var sinceCounts = selection is null
            ? null
            : new LegacySinceCounts(LegacySince.Format(selection.Since), selection.Groups.Count, candidates.Count, selection.CasesSelected, candidates.Sum(g => selection.CasesByGroup.GetValueOrDefault(g)));
        if (sinceCounts is not null)
        {
            logger.LogInformation(
                "Legacy structure import {RunId}: since {Since}, {Groups} of {GroupsTotal} groups, {Cases} of {CasesTotal} cases selected",
                runId,
                sinceCounts.Date,
                sinceCounts.GroupsSelected,
                sinceCounts.GroupsTotal,
                sinceCounts.CasesSelected,
                sinceCounts.CasesTotal);
        }

        progress?.Invoke(LegacyProgress.ReadingUsers);
        var userReport = await users.RunAsync(new LegacyImportRequest(request.DryRun, request.StartedBy, SinceUsers: selection?.Users), ct);
        if (request.DryRun)
        {
            return new LegacyStructureReport(runId, request.StartedBy, time.GetElapsedTime(started), userReport, 0, 0, 0, [], new SortedDictionary<string, int>(), new LegacyCommunityRebuild(0, 0, 0, 0, 0, 0), sinceCounts);
        }

        var selected = selection is null ? candidates : candidates.Where(selection.Groups.Contains).ToList();

        var skipped = new List<LegacyStructureGroupSkip>();
        var rows = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var finished = 0;
        var resumed = 0;
        var counter = new LegacyProgress.GroupCounter(selected.Count, "processed", progress);
        foreach (var legacyGroupId in selected)
        {
            var (run, wasResumed, skip) = await GroupAsync(legacyGroupId, ct);
            counter.Done();
            if (skip is not null)
            {
                skipped.Add(new LegacyStructureGroupSkip(legacyGroupId, skip));
                logger.LogWarning("Legacy structure import {RunId}: group {LegacyGroupId} skipped ({Reason})", runId, legacyGroupId, skip);
                continue;
            }

            finished++;
            resumed += wasResumed ? 1 : 0;
            foreach (var count in run!.Counts())
            {
                var key = count.Reason is null ? $"{count.Kind}.{count.Outcome}" : $"{count.Kind}.{count.Outcome}.{count.Reason}";
                rows[key] = rows.GetValueOrDefault(key) + count.Count;
            }
        }

        progress?.Invoke(LegacyProgress.RebuildingCommunities);
        var rebuild = await RebuildCommunitiesAsync(selected, ct);
        var report = new LegacyStructureReport(runId, request.StartedBy, time.GetElapsedTime(started), userReport, selected.Count, finished, resumed, skipped, rows, rebuild, sinceCounts);
        db.Record(new LegacyStructureImportRan(runId, request.StartedBy, report.Counts(), (long)report.Duration.TotalMilliseconds, time.GetUtcNow(), sinceCounts?.Date));
        await db.SaveChangesAsync(ct);
        logger.LogInformation(
            "Legacy structure import {RunId} ended: {Selected} groups selected, {Finished} finished, {Resumed} resumed, {Skipped} skipped; community memberships {Added} added, {Extra} extra",
            runId,
            selected.Count,
            finished,
            resumed,
            skipped.Count,
            rebuild.Added,
            rebuild.ExtraMembers + rebuild.ExtraAdmins);
        return report;
    }

    private async Task<(LegacyImportRun? Run, bool Resumed, string? Skip)> GroupAsync(int legacyGroupId, CancellationToken ct)
    {
        var group = await source.ReadGroupAsync(legacyGroupId, ct);
        if (group is null)
        {
            return (null, false, LegacyStructureReasons.NotFound);
        }

        if (LegacyHomeCommunity.Decide(legacyGroupId, group.CommunityIds, options).Kind == HomeCommunityKind.Undecided)
        {
            return (null, false, LegacyStructureReasons.HomeCommunityNotDecided);
        }

        var unfinished = db.LegacyImportRuns.Where(r => r.LegacyGroupId == legacyGroupId && r.FinishedOn == null);
        if (await unfinished.AnyAsync(r => db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Processing)), ct))
        {
            return (null, false, LegacyStructureReasons.ImportRunning);
        }

        // A structure run has no job; an unfinished one was interrupted and is completed now.
        var runId = await unfinished
            .Where(r => r.StartedBy == Guid.Empty && !db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id))
            .OrderBy(r => r.Id)
            .Select(r => (Guid?)r.Id)
            .FirstOrDefaultAsync(ct);
        var resumed = runId is not null;
        if (runId is null)
        {
            var now = time.GetUtcNow();
            var run = LegacyImportRun.Start(Guid.CreateVersion7(now), legacyGroupId, Guid.Empty, now);
            db.LegacyImportRuns.Add(run);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            runId = run.Id;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LegacyGroupImport>().RunStructureAsync(runId.Value, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Legacy structure import: the run of group {LegacyGroupId} failed ({ExceptionType})", legacyGroupId, ex.GetType().Name);
            return (null, resumed, $"{LegacyStructureReasons.Failed}:{ex.GetType().Name}");
        }

        return (await db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct), resumed, null);
    }

    private async Task<LegacyCommunityRebuild> RebuildCommunitiesAsync(List<int> selected, CancellationToken ct)
    {
        var legacyIds = selected.Select(id => (int?)id).ToList();
        var groups = await db.Groups.AsNoTracking()
            .Where(g => legacyIds.Contains(g.LegacyId))
            .Select(g => new { g.Id, g.CommunityId })
            .ToListAsync(ct);
        var total = new LegacyCommunityRebuild(0, 0, 0, 0, 0, 0);
        foreach (var community in groups.GroupBy(g => g.CommunityId).OrderBy(g => g.Key))
        {
            var groupIds = community.Select(g => g.Id).ToList();
            var wanted = (await db.GroupMembers.AsNoTracking()
                    .Where(m => groupIds.Contains(m.GroupId) && m.ImportedOn != null && m.Role != GroupRole.Banned)
                    .Select(m => m.UserId)
                    .Distinct()
                    .ToListAsync(ct))
                .Order()
                .ToList();
            var added = 0;
            foreach (var chunk in wanted.Chunk(BatchSize))
            {
                added += await AddMembersAsync(community.Key, chunk, ct);
            }

            var importedGroups = db.Groups.Where(g => g.CommunityId == community.Key && g.LegacyId != null).Select(g => g.Id);
            var inGroups = (await db.GroupMembers.AsNoTracking().Where(m => importedGroups.Contains(m.GroupId) && m.Role != GroupRole.Banned).Select(m => m.UserId)
                    .ToListAsync(ct))
                .ToHashSet();
            var memberships = await db.CommunityMemberships.AsNoTracking()
                .Where(m => m.CommunityId == community.Key)
                .Select(m => new { m.UserId, m.Role })
                .ToListAsync(ct);
            var wantedSet = wanted.ToHashSet();
            total = new LegacyCommunityRebuild(
                total.Communities + 1,
                total.Added + added,
                total.AlreadyMember + memberships.Count(m => wantedSet.Contains(m.UserId) && m.Role == CommunityRole.Member) - added,
                total.AlreadyAdmin + memberships.Count(m => wantedSet.Contains(m.UserId) && m.Role == CommunityRole.Admin),
                total.ExtraMembers + memberships.Count(m => !inGroups.Contains(m.UserId) && m.Role == CommunityRole.Member),
                total.ExtraAdmins + memberships.Count(m => !inGroups.Contains(m.UserId) && m.Role == CommunityRole.Admin),
                total.KeptBanned + memberships.Count(m => wantedSet.Contains(m.UserId) && m.Role == CommunityRole.Banned));
        }

        return total;
    }

    // One short transaction per chunk: whoever has any membership row (member or admin) keeps it as it is. A row added
    // by someone else meanwhile fails the unique index; the chunk is then read and written again.
    private async Task<int> AddMembersAsync(Guid communityId, Guid[] userIds, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                var existing = (await db.CommunityMemberships
                        .Where(m => m.CommunityId == communityId && userIds.Contains(m.UserId))
                        .Select(m => m.UserId)
                        .ToListAsync(ct))
                    .ToHashSet();
                var now = time.GetUtcNow();
                var missing = userIds.Where(id => !existing.Contains(id)).ToList();
                foreach (var userId in missing)
                {
                    db.CommunityMemberships.Add(CommunityMembership.Import(Guid.CreateVersion7(now), communityId, userId));
                }

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return missing.Count;
            }
            catch (DbUpdateException) when (attempt < MaxConflictRetries)
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}
