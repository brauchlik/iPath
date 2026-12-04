using System.Text.Json;
using iPath.Application.Audit;
using iPath.Domain.Audit;
using iPath.Domain.Common;
using iPath.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.ApiTokens;

// The "Used" and "Refused" entries of an API token (TOKEN1) and the "Refused" entry of an upload link (UPLINK1, the object type says which): not changes of an entity, so not domain events. Each is one insert through a
// scope and a context of its own, independent of the request's save, so a request that fails is still recorded. The payload never holds the
// secret or its hash.
public sealed class ApiTokenAuditWriter(IServiceScopeFactory scopes, TimeProvider time)
{
    public const string UsedAction = "Used";
    public const string RefusedAction = "Refused";

    public async Task WriteAsync(string action, Guid tokenId, Guid accountId, object payload, string objectType = DomainEventMappings.ApiTokenObjectType)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        db.Set<AuditLogEntry>().Add(new AuditLogEntry(
            Guid.CreateVersion7(now),
            now,
            accountId.ToString(),
            action,
            objectType,
            tokenId.ToString(),
            JsonSerializer.Serialize(payload)));
        await db.SaveChangesAsync(CancellationToken.None);
    }
}
