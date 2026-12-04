using System.Text.Json;
using iPath.Domain.Common;
using iPath.Domain.Jobs;

namespace iPath.Domain.LegacyImport;

// The order of a group import (P1b brief §2). A resumed run continues at its phase and cursor. Stored by name.
// Images come before Comments (P1d): a comment on an image needs the image's document.
public enum LegacyImportPhase
{
    Communities,
    Group,
    Members,
    Cases,
    Images,
    Comments,
    Visits,
    Done,
}

// What happened to one legacy row: written new, written over (Updated), left as it was (Unchanged), not written because
// it is structure changed in iPath since the last import (Kept; never content since OW1), not imported at all (Skipped,
// with a reason), or brought back after it was removed in iPath (Restored, reason RemovedHere).
public enum LegacyRowOutcome
{
    Imported,
    Updated,
    Unchanged,
    Kept,
    Skipped,
    Restored,
}

public sealed record LegacyImportCount(string Kind, LegacyRowOutcome Outcome, string? Reason, int Count);

// One import of one legacy group, started from /dev. The job (LegacyGroupImportJob) does the work; this row holds its
// progress (phase, cursor: the last legacy id finished in the phase), its counts and when it ended. Every batch saves
// the row together with the rows it wrote, so counts and cursor always match what is in the database.
public sealed class LegacyImportRun : AuditableEntity
{
    private Dictionary<string, int> _counts = [];

    private LegacyImportRun(Guid id, int legacyGroupId, Guid startedBy, DateTimeOffset startedOn) : base(id)
    {
        LegacyGroupId = legacyGroupId;
        StartedBy = startedBy;
        StartedOn = startedOn;
        Phase = LegacyImportPhase.Communities;
        CountsJson = "{}";
    }

    public int LegacyGroupId { get; private set; }

    public Guid StartedBy { get; private set; }

    public DateTimeOffset StartedOn { get; private set; }

    public DateTimeOffset? FinishedOn { get; private set; }

    public LegacyImportPhase Phase { get; private set; }

    public int Cursor { get; private set; }

    // The tree of the group was classified and its review items written (once per run, at the start of Cases).
    public bool Planned { get; private set; }

    // The imported group, once the Group phase has run.
    public Guid? GroupId { get; private set; }

    // "Kind|Outcome|Reason" → count, as JSON; read through Counts().
    public string CountsJson { get; private set; }

    // The concurrency token: raised by every batch, so an attempt that overlaps another (after a lost lease) fails
    // instead of writing over its cursor and counts.
    public int Version { get; private set; }

    public static LegacyImportRun Start(Guid id, int legacyGroupId, Guid startedBy, DateTimeOffset now) =>
        new(id, legacyGroupId, startedBy, now);

    public IReadOnlyList<LegacyImportCount> Counts() =>
        Load().Select(c =>
            {
                var parts = c.Key.Split('|');
                return new LegacyImportCount(parts[0], Enum.Parse<LegacyRowOutcome>(parts[1]), parts[2].Length == 0 ? null : parts[2], c.Value);
            })
            .OrderBy(c => c.Kind, StringComparer.Ordinal)
            .ThenBy(c => c.Outcome)
            .ThenBy(c => c.Reason, StringComparer.Ordinal)
            .ToList();

    public int CountOf(string kind, LegacyRowOutcome outcome, string? reason = null) =>
        Load().GetValueOrDefault(Key(kind, outcome, reason));

    public void Count(string kind, LegacyRowOutcome outcome, string? reason = null, int count = 1)
    {
        if (count == 0)
        {
            return;
        }

        var counts = Load();
        var key = Key(kind, outcome, reason);
        counts[key] = counts.GetValueOrDefault(key) + count;
        CountsJson = JsonSerializer.Serialize(new SortedDictionary<string, int>(counts, StringComparer.Ordinal));
    }

    public void ImportedGroup(Guid groupId) => GroupId = groupId;

    public void NextVersion() => Version++;

    public void MarkPlanned() => Planned = true;

    public void Progress(int cursor) => Cursor = cursor;

    public void Advance(LegacyImportPhase phase)
    {
        Phase = phase;
        Cursor = 0;
    }

    public void Finish(DateTimeOffset now)
    {
        Phase = LegacyImportPhase.Done;
        Cursor = 0;
        FinishedOn = now;
    }

    // Ends an unfinished command-line run without completing it: the phase stays where it stopped, which tells it apart
    // from a finished run (Done). A later run of the group starts fresh. The version moves, so a run of another process that
    // is still working on it fails its next batch instead of finishing it.
    public void Abandon(DateTimeOffset now)
    {
        FinishedOn = now;
        NextVersion();
    }

