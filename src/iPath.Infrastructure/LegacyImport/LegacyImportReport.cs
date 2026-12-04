using System.Globalization;
using System.Text;

namespace iPath.Infrastructure.LegacyImport;

public enum LegacyImportOutcome
{
    // A dry run: everything validated and counted, no account written.
    DryRun,

    // A real run that imported.
    Imported,
}

// A legacy row skipped because its email or user name (case-insensitive) is already taken: by an earlier legacy row
// (lower id, ClashesWith) or by an account in iPath that stays (ClashesWith null). Ids, the reason code and the legacy
// status and deleted flags only: never a name or an address, so the report can go to the console, a file or a log.
public sealed record LegacyDuplicate(
    int LegacyId,
    string Reason,
    int? Status,
    int? Deleted,
    int? ClashesWith);

public sealed record LegacyMappingLine(string Source, string Target, int Count);

// The outcome of one run. The counts of a dry run are what a real run would have done at that moment. Kept rows are
// counted as kept only: the mapping lists them as "kept", never as written. Imported: new accounts. Updated/Unchanged:
// imported accounts refreshed in place, with or without a change. Kept: protected accounts (never touched). Orphaned:
// imported accounts whose legacy row is gone, deleted or unusable (never deleted; OrphansDisabled: those of them disabled
// now because the row is deleted or gone). ClashKept: imported accounts whose row
// now clashes; they stay as they are. StatusNotRelaxed: refreshed accounts whose stricter status here was kept.
public sealed record LegacyImportReport(
    Guid RunId,
    string StartedBy,
    LegacyImportOutcome Outcome,
    TimeSpan Duration,
    int SourceRows,
    int Imported,
    int Updated,
    int Unchanged,
    int Kept,
    int Orphaned,
    int ClashKept,
    int StatusNotRelaxed,
    IReadOnlyDictionary<string, int> Skipped,
    IReadOnlyList<LegacyMappingLine> Mapping,
    IReadOnlyList<LegacyDuplicate> Duplicates,
    IReadOnlyList<IReadOnlyList<int>> AccentVariants,
    IReadOnlyList<LegacyProblem> Problems,
    int AdminsGranted = 0,
    int AdminsAlready = 0,
    int AdminGroupMemberships = 0,
    int OrphansDisabled = 0)
{
    public int SkippedTotal => Skipped.Values.Sum();

    public int Banned => Mapping.Where(m => m.Target.StartsWith("Banned", StringComparison.Ordinal)).Sum(m => m.Count);

    // The numbers of the audit entry: counts only, never a name or an address.
    public IReadOnlyDictionary<string, int> Counts() => new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["SourceRows"] = SourceRows,
        ["Imported"] = Imported,
        ["Updated"] = Updated,
        ["Unchanged"] = Unchanged,
        ["Kept"] = Kept,
        ["Orphaned"] = Orphaned,
        ["OrphansDisabled"] = OrphansDisabled,
        ["ClashKept"] = ClashKept,
        ["StatusNotRelaxed"] = StatusNotRelaxed,
        ["Skipped"] = SkippedTotal,
        ["Banned"] = Banned,
        ["Duplicates"] = Duplicates.Count,
        ["Problems"] = Problems.Count,
        ["AdminsGranted"] = AdminsGranted,
        ["AdminsAlready"] = AdminsAlready,
        ["Group1Skipped"] = AdminGroupMemberships,
    };

    public string ToText()
    {
        var text = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        text.AppendLine(inv, $"Legacy user import {RunId}: {Outcome}, started by {StartedBy}, {Duration.TotalSeconds:F1} s");
        text.AppendLine(inv, $"Source rows: {SourceRows}");
        var verb = Outcome == LegacyImportOutcome.Imported ? "Imported" : "Would import";
        text.AppendLine(inv, $"{verb} (new accounts): {Imported}");
        text.AppendLine(inv, $"Refreshed in place: {Updated} updated, {Unchanged} unchanged; status not relaxed: {StatusNotRelaxed}");
        text.AppendLine(inv, $"Banned (deny access): {Banned}");
        text.AppendLine(inv, $"Kept (protected: taken over, marked, Admin role or community admin; never touched): {Kept}");
        text.AppendLine(inv, $"Orphaned (earlier import, legacy row gone, deleted or unusable; never deleted): {Orphaned}, of which disabled now (row deleted or gone): {OrphansDisabled}");
        text.AppendLine(inv, $"Kept on a clash (earlier import whose row now clashes; unchanged): {ClashKept}");
        text.AppendLine(inv, $"Admin role (members of legacy group 1, which is not imported as a group): granted {AdminsGranted}, already had it {AdminsAlready}; group 1 memberships skipped {AdminGroupMemberships}");
        text.AppendLine(inv, $"Skipped: {SkippedTotal}");
        foreach (var (reason, count) in Skipped.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            text.AppendLine(inv, $"  {reason}: {count}");
        }

        text.AppendLine().AppendLine("Mapping (source -> target: rows)");
        foreach (var line in Mapping)
        {
            text.AppendLine(inv, $"  {line.Source} -> {line.Target}: {line.Count}");
        }

        text.AppendLine().AppendLine(inv, $"Skipped as duplicates: {Duplicates.Count}");
        foreach (var d in Duplicates)
        {
            var with = d.ClashesWith is { } first ? $"legacy id {first}" : "an existing iPath account";
            text.AppendLine(
                inv,
                $"  legacy id {d.LegacyId}: {d.Reason}, clashes with {with}; status {d.Status?.ToString(inv) ?? "null"}, deleted {d.Deleted?.ToString(inv) ?? "null"}");
        }

        text.AppendLine().AppendLine(inv, $"User names equal except for accents (both imported; look at them by hand): {AccentVariants.Count}");
        foreach (var ids in AccentVariants)
        {
            text.AppendLine(inv, $"  legacy ids {string.Join(", ", ids)}");
        }

        text.AppendLine().AppendLine(inv, $"Problems: {Problems.Count}");
        foreach (var group in Problems.GroupBy(p => (p.Kind, p.Field)).OrderBy(g => g.Key.Kind, StringComparer.Ordinal).ThenBy(g => g.Key.Field, StringComparer.Ordinal))
        {
            var ids = group.Take(50).Select(p => p.LegacyId.ToString(inv));
            text.AppendLine(inv, $"  {group.Key.Kind} in {group.Key.Field}: {group.Count()} (legacy ids {string.Join(", ", ids)}{(group.Count() > 50 ? ", ..." : string.Empty)})");
        }

        return text.ToString();
    }
}
