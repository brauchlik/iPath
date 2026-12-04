using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// When a user last opened a document of a case (an image, a folder, an external slide): one row per (user, document),
// from the legacy lastvisit rows of child objects (P1d fix round). Only ever moves forward, like CaseVisit. The UI uses
// case visits only for now.
public sealed class CaseDocumentVisit : AuditableEntity
{
    private CaseDocumentVisit(Guid id, Guid userId, Guid documentId, DateTimeOffset lastVisitedOn) : base(id)
    {
        UserId = userId;
        DocumentId = documentId;
        LastVisitedOn = lastVisitedOn;
    }

    public Guid UserId { get; private set; }

    public Guid DocumentId { get; private set; }

    public DateTimeOffset LastVisitedOn { get; private set; }

    public static CaseDocumentVisit Record(Guid id, Guid userId, Guid documentId, DateTimeOffset visitedOn) => new(id, userId, documentId, visitedOn);

    // False: the visit is not newer than the one stored; nothing changes.
    public bool Visit(DateTimeOffset visitedOn)
    {
        if (visitedOn <= LastVisitedOn)
        {
            return false;
        }

        LastVisitedOn = visitedOn;
        return true;
    }
}
