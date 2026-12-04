using System.Text.Json;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.UserFeedback;
using iPath.Domain.Common;
using Microsoft.Net.Http.Headers;
using Wolverine;

namespace iPath.Api.UserFeedback;

public sealed record FeedbackRequest(string? Text, JsonElement? Context);

public sealed record FeedbackSearchRequest(string? Text, int Page = 1, int PageSize = 25);

public sealed record FeedbackIdsRequest(IReadOnlyList<Guid>? Ids);

// FB1: "Give feedback" for every signed-in user; list, count, export and delete for system admins only (decided in the handlers).
public static class FeedbackEndpoints
{
    private const string ZipType = "application/zip";

    // The text (4000) and the raw context (16 KB) fit with room to spare; Kestrel's default would read 30 MB first.
    public const long SendBodyLimit = 48 * 1024;

    public static IEndpointRouteBuilder MapFeedbackEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/feedback", async (FeedbackRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new SendFeedback(request.Text, request.Context), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .WithTags("Feedback")
            .RequireRateLimiting(RateLimits.Feedback)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(SendBodyLimit))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        var admin = routes.MapGroup("/admin/feedback").WithTags("Admin");

        // A POST body, not a query string: the search text goes into no access log.
        admin.MapPost("/search", async (FeedbackSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<FeedbackItemDto>, Error>>(new SearchFeedback(request.Text, request.Page, request.PageSize), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<FeedbackItemDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapGet("/new-count", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<NewFeedbackCountDto, Error>>(new GetNewFeedbackCount(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<NewFeedbackCountDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        admin.MapPost("/export", async (FeedbackIdsRequest request, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<FeedbackZipDto, Error>>(new ExportFeedback(request.Ids), ct)).ToHttpResult(zip => SendZip(http, zip)))
            .Produces<byte[]>(StatusCodes.Status200OK, ZipType)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        admin.MapPost("/delete", async (FeedbackIdsRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new DeleteFeedback(request.Ids), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return routes;
    }

    private static IResult SendZip(HttpContext http, FeedbackZipDto zip)
    {
        http.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        http.Response.Headers[HeaderNames.CacheControl] = "private, no-store";
        return TypedResults.File(zip.Content, ZipType, fileDownloadName: zip.FileName);
    }
}
