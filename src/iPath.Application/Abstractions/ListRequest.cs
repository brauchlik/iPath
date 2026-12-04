using System.Linq.Expressions;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Abstractions;

// The one request shape of a paged, sortable admin list. Filter is a list-specific key (a status chip); Search is free text.
public sealed record ListRequest(int Page = 1, int PageSize = 25, string? Sort = null, bool Desc = false, string? Search = null, string? Filter = null)
{
    public const int MaxPageSize = 100;
}

public static class ListErrors
{
    public static readonly Error InvalidPage = Error.Validation(
        "List.InvalidPage",
        "PageSize",
        $"Page must be at least 1 and page size between 1 and {ListRequest.MaxPageSize}.");

    public static Error UnknownFilter(string key) => Error.Validation("List.UnknownFilter", "Filter", $"Unknown filter '{key}'.");

    public static Error UnknownSort(string key) => Error.Validation("List.UnknownSort", "Sort", $"Cannot sort by '{key}'.");
}

// Each list declares what may be sorted as key -> expression; a key outside it is refused (400), never passed to the query.
public sealed class SortWhitelist<T>(string defaultKey, Expression<Func<T, object?>> tieBreak)
{
    private readonly Dictionary<string, Expression<Func<T, object?>>> _keys = new(StringComparer.OrdinalIgnoreCase);

    public SortWhitelist<T> By(string key, Expression<Func<T, object?>> expression)
    {
        _keys[key] = expression;
        return this;
    }

    // Sort, then the tie-break, so pages never overlap or skip a row.
    public Task<Result<PagedResult<T>, Error>> PageAsync(IQueryable<T> query, ListRequest request, CancellationToken ct) =>
        PageAsync(query, request, q => q, ct);

    // The same, ordering the source rows first and projecting only the rows of the page.
    public async Task<Result<PagedResult<TOut>, Error>> PageAsync<TOut>(
        IQueryable<T> query,
        ListRequest request,
        Func<IQueryable<T>, IQueryable<TOut>> project,
        CancellationToken ct)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var key = string.IsNullOrWhiteSpace(request.Sort) ? defaultKey : request.Sort.Trim();
        if (!_keys.TryGetValue(key, out var expression))
        {
            return ListErrors.UnknownSort(key);
        }

        var ordered = request.Desc ? query.OrderByDescending(expression) : query.OrderBy(expression);
        var total = await query.CountAsync(ct);
        var items = await project(ordered.ThenBy(tieBreak).Skip((request.Page - 1) * request.PageSize).Take(request.PageSize)).ToListAsync(ct);
        return new PagedResult<TOut>(items, request.Page, request.PageSize, total);
    }
}
