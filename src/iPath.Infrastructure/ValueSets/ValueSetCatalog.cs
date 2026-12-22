using iPath.Application.ValueSets;
using iPath.Domain.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.ValueSets;

// K1c: the loaded sets, in memory and read-only; Load swaps the whole snapshot (startup, tests). Nothing is cached per user.
public sealed class ValueSetCatalog(ILogger<ValueSetCatalog> logger) : IValueSetCatalog
{
    public const string FolderKey = "ValueSets:Folder";

    private const int MaxPathSteps = 8;

    private volatile ValueSetSnapshot snapshot = ValueSetSnapshot.Empty;

    private Dictionary<string, LoadedValueSet> sets => snapshot.Sets;

    private Dictionary<string, LoadedCodeSystem> systems => snapshot.CodeSystems;

    public string? FolderName { get; private set; }

    public void Load(string? folder, ValueSetLimits? limits = null)
    {
        FolderName = string.IsNullOrWhiteSpace(folder) ? null : Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        snapshot = FhirValueSetLoader.Load(folder, limits ?? ValueSetLimits.Default, logger);
    }

    public IReadOnlyList<ValueSetInfo> List(string language) =>
        sets.Values
            .Where(s => s.Kind is not null)
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .Select(s => new ValueSetInfo(
                s.Id,
                s.Kind!.Value.ToString().ToLowerInvariant(),
                TitleOf(s.Titles, language) ?? s.Id,
                [.. s.Languages],
                s.Entries.Count))
            .ToList();

    public ValueSetKind? KindOf(string id) => sets.TryGetValue(id, out var set) ? set.Kind : null;

    public bool Contains(string id, string code) => sets.TryGetValue(id, out var set) && set.ByCode.ContainsKey(code);

    public ValueSetPage? Search(string id, string? query, string? parent, string language, int skip, int take)
    {
        if (!sets.TryGetValue(id, out var set) || set.Kind is null)
        {
            return null;
        }

        var kind = set.Kind.Value;
        IEnumerable<ValueSetEntry> source;
        var q = query?.Trim();
        var whole = q is null ? [] : TextFold.Variants(q);
        var words = q is null ? [] : TextFold.Words(q);
        if (!string.IsNullOrEmpty(q))
        {
            source = set.Entries
                .Where(e => kind == ValueSetKind.Topography || e.Pickable)
                .Select(e => (Entry: e, Score: Score(e, words, whole, language)))
                .Where(x => x.Score < NoMatch)
                .OrderBy(x => x.Score)
                .ThenBy(x => x.Entry.Code, StringComparer.Ordinal)
                .Select(x => x.Entry);
        }
        else if (kind == ValueSetKind.Morphology)
        {
            source = set.Entries.Where(e => e.Pickable);
        }
        else
        {
            source = parent is null ? set.Roots : set.ByCode.TryGetValue(parent, out var node) ? node.Children : [];
        }

        var all = source.ToList();
        var items = all
            .Skip(skip)
            .Take(take)
            .Select(e => new ValueSetCode(e.Code, TitleOf(e.Titles, language) ?? e.Code, e.Pickable, e.Children.Count > 0, kind == ValueSetKind.Topography ? PathOf(e, language) : []))
            .ToList();
        return new ValueSetPage(items, all.Count);
    }

    public IReadOnlyList<ValueSetCode>? Codes(string id, string language) =>
        sets.TryGetValue(id, out var set) && set.Kind is not null
            ? set.Entries
                .OrderBy(e => e.Code, StringComparer.Ordinal)
                .Select(e => new ValueSetCode(e.Code, TitleOf(e.Titles, language) ?? e.Code, e.Pickable, e.Children.Count > 0, []))
                .ToList()
            : null;

    public IReadOnlyDictionary<string, string>? Titles(string id, IEnumerable<string> codes, string language)
    {
        if (!sets.TryGetValue(id, out var set))
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var code in codes)
        {
            if (set.ByCode.TryGetValue(code, out var entry))
            {
                result[code] = TitleOf(entry.Titles, language) ?? code;
            }
        }

