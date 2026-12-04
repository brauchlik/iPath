using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Authorization;
using iPath.Domain.Accounts;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.ApiTokens;

// TOKEN3: the admin view of how API tokens are used. Read only, system admin only (Permission.ManageApiTokens), no step-up (nothing is changed).

// Reads, Writes, Refused: the counts of the period (ApiTokenUsageDay). Unused: no request at all in the period.
public sealed record ApiTokenUsageRow(
    Guid Id,
    string Name,
    string DisplayPrefix,
    ApiTokenPerson ActsAs,
    ApiTokenPerson CreatedBy,
    DateTimeOffset? LastUsedOn,
    string State,
    int Reads,
    int Writes,
    int Refused,
    bool Unused);

public sealed record ApiTokenUsageTotal(int Reads, int Writes, int Refused);

// From and To: the first and the last UTC day of the period, both included (To is today).
public sealed record ApiTokenUsageDto(string Period, DateOnly From, DateOnly To, IReadOnlyList<ApiTokenUsageRow> Rows, ApiTokenUsageTotal Total);

public static class ApiTokenUsagePeriods
{
    public const string Default = "7d";

    public static int? Days(string? period) => (period ?? Default) switch
    {
        "7d" => 7,
        "30d" => 30,
        "90d" => 90,
        _ => null,
    };
}

public sealed record GetApiTokenUsage(string? Period) : IQuery<Result<ApiTokenUsageDto, Error>>;

// One row per token that is not revoked, and per revoked token that was used in the period. Today counts as a day of the period (7d is today and the six days
// before). The counts are what has been flushed to the table (at most about a minute behind).
public static class GetApiTokenUsageHandler
{
    public static async Task<Result<ApiTokenUsageDto, Error>> Handle(
        GetApiTokenUsage query,
        IAuthorizer authorizer,
        IAppDbContext db,
        UserManager<User> users,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (ApiTokenUsagePeriods.Days(query.Period) is not { } days)
        {
            return ApiTokenErrors.PeriodInvalid;
        }

        var now = clock.UtcNow;
        var to = DateOnly.FromDateTime(now.UtcDateTime);
        var from = to.AddDays(1 - days);
        var counts = await db.ApiTokenUsage.AsNoTracking()
            .Where(u => u.Day >= from && u.Day <= to)
            .GroupBy(u => u.TokenId)
            .Select(g => new { TokenId = g.Key, Reads = g.Sum(u => u.Reads), Writes = g.Sum(u => u.Writes), Refused = g.Sum(u => u.Refused) })
            .ToDictionaryAsync(c => c.TokenId, ct);
        var tokens = await db.ApiTokens.AsNoTracking().Where(t => t.RevokedOn == null || counts.Keys.Contains(t.Id)).ToListAsync(ct);
        var view = await ApiTokenViews.LoadAsync(db, users, tokens, ct);

        var rows = tokens
            .Select(t =>
            {
                counts.TryGetValue(t.Id, out var c);
                var (reads, writes, refused) = (c?.Reads ?? 0, c?.Writes ?? 0, c?.Refused ?? 0);
                return new ApiTokenUsageRow(t.Id, t.Name, t.DisplayPrefix, view.Person(t.AccountId), view.Person(t.CreatedById), t.LastUsedOn, view.State(t, now), reads, writes, refused, reads + writes + refused == 0);
            })
            .OrderByDescending(r => r.Reads + r.Writes + r.Refused)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new ApiTokenUsageDto(query.Period ?? ApiTokenUsagePeriods.Default, from, to, rows, new ApiTokenUsageTotal(rows.Sum(r => r.Reads), rows.Sum(r => r.Writes), rows.Sum(r => r.Refused)));
    }
}

// Kind: "Used" (a request of the token, as the sampled "Used" audit entry records it), "Refused" (a refusal of a token that exists: Reason) or "Change" (an audit
// entry that a write of the token caused: Action, ObjectType and ObjectId say what it changed, never the content). Method, Route (the route pattern) and
// Status are set for "Used".
public sealed record ApiTokenLogRow(
    Guid Id,
    DateTimeOffset OccurredOn,
    string Kind,
    string? Method,
    string? Route,
    int? Status,
    string? Reason,
    string? Action,
    string? ObjectType,
    string? ObjectId);

public sealed record GetApiTokenLog(Guid TokenId, int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<ApiTokenLogRow>, Error>>;

// The token's actions, newest first: its "Used" and "Refused" entries (the audit object is the token), and the audit entries of the changes its writes made
// (the entry's payload names the token: AppDbContext.WithCredential). Nothing before the token existed is looked at. The payload is read here only to pick
// out method, route pattern, status and reason; it is never passed on.
public static class GetApiTokenLogHandler
{
    public static async Task<Result<PagedResult<ApiTokenLogRow>, Error>> Handle(GetApiTokenLog query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageApiTokens, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var token = await db.ApiTokens.AsNoTracking().Where(t => t.Id == query.TokenId).Select(t => new { t.Id, t.CreatedOn }).SingleOrDefaultAsync(ct);
        if (token is null)
        {
            return ApiTokenErrors.NotFound;
        }

        var id = token.Id.ToString();
        var marker = $"\"apiTokenId\":\"{id}\"";
        var entries = db.AuditLog.AsNoTracking().Where(e => e.OccurredOn >= token.CreatedOn
            && ((e.ObjectType == DomainEventMappings.ApiTokenObjectType && e.ObjectId == id && (e.Action == ApiTokenLogKinds.Used || e.Action == ApiTokenLogKinds.Refused))
                || e.Payload.Contains(marker)));
        var total = await entries.CountAsync(ct);
        var page = await entries
            .OrderByDescending(e => e.OccurredOn)
            .ThenByDescending(e => e.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);
        return new PagedResult<ApiTokenLogRow>(page.Select(e => Row(e, id)).ToList(), query.Page, query.PageSize, total);
    }

    private static ApiTokenLogRow Row(Domain.Audit.AuditLogEntry e, string tokenId)
    {
        var ofToken = e.ObjectType == DomainEventMappings.ApiTokenObjectType && e.ObjectId == tokenId;
        if (!ofToken)
        {
            return new ApiTokenLogRow(e.Id, e.OccurredOn, ApiTokenLogKinds.Change, null, null, null, null, e.Action, e.ObjectType, e.ObjectId);
        }

        using var payload = Parse(e.Payload);
        return new ApiTokenLogRow(
            e.Id,
            e.OccurredOn,
            e.Action,
            Text(payload, "Method"),
            Text(payload, "Route"),
            payload is not null && payload.RootElement.TryGetProperty("Status", out var status) && status.TryGetInt32(out var code) ? code : null,
            Text(payload, "Reason"),
            null,
            null,
            null);
    }

    private static JsonDocument? Parse(string payload)
    {
        try
        {
            var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
        }
        catch (JsonException)
        {
            // An entry that is no JSON object shows no details.
        }

        return null;
    }

    private static string? Text(JsonDocument? payload, string name) =>
        payload is not null && payload.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public static class ApiTokenLogKinds
{
    public const string Used = "Used";
    public const string Refused = "Refused";
    public const string Change = "Change";
}
