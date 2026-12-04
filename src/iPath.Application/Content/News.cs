using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Content;

// CT1 rule tables V (who sees which item) and W (who writes) in the CT1 report (project archive). AuthorName is filled for the admin
// list only; a public reader never gets the author.
public sealed record NewsItemDto(
    Guid Id,
    string Title,
    string Body,
    DateTimeOffset PublishedOn,
    bool Pinned,
    string Audience,
    Guid? CommunityId,
    string? CommunityName,
    string Version,
    string? AuthorName);

internal sealed record NewsRow(
    Guid Id,
    string Title,
    string Body,
    DateTimeOffset PublishedOn,
    DateTimeOffset ModifiedOn,
    bool Pinned,
    NewsAudience Audience,
    Guid? CommunityId,
    string? CommunityName,
    string? AuthorName)
{
    public NewsItemDto ToDto() => new(Id, Title, Body, PublishedOn, Pinned, Audience.ToString(), CommunityId, CommunityName, VersionToken.Of(ModifiedOn), AuthorName);
}

internal static class NewsProjection
{
    public static IQueryable<NewsRow> Rows(IAppDbContext db, IQueryable<News> news) =>
        news.Select(n => new NewsRow(
            n.Id,
            n.Title,
            n.Body,
            n.PublishedOn,
            n.ModifiedOn,
            n.Pinned,
            n.Audience,
            n.CommunityId,
            db.Communities.Where(c => c.Id == n.CommunityId).Select(c => c.Name).FirstOrDefault(),
            null));

    public static NewsItemDto Dto(News news, string? communityName) =>
        new(news.Id, news.Title, news.Body, news.PublishedOn, news.Pinned, news.Audience.ToString(), news.CommunityId, communityName, news.Version, null);
}

public sealed record ListNews(int Page = 1, int PageSize = 10) : IQuery<Result<PagedResult<NewsItemDto>, Error>>;

public static class ListNewsHandler
{
    public const int MaxPageSize = 50;
    public const int MaxPage = 100_000;

    public static async Task<Result<PagedResult<NewsItemDto>, Error>> Handle(ListNews query, IAuthorizer authorizer, UserManager<User> users, IAppDbContext db, CancellationToken ct)
    {
        if (query.Page is < 1 or > MaxPage || query.PageSize is < 1 or > MaxPageSize)
        {
            return Error.Validation("List.InvalidPage", "PageSize", $"Page must be at least 1 and page size between 1 and {MaxPageSize}.");
        }

        var viewer = await NewsVisibility.ViewerAsync(authorizer, users, db, ct);
        var visible = NewsVisibility.For(db, viewer).AsNoTracking();
        var total = await visible.CountAsync(ct);
        var rows = await NewsProjection.Rows(db, visible
                .OrderByDescending(n => n.Pinned)
                .ThenByDescending(n => n.PublishedOn)
                .ThenByDescending(n => n.Id)
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize))
            .ToListAsync(ct);
        return new PagedResult<NewsItemDto>(rows.Select(r => r.ToDto()).ToList(), query.Page, query.PageSize, total);
    }
}

public sealed record GetNews(Guid Id) : IQuery<Result<NewsItemDto, Error>>;

public static class GetNewsHandler
{
    // An item the viewer may not see is the same 404 as one that does not exist.
    public static async Task<Result<NewsItemDto, Error>> Handle(GetNews query, IAuthorizer authorizer, UserManager<User> users, IAppDbContext db, CancellationToken ct)
    {
        var viewer = await NewsVisibility.ViewerAsync(authorizer, users, db, ct);
        var row = await NewsProjection.Rows(db, NewsVisibility.For(db, viewer).AsNoTracking().Where(n => n.Id == query.Id)).SingleOrDefaultAsync(ct);
        return row is null ? ContentErrors.NewsNotFound : row.ToDto();
    }
}

// The Content grid: chips all, pinned, public (everyone, no community), signedIn (signed-in, no community), community.
public sealed record SearchNews(int Page = 1, int PageSize = 25, string? Sort = null, bool Desc = false, string? Search = null, string? Filter = null)
    : IQuery<Result<PagedResult<NewsItemDto>, Error>>;

public sealed record NewsChipCounts(int All, int Pinned, int Public, int SignedIn, int Community);

public sealed record CountNews(string? Search) : IQuery<Result<NewsChipCounts, Error>>;

internal static class NewsAdminFilter
{
    public static readonly string[] Chips = ["all", "pinned", "public", "signedIn", "community"];

    public static IQueryable<News> Searched(IQueryable<News> news, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return news;
        }

        var needle = search.Trim().ToUpperInvariant();
        needle = needle.Length > 100 ? needle[..100] : needle;
        return news.Where(n => n.Title.ToUpper().Contains(needle));
    }

    public static IQueryable<News> Chip(IQueryable<News> news, string chip) => chip switch
    {
        "pinned" => news.Where(n => n.Pinned),
        "public" => news.Where(n => n.CommunityId == null && n.Audience == NewsAudience.Public),
        "signedIn" => news.Where(n => n.CommunityId == null && n.Audience == NewsAudience.SignedIn),
        "community" => news.Where(n => n.CommunityId != null),
        _ => news,
    };
}

