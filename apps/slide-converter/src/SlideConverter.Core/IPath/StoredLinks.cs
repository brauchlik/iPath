using System.Text.Json;

namespace SlideConverter;

/// <summary>One kept link: the case it belongs to (host + case id, see <see cref="TargetKeys"/>) and the link text with its ticket.</summary>
public sealed record StoredLink(string? Key, string Link)
{
    /// <summary>The ticket must never reach a log by accident.</summary>
    public override string ToString() => "StoredLink";
}

/// <summary>
/// The text the link store protects: the list of case links the converter keeps between runs and which of them is the active one
/// (the one new Slide Scans use). One blob for all links (DPAPI file, Secret Service item or owner-only file). The text of a link of
/// the version before this one (a single link, no list) is still read.
/// </summary>
public static class StoredLinks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Blob(int V, string? Active, List<StoredLink>? Links);

    public static string Serialize(IReadOnlyList<StoredLink> links, string? activeKey) =>
        JsonSerializer.Serialize(new Blob(2, activeKey, [.. links]), Json);

    /// <summary>The links of a stored text; the active key is null when none is marked (or for a single link of the older version, which is the active one).</summary>
    public static (IReadOnlyList<StoredLink> Links, string? ActiveKey) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ([], null);
        }
        var trimmed = text.Trim();
        if (!trimmed.StartsWith('{'))
        {
            return ([new StoredLink(null, trimmed)], null);
        }
        try
        {
            var blob = JsonSerializer.Deserialize<Blob>(trimmed, Json);
            var links = blob?.Links?.Where(l => !string.IsNullOrWhiteSpace(l?.Link)).ToList() ?? [];
            return (links, blob?.Active);
        }
        catch (JsonException)
        {
            return ([], null);
        }
    }
}

/// <summary>A case is identified by the server it lives on and its id: the same host and case again is the same target (a new link replaces the ticket).</summary>
public static class TargetKeys
{
    public static string Of(string host, Guid caseId) => $"{host}/{caseId:D}";
}
