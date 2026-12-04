using iPath.Domain.LegacyImport;

namespace iPath.Infrastructure.LegacyImport;

// A row a content run wrote (Imported, Updated or Restored): its kind, its legacy id (an image comment: the image's) and,
// for an overwrite, the reason (ChangedHere, RemovedHere). Ids only.
public sealed record LegacyRunRow(string Kind, int LegacyId, LegacyRowOutcome Outcome, string? Reason);

// What a content run wrote, in memory, for the review playbook (PLAY1). The runs keep counts only (and stay exact); this holds
// examples only: per (kind, outcome, reason) the Limit lowest legacy ids, so memory stays bounded however big the import is.
// Limit 0 records nothing (the job path, which nobody reads). Scoped in a group's scope; the content import merges every
// group's rows into one instance of its own.
public sealed class LegacyRunRows
{
    public const int MinimumLimit = 200;

    private readonly Dictionary<(string Kind, LegacyRowOutcome Outcome, string? Reason), SortedSet<int>> _buckets = [];

    public int Limit { get; set; }

    public IReadOnlyCollection<LegacyRunRow> Rows =>
        _buckets.SelectMany(b => b.Value.Select(id => new LegacyRunRow(b.Key.Kind, id, b.Key.Outcome, b.Key.Reason))).ToList();

    public static int LimitFor(int examples) => Math.Max(MinimumLimit, 20 * examples);

    public void Note(string kind, int legacyId, LegacyRowOutcome outcome, string? reason = null)
    {
        if (Limit <= 0)
        {
            return;
        }

        if (!_buckets.TryGetValue((kind, outcome, reason), out var ids))
        {
            _buckets[(kind, outcome, reason)] = ids = [];
        }

        ids.Add(legacyId);
        if (ids.Count > Limit)
        {
            ids.Remove(ids.Max);
        }
    }

    public void Merge(IEnumerable<LegacyRunRow> rows)
    {
        foreach (var row in rows)
        {
            Note(row.Kind, row.LegacyId, row.Outcome, row.Reason);
        }
    }
}