        return result;
    }

    public IReadOnlyList<BodySiteQualifierAxisDto> QualifierAxes(string topographySetId, string bodySiteCode, string language)
    {
        if (!sets.TryGetValue(topographySetId, out var topography) || string.IsNullOrWhiteSpace(topography.System)
            || !systems.TryGetValue(topography.System, out var system))
        {
            return [];
        }

        var result = new List<BodySiteQualifierAxisDto>();
        foreach (var axis in system.AxesFor(bodySiteCode))
        {
            if (!sets.TryGetValue($"icdo-qual-{axis}", out var values) || values.QualifierAxis != axis)
            {
                continue;
            }

            var options = values.Entries
                .Where(e => e.Pickable)
                .Select(e => new BodySiteQualifierOptionDto(e.Code, e.System, TitleOf(e.Titles, language) ?? e.Code))
                .ToList();
            if (options.Count == 0)
            {
                continue;
            }

            result.Add(new BodySiteQualifierAxisDto(axis, TitleOf(values.Titles, language) ?? axis, options));
        }

        return result;
    }

    public bool ContainsQualifier(string axis, string code, string system) =>
        sets.TryGetValue($"icdo-qual-{axis}", out var set)
        && set.QualifierAxis == axis
        && set.ByCode.TryGetValue(code, out var entry)
        && entry.Pickable
        && string.Equals(entry.System, system, StringComparison.Ordinal);

    public string QualifierTitle(string language, string axis, string code, string system)
    {
        if (sets.TryGetValue($"icdo-qual-{axis}", out var set) && set.QualifierAxis == axis && set.ByCode.TryGetValue(code, out var entry)
            && string.Equals(entry.System, system, StringComparison.Ordinal))
        {
            return TitleOf(entry.Titles, language) ?? code;
        }

        return code;
    }

    private const int NoMatch = 4;

    // 0: the code starts with the text; 1: the title in the user's language starts with it; 2: every word is in that title; 3: every word is in the code
    // or in a title of any language; 4: no match. Case, accents, umlaut spellings and word parts do not matter (TextFold).
    private static int Score(ValueSetEntry entry, string[][] words, string[] whole, string language)
    {
        if (words.Length == 0)
        {
            return NoMatch;
        }

        if (whole.Any(w => entry.FoldedCode.StartsWith(w, StringComparison.Ordinal)))
        {
            return 0;
        }

        if (entry.Titles.TryGetValue(language, out var title))
        {
            var own = TextFold.Variants(title);
            if (own.Any(o => whole.Any(w => o.StartsWith(w, StringComparison.Ordinal))))
            {
                return 1;
            }

            if (words.All(w => own.Any(o => w.Any(v => o.Contains(v, StringComparison.Ordinal)))))
            {
                return 2;
            }
        }

        return words.All(w => w.Any(v => entry.FoldedCode.Contains(v, StringComparison.Ordinal) || entry.FoldedTitles.Any(t => t.Contains(v, StringComparison.Ordinal)))) ? 3 : NoMatch;
    }

    // The language asked for, else English, else any (an entry without a title shows its code at the caller).
    private static string? TitleOf(Dictionary<string, string> titles, string language) =>
        titles.TryGetValue(language, out var own) ? own : titles.TryGetValue("en", out var english) ? english : titles.Values.FirstOrDefault();

    private static List<string> PathOf(ValueSetEntry entry, string language)
    {
        var path = new List<string>();
        var current = entry.Parent;
        for (var step = 0; step < MaxPathSteps && current is not null; step++)
        {
            path.Insert(0, TitleOf(current.Titles, language) ?? current.Code);
            current = current.Parent;
        }

        return path;
    }
}

// Loads the catalog when the host starts, from configuration only. A failure here never stops the host.
internal sealed class ValueSetLoading(ValueSetCatalog catalog, IConfiguration configuration, ILogger<ValueSetLoading> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            catalog.Load(configuration[ValueSetCatalog.FolderKey]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The value sets could not be loaded ({Reason})", ex.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
