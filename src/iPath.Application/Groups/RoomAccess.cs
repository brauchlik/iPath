using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// The room grant (CR1 rule table G): the one small check, next to ContentAccess, that lets a member of a live room read the case
// the room presents. It never widens ContentAccess: the normal routes do not call it, and it knows one case, the room's
// presented one (RoomStore.PresentedCase, which already knows that the caller is a member of a live room).
public static class RoomAccess
{
    // A case a room may present, and keep presenting: Published and not trashed (rule D1).
    public static IQueryable<Case> Presentable(IQueryable<Case> cases) =>
        cases.Where(c => c.State == CaseState.Published && c.TrashedOn == null);

    // The cases an owner may present now: the ones he sees, Published.
    public static IQueryable<Case> PresentableBy(IAppDbContext db, Actor actor) =>
        Presentable(ContentAccess.VisibleCases(db, actor));

    // The one case the room presents, if it still can be presented; everything a room member reads about the case starts here.
    public static IQueryable<Guid> PresentedCase(IAppDbContext db, Guid caseId) =>
        Presentable(db.Cases).Where(c => c.Id == caseId).Select(c => c.Id);
}
