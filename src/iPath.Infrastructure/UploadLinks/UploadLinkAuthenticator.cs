using System.Security.Cryptography;
using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Audit;
using iPath.Application.Authorization;
using iPath.Application.Devices;
using iPath.Application.UploadLinks;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.UploadLinks;
using iPath.Infrastructure.ApiTokens;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.UploadLinks;

public sealed record AuthenticatedUploadLink(Guid LinkId, Guid CaseId, Guid CreatorId);

// RetryAfter: set with the Throttled refusal only.
public sealed record UploadLinkAuthentication(AuthenticatedUploadLink? Link, Error? Refusal, TimeSpan? RetryAfter = null);

// The same sliding count of refused "ipu_" tickets per client address as for API tokens (same settings), but its own counter: a wrong link never uses up an API token's budget.
public sealed class UploadLinkFailureThrottle(ApiTokenThrottleSettings settings, TimeProvider time)
    : FailureThrottle(settings.PermitLimit, settings.Window, time);

// The sign-in of an "ipu_" request, every request (UPLINK1): the ticket's hash names a row that is not revoked and not expired, its creator passes the cookie's own account check
// (User.ActRefusal: banned, locked, disabled, not taken over), and the creator may still upload to the link's case right now (UploadLinkAccess: the same check the upload endpoint makes, so a
// creator who left the group, a case that was withdrawn, removed or deleted ends the link). No foreign keys: this is where a missing case or account is noticed. The link has no
// rights of its own: the principal is the creator, and the guards in the host narrow it to the allowlist and to this case. One refusal code for all of it; a refusal of a link that
// exists is written to the audit with the reason (at most once per link and reason in five minutes). Scoped, with the request's context: it reads without tracking and writes
// LastUsedOn with one set-based update, at most once per granularity.
public sealed class UploadLinkAuthenticator(
    AppDbContext db,
    UserManager<User> users,
    UploadLinkFailureThrottle throttle,
    ApiTokenAuditWriter audit,
    ApiTokenUsedGate gate,
    TimeProvider time)
{
    public async Task<UploadLinkAuthentication> AuthenticateAsync(string secret, string clientKey, CancellationToken ct)
    {
        if (throttle.RetryAfter(clientKey) is { } wait)
        {
            return new(null, UploadLinkErrors.Throttled, wait);
        }

        var hash = BearerTokens.Hash(secret);
        var link = await db.UploadLinks.AsNoTracking().SingleOrDefaultAsync(l => l.TokenHash == hash, ct);

        // Defence in depth: the row was found by the hash through an index; compare the two hashes again in constant time.
        if (link is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(link.TokenHash), Encoding.ASCII.GetBytes(hash)))
        {
            throttle.RecordFailure(clientKey);
            return new(null, UploadLinkErrors.Refused);
        }

        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        var reason = link.RevokedOn is not null ? "Revoked" : link.IsExpired(now) ? "Expired" : await CreatorRefusalAsync(link, ct);
        if (reason is not null)
        {
            // A link whose creator or case stopped qualifying is over for good, not paused: the row is revoked here, so undoing the cause (the member comes back, the case is restored by a re-run
            // of the import) never revives it. A revoked or expired link needs nothing.
            if (link.RevokedOn is null && !link.IsExpired(now))
            {
                await db.UploadLinks
                    .Where(l => l.Id == link.Id && l.RevokedOn == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.RevokedOn, now).SetProperty(l => l.RevokedBy, ActingUser.System).SetProperty(l => l.RevokeReason, reason), ct);
            }

            // Not counted against the address: whoever sends a ticket that exists is its holder, not a guesser, and a converter that retries a dead link must not lock a whole office's address.
            if (gate.ShouldWrite(link.Id, "Refused", reason, StatusCodes.Status401Unauthorized))
            {
                await audit.WriteAsync(ApiTokenAuditWriter.RefusedAction, link.Id, link.CreatedById, new { link.CaseId, link.DisplayPrefix, Reason = reason }, DomainEventMappings.UploadLinkObjectType);
            }

            return new(null, UploadLinkErrors.Refused);
        }

        if (link.LastUsedOn is null || now - link.LastUsedOn >= MobileSettings.LastUsedGranularity)
        {
            var threshold = now - MobileSettings.LastUsedGranularity;
            await db.UploadLinks
                .Where(l => l.Id == link.Id && (l.LastUsedOn == null || l.LastUsedOn <= threshold))
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastUsedOn, now), ct);
        }

        return new(new AuthenticatedUploadLink(link.Id, link.CaseId, link.CreatedById), null);
    }

    private async Task<string?> CreatorRefusalAsync(UploadLink link, CancellationToken ct)
    {
        var creator = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == link.CreatedById, ct);
        if (creator is null)
        {
            return "CreatorGone";
        }

        if (creator.ActRefusal() is not null)
        {
            return "CreatorCannotAct";
        }

        var roles = await users.GetRolesAsync(creator);
        var actor = new Actor(creator.Id, roles.Contains(Roles.Admin), roles.Contains(Roles.Developer), null);
        return (await UploadLinkAccess.CheckAsync(db, actor, link.CaseId, ct)).IsFailure ? "CannotUploadToCase" : null;
    }
}
