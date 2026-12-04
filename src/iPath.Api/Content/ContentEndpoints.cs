using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.Content;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Content;

public sealed record NewsRequest(string? Version, string? Title, string? Body, string? Audience, Guid? CommunityId, bool Pinned);

public sealed record PageRequest(string? Name, string? Version, string? Title, string? Body);

// CT1 (rule tables V, W, P in the CT1 report (project archive)). Reading news and pages is anonymous: the news handlers resolve the
// viewer themselves and filter (NewsVisibility); everything that writes is for system admins, decided in the handlers.
public static class ContentEndpoints
{
    // A text of 50 000 characters is at most 200 KB; Kestrel's default would read 30 MB first.
    public const long WriteBodyLimit = 256 * 1024;

    public static IEndpointRouteBuilder MapContentEndpoints(this IEndpointRouteBuilder routes)
    {
        var news = routes.MapGroup("/news").WithTags("Content");
        news.MapGet("/", async (int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<NewsItemDto>, Error>>(new ListNews(page ?? 1, pageSize ?? 10), ct)).ToHttpResult(TypedResults.Ok))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Content)
            .Produces<PagedResult<NewsItemDto>>()
            .ProducesValidationProblem();
        news.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NewsItemDto, Error>>(new GetNews(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Content)
            .Produces<NewsItemDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapGet("/pages/{name}", async (string name, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PublicPageDto, Error>>(new GetPage(name), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Content")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Content)
            .Produces<PublicPageDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        var adminNews = routes.MapGroup("/admin/news").WithTags("Admin");
        adminNews.MapGet("/", async (int? page, int? pageSize, string? sort, bool? desc, string? search, string? filter, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<NewsItemDto>, Error>>(new SearchNews(page ?? 1, pageSize ?? 25, sort, desc ?? false, search, filter), ct))
                .ToHttpResult(TypedResults.Ok))
            .Produces<PagedResult<NewsItemDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        adminNews.MapGet("/counts", async (string? search, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NewsChipCounts, Error>>(new CountNews(search), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<NewsChipCounts>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        adminNews.MapPost("/", async (NewsRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NewsItemDto, Error>>(new CreateNews(request.Title, request.Body, request.Audience, request.CommunityId, request.Pinned), ct))
                .ToHttpResult(dto => TypedResults.Created($"/api/news/{dto.Id}", dto)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(WriteBodyLimit))
            .Produces<NewsItemDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        adminNews.MapPut("/{id:guid}", async (Guid id, NewsRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NewsItemDto, Error>>(new SaveNews(id, request.Version, request.Title, request.Body, request.Audience, request.CommunityId, request.Pinned), ct))
                .ToHttpResult(TypedResults.Ok))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(WriteBodyLimit))
            .Produces<NewsItemDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        adminNews.MapDelete("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new DeleteNews(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var adminPages = routes.MapGroup("/admin/pages").WithTags("Admin");
        adminPages.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<PageDto>, Error>>(new ListAdminPages(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<PageDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        adminPages.MapPost("/", async (PageRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PageDto, Error>>(new CreatePage(request.Name, request.Title, request.Body), ct))
                .ToHttpResult(dto => TypedResults.Created($"/api/pages/{dto.Name}", dto)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(WriteBodyLimit))
            .Produces<PageDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
        adminPages.MapPut("/{name}", async (string name, PageRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PageDto, Error>>(new SavePage(name, request.Version, request.Title, request.Body), ct)).ToHttpResult(TypedResults.Ok))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(WriteBodyLimit))
            .Produces<PageDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        adminPages.MapDelete("/{name}", async (string name, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new DeletePage(name), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }
}