public static class SearchNewsHandler
{
    public static async Task<Result<PagedResult<NewsItemDto>, Error>> Handle(
        SearchNews query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page is < 1 or > ListNewsHandler.MaxPage || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var chip = string.IsNullOrWhiteSpace(query.Filter) ? "all" : query.Filter.Trim();
        if (!NewsAdminFilter.Chips.Contains(chip))
        {
            return ListErrors.UnknownFilter(chip);
        }

        var rows = NewsAdminFilter.Chip(NewsAdminFilter.Searched(db.News.AsNoTracking(), query.Search), chip);
        var ordered = (query.Sort?.Trim().ToLowerInvariant(), query.Desc) switch
        {
            ("title", false) => rows.OrderBy(n => n.Title),
            ("title", true) => rows.OrderByDescending(n => n.Title),
            ("date", false) => rows.OrderBy(n => n.PublishedOn),
            ("date", true) => rows.OrderByDescending(n => n.PublishedOn),
            (null or "", _) => rows.OrderByDescending(n => n.Pinned).ThenByDescending(n => n.PublishedOn),
            _ => null,
        };
        if (ordered is null)
        {
            return ListErrors.UnknownSort(query.Sort!);
        }

        var total = await rows.CountAsync(ct);
        var page = await ordered.ThenByDescending(n => n.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(n => new NewsRow(
                n.Id,
                n.Title,
                n.Body,
                n.PublishedOn,
                n.ModifiedOn,
                n.Pinned,
                n.Audience,
                n.CommunityId,
                db.Communities.Where(c => c.Id == n.CommunityId).Select(c => c.Name).FirstOrDefault(),
                users.Users.Where(u => u.Id == n.AuthorId).Select(u => u.UserName).FirstOrDefault()))
            .ToListAsync(ct);
        return new PagedResult<NewsItemDto>(page.Select(r => r.ToDto()).ToList(), query.Page, query.PageSize, total);
    }
}

public static class CountNewsHandler
{
    public static async Task<Result<NewsChipCounts, Error>> Handle(CountNews query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var rows = NewsAdminFilter.Searched(db.News.AsNoTracking(), query.Search);
        return new NewsChipCounts(
            await rows.CountAsync(ct),
            await NewsAdminFilter.Chip(rows, "pinned").CountAsync(ct),
            await NewsAdminFilter.Chip(rows, "public").CountAsync(ct),
            await NewsAdminFilter.Chip(rows, "signedIn").CountAsync(ct),
            await NewsAdminFilter.Chip(rows, "community").CountAsync(ct));
    }
}

public sealed record CreateNews(string? Title, string? Body, string? Audience, Guid? CommunityId, bool Pinned);

public static class CreateNewsHandler
{
    public static async Task<Result<NewsItemDto, Error>> Handle(
        CreateNews command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var valid = News.Validate(NewsValuesOf(command.Title, command.Body, command.Audience, command.CommunityId, command.Pinned));
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var communityName = await CommunityNameAsync(db, valid.Value.CommunityId, ct);
        if (valid.Value.CommunityId is { } id && communityName is null)
        {
            return CommunityErrors.NotFound(id);
        }

        var news = News.Create(Guid.CreateVersion7(clock.UtcNow), valid.Value, actor.Value.UserId, clock.UtcNow);
        db.News.Add(news);
        return NewsProjection.Dto(news, communityName) with { Version = VersionToken.Of(clock.UtcNow) };
    }

    internal static NewsValues NewsValuesOf(string? title, string? body, string? audience, Guid? communityId, bool pinned) =>
        new(title, body, Enum.TryParse<NewsAudience>(audience, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed) ? parsed : null, communityId, pinned);

    internal static Task<string?> CommunityNameAsync(IAppDbContext db, Guid? communityId, CancellationToken ct) =>
        communityId is { } id ? db.Communities.Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync(ct) : Task.FromResult<string?>(null);
}

// Every field is sent with the version the page was loaded with (a missing version is 400, a stale one 409). Pin and unpin
// are this same request.
public sealed record SaveNews(Guid Id, string? Version, string? Title, string? Body, string? Audience, Guid? CommunityId, bool Pinned);

public static class SaveNewsHandler
{
    public static async Task<Result<NewsItemDto, Error>> Handle(
        SaveNews command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var news = await db.News.SingleOrDefaultAsync(n => n.Id == command.Id, ct);
        if (news is null)
        {
            return ContentErrors.NewsNotFound;
        }

        if (command.Version != news.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var valid = News.Validate(CreateNewsHandler.NewsValuesOf(command.Title, command.Body, command.Audience, command.CommunityId, command.Pinned));
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var communityName = await CreateNewsHandler.CommunityNameAsync(db, valid.Value.CommunityId, ct);
        if (valid.Value.CommunityId is { } id && communityName is null)
        {
            return CommunityErrors.NotFound(id);
        }

        var version = news.Version;
        var changed = news.Edit(valid.Value, clock.UtcNow);
        return NewsProjection.Dto(news, communityName) with { Version = changed ? VersionToken.Of(clock.UtcNow) : version };
    }
}

public sealed record DeleteNews(Guid Id);

public static class DeleteNewsHandler
{
    public static async Task<Result<Unit, Error>> Handle(DeleteNews command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var news = await db.News.SingleOrDefaultAsync(n => n.Id == command.Id, ct);
        if (news is null)
        {
            return ContentErrors.NewsNotFound;
        }

        news.RaiseDeleted(clock.UtcNow);
        db.News.Remove(news);
        return Unit.Value;
    }
}