    private Dictionary<string, int> Load()
    {
        if (_counts.Count == 0 && CountsJson != "{}")
        {
            _counts = JsonSerializer.Deserialize<Dictionary<string, int>>(CountsJson) ?? [];
        }

        return _counts;
    }

    private static string Key(string kind, LegacyRowOutcome outcome, string? reason) => $"{kind}|{outcome}|{reason}";
}

// The work of a run, on the shared job table (lease, heartbeat, retry, restart).
public sealed class LegacyGroupImportJob : Job
{
    private LegacyGroupImportJob(Guid id, Guid runId, DateTimeOffset nextAttemptOn) : base(id, nextAttemptOn)
    {
        RunId = runId;
    }

    public Guid RunId { get; private set; }

    public static LegacyGroupImportJob For(Guid id, LegacyImportRun run, DateTimeOffset now) => new(id, run.Id, now);
}

// A line of a run's log. Text is safe by construction: counts, legacy ids, phases and exception type names only, never a
// title, a name or a text from the legacy data. Append-only, so it carries its own time.
public sealed class LegacyImportLogLine
{
    public const int TextMaxLength = 500;

    public LegacyImportLogLine(Guid id, Guid runId, DateTimeOffset at, string text)
    {
        Id = id;
        RunId = runId;
        At = at;
        Text = TextLimit.Cut(text, TextMaxLength);
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string Text { get; private set; }
}

public enum LegacyReviewKind
{
    // A folder at the top of the group holding cases; neither it nor its contents are imported (the maintainer, P1b decision 3).
    GroupRootFolder,

    // A case inside another case; not imported, nor its contents.
    NestedCase,
}

// What the import left out for the maintainer to look at, shown only in the run details. Title: the folder's title, only for
// GroupRootFolder; it never reaches a log. Counts: the cases and images inside (all levels, deleted ones left out).
public sealed class LegacyImportReviewItem
{
    public const int TitleMaxLength = 200;

    public LegacyImportReviewItem(
        Guid id,
        Guid runId,
        LegacyReviewKind kind,
        int legacyId,
        int? parentLegacyId,
        string? title,
        int caseCount,
        int imageCount)
    {
        Id = id;
        RunId = runId;
        Kind = kind;
        LegacyId = legacyId;
        ParentLegacyId = parentLegacyId;
        Title = kind == LegacyReviewKind.GroupRootFolder && title is { Length: > 0 } ? TextLimit.Cut(title, TitleMaxLength) : null;
        CaseCount = caseCount;
        ImageCount = imageCount;
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    public LegacyReviewKind Kind { get; private set; }

    public int LegacyId { get; private set; }

    public int? ParentLegacyId { get; private set; }

    public string? Title { get; private set; }

    public int CaseCount { get; private set; }

    public int ImageCount { get; private set; }
}

// One audit entry per finished run: the counts, never a name or a text.
public sealed record LegacyGroupImported(
    Guid RunId,
    int LegacyGroupId,
    Guid? GroupId,
    Guid StartedBy,
    IReadOnlyDictionary<string, int> Counts,
    DateTimeOffset OccurredOn) : IDomainEvent;

// OW1: a row removed in iPath that the old system still has was brought back by a run: one audit entry per row (kind and ids only),
// so the trail does not end at the removal.
public sealed record LegacyContentRestored(
    Guid RunId,
    Guid CaseId,
    string Kind,
    int LegacyId,
    DateTimeOffset OccurredOn) : IDomainEvent;

// I1: one structure import run (users, the selected groups' structure, the community membership rebuild); its own audit
// entry next to the user import's and each group run's. Counts only.
public sealed record LegacyStructureImportRan(
    Guid RunId,
    string StartedBy,
    IReadOnlyDictionary<string, int> Counts,
    long DurationMilliseconds,
    DateTimeOffset OccurredOn,
    string? Since = null) : IDomainEvent;

// SINCE1: a content import run that took a --since date (a partial test import); written only for such a run. Counts only.
public sealed record LegacyContentImportRan(
    Guid RunId,
    string StartedBy,
    string Since,
    int GroupsSelected,
    int GroupsTotal,
    int CasesSelected,
    int CasesTotal,
    DateTimeOffset OccurredOn) : IDomainEvent;

// FX2: command-line runs ended by abandon-legacy-run; the run ids and a count only.
public sealed record LegacyRunsAbandoned(
    Guid Id,
    string StartedBy,
    IReadOnlyList<Guid> RunIds,
    DateTimeOffset OccurredOn) : IDomainEvent;
