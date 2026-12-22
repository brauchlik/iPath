using System.Text.Json;
using System.Text.RegularExpressions;
using iPath.Domain.Common;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.ValueSets;

public sealed record ValueSetLimits(long MaxFileBytes, int MaxEntries)
{
    public static readonly ValueSetLimits Default = new(8L * 1024 * 1024, 20_000);
}

internal sealed class ValueSetEntry(string code, bool pickable, string system)
{
    public string Code { get; } = code;

    public bool Pickable { get; } = pickable;

    public string System { get; } = system;

    public Dictionary<string, string> Titles { get; } = new(StringComparer.Ordinal);

    public ValueSetEntry? Parent { get; set; }

    public List<ValueSetEntry> Children { get; } = [];

    private string? foldedCode;
    private string[]? foldedTitles;

    public string FoldedCode => foldedCode ??= TextFold.Fold(Code);

    // Built on first search, after loading has filled Titles.
    public string[] FoldedTitles => foldedTitles ??= [.. Titles.Values.SelectMany(TextFold.Variants)];
}

internal sealed class LoadedValueSet(string id, ValueSetKind? kind, string? qualifierAxis = null)
{
    public string Id { get; } = id;

    public ValueSetKind? Kind { get; } = kind;

    public string? QualifierAxis { get; } = qualifierAxis;

    public string System { get; init; } = string.Empty;

    public Dictionary<string, string> Titles { get; } = new(StringComparer.Ordinal);

    public SortedSet<string> Languages { get; } = new(StringComparer.Ordinal);

    public List<ValueSetEntry> Entries { get; } = [];

    public Dictionary<string, ValueSetEntry> ByCode { get; } = new(StringComparer.Ordinal);

    public List<ValueSetEntry> Roots { get; } = [];
}

// BSQ1: the ICD-O concepts and the qualifier axes they inherit (a CodeSystem supplement adds the axes to the base system).
internal sealed class LoadedCodeSystem(string url)
{
    public string Url { get; } = url;

