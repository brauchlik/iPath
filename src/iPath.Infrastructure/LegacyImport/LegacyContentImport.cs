using System.Globalization;
using System.Text;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.LegacyImport;

// Groups: the legacy group ids to take; null takes "LegacyImport:Structure:Groups", and when that is empty every group with
// a case that is not deleted (the structure import's selection). RequireImported: a listed group that is not imported is a
// precondition failure (--group) instead of a skip. Estimate: counts what would be imported, writes nothing, takes no lock.
// Since (SINCE1, test imports only): only the groups with activity on or after it, the structure import's selection.
public sealed record LegacyContentRequest(string StartedBy, IReadOnlyList<int>? Groups = null, bool RequireImported = false, bool Estimate = false, int? PlaybookExamples = null, string? PlaybookFolder = null, DateTimeOffset? Since = null);

public static class LegacyContentReasons
{
    public const string NotImported = "NotImported";
    public const string StructureIncomplete = "StructureIncomplete";
    public const string ImportRunning = "ImportRunning";
    public const string NotFound = "NotFound";
}

public static class LegacyContentPreconditions
{
    public const string NotConfigured = "The legacy database is not configured.";
    public const string LockHeld = "The import lock is not available: another import of this database is running, or the lock cannot be taken.";
    public const string GroupNotImported = "The group is not imported by the structure import.";
}

// Outcome: "Done", "Skipped:<reason>", "Failed:<exception type>", "Cancelled" or, for an estimate, "Estimated". Counts and
// the group's legacy id only, never a name or a text. Estimated: kind -> rows (an estimate only).
public sealed record LegacyContentGroupResult(
    int LegacyGroupId,
    string Outcome,
    bool Resumed,
    IReadOnlyList<LegacyImportCount> Counts,
    TimeSpan Duration,
    IReadOnlyDictionary<string, int>? Estimated = null)
{
    public static readonly string[] Kinds = ["Case", "Folder", "ExternalSlide", "Image", "File", "Comment", "ImageComment"];

    // IMP2A: what an image row carries besides itself; shown in the progress lines, not part of the rows written.
    public static readonly string[] DetailKinds = ["Caption", "Magnification"];

    public bool Ran => Outcome == "Done" || Failed;

    public bool Failed => Outcome.StartsWith("Failed:", StringComparison.Ordinal);

    public bool IsSkipped => Outcome.StartsWith("Skipped:", StringComparison.Ordinal);

    // Rows written: imported, updated or restored, over the kinds.
    public int Rows => Counts.Where(c => Kinds.Contains(c.Kind) && c.Outcome is LegacyRowOutcome.Imported or LegacyRowOutcome.Updated or LegacyRowOutcome.Restored).Sum(c => c.Count);

    public double RowsPerSecond => Duration.TotalSeconds > 0 ? Rows / Duration.TotalSeconds : 0;

    // Rows of the kind that the run looked at and did not skip: imported, updated, restored or unchanged.
    public int Processed(string kind) => Estimated is not null
        ? Estimated.GetValueOrDefault(kind)
        : Counts.Where(c => c.Kind == kind && c.Outcome != LegacyRowOutcome.Skipped).Sum(c => c.Count);
}

public sealed record LegacyContentReport(Guid RunId, string StartedBy, bool Estimate, TimeSpan Duration, string? Precondition, IReadOnlyList<LegacyContentGroupResult> Groups, bool Cancelled = false, string? PlaybookFile = null, int PlaybookWriteFailed = 0, LegacySinceCounts? Since = null)
{
    public const int SlowestCount = 10;

    // 0: every selected group is Done or skipped by rule; 1: a precondition failed, nothing written; 2: the import lock is not
    // available (nothing written), or finished, but a
    // group failed (or the run was cancelled before every group was done).
    public int ExitCode => Precondition == LegacyContentPreconditions.LockHeld ? 2 : Precondition is not null ? 1 : Cancelled || Groups.Any(g => g.Failed) ? 2 : 0;

    public int Rows => Groups.Sum(g => g.Rows);

