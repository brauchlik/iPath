using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// When a user last opened a case: one row per (user, case), the model of the "new" and "new comments" markers
// (the maintainer's finding 5, legacy table lastvisit). Only ever moves forward, so an older time (a re-import of an old legacy
// row, a late request) never hides a newer visit.
public sealed class CaseVisit : AuditableEntity
{
    private CaseVisit(Guid id, Guid userId, Guid caseId, DateTimeOffset lastVisitedOn) : base(id)
    {
        UserId = userId;
        CaseId = caseId;
        LastVisitedOn = lastVisitedOn;
    }

    public Guid UserId { get; private set; }

    public Guid CaseId { get; private set; }

    public DateTimeOffset LastVisitedOn { get; private set; }

    public static CaseVisit Record(Guid id, Guid userId, Guid caseId, DateTimeOffset visitedOn) => new(id, userId, caseId, visitedOn);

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
