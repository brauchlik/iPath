using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.UploadLinks;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Cases;

// UPLINK1: the upload link of a case, for the slide converter. The three case-page endpoints are for the signed-in web session only: none of them carries a marker for devices, API tokens
// or upload links, so a bearer request never reaches them (a link cannot make links). Creating takes the case's turn (the limit is counted inside it); the answer that holds the
// ticket is "no-store", and the ticket is in no other answer. Revoking ends access, so it works while the site is read-only. The two reads below are what a link (or, for the limits, an
// API token with cases:read) may call besides the upload itself.
public static class UploadLinkEndpoints
{
    public static IEndpointRouteBuilder MapUploadLinkEndpoints(this IEndpointRouteBuilder routes)
    {
        var links = routes.MapGroup("/cases/{id:guid}/upload-links").WithTags("UploadLinks");

        links.MapPost("/", async (Guid id, HttpContext http, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var result = await gate.RunAsync($"upload-links:{id}", () => bus.InvokeAsync<Result<UploadLinkCreatedDto, Error>>(new CreateUploadLink(id), ct), ct);
                return result.ToHttpResult(created => TypedResults.Created($"/api/cases/{id}/upload-links", created));
            })
            .RequireRateLimiting(RateLimits.UploadLinkReads)
            .Produces<UploadLinkCreatedDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        links.MapGet("/", async (Guid id, HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<IReadOnlyList<UploadLinkDto>, Error>>(new ListUploadLinks(id), ct)).ToHttpResult(TypedResults.Ok);
            })
            .Produces<IReadOnlyList<UploadLinkDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        links.MapDelete("/{linkId:guid}", async (Guid id, Guid linkId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new RevokeUploadLink(id, linkId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Who the link is for: the link and its case come from the principal, there is no id in the route.
        routes.MapGet("/upload-link/self", async (HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<UploadLinkSelfDto, Error>>(new GetUploadLinkSelf(), ct)).ToHttpResult(TypedResults.Ok);
            })
            .WithTags("UploadLinks")
            .RequireRateLimiting(RateLimits.UploadLinkReads)
            .AllowedForUploadLinks()
            .Produces<UploadLinkSelfDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        // G3: the limits that apply to the caller's own uploads. One route for a link and for an API token with cases:read; a cookie session may read it as well.
        routes.MapGet("/upload-limits", async (HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<UploadLimitsDto, Error>>(new GetUploadLimits(), ct)).ToHttpResult(TypedResults.Ok);
            })
            .WithTags("UploadLinks")
            .RequireRateLimiting(RateLimits.UploadLinkReads)
            .AllowedForUploadLinks()
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesRead)
            .Produces<UploadLimitsDto>();

        return routes;
    }
}