    public Dictionary<string, string> Parents { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, List<string>> Qualifiers { get; } = new(StringComparer.Ordinal);

    private const int MaxSteps = 64;

    public IReadOnlyList<string> AxesFor(string code)
    {
        var chain = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = code;
        while (current is not null && seen.Add(current) && chain.Count < MaxSteps)
        {
            chain.Add(current);
            current = Parents.GetValueOrDefault(current);
        }

        chain.Reverse();
        var axes = new List<string>();
        foreach (var item in chain)
        {
            if (!Qualifiers.TryGetValue(item, out var own))
            {
                continue;
            }

            foreach (var axis in own)
            {
                if (!axes.Contains(axis, StringComparer.Ordinal))
                {
                    axes.Add(axis);
                }
            }
        }

        return axes;
    }
}

internal sealed record ValueSetSnapshot(Dictionary<string, LoadedValueSet> Sets, Dictionary<string, LoadedCodeSystem> CodeSystems)
{
    public static readonly ValueSetSnapshot Empty = new(new(StringComparer.Ordinal), new(StringComparer.Ordinal));
}

// K1c: reads the ICD-O FHIR files from <folder>/ValueSet and <folder>/CodeSystem. The folder comes from the server's configuration only. A file that
// is too large, malformed or inconsistent is skipped with one warning that names the file and a fixed reason (never any content: a parser message can
// echo bytes of the file). A value set needs its base file (the file named like the set); the language files of the set only add titles for the codes the
// base holds, so a broken base file never leaves a partial set built from a translation. A set is registered whole or not at all; nothing here throws.
internal static partial class FhirValueSetLoader
{
    private const int MaxJsonDepth = 32;
    private const int MaxAncestorSteps = 16;
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    public static ValueSetSnapshot Load(string? folder, ValueSetLimits limits, ILogger logger)
    {
        var sets = new Dictionary<string, LoadedValueSet>(StringComparer.Ordinal);
        var empty = ValueSetSnapshot.Empty;
        if (string.IsNullOrWhiteSpace(folder))
        {
            logger.LogWarning("ValueSets:Folder is not configured (set ValueSets__Folder): no value-set titles, hierarchy or membership checks (codes are checked by their pattern only)");
            return empty;
        }

        try
        {
            if (!Directory.Exists(folder))
            {
                logger.LogWarning("The value-set folder does not exist: no value-set titles, hierarchy or membership checks");
                return empty;
            }

            var rawSystems = ReadCodeSystems(Path.Combine(folder, "CodeSystem"), limits, logger);
            var systems = MergeCodeSystems(rawSystems, logger);
            var parsed = ReadValueSets(Path.Combine(folder, "ValueSet"), limits, logger);
            if (systems.Count == 0 && parsed.Count == 0)
            {
                logger.LogWarning("The value-set folder holds no ValueSet or CodeSystem files (expected ValueSet/*.json and CodeSystem/*.json): no value-set titles, hierarchy or membership checks");
                return empty;
            }

            foreach (var group in parsed.GroupBy(p => p.Id).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                if (Build(group.OrderBy(p => IsBase(p) ? 0 : 1).ThenBy(p => p.Language == "en" ? 0 : 1).ThenBy(p => p.File, StringComparer.Ordinal).ToList(), systems, logger) is { } set)
                {
                    sets[set.Id] = set;
                }
            }

            logger.LogInformation(
                "ICD-O value sets loaded: {ValueSets} value sets ({Sets}), {CodeSystems} code systems, languages {Languages}",
                sets.Count,
                string.Join(", ", sets.Keys),
                systems.Count,
                string.Join(", ", sets.Values.SelectMany(s => s.Languages).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)));
            foreach (var id in new[] { ValueSetIds.DefaultMorphology, ValueSetIds.DefaultTopography }.Where(id => !sets.ContainsKey(id)))
            {
                logger.LogWarning("The default value set {Id} did not load: codes that rely on it are checked by their pattern only", id);
            }

            return new ValueSetSnapshot(sets, systems);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            logger.LogWarning("The value-set folder could not be read ({Reason}): no value-set titles, hierarchy or membership checks", ex.GetType().Name);
            return empty;
        }
    }

    private sealed record ParsedCodeSystem(string File, string Url, Dictionary<string, string> Parents, string? Supplements, Dictionary<string, List<string>> Qualifiers);

    private sealed record ParsedValueSet(string File, string Id, string Language, ValueSetKind? Kind, string? QualifierAxis, string? Title, string System, List<(string Code, string? Display, string System)> Entries);

