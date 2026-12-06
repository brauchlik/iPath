using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Authorization;
using iPath.Domain.Audit;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

// S1 (rules E1 to E3): a read-only list over the audit table. What happened, to what, when, by whom; never the payload.
// By: the display-safe user name (null: "iPath user", or a system action: BySystem).
//
// SIGNIN1: the one exception to "never the payload" is a sign-in row (object type SignIn): its stored fields are codes and counters, read into SignIn.
// A row of any other type has no SignIn member at all. Address is there only when the system setting "Record the network address of sign-ins" was on when the entry was written.
public sealed record EventRow(Guid Id, DateTimeOffset OccurredOn, string ObjectType, string ObjectId, string Action, string? By, bool BySystem, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] SignInDetail? SignIn = null);

public sealed record SignInDetail(string? Method, bool? TwoFactor, string? Reason, string? Address, bool Capped);

public sealed record EventChipCounts(int All, IReadOnlyDictionary<string, int> ByObjectType);

// Search: part of the object id or the action. ObjectType: one chip (exact). From, To: the period (From included, To excluded).
public sealed record SearchEvents(
    string? Search,
    string? ObjectType,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Page = 1,
    int PageSize = 25) : IQuery<Result<PagedResult<EventRow>, Error>>;

public sealed record CountEvents(string? Search, DateTimeOffset? From, DateTimeOffset? To) : IQuery<Result<EventChipCounts, Error>>;

internal static class EventLogQueries
{
    public const int MaxSearchLength = 100;

    public static IQueryable<AuditLogEntry> Narrow(IQueryable<AuditLogEntry> entries, string? search, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start)
        {
            entries = entries.Where(e => e.OccurredOn >= start);
        }

        if (to is { } end)
        {
            entries = entries.Where(e => e.OccurredOn < end);
        }

        var needle = search?.Trim();
        if (!string.IsNullOrEmpty(needle))
        {
            needle = needle.Length > MaxSearchLength ? needle[..MaxSearchLength] : needle;
            entries = entries.Where(e => e.ObjectId.Contains(needle) || e.Action.Contains(needle));
        }

        return entries;
    }
}

public static class SearchEventsHandler
{
    public static async Task<Result<PagedResult<EventRow>, Error>> Handle(SearchEvents query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewEventLog, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var entries = EventLogQueries.Narrow(db.AuditLog, query.Search, query.From, query.To);
        if (!string.IsNullOrWhiteSpace(query.ObjectType))
        {
            var type = query.ObjectType.Trim();
            entries = entries.Where(e => e.ObjectType == type);
        }

        var total = await entries.CountAsync(ct);
        var page = await entries
            .OrderByDescending(e => e.OccurredOn)
            .ThenByDescending(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(e => new { e.Id, e.OccurredOn, e.ObjectType, e.ObjectId, e.Action, e.UserId })
            .ToListAsync(ct);

        var ids = page.Select(e => Guid.TryParse(e.UserId, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().ToList();
        var names = ids.Count == 0
            ? []
            : await db.UserNames.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => PersonNames.ShownUserName(u.UserName), ct);
        var signInIds = page.Where(e => e.ObjectType == DomainEventMappings.SignInObjectType).Select(e => e.Id).ToList();
        var signIns = signInIds.Count == 0
            ? []
            : (await db.AuditLog.Where(e => signInIds.Contains(e.Id)).Select(e => new { e.Id, e.Payload }).ToListAsync(ct))
                .ToDictionary(e => e.Id, e => SignInDetailOf(e.Payload));
        var rows = page
            .Select(e => Guid.TryParse(e.UserId, out var id)
                ? new EventRow(e.Id, e.OccurredOn, e.ObjectType, e.ObjectId, e.Action, names.GetValueOrDefault(id), false, signIns.GetValueOrDefault(e.Id))
                : new EventRow(e.Id, e.OccurredOn, e.ObjectType, e.ObjectId, e.Action, null, true, signIns.GetValueOrDefault(e.Id)))
            .ToList();
        return new PagedResult<EventRow>(rows, query.Page, query.PageSize, total);
    }

    // Only the keys SignInAudit writes are read; anything else in the json is ignored.
    private static SignInDetail SignInDetailOf(string payload)
    {
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        var root = json.RootElement;
        string? Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        return new SignInDetail(
            Text("Method"),
            root.TryGetProperty("TwoFactor", out var two) && two.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? two.GetBoolean() : null,
            Text("Reason"),
            Text("Address"),
            root.TryGetProperty("Capped", out var capped) && capped.ValueKind == System.Text.Json.JsonValueKind.True);
    }
}

public static class CountEventsHandler
{
    public static async Task<Result<EventChipCounts, Error>> Handle(CountEvents query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewEventLog, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var entries = EventLogQueries.Narrow(db.AuditLog, query.Search, query.From, query.To);
        var byType = await entries.GroupBy(e => e.ObjectType).Select(g => new { Type = g.Key, Count = g.Count() }).ToListAsync(ct);
        return new EventChipCounts(byType.Sum(g => g.Count), byType.ToDictionary(g => g.Type, g => g.Count));
    }
}
