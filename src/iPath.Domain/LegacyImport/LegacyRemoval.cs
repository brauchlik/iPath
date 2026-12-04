using iPath.Domain.Common;

namespace iPath.Domain.LegacyImport;

public enum LegacyRemovalKind
{
    Member,
    Moderator,
    Comment,
    Document,
}

// A row of the legacy import that was removed in iPath (P1b fix round, decision 1). Since OW1 every kind is information only:
// the content re-import brings the row back while the old system has it and deletes its Comment or Document removal row;
// the structure import re-adds members by the maintainer's rule (2 Nov). Members and moderators: the legacy group and the legacy user id. Comments and documents: their
// legacy id, which is unique on its own, with LegacyGroupId 0.
public sealed class LegacyRemoval : AuditableEntity
{
    private LegacyRemoval(Guid id, LegacyRemovalKind kind, int legacyGroupId, int legacyId) : base(id)
    {
        Kind = kind;
        LegacyGroupId = legacyGroupId;
        LegacyId = legacyId;
    }

    public LegacyRemovalKind Kind { get; private set; }

    public int LegacyGroupId { get; private set; }

    public int LegacyId { get; private set; }

    public static LegacyRemoval OfGroupUser(Guid id, LegacyRemovalKind kind, int legacyGroupId, int legacyUserId) =>
        new(id, kind, legacyGroupId, legacyUserId);

    public static LegacyRemoval OfContent(Guid id, LegacyRemovalKind kind, int legacyId) => new(id, kind, 0, legacyId);
}