    private static IEnumerable<string> JsonFiles(string directory, ValueSetLimits limits, ILogger logger)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.Ordinal))
        {
            var info = new FileInfo(path);
            var name = info.Name;
            if (!string.Equals(info.Extension, ".json", StringComparison.Ordinal))
            {
                continue;
            }

            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Attributes.HasFlag(FileAttributes.Directory))
            {
                Skip(logger, name, "not a regular file");
                continue;
            }

            if (info.Length > limits.MaxFileBytes)
            {
                Skip(logger, name, "file too large");
                continue;
            }

            yield return path;
        }
    }

    private static void Skip(ILogger logger, string file, string reason) =>
        logger.LogWarning("Value-set file {File} skipped: {Reason}", file, reason);

    private static JsonDocument? Open(string path, ILogger logger)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var bom = bytes.AsSpan().StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;
            return JsonDocument.Parse(bytes.AsMemory(bom), new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Skip(logger, Path.GetFileName(path), "unreadable or not valid JSON");
            return null;
        }
    }

    private static List<ParsedCodeSystem> ReadCodeSystems(string directory, ValueSetLimits limits, ILogger logger)
    {
        var result = new List<ParsedCodeSystem>();
        foreach (var path in JsonFiles(directory, limits, logger))
        {
            using var document = Open(path, logger);
            if (document is null)
            {
                continue;
            }

            ParsedCodeSystem? system;
            try
            {
                system = ParseCodeSystem(Path.GetFileName(path), document.RootElement, limits);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                Skip(logger, Path.GetFileName(path), "unreadable or not valid JSON");
                continue;
            }

            if (system is null)
            {
                Skip(logger, Path.GetFileName(path), "not a usable CodeSystem");
            }
            else if (result.Any(s => s.Url == system.Url))
            {
                Skip(logger, Path.GetFileName(path), "duplicate CodeSystem url");
            }
            else
            {
                result.Add(system);
            }
        }

        return result;
    }

    private static ParsedCodeSystem? ParseCodeSystem(string file, JsonElement root, ValueSetLimits limits)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "resourceType") != "CodeSystem" || Text(root, "url") is not { Length: > 0 } url
            || !root.TryGetProperty("concept", out var concepts) || concepts.ValueKind != JsonValueKind.Array || concepts.GetArrayLength() > limits.MaxEntries)
        {
            return null;
        }

        var content = Text(root, "content");
        var supplements = Text(root, "supplements");
        if (content == "supplement" && string.IsNullOrWhiteSpace(supplements))
        {
            return null;
        }

        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var qualifiers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var concept in concepts.EnumerateArray())
        {
            if (Text(concept, "code") is not { Length: > 0 } code)
            {
                return null;
            }

            if (concept.TryGetProperty("property", out var properties) && properties.ValueKind == JsonValueKind.Array)
            {
                foreach (var property in properties.EnumerateArray())
                {
                    if (Text(property, "code") == "parent" && Text(property, "valueCode") is { Length: > 0 } parent && content != "supplement")
                    {
                        parents[code] = parent;
                    }
                    else if (Text(property, "code") == "qualifier" && Text(property, "valueCode") is { Length: > 0 } axis)
                    {
                        if (!qualifiers.TryGetValue(code, out var list))
                        {
                            list = [];
                            qualifiers[code] = list;
                        }

                        if (!list.Contains(axis, StringComparer.Ordinal))
                        {
                            list.Add(axis);
                        }
                    }
                }
            }
        }

        return new ParsedCodeSystem(file, url, parents, content == "supplement" ? supplements : null, qualifiers);
    }

    private static Dictionary<string, LoadedCodeSystem> MergeCodeSystems(List<ParsedCodeSystem> raw, ILogger logger)
    {
        var systems = new Dictionary<string, LoadedCodeSystem>(StringComparer.Ordinal);
        foreach (var parsed in raw.Where(p => p.Supplements is null))
        {
            if (systems.TryGetValue(parsed.Url, out var existing))
            {
                if (parsed.Parents.Count > 0 || parsed.Qualifiers.Count > 0)
                {
                    Skip(logger, parsed.File, "duplicate CodeSystem url");
                }

                continue;
            }

            var system = new LoadedCodeSystem(parsed.Url);
            foreach (var pair in parsed.Parents)
            {
                system.Parents[pair.Key] = pair.Value;
            }

            foreach (var pair in parsed.Qualifiers)
            {
                system.Qualifiers[pair.Key] = [.. pair.Value];
            }

            systems[parsed.Url] = system;
        }

        foreach (var parsed in raw.Where(p => p.Supplements is not null))
        {
            if (!systems.TryGetValue(parsed.Supplements!, out var system))
            {
                Skip(logger, parsed.File, "supplement has no base CodeSystem");
                continue;
            }

            foreach (var pair in parsed.Qualifiers)
            {
                if (!system.Qualifiers.TryGetValue(pair.Key, out var list))
                {
                    list = [];
                    system.Qualifiers[pair.Key] = list;
                }

                foreach (var axis in pair.Value)
                {
                    if (!list.Contains(axis, StringComparer.Ordinal))
                    {
                        list.Add(axis);
                    }
                }
            }
        }

        return systems;
    }

    private static List<ParsedValueSet> ReadValueSets(string directory, ValueSetLimits limits, ILogger logger)
    {
        var result = new List<ParsedValueSet>();
        foreach (var path in JsonFiles(directory, limits, logger))
        {
            using var document = Open(path, logger);
            if (document is null)
            {
                continue;
            }

            var name = Path.GetFileName(path);
            ParsedValueSet? parsed;
            try
            {
                parsed = ParseValueSet(name, document.RootElement, limits);
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException)
            {
                Skip(logger, name, "unreadable or not valid JSON");
                continue;
            }

            if (parsed is null)
            {
                Skip(logger, name, "not a usable ValueSet");
            }
            else
            {
                result.Add(parsed);
            }
        }

        return result;
    }

    private static ParsedValueSet? ParseValueSet(string file, JsonElement root, ValueSetLimits limits)
    {
        if (root.ValueKind != JsonValueKind.Object || Text(root, "resourceType") != "ValueSet"
            || !root.TryGetProperty("expansion", out var expansion) || expansion.ValueKind != JsonValueKind.Object
            || !expansion.TryGetProperty("contains", out var contains) || contains.ValueKind != JsonValueKind.Array
            || contains.GetArrayLength() > limits.MaxEntries)
        {
            return null;
        }

        var language = DisplayLanguage(root, expansion);
        var stem = Path.GetFileNameWithoutExtension(file);
        var suffix = LanguageSuffix().Match(stem);
        var id = suffix.Success && suffix.Groups["lang"].Value == language ? suffix.Groups["base"].Value : stem;
        if (id.Length > ValueSetIds.MaxIdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
        {
            return null;
        }

        var qualifierAxis = id.StartsWith("icdo-qual-", StringComparison.Ordinal) ? id["icdo-qual-".Length..] : null;
        if (qualifierAxis is { Length: 0 })
        {
            qualifierAxis = null;
        }

        var kind = KindOf(root);
        if (kind is null && qualifierAxis is null)
        {
            return null;
        }

        var system = ComposeSystem(root) ?? string.Empty;
        var entries = new List<(string Code, string? Display, string System)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in contains.EnumerateArray())
        {
            if (Text(item, "code") is not { Length: > 0 } code || !seen.Add(code))
            {
                return null;
            }

            entries.Add((code, Text(item, "display"), Text(item, "system") ?? system));
        }

        return new ParsedValueSet(file, id, language, kind, qualifierAxis, Text(root, "title"), system, entries);
    }

    private static string? ComposeSystem(JsonElement root) =>
        root.TryGetProperty("compose", out var compose) && compose.ValueKind == JsonValueKind.Object
        && compose.TryGetProperty("include", out var include) && include.ValueKind == JsonValueKind.Array
        && include.EnumerateArray().Select(i => Text(i, "system")).FirstOrDefault(s => s is not null) is { } system
            ? system
            : null;

    // compose.include[].filter: concept descendent-of M (morphology) or T (topography).
    private static ValueSetKind? KindOf(JsonElement root)
    {
        if (!root.TryGetProperty("compose", out var compose) || compose.ValueKind != JsonValueKind.Object
            || !compose.TryGetProperty("include", out var include) || include.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in include.EnumerateArray())
        {
            if (!item.TryGetProperty("filter", out var filters) || filters.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var filter in filters.EnumerateArray())
            {
                if (Text(filter, "property") == "concept" && Text(filter, "op") == "descendent-of")
                {
                    switch (Text(filter, "value"))
                    {
                        case "M":
                            return ValueSetKind.Morphology;
                        case "T":
                            return ValueSetKind.Topography;
                    }
                }
            }
        }

        return null;
    }

    private static string DisplayLanguage(JsonElement root, JsonElement expansion)
    {
        if (expansion.TryGetProperty("parameter", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
        {
            foreach (var parameter in parameters.EnumerateArray())
            {
                if (Text(parameter, "name") == "displayLanguage" && Text(parameter, "valueString") is { } value && LanguagePattern().IsMatch(value))
                {
                    return value;
                }
            }
        }

        return Text(root, "language") is { } language && LanguagePattern().IsMatch(language) ? language : "en";
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool IsBase(ParsedValueSet file) => string.Equals(Path.GetFileNameWithoutExtension(file.File), file.Id, StringComparison.Ordinal);

    // files: the base file first (if there is one), then English, then by name.
    private static LoadedValueSet? Build(List<ParsedValueSet> files, Dictionary<string, LoadedCodeSystem> systems, ILogger logger)
    {
        var first = files[0];
        if (!IsBase(first))
        {
            foreach (var file in files)
            {
                Skip(logger, file.File, "the value set has no usable base file");
            }

            return null;
        }

        var set = new LoadedValueSet(first.Id, first.Kind, first.QualifierAxis) { System = first.System };
        foreach (var file in files)
        {
            if (file.Kind != first.Kind || file.QualifierAxis != first.QualifierAxis)
            {
                Skip(logger, file.File, "kind differs from the base file of the value set");
                continue;
            }

            if (!set.Languages.Add(file.Language))
            {
                Skip(logger, file.File, "duplicate value set id and language");
                continue;
            }

            if (file.Title is { Length: > 0 } title)
            {
                set.Titles[file.Language] = title;
            }

            foreach (var (code, display, systemOfCode) in file.Entries)
            {
                if (!set.ByCode.TryGetValue(code, out var entry))
                {
                    if (!ReferenceEquals(file, first))
                    {
                        continue;
                    }

                    entry = new ValueSetEntry(code, IsPickable(first.Kind, first.QualifierAxis, code), string.IsNullOrWhiteSpace(systemOfCode) ? first.System : systemOfCode);
                    set.ByCode[code] = entry;
                    set.Entries.Add(entry);
                }

                if (!string.IsNullOrWhiteSpace(display))
                {
                    entry.Titles[file.Language] = display;
                }
            }
        }

        if (first.Kind == ValueSetKind.Topography)
        {
            var parents = systems.GetValueOrDefault(first.System)?.Parents;
            foreach (var entry in set.Entries)
            {
                entry.Parent = NearestAncestor(entry.Code, parents, set.ByCode);
            }

            foreach (var entry in set.Entries.Where(e => ReturnsToItself(e, set.Entries.Count)))
            {
                entry.Parent = null;
            }

            foreach (var entry in set.Entries)
            {
                (entry.Parent?.Children ?? set.Roots).Add(entry);
            }
        }

        return set;
    }

    // A cycle in the parent links (a code under itself, or two codes under each other) would leave its members unreachable from any root: the entry that closes it becomes a root.
    private static bool ReturnsToItself(ValueSetEntry entry, int limit)
    {
        var current = entry.Parent;
        for (var step = 0; step < limit && current is not null; step++)
        {
            if (ReferenceEquals(current, entry))
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
    }

    private static ValueSetEntry? NearestAncestor(string code, Dictionary<string, string>? parents, Dictionary<string, ValueSetEntry> inSet)
    {
        var current = code;
        for (var step = 0; step < MaxAncestorSteps && parents is not null && parents.TryGetValue(current, out var parent); step++)
        {
            if (parent != code && inSet.TryGetValue(parent, out var found))
            {
                return found;
            }

            current = parent;
        }

        return null;
    }

    private static bool IsPickable(ValueSetKind? kind, string? qualifierAxis, string code) =>
        qualifierAxis is not null || (kind == ValueSetKind.Morphology ? Morphology.Parse(code) == code : Topography.Parse(code) == code);

    [GeneratedRegex("^(?<base>.+)-(?<lang>[a-z]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguageSuffix();

    [GeneratedRegex("^[a-z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();
}
