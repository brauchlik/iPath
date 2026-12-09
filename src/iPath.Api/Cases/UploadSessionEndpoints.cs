using System.Security.Claims;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.UploadSessions;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace iPath.Api.Cases;

// MaxChunkBytes (CHUNK1): an optional hint, a positive integer. The session's chunk size is the smaller of Files:UploadChunkBytes and the hint, never below 1 MiB.
public sealed record UploadSessionRequest(string? FileName, long Size, string? Sha256, Guid? ParentId, long? MaxChunkBytes = null)
{
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

// UPRES1: the resumable chunked upload (docs/api-for-ui.md section 7x). Start, send chunks, ask which chunks are there, complete, abort. The same credentials as the normal upload (cookie session with the
// origin check, an API token with cases:write, an upload link of the case's creator for its own case, never a device token), the same right at every call, the same slots (UploadConcurrency,
// shared with the normal upload) for the calls that stream, and a bucket of their own for the rate (RateLimits.UploadChunks). The upload id is a random GUID and is not a credential: the owner is checked.
public static class UploadSessionEndpoints
{
    public const string ChunkHashHeader = "X-Chunk-Sha256";

    public static IEndpointRouteBuilder MapUploadSessionEndpoints(this IEndpointRouteBuilder routes)
    {
        var limits = routes.ServiceProvider.GetRequiredService<UploadLimits>();
        var concurrency = routes.ServiceProvider.GetRequiredService<UploadConcurrency>();

        routes.MapPost("/cases/{id:guid}/uploads", async (Guid id, UploadSessionRequest request, HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (!concurrency.TryEnter(UserKey(http), limits.MaxConcurrentPerUser))
                {
                    return ResultHttpMapping.ToProblem(CaseErrors.TooManyUploads);
                }

                try
                {
                    var result = await bus.InvokeAsync<Result<UploadSessionCreatedDto, Error>>(new CreateUploadSession(id, request.FileName, request.Size, request.Sha256, request.ParentId, request.MaxChunkBytes), ct);
                    return result.ToHttpResult(created => TypedResults.Created($"/api/uploads/{created.UploadId}", created));
                }
                finally
                {
                    concurrency.Exit(UserKey(http));
                }
            })
            .WithTags("Uploads")
            .RequireRateLimiting(RateLimits.UploadChunks)
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesWrite)
            .AllowedForUploadLinks(caseBound: true)
            .Produces<UploadSessionCreatedDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        var uploads = routes.MapGroup("/uploads").WithTags("Uploads").RequireRateLimiting(RateLimits.UploadChunks);

        uploads.MapGet("/{uploadId:guid}", async (Guid uploadId, HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<UploadSessionDto, Error>>(new GetUploadSession(uploadId), ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesWrite)
            .AllowedForUploadLinks()
            .Produces<UploadSessionDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        uploads.MapPut("/{uploadId:guid}/chunks/{index:int}", async (Guid uploadId, int index, HttpContext http, HttpRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                if (!concurrency.TryEnter(UserKey(http), limits.MaxConcurrentPerUser))
                {
                    return ResultHttpMapping.ToProblem(CaseErrors.TooManyUploads);
                }

                try
                {
                    // Kestrel's own minimum data rate (a trickling client) is in force too; the handler adds a time budget for the whole chunk.
                    var result = await bus.InvokeAsync<Result<Unit, Error>>(new PutUploadChunk(uploadId, index, request.ContentLength, request.Headers[ChunkHashHeader].ToString(), request.Body), ct);
                    return result.ToHttpResult(_ => TypedResults.NoContent());
                }
                finally
                {
                    concurrency.Exit(UserKey(http));
                }
            })
            .WithMetadata(new RequestSizeLimitAttribute(UploadSessionSettings.MaxChunkBytes))
            // Accepts: any other content type is answered 415 by the routing before the handler runs.
            .Accepts<byte[]>("application/octet-stream")
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesWrite)
            .AllowedForUploadLinks()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesProblem(StatusCodes.Status409Conflict);

        uploads.MapPost("/{uploadId:guid}/complete", async (Guid uploadId, HttpContext http, IMessageBus bus, IUploadSessions sessions, IHostApplicationLifetime lifetime, TimeProvider time) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (!concurrency.TryEnter(UserKey(http), limits.MaxConcurrentPerUser))
                {
                    return ResultHttpMapping.ToProblem(CaseErrors.TooManyUploads);
                }

                // The work runs on the application's stopping token, not the request's: a 4 GB file that is still being stored when the proxy gives up the connection is finished (and committed), not rolled back,
                // so the client's retry meets "busy" and then the stored file instead of starting the same work over for ever. The gate keeps the upload locked until the commit and the marking are done.
                using var gate = new UploadCompletionGate(sessions);
                try
                {
                    var result = await bus.InvokeAsync<Result<CaseImageDto, Error>>(new CompleteUploadSession(uploadId, gate), lifetime.ApplicationStopping);
                    if (result.IsSuccess)
                    {
                        // After the commit (the invoke returned): the chunks go, the manifest stays, so a repeated complete finds the file.
                        await sessions.CompleteAsync(uploadId, result.Value.Id, time.GetUtcNow());
                    }

                    return result.ToHttpResult(image => TypedResults.Created($"/api/images/{image.Id}", image));
                }
                finally
                {
                    concurrency.Exit(UserKey(http));
                }
            })
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesWrite)
            .AllowedForUploadLinks()
            .Produces<CaseImageDto>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        uploads.MapDelete("/{uploadId:guid}", async (Guid uploadId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new AbortUploadSession(uploadId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(iPath.Application.ApiTokens.ApiScopes.CasesWrite)
            .AllowedForUploadLinks()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }

    // The same key as the normal upload endpoint, so the slots are shared with it.
    private static string UserKey(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{http.Connection.RemoteIpAddress}";
}
