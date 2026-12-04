using iPath.Domain.LegacyImport;

namespace iPath.Application.LegacyImport;

public sealed record LegacyCommunityRef(int LegacyId, string Name);

// A group of the old iPath as the /dev list shows it. CaseCount: cases not deleted; LastActivity: the newest object.
public sealed record LegacyGroupInfo(
    int LegacyId,
    string Name,
    IReadOnlyList<LegacyCommunityRef> Communities,
    int CaseCount,
    int MemberCount,
    DateTimeOffset? LastActivity);

// The legacy database, read-only ("ConnectionStrings:LegacyIPath", user secrets or environment only).
public interface ILegacyGroupDirectory
{
    bool IsConfigured { get; }

    // Search: part of the name, any case; ordered by name, then id.
    Task<(IReadOnlyList<LegacyGroupInfo> Items, int TotalCount)> ListGroupsAsync(string? search, int page, int pageSize, CancellationToken ct);

    Task<LegacyGroupInfo?> FindGroupAsync(int legacyGroupId, CancellationToken ct);
}

// The maintainer's decisions that live in configuration, never in the repository ("LegacyImport:HomeCommunityByGroup:{group id}"
// = community id, both legacy ids; "LegacyImport:DefaultCommunityName").
public sealed record LegacyImportOptions(IReadOnlyDictionary<int, int> HomeCommunityByGroup, string DefaultCommunityName)
{
    public const string DefaultName = "iPath";
}

public enum HomeCommunityKind
{
    // A legacy community (CommunityLegacyId).
    Legacy,

    // The system's default community, created by the import when there is none.
    SystemDefault,

    // Several links and no mapping entry: the import refuses the group.
    Undecided,
}

public sealed record HomeCommunityDecision(HomeCommunityKind Kind, int? CommunityLegacyId);

// The maintainer's home-community rule (P1b decision 4): a mapping entry wins; else a single link; else no link takes the system
// default; several links without a mapping entry are not guessed.
public static class LegacyHomeCommunity
{
    public static HomeCommunityDecision Decide(int legacyGroupId, IReadOnlyCollection<int> linkedCommunities, LegacyImportOptions options) =>
        options.HomeCommunityByGroup.TryGetValue(legacyGroupId, out var mapped) ? new(HomeCommunityKind.Legacy, mapped)
        : linkedCommunities.Distinct().ToList() switch
        {
            [] => new(HomeCommunityKind.SystemDefault, null),
            [var single] => new(HomeCommunityKind.Legacy, single),
            _ => new(HomeCommunityKind.Undecided, null),
        };
}

public sealed record LegacyImageKey(int ObjectId, string? FileName, string? OriginalName);

// The read-only source of legacy image originals (the migration store, doc 31 §1), keyed by the legacy object id.
// OpenAsync answers null for a missing object and throws for one that cannot be read.
public interface ILegacyImageSource
{
    bool IsConfigured { get; }

    Task<Stream?> OpenAsync(LegacyImageKey key, CancellationToken ct);
}

// Queues the job of a run in the handler's unit of work, so the run and its job commit together.
public interface ILegacyImportQueue
{
    void Enqueue(LegacyImportRun run);
}
