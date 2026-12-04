using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Content;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Content;

// CT1 rule tables P (names) and W (who writes) in the CT1 report (project archive). The front page is the page named "front".
public sealed record PageDto(Guid Id, string Name, string Title, string Body, string Version, DateTimeOffset ModifiedOn)
{
    public static PageDto From(Page page) => new(page.Id, page.Name, page.Title, page.Body, page.Version, page.ModifiedOn);
}

// What an anonymous reader gets: no id and no edit time.
public sealed record PublicPageDto(string Name, string Title, string Body, string Version)
{
    public static PublicPageDto From(Page page) => new(page.Name, page.Title, page.Body, page.Version);
}

// Public. A name that is no valid name and a name that has no page are the same 404.
public sealed record GetPage(string? Name) : IQuery<Result<PublicPageDto, Error>>;

public static class GetPageHandler
{
    public static async Task<Result<PublicPageDto, Error>> Handle(GetPage query, IAppDbContext db, CancellationToken ct)
    {
        var name = Page.Normalize(query.Name);
        var page = await db.Pages.AsNoTracking().SingleOrDefaultAsync(p => p.Name == name, ct);
        return page is null ? ContentErrors.PageNotFound : PublicPageDto.From(page);
    }
}

public sealed record ListAdminPages : IQuery<Result<IReadOnlyList<PageDto>, Error>>;

public static class ListAdminPagesHandler
{
    public static async Task<Result<IReadOnlyList<PageDto>, Error>> Handle(ListAdminPages query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var pages = await db.Pages.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        return pages.Select(PageDto.From).ToList();
    }
}

public sealed record CreatePage(string? Name, string? Title, string? Body);

public static class CreatePageHandler
{
    public static async Task<Result<PageDto, Error>> Handle(CreatePage command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var name = Page.ValidName(command.Name);
        if (name.IsFailure)
        {
            return name.Error;
        }

        var text = Page.ValidText(command.Title, command.Body);
        if (text.IsFailure)
        {
            return text.Error;
        }

        if (await db.Pages.AnyAsync(p => p.Name == name.Value, ct))
        {
            return ContentErrors.PageNameTaken;
        }

        var page = Page.Create(Guid.CreateVersion7(clock.UtcNow), name.Value, text.Value.Title, text.Value.Body, clock.UtcNow);
        db.Pages.Add(page);
        return PageDto.From(page) with { Version = VersionToken.Of(clock.UtcNow), ModifiedOn = clock.UtcNow };
    }
}

// The name never changes. "front" is created by its first save (version "0"); any other name must exist.
public sealed record SavePage(string? Name, string? Version, string? Title, string? Body);

public static class SavePageHandler
{
    public static async Task<Result<PageDto, Error>> Handle(SavePage command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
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

        var name = Page.ValidName(command.Name, allowReserved: true);
        if (name.IsFailure)
        {
            return ContentErrors.PageNotFound;
        }

        var page = await db.Pages.SingleOrDefaultAsync(p => p.Name == name.Value, ct);
        if (page is null && name.Value != Page.FrontName)
        {
            return ContentErrors.PageNotFound;
        }

        if (command.Version != (page?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        var text = Page.ValidText(command.Title, command.Body);
        if (text.IsFailure)
        {
            return text.Error;
        }

        if (page is null)
        {
            page = Page.Create(Guid.CreateVersion7(clock.UtcNow), name.Value, text.Value.Title, text.Value.Body, clock.UtcNow);
            db.Pages.Add(page);
            return PageDto.From(page) with { Version = VersionToken.Of(clock.UtcNow), ModifiedOn = clock.UtcNow };
        }

        var version = page.Version;
        var changed = page.Edit(text.Value.Title, text.Value.Body, clock.UtcNow);
        return PageDto.From(page) with { Version = changed ? VersionToken.Of(clock.UtcNow) : version };
    }
}

public sealed record DeletePage(string? Name);

public static class DeletePageHandler
{
    public static async Task<Result<Unit, Error>> Handle(DeletePage command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var name = Page.Normalize(command.Name);
        if (name == Page.FrontName)
        {
            return ContentErrors.PageReserved;
        }

        var page = await db.Pages.SingleOrDefaultAsync(p => p.Name == name, ct);
        if (page is null)
        {
            return ContentErrors.PageNotFound;
        }

        page.RaiseDeleted(clock.UtcNow);
        db.Pages.Remove(page);
        return Unit.Value;
    }
}
