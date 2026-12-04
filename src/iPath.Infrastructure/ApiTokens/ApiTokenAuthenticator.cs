using System.Security.Cryptography;
using System.Text;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Infrastructure.ApiTokens;

public sealed record AuthenticatedApiToken(Guid TokenId, string Name, Guid AccountId, IReadOnlyList<string> Scopes);

// RetryAfter: set with the Throttled refusal only.
public sealed record ApiTokenAuthentication(AuthenticatedApiToken? Token, Error? Refusal, TimeSpan? RetryAfter = null);

// The sign-in of an "ipt_" request, every request: the token's hash names a row that is not revoked and not expired, the account it acts as (the
// subject) passes the cookie's own check (User.ActRefusal), and the creator is still a system admin (ApiTokenPolicy: the Admin role); a subject other
// than the creator is no system admin. Roles are read, not trusted from a claim, so a demoted creator's token stops at once. One refusal code for all of it (the answer does not say which); a refusal of a token that exists is
// written to the audit with the reason. Scoped, with the request's context: it reads without tracking and writes LastUsedOn with one
// set-based update, at most once per granularity, so no audit field is stamped and a read does not write on every request.
public sealed class ApiTokenAuthenticator(
    AppDbContext db,
    UserManager<User> users,
    ApiTokenFailureThrottle throttle,
    ApiTokenAuditWriter audit,
    ApiTokenUsageCounter usage,
    TimeProvider time)
{
    public async Task<ApiTokenAuthentication> AuthenticateAsync(string secret, string clientKey, CancellationToken ct)
    {
        if (throttle.RetryAfter(clientKey) is { } wait)
        {
            return new(null, ApiTokenErrors.Throttled, wait);
        }

        var hash = BearerTokens.Hash(secret);
        var token = await db.ApiTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);

        // Defence in depth: the row was found by the hash through an index; compare the two hashes again in constant time.
        if (token is null || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token.TokenHash), Encoding.ASCII.GetBytes(hash)))
        {
            throttle.RecordFailure(clientKey);
            return new(null, ApiTokenErrors.Refused);
        }

        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        var reason = RefusalReason(token, now) ?? await AccountRefusalAsync(token, ct);
        if (reason is not null)
        {
            throttle.RecordFailure(clientKey);
            usage.Count(token.Id, ApiTokenUse.Refused);
            await audit.WriteAsync(ApiTokenAuditWriter.RefusedAction, token.Id, token.AccountId, new { token.Name, Reason = reason });
            return new(null, ApiTokenErrors.Refused);
        }

        if (token.LastUsedOn is null || now - token.LastUsedOn >= MobileSettings.LastUsedGranularity)
        {
            var threshold = now - MobileSettings.LastUsedGranularity;
            await db.ApiTokens
                .Where(t => t.Id == token.Id && (t.LastUsedOn == null || t.LastUsedOn <= threshold))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedOn, now), ct);
        }

        var known = token.ScopeList.Where(ApiScopes.IsKnown).ToList();
        return new(new AuthenticatedApiToken(token.Id, token.Name, token.AccountId, known), null);
    }

    private static string? RefusalReason(ApiToken token, DateTimeOffset now) =>
        token.RevokedOn is not null ? "Revoked" : token.IsExpired(now) ? "Expired" : null;

    private async Task<string?> AccountRefusalAsync(ApiToken token, CancellationToken ct)
    {
        var subject = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == token.AccountId, ct);
        if (subject is null || subject.ActRefusal() is not null)
        {
            return "AccountCannotAct";
        }

        if (token.CreatedById == token.AccountId)
        {
            return await users.IsInRoleAsync(subject, Roles.Admin) ? null : "NotAdmin";
        }

        var creator = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == token.CreatedById, ct);
        if (creator is null || !await users.IsInRoleAsync(creator, Roles.Admin))
        {
            return "CreatorNotAdmin";
        }

        return await users.IsInRoleAsync(subject, Roles.Admin) ? "SubjectIsAdmin" : null;
    }
}
