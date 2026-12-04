using System.Text.Json;
using iPath.Application.Audit;
using iPath.Application.CaseAssist;
using iPath.Domain.Audit;
using iPath.Domain.Common;
using iPath.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.CaseAssist;

// One entry per model call and per refusal before a call: Action "CaseAssist", ObjectType "Case", ObjectId the draft. Each is one insert through a
// scope and a context of its own (like the API token entries), so a request that fails is still recorded. The payload names counts, tokens and the
// outcome only: never text, codes, answers or image data.
public sealed class CaseAssistAuditWriter(IServiceScopeFactory scopes, TimeProvider time) : ICaseAssistAudit
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task WriteAsync(Guid userId, Guid caseId, AssistAuditEntry entry)
    {
        var payload = new
        {
            groupId = entry.GroupId,
            step = entry.Step,
            provider = entry.Provider,
            model = entry.Model,
            modelVersion = entry.ModelVersion,
            promptVersion = entry.PromptVersion,
            external = entry.External,
            inputTokens = entry.InputTokens,
            outputTokens = entry.OutputTokens,
            images = entry.Images,
            ms = entry.Ms,
            outcome = entry.Outcome,
            kept = new { site = entry.KeptSite, form = entry.KeptForm, answers = entry.KeptAnswers },
            dropped = entry.Dropped,
            leakHits = entry.LeakHits,
        };
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = OperationClock.TruncateToMicroseconds(time.GetUtcNow());
        db.Set<AuditLogEntry>().Add(new AuditLogEntry(
            Guid.CreateVersion7(now),
            now,
            userId.ToString(),
            "CaseAssist",
            DomainEventMappings.CaseObjectType,
            caseId.ToString(),
            JsonSerializer.Serialize(payload, Json)));
        await db.SaveChangesAsync(CancellationToken.None);
    }
}
