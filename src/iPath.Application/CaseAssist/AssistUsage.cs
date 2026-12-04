using System.Text.Json;
using iPath.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.CaseAssist;

// Today's (UTC) model calls and their tokens against the caps of the whole site.
public sealed record AssistUsageDto(int Calls, long Tokens, int MaxCalls, long MaxTokens)
{
    public bool CapReached => Calls >= MaxCalls || Tokens >= MaxTokens;
}

internal static class AssistUsage
{
    public const string Action = "CaseAssist";
    public const string CaseObjectType = "Case";

    // Counted from the audit entries (an entry with a step is one model call): it survives restarts, and local models count too (they protect the GPU).
    public static async Task<AssistUsageDto> TodayAsync(IAppDbContext db, AssistLimits limits, DateTimeOffset now, CancellationToken ct)
    {
        var dayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var payloads = await db.AuditLog.AsNoTracking()
            .Where(e => e.Action == Action && e.ObjectType == CaseObjectType && e.OccurredOn >= dayStart)
            .Select(e => e.Payload)
            .ToListAsync(ct);
        var calls = 0;
        long tokens = 0;
        foreach (var payload in payloads)
        {
            try
            {
                using var document = JsonDocument.Parse(payload);
                var root = document.RootElement;
                if (root.TryGetProperty("step", out var step) && step.ValueKind == JsonValueKind.String)
                {
                    calls++;
                    tokens += Number(root, "inputTokens") + Number(root, "outputTokens");
                }
            }
            catch (JsonException)
            {
            }
        }

        return new AssistUsageDto(calls, tokens, limits.DailyCalls, limits.DailyTokens);
    }

    private static long Number(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;
}
