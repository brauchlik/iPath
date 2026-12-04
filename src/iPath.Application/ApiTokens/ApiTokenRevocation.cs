using iPath.Application.Abstractions;
using iPath.Domain.ApiTokens;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.ApiTokens;

public static class ApiTokenRevocation
{
    // The account is a recovery step's target, loses the Admin role, or is locked or banned: the tokens that act as it end for good (the subject
    // side), with one Revoked audit entry each. The own, signed-in password change does not call this.
    public static async Task RevokeAsSubjectAsync(IAppDbContext db, Guid accountId, string reason, string revokedBy, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var token in await db.ApiTokens.Where(t => t.AccountId == accountId && t.RevokedOn == null).ToListAsync(ct))
        {
            token.Revoke(now, revokedBy, reason);
        }
    }

    // TOKEN2: the tokens an admin made for other accounts end when the admin loses the Admin role or is recovered: a de-admined person must not
    // leave a working key behind. A token the admin made for itself is the subject side's.
    public static async Task RevokeCreatedByAsync(IAppDbContext db, Guid creatorId, string reason, string revokedBy, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var token in await db.ApiTokens.Where(t => t.CreatedById == creatorId && t.AccountId != creatorId && t.RevokedOn == null).ToListAsync(ct))
        {
            token.Revoke(now, revokedBy, reason);
        }
    }

    // The account became a system admin: the tokens that act as it and were made by someone else end.
    public static async Task RevokeMadeByOthersAsync(IAppDbContext db, Guid accountId, string reason, string revokedBy, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var token in await db.ApiTokens.Where(t => t.AccountId == accountId && t.CreatedById != accountId && t.RevokedOn == null).ToListAsync(ct))
        {
            token.Revoke(now, revokedBy, reason);
        }
    }

    // The account is a recovery step's target or lost the Admin role: both sides.
    public static async Task RevokeAllAsync(IAppDbContext db, Guid accountId, string reason, string creatorReason, string revokedBy, DateTimeOffset now, CancellationToken ct)
    {
        await RevokeAsSubjectAsync(db, accountId, reason, revokedBy, now, ct);
        await RevokeCreatedByAsync(db, accountId, creatorReason, revokedBy, now, ct);
    }
}