    public double RowsPerSecond => Duration.TotalSeconds > 0 ? Rows / Duration.TotalSeconds : 0;

    public IReadOnlyList<LegacyContentGroupResult> Slowest() =>
        Groups.Where(g => g.Ran).OrderByDescending(g => g.Duration).ThenBy(g => g.LegacyGroupId).Take(SlowestCount).ToList();

    public static string Line(LegacyContentGroupResult group)
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append(inv, $"legacy group {group.LegacyGroupId}: {group.Outcome}{(group.Resumed ? " (resumed)" : string.Empty)}");
        if (group.Estimated is not null)
        {
            return text.Append(inv, $"; {string.Join(", ", LegacyContentGroupResult.Kinds.Where(group.Estimated.ContainsKey).Select(k => $"{k} {group.Processed(k)}"))}").ToString();
        }

        text.Append(inv, $"; {group.Duration.TotalSeconds:F1} s; {group.RowsPerSecond:F1} rows/s");
        foreach (var count in group.Counts.Where(c => LegacyContentGroupResult.Kinds.Contains(c.Kind) || LegacyContentGroupResult.DetailKinds.Contains(c.Kind)))
        {
            text.Append(inv, $"; {Key(count)}={count.Count}");
        }

        return text.ToString();
    }

    public string ToText()
    {
        var inv = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine(inv, $"Legacy content import {RunId}: started by {StartedBy}, {Duration.TotalSeconds:F1} s{(Estimate ? " (estimate only: nothing written)" : string.Empty)}");
        if (Precondition is not null)
        {
            return text.AppendLine(inv, $"Precondition failed, nothing written: {Precondition}").ToString();
        }

        if (Since is { } since)
        {
            text.AppendLine(inv, $"Partial test import, since {since.Date} (the final import runs without --since): {since.GroupsSelected} of {since.GroupsTotal} groups, {since.CasesSelected} of {since.CasesTotal} cases");
        }

        text.AppendLine().AppendLine("Groups");
        foreach (var group in Groups)
        {
            text.AppendLine(inv, $"  {Line(group)}");
            foreach (var count in group.Counts)
            {
                text.AppendLine(inv, $"    {Key(count)}: {count.Count}");
            }
        }

        var failed = Groups.Count(g => g.Failed);
        text.AppendLine().AppendLine(inv, $"Total: {Groups.Count} selected, {Groups.Count(g => g.Outcome is "Done" or "Estimated")} done, {Groups.Count(g => g.IsSkipped)} skipped, {failed} failed{(Cancelled ? ", cancelled" : string.Empty)}");
        foreach (var skip in Groups.Where(g => g.IsSkipped).GroupBy(g => g.Outcome).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.AppendLine(inv, $"  {skip.Key}: {skip.Count()} group(s)");
        }

        if (Estimate)
        {
            foreach (var kind in LegacyContentGroupResult.Kinds.Where(k => Groups.Any(g => g.Estimated?.ContainsKey(k) == true)))
            {
                text.AppendLine(inv, $"  {kind}: {Groups.Sum(g => g.Processed(kind))}");
            }

            return text.ToString();
        }

        foreach (var total in Groups.SelectMany(g => g.Counts).GroupBy(Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.AppendLine(inv, $"  {total.Key}: {total.Sum(c => c.Count)}");
        }

        if (PlaybookFile is not null)
        {
            text.AppendLine(inv, $"  Review playbook written: {PlaybookFile}");
        }

        if (PlaybookWriteFailed > 0)
        {
            text.AppendLine(inv, $"  PlaybookWriteFailed: {PlaybookWriteFailed}");
        }

        text.AppendLine(inv, $"  Rows written (imported, updated or restored: Case, Folder, ExternalSlide, Image, File, Comment, ImageComment): {Rows}");
        text.AppendLine(inv, $"  Total time: {Duration.TotalSeconds:F1} s; {RowsPerSecond:F1} rows/s over the whole run");
        text.AppendLine().AppendLine(inv, $"Slowest {SlowestCount} groups (rows seen: imported, updated, restored or unchanged)");
        var rank = 0;
        foreach (var group in Slowest())
        {
            text.AppendLine(inv, $"  {++rank}. legacy group {group.LegacyGroupId}: {group.Duration.TotalSeconds:F1} s, {group.Processed("Case")} cases, {group.Processed("Comment")} comments, {group.Processed("Image")} images, {group.Processed("Folder")} folders, {group.RowsPerSecond:F1} rows/s");
        }

        return text.ToString();
    }

    private static string Key(LegacyImportCount count) => count.Reason is null ? $"{count.Kind}.{count.Outcome}" : $"{count.Kind}.{count.Outcome}.{count.Reason}";
}

