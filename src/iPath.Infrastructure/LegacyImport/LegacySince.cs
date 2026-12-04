using System.Globalization;

namespace iPath.Infrastructure.LegacyImport;

// SINCE1: the start date of a partial test import. Import option only; nothing about it is stored on the data.
public static class LegacySince
{
    public const string FlagDescription = "For test imports only (the final import runs without it): only groups with activity on or after this date (yyyy-MM-dd, UTC day start), with all their cases, and the users with activity since or authors of those groups' content";

    public static bool TryParse(string? text, DateTimeOffset now, out DateTimeOffset since, out string? error)
    {
        since = default;
        error = null;
        if (!DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            error = "--since is a date as yyyy-MM-dd (UTC day start).";
            return false;
        }

        since = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        if (since > now)
        {
            error = "--since must not be in the future.";
            return false;
        }

        return true;
    }

    public static string Format(DateTimeOffset since) => since.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

// The one selection both import steps compute from the legacy source (deterministic, so they agree). Groups: the candidate
// groups with activity on or after Since. Users: those with activity, plus every author of content in those groups.
// CasesByGroup: the cases (not deleted) per group over all groups, for the counts.
public sealed record LegacySinceSelection(
    DateTimeOffset Since,
    IReadOnlySet<int> Groups,
    IReadOnlySet<int> Users,
    IReadOnlyDictionary<int, int> CasesByGroup)
{
    public int CasesTotal => CasesByGroup.Sum(c => c.Value);

    public int CasesSelected => Groups.Sum(g => CasesByGroup.GetValueOrDefault(g));

    public string CountsLine(int groupsTotal) =>
        string.Create(CultureInfo.InvariantCulture, $"since {LegacySince.Format(Since)}: {Groups.Count} of {groupsTotal} groups, {CasesSelected} of {CasesTotal} cases");
}
