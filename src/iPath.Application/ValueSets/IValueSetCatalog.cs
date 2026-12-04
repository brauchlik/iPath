using iPath.Domain.Common;

namespace iPath.Application.ValueSets;

public sealed record ValueSetInfo(string Id, string Kind, string Title, IReadOnlyList<string> Languages, int CodeCount);

public sealed record ValueSetCode(string Code, string Title, bool Pickable, bool HasChildren, IReadOnlyList<string> Path);

public sealed record ValueSetPage(IReadOnlyList<ValueSetCode> Items, int Total);

// K1c: the ICD-O value sets the server loaded from its configured folder at startup (reference data, the same for everybody). Without the
// folder, or for a set that did not load, every question answers "not loaded": callers then check the code pattern only.
public interface IValueSetCatalog
{
    // The last segment of the configured folder, never the full path; null when no folder is configured.
    string? FolderName { get; }

    IReadOnlyList<ValueSetInfo> List(string language);

    // Null: the catalog does not hold this id.
    ValueSetKind? KindOf(string id);

    bool Contains(string id, string code);

    // q: code prefix or title text at any level; without q, parent null lists the roots (a morphology set is flat: all codes) and a code lists its children.
    // Null: unknown id.
    ValueSetPage? Search(string id, string? query, string? parent, string language, int skip, int take);

    // AI1a: every code of the set in code order (not only the pickable ones; the caller filters), titles in the language asked for. Null: unknown id.
    IReadOnlyList<ValueSetCode>? Codes(string id, string language);

    // The titles of the codes the set holds (others are left out). Null: unknown id.
    IReadOnlyDictionary<string, string>? Titles(string id, IEnumerable<string> codes, string language);
}