// IMP1: the content mode of the legacy import, in one process: for every selected group that the structure import took, the
// Cases, Images and Comments phases of a group run (the code of the /dev import, LegacyGroupImport.RunContentAsync), which
// then ends as Done. Visits are not imported. Users and members are never touched; a group's blind-opinions mode follows the
// legacy cases' flags. Re-runnable: a run interrupted half-way is resumed at its phase and cursor, a finished group gets a new run that compares and updates. Runs started
// here have no job and no starting user (Guid.Empty). One DI scope per group; one group's tree in memory at a time. One
// invocation at a time per database (ImportLock).
public sealed class LegacyContentImport(
    LegacyContentSource source,
    LegacyStructureSettings settings,
    DatabaseSettings database,
    IServiceScopeFactory scopes,
    LegacyReviewPlaybook playbook,
    TimeProvider time,
    LegacyProgress.IClock progressClock,
    ILogger<LegacyContentImport> logger)
{
    public async Task<LegacyContentReport> RunAsync(LegacyContentRequest request, Action<string>? progress, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var runId = Guid.CreateVersion7(time.GetUtcNow());
        if (!source.IsConfigured)
        {
            return Refused(runId, request, started, LegacyContentPreconditions.NotConfigured);
        }

        progress?.Invoke(LegacyProgress.Reading);
        var candidates = (request.Groups ?? (settings.Groups.Count > 0 ? settings.Groups : await source.ReadGroupsWithCasesAsync(ct)))
            .Where(id => id != LegacyUserSource.AdminGroupId)
            .Distinct()
            .Order()
            .ToList();
        var selected = candidates;
        IReadOnlyDictionary<int, int>? sinceCases = null;
        LegacySinceCounts? sinceCounts = null;
        if (request.Since is { } since)
        {
            progress?.Invoke(LegacyProgress.ReadingSince);
            var selection = await source.ReadSinceSelectionAsync(since, candidates, ct);
            selected = candidates.Where(selection.Groups.Contains).ToList();
            sinceCases = selection.CasesByGroup;
            sinceCounts = new LegacySinceCounts(LegacySince.Format(since), selected.Count, candidates.Count, selection.CasesSelected, candidates.Sum(g => selection.CasesByGroup.GetValueOrDefault(g)));
            progress?.Invoke($"Since {sinceCounts.Date}: {sinceCounts.GroupsSelected} of {sinceCounts.GroupsTotal} groups, {sinceCounts.CasesSelected} of {sinceCounts.CasesTotal} cases selected");
        }

        if (request.Estimate)
        {
            var estimateCases = sinceCases ?? await CaseCountsAsync(selected, progress, ct);
            return (await EstimateAsync(runId, request, started, selected, estimateCases, progress, ct)) with { Since = sinceCounts };
        }

        if (request.RequireImported && await AnyNotImportedAsync(selected, ct))
        {
            return Refused(runId, request, started, LegacyContentPreconditions.GroupNotImported);
        }

        await using var held = await ImportLock.TryAcquireAsync(database, ct);
        if (held is null)
        {
            return Refused(runId, request, started, LegacyContentPreconditions.LockHeld);
        }

        var casesByGroup = sinceCases ?? await CaseCountsAsync(selected, progress, ct);
        logger.LogInformation("Legacy content import {RunId} started: {Selected} groups selected", runId, selected.Count);
        var results = new List<LegacyContentGroupResult>();
        var written = new LegacyRunRows { Limit = request.PlaybookExamples is { } wanted ? LegacyRunRows.LimitFor(wanted) : 0 };
        var cancelled = false;
        var cases = new LegacyProgress.CaseCounter(progress, progressClock);
        cases.Begin(selected.Sum(g => (long)casesByGroup.GetValueOrDefault(g)));
        long finished = 0;
        var position = 0;
        foreach (var legacyGroupId in selected)
        {
            var weight = casesByGroup.GetValueOrDefault(legacyGroupId);
            cases.Group(++position);
            var before = finished;
            if (!held.IsHeld)
            {
                logger.LogWarning("Legacy content import {RunId}: the import lock was lost (its database connection ended); stopped", runId);
                progress?.Invoke("The import lock was lost: stopped. Check that no other import is running, then run the command again.");
                cancelled = true;
                break;
            }

            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var result = await GroupAsync(legacyGroupId, written, (phase, done, total) => cases.Report(PhaseName(phase), (long)(before + PhaseShare(phase, done, total) * weight)), ct);
            if (result.Outcome == "Cancelled")
            {
                cancelled = true;
                break;
            }

            results.Add(result);
            logger.LogInformation(
                "Legacy content import {RunId}: group {LegacyGroupId} {Outcome} in {Seconds:F1} s, {Rows} rows written",
                runId,
                legacyGroupId,
                result.Outcome,
                result.Duration.TotalSeconds,
                result.Rows);
            progress?.Invoke(LegacyContentReport.Line(result));
            finished += weight;
            cases.Report(null, finished);
        }

        if (!cancelled)
        {
            cases.Finish();
        }

        string? playbookFile = null;
        var playbookFailed = 0;
        if (request.PlaybookExamples is { } examples)
        {
            playbookFile = await playbook.WriteAsync(runId, written.Rows, results, examples, request.PlaybookFolder, ct);
            playbookFailed = playbookFile is null ? 1 : 0;
        }

        var report = new LegacyContentReport(runId, request.StartedBy, false, time.GetElapsedTime(started), null, results, cancelled, playbookFile, playbookFailed, sinceCounts);
        if (sinceCounts is not null)
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Record(new LegacyContentImportRan(runId, request.StartedBy, sinceCounts.Date, sinceCounts.GroupsSelected, sinceCounts.GroupsTotal, sinceCounts.CasesSelected, sinceCounts.CasesTotal, time.GetUtcNow()));
            await db.SaveChangesAsync(CancellationToken.None);
        }

        logger.LogInformation(
            "Legacy content import {RunId} ended in {Seconds:F1} s: {Groups} groups, {Rows} rows written, exit {ExitCode}",
            runId,
            report.Duration.TotalSeconds,
            results.Count,
            report.Rows,
            report.ExitCode);
        return report;
    }

    private async Task<IReadOnlyDictionary<int, int>> CaseCountsAsync(List<int> selected, Action<string>? progress, CancellationToken ct)
    {
        if (progress is null)
        {
            return new Dictionary<int, int>();
        }

        progress(LegacyProgress.CountingCases);
        return await source.ReadCaseCountsAsync(selected, ct);
    }

    private static string? PhaseName(LegacyImportPhase phase) => phase switch
    {
        LegacyImportPhase.Cases => "cases",
        LegacyImportPhase.Images => "images",
        LegacyImportPhase.Comments => "comments",
        _ => null,
    };

    // A group's cases pass three phases; each counts a third of them, so a big group moves the percentage in all of them.
    private static double PhaseShare(LegacyImportPhase phase, int done, int total)
    {
        var index = phase switch { LegacyImportPhase.Cases => 0, LegacyImportPhase.Images => 1, _ => 2 };
        return (index + (total > 0 ? (double)done / total : 1)) / 3;
    }

    private LegacyContentReport Refused(Guid runId, LegacyContentRequest request, long started, string precondition)
    {
        logger.LogWarning("Legacy content import {RunId} refused: {Precondition}", runId, precondition);
        return new LegacyContentReport(runId, request.StartedBy, request.Estimate, time.GetElapsedTime(started), precondition, []);
    }

    private async Task<bool> AnyNotImportedAsync(List<int> selected, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var legacyIds = selected.Select(id => (int?)id).ToList();
        var imported = await db.Groups.AsNoTracking().Where(g => legacyIds.Contains(g.LegacyId)).Select(g => g.LegacyId!.Value).ToListAsync(ct);
        return imported.Count < selected.Count;
    }

    private async Task<LegacyContentGroupResult> GroupAsync(int legacyGroupId, LegacyRunRows written, Action<LegacyImportPhase, int, int> onPhase, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var resumed = false;
        Guid? runId = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var groupId = await db.Groups.AsNoTracking().Where(g => g.LegacyId == legacyGroupId).Select(g => (Guid?)g.Id).FirstOrDefaultAsync(ct);
            if (groupId is null)
            {
                return Skipped(legacyGroupId, LegacyContentReasons.NotImported, started);
            }

            var unfinished = db.LegacyImportRuns.Where(r => r.LegacyGroupId == legacyGroupId && r.FinishedOn == null);
            if (await unfinished.AnyAsync(r => db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Processing)), ct))
            {
                return Skipped(legacyGroupId, LegacyContentReasons.ImportRunning, started);
            }

            // The phase is stored by name, so the order of the phases is compared here.
            var own = await unfinished
                .Where(r => r.StartedBy == Guid.Empty && !db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id))
                .OrderBy(r => r.Id)
                .Select(r => new { r.Id, r.Phase })
                .ToListAsync(ct);
            if (own.Any(r => r.Phase < LegacyImportPhase.Cases))
            {
                return Skipped(legacyGroupId, LegacyContentReasons.StructureIncomplete, started);
            }

            // An abandoned structure run is finished but never got to the content phases: the structure import must run again.
            var latestFinished = await db.LegacyImportRuns
                .Where(r => r.LegacyGroupId == legacyGroupId && r.FinishedOn != null && r.StartedBy == Guid.Empty && !db.LegacyGroupImportJobs.Any(j => j.RunId == r.Id))
                .OrderByDescending(r => r.Id)
                .Select(r => (LegacyImportPhase?)r.Phase)
                .FirstOrDefaultAsync(ct);
            if (own.Count == 0 && latestFinished < LegacyImportPhase.Cases)
            {
                return Skipped(legacyGroupId, LegacyContentReasons.StructureIncomplete, started);
            }

            runId = own.Select(r => (Guid?)r.Id).FirstOrDefault();
            resumed = runId is not null;
            if (runId is null)
            {
                var now = time.GetUtcNow();
                var run = LegacyImportRun.Start(Guid.CreateVersion7(now), legacyGroupId, Guid.Empty, now);
                run.ImportedGroup(groupId.Value);
                run.Advance(LegacyImportPhase.Cases);
                db.LegacyImportRuns.Add(run);
                await db.SaveChangesAsync(ct);
                runId = run.Id;
            }

            var recorder = scope.ServiceProvider.GetRequiredService<LegacyRunRows>();
            recorder.Limit = written.Limit;
            scope.ServiceProvider.GetRequiredService<LegacyProgress.PhaseProgress>().Sink = onPhase;
            await scope.ServiceProvider.GetRequiredService<LegacyGroupImport>().RunContentAsync(runId.Value, ct);
            written.Merge(recorder.Rows);
            return new LegacyContentGroupResult(legacyGroupId, "Done", resumed, await CountsAsync(db, runId.Value, ct), time.GetElapsedTime(started));
        }
        catch (OperationCanceledException)
        {
            return new LegacyContentGroupResult(legacyGroupId, "Cancelled", resumed, [], time.GetElapsedTime(started));
        }
        catch (Exception ex)
        {
            logger.LogWarning("Legacy content import: the run of group {LegacyGroupId} failed ({ExceptionType})", legacyGroupId, ex.GetType().Name);
            IReadOnlyList<LegacyImportCount> counts = [];
            if (runId is { } id)
            {
                // A dropped connection is probably why the run failed: the report goes on with empty counts for the remaining groups.
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    counts = await CountsAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), id, CancellationToken.None);
                }
                catch (Exception countEx)
                {
                    logger.LogWarning("Legacy content import: the counts of group {LegacyGroupId} could not be read ({ExceptionType})", legacyGroupId, countEx.GetType().Name);
                }
            }

            return new LegacyContentGroupResult(legacyGroupId, $"Failed:{ex.GetType().Name}", resumed, counts, time.GetElapsedTime(started));
        }
    }

    private LegacyContentGroupResult Skipped(int legacyGroupId, string reason, long started) =>
        new(legacyGroupId, $"Skipped:{reason}", false, [], time.GetElapsedTime(started));

    private static async Task<IReadOnlyList<LegacyImportCount>> CountsAsync(AppDbContext db, Guid runId, CancellationToken ct) =>
        (await db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct)).Counts();

    private async Task<LegacyContentReport> EstimateAsync(Guid runId, LegacyContentRequest request, long started, List<int> selected, IReadOnlyDictionary<int, int> casesByGroup, Action<string>? progress, CancellationToken ct)
    {
        var results = new List<LegacyContentGroupResult>();
        var cases = new LegacyProgress.CaseCounter(progress, progressClock);
        cases.Begin(selected.Sum(g => (long)casesByGroup.GetValueOrDefault(g)));
        long finished = 0;
        var position = 0;
        foreach (var legacyGroupId in selected)
        {
            ct.ThrowIfCancellationRequested();
            cases.Group(++position);
            var groupStarted = time.GetTimestamp();
            LegacyContentGroupResult result;
            try
            {
                result = await EstimateGroupAsync(legacyGroupId, groupStarted, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Legacy content estimate: group {LegacyGroupId} failed ({ExceptionType})", legacyGroupId, ex.GetType().Name);
                result = new LegacyContentGroupResult(legacyGroupId, $"Failed:{ex.GetType().Name}", false, [], time.GetElapsedTime(groupStarted));
            }

            results.Add(result);
            progress?.Invoke(LegacyContentReport.Line(result));
            finished += casesByGroup.GetValueOrDefault(legacyGroupId);
            cases.Report(null, finished);
        }

        cases.Finish();
        return new LegacyContentReport(runId, request.StartedBy, true, time.GetElapsedTime(started), null, results);
    }

    private async Task<LegacyContentGroupResult> EstimateGroupAsync(int legacyGroupId, long started, CancellationToken ct)
    {
        if (await source.ReadGroupAsync(legacyGroupId, ct) is null)
        {
            return Skipped(legacyGroupId, LegacyContentReasons.NotFound, started);
        }

        var nodes = LegacyTree.Classify(await source.ReadTreeAsync(legacyGroupId, ct));
        var counts = new Dictionary<string, int>
        {
            ["Case"] = nodes.Values.Count(n => n.Placement == LegacyPlacement.Case),
            ["Folder"] = nodes.Values.Count(n => n.Placement == LegacyPlacement.Folder),
            ["ExternalSlide"] = nodes.Values.Count(n => n.Placement == LegacyPlacement.ExternalSlide),
            ["Image"] = nodes.Values.Count(n => n.Placement == LegacyPlacement.Image),
            ["File"] = nodes.Values.Count(n => n.Placement == LegacyPlacement.File),
        };
        var imported = nodes.Values
            .Where(n => n.Placement is LegacyPlacement.Case or LegacyPlacement.Folder or LegacyPlacement.Image or LegacyPlacement.File or LegacyPlacement.ExternalSlide)
            .Select(n => n.Row.Id)
            .ToList();
        counts["Comment"] = await source.CountAnnotationsAsync(imported, ct);
        return new LegacyContentGroupResult(legacyGroupId, "Estimated", false, [], time.GetElapsedTime(started), counts);
    }
}
