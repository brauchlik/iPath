using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.UploadLinks;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.UploadLinks;

// "May this account add files to this case right now": the one check, the same the upload endpoint makes (the caller sees the case, is one of its editors, and the case still takes
// files). The case page asks it before it makes a link; the link's sign-in asks it on every request for the creator, so a link of a creator who left the group, of a case that was
// withdrawn or removed, or of a case that is gone, does not work. Read-only: nothing is tracked.
public static class UploadLinkAccess
{
    public static async Task<Result<Case, Error>> CheckAsync(IAppDbContext db, Actor actor, Guid caseId, CancellationToken ct)
    {
        var found = await ContentAccess.VisibleCases(db, actor).AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        var rights = await ContentAccess.RightsAsync(db, actor, found, ct);
        if (!rights.IsEditor)
        {
            return AccessRules.Forbidden;
        }

        return rights.AddImages ? found : CaseErrors.InvalidTransition;
    }
}

public static class UploadLinkRevocation
{
    // The creator was locked, banned or disabled, or a recovery step threw the account's sessions out (the same steps that remove its devices and revoke its API tokens): its links end for good.
    public static async Task RevokeCreatedByAsync(IAppDbContext db, Guid creatorId, string reason, string revokedBy, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var link in await db.UploadLinks.Where(l => l.CreatedById == creatorId && l.RevokedOn == null).ToListAsync(ct))
        {
            link.Revoke(now, revokedBy, reason);
        }
    }

    // A case that is deleted takes its links along (discard, purge of a trashed draft).
    public static async Task RemoveOfCaseAsync(IAppDbContext db, Guid caseId, CancellationToken ct) =>
        db.UploadLinks.RemoveRange(await db.UploadLinks.Where(l => l.CaseId == caseId).ToListAsync(ct));
}
