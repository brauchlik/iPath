using System.Security.Claims;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Application.Cases;
using iPath.Application.CaseAssist;
using iPath.Application.Questionnaires;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Wolverine;

namespace iPath.Api.Cases;

public sealed record CommentRequest(string? Text, Guid? DocumentId = null, string? Type = null, string? MorphologyCode = null, CommentFormInput? Form = null, Guid? Id = null, ViewRegionRequest? ViewRegion = null);

// VIEW1: the region as the client sends it. Nullable members, so a missing number is not a silent 0; it is mapped to NaN, which the rules refuse
// (Comment.ViewRegionInvalid) at the same place in the order of the checks as a bad number. The HTTP shape is not the stored record.
public sealed record ViewRegionRequest(double? X, double? Y, double? Width, double? Height, string? Thumbnail = null)
{
    public ViewRegion ToDomain() => new() { X = X ?? double.NaN, Y = Y ?? double.NaN, Width = Width ?? double.NaN, Height = Height ?? double.NaN, Thumbnail = Thumbnail };
}

public sealed record SyncRequest(string? Position, string? Cursor, int? Limit, string? VisibleHash, IReadOnlyList<Guid>? Viewed, IReadOnlyList<Guid>? Ids);

public sealed record CommentTextRequest(string? Text, string? MorphologyCode = null, string? Response = null);

public sealed record CaseFieldsRequest(string? Title, string? AccessionNo, string? CaseType, string? Description, bool? BlindOpinions = null, string? BodySiteCode = null, string? Subtitle = null);

public sealed record BodySiteQualifierRequest(string? Axis, string? Code, string? System);

public sealed record BodySiteRequest(int? Version, string? Code, IReadOnlyList<BodySiteQualifierRequest>? Qualifiers = null);

public sealed record CaseTemplatePreviewRequest(Guid? CommunityId, string? SummaryTemplate, string? TitleTemplate, string? Lang);

public sealed record EditCaseRequest(int? Version, string? Title, string? AccessionNo, string? CaseType, string? Description, bool? BlindOpinions = null, string? Subtitle = null);

public sealed record DocumentTextRequest(string? Title, string? Description)
{
    private readonly string? _stain;

    // An omitted stain leaves it unchanged; null or blank clears it.
    public string? Stain
    {
        get => _stain;
        init
        {
            _stain = value;
            StainGiven = true;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool StainGiven { get; private init; }
}

public sealed record ImageOrderRequest(IReadOnlyList<Guid>? ImageIds);

public sealed record FolderRequest(string? Title);

public sealed record PublishRequest(int? Version);

public sealed record SaveResponseRequest(int? Version, Guid? VersionId, System.Text.Json.JsonElement? Response);

// Cases, comments and images. Anything the caller may not see answers 404, exactly as an id that does not exist.
public sealed record AssistRequest(IReadOnlyList<Guid>? ImageIds);

public static class CaseEndpoints
{
    private const int MaxConcurrentAssist = 2;

    // Marks a response that carries the placeholder instead of the image (missing or unreadable original).
    public const string PlaceholderHeader = "X-iPath-Placeholder";

    // Images are private to those who see the case. The browser keeps a copy but asks every time (ETag, 304), so the
    // case's access check runs on every use: a removed case or a sign-out on a shared computer counts at once.
    public const string ImageCacheControl = "private, no-cache";

    // Stored originals and slide tiles never change under their address, so the browser may reuse them for a day without
    // asking; after that it revalidates with the SHA-256 as ETag and the access check runs again (304 when unchanged).
    // One day, never "public": access can be withdrawn and clinic computers are shared.
    public const string FileCacheControl = "private, max-age=86400";

    // A device (the app) keeps pictures, slide files and tiles only in memory: the web view's disk cache is unencrypted, survives an unpair and would
    // answer for a day without the access check. The cookie's caching rules are unchanged.
    private static async ValueTask<object?> NoStoreForDevices(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (BearerRequest.Is(http.Request))
        {
            http.Response.OnStarting(() =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers.Remove(HeaderNames.ETag);
                return Task.CompletedTask;
            });
        }

        return await next(context);
    }

    public static IEndpointRouteBuilder MapCaseEndpoints(this IEndpointRouteBuilder routes)
    {
        var cases = routes.MapGroup("/cases").WithTags("Cases");

        cases.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseDto, Error>>(new GetCase(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<CaseDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        cases.MapGet("/{id:guid}/title-suggestion", async (Guid id, string? lang, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<string, Error>>(new GetCaseTitleSuggestion(id, lang), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<string>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapPost("/case-template-preview", async (CaseTemplatePreviewRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseTemplatePreviewDto, Error>>(new PreviewCaseTemplates(request.CommunityId, request.SummaryTemplate, request.TitleTemplate, request.Lang), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Cases")
            .Produces<CaseTemplatePreviewDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        cases.MapGet("/", async (
                string? search,
                bool? mine,
                bool? unread,
                string? sort,
                int? page,
                int? pageSize,
                string? after,
                bool? drafts,
                bool? @new,
                bool? newComments,
                string? lang,
                IMessageBus bus,
                CancellationToken ct) =>
            {
                var query = new ListGroupCases(null, search, mine ?? false, unread ?? false, sort, page ?? 1, pageSize ?? 25, after, drafts ?? false, @new ?? false, newComments ?? false, lang);
                return (await bus.InvokeAsync<Result<CaseListPageDto, Error>>(query, ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<CaseListPageDto>()
            .ProducesValidationProblem();

        cases.MapGet("/counts", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MyCountsDto, Error>>(new GetMyCounts(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<MyCountsDto>();

        cases.MapGet("/hidden", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<HiddenCaseDto>, Error>>(new ListMyHiddenCases(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<HiddenCaseDto>>();

        cases.MapPost("/{id:guid}/visit", async (Guid id, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"visits:{currentUser.UserId}", () => bus.InvokeAsync<Result<Unit, Error>>(new RecordCaseVisit(id), ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForDevices()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        cases.MapPost("/{id:guid}/comments", async (Guid id, CommentRequest request, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var post = new PostComment(id, request.Text, request.DocumentId, request.Type, request.MorphologyCode, request.Form, request.Id, request.ViewRegion?.ToDomain());
                var result = request.Id is null
                    ? await bus.InvokeAsync<Result<CommentDto, Error>>(post, ct)
                    : await gate.RunAsync($"comments:{currentUser.UserId}", () => bus.InvokeAsync<Result<CommentDto, Error>>(post, ct), ct);
                return result.ToHttpResult(comment => TypedResults.Created($"/api/cases/{id}", comment));
            })
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CommentsWrite)
            .Produces<CommentDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // MOB3: the phone's sync. It carries case content, so it is never stored; only a bearer request is compressed (ResponseCompressionSetup).
        routes.MapPost("/sync", async (SyncRequest request, HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "private, no-store";
                // Only what an attacker cannot make happen is compressed: the first sync (no position) and fetch by ids. An incremental sync follows other members' events (ADR 0003, item 7).
                if (request.Position is not null && http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpsCompressionFeature>() is { } compression)
                {
                    compression.Mode = Microsoft.AspNetCore.Http.Features.HttpsCompressionMode.DoNotCompress;
                }

                return (await bus.InvokeAsync<Result<SyncDto, Error>>(new SyncCases(request.Position, request.Cursor, request.Limit, request.VisibleHash, request.Viewed, request.Ids), ct))
                    .ToHttpResult(TypedResults.Ok);
            })
            .WithTags("Sync")
            .RequireRateLimiting(RateLimits.Sync)
            .AllowedForDevices()
            .AllowedWhileReadOnly()
            .Produces<SyncDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // D1: editing within the grace time (or by a manager after it), locking an opinion, revealing hidden opinions.
        cases.MapPut("/{id:guid}/comments/{commentId:guid}", async (Guid id, Guid commentId, CommentTextRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommentDto, Error>>(new EditComment(id, commentId, request.Text, request.MorphologyCode, request.Response), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommentsWrite)
            .Produces<CommentDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // K1b (rule table F): the forms a comment of this type offers on this case (body site, usage), for whoever sees the case.
        cases.MapGet("/{id:guid}/comment-forms", async (Guid id, string? type, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupFormsDto, Error>>(new GetCaseCommentForms(id, type), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<GroupFormsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // K1a: removes a comment and leaves a tombstone (no text); 200 with the tombstone.
        cases.MapDelete("/{id:guid}/comments/{commentId:guid}", async (Guid id, Guid commentId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommentDto, Error>>(new DeleteComment(id, commentId), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommentsWrite)
            .Produces<CommentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPost("/{id:guid}/comments/{commentId:guid}/lock", async (Guid id, Guid commentId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommentDto, Error>>(new LockComment(id, commentId), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<CommentDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPost("/{id:guid}/hidden-opinions", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<RevealedOpinionsDto, Error>>(new RevealHiddenOpinions(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<RevealedOpinionsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        MapCaseEntry(routes, cases);

        var images = routes.MapGroup("/images").WithTags("Images").AddEndpointFilter(NoStoreForDevices);

        images.MapGet("/{id:guid}", async (Guid id, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ImageFile, Error>>(new GetImageOriginal(id), ct)).ToHttpResult(file => Send(http, file, $"\"{id:N}\"")))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<Stream>(StatusCodes.Status200OK, "image/jpeg", "image/png", "image/gif", "image/bmp", "image/tiff", "image/webp")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);

        images.MapGet("/{id:guid}/thumbnails/{size}", async (Guid id, string size, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ImageFile, Error>>(new GetImageThumbnail(id, size), ct)).ToHttpResult(file => Send(http, file, $"\"{id:N}-{size}\"")))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<Stream>(StatusCodes.Status200OK, IThumbnails.ContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // F1: every stored file, as a download only. Never rendered inside the site's origin: attachment, nosniff, a
        // neutral or archive type and a sandboxing CSP, whatever the file is.
        var files = routes.MapGroup("/files").WithTags("Files").RequireRateLimiting(RateLimits.Files).AddEndpointFilter(NoStoreForDevices);

        files.MapGet("/{id:guid}", async (Guid id, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<FileDownload, Error>>(new GetCaseFile(id), ct)).ToHttpResult(file => SendDownload(http, file)))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<Stream>(StatusCodes.Status200OK, "application/octet-stream", "application/zip", "application/gzip", "image/tiff")
            .Produces(StatusCodes.Status206PartialContent)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // R19: a stored PDF shown inline in the file viewer's frame. Only a PDF (stored type and first bytes), otherwise 404 File.NotFound; the download above stays an attachment.
        files.MapGet("/{id:guid}/preview", async (Guid id, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<FileDownload, Error>>(new GetCaseFile(id, PdfPreview: true), ct)).ToHttpResult(file => SendPreview(http, file)))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<Stream>(StatusCodes.Status200OK, GetCaseFileHandler.PdfContentType)
            .Produces(StatusCodes.Status206PartialContent)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // V1a: a stored .dzi.zip as a slide: the descriptor and the raw tiles, read by byte range from the zip.
        files.MapGet("/{id:guid}/dzi", async (Guid id, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<DziResponse, Error>>(new GetDziDescriptor(id), ct)).ToHttpResult(slide => SendSlide(http, slide)))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<byte[]>(StatusCodes.Status200OK, DziHandlers.DescriptorContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);

        files.MapGet("/{id:guid}/dzi_files/{level}/{tile}", async (Guid id, string level, string tile, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<DziResponse, Error>>(new GetDziTile(id, level, tile), ct)).ToHttpResult(slide => SendSlide(http, slide)))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<byte[]>(StatusCodes.Status200OK, "image/jpeg", "image/webp")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    // The room's tiles pass cacheControl "private, no-cache": the grant is asked again on every use.
    internal static IResult SendSlide(HttpContext http, DziResponse slide, string cacheControl = FileCacheControl)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = DownloadContentSecurityPolicy;
        headers[HeaderNames.CacheControl] = cacheControl;
        return TypedResults.Bytes(slide.Bytes, slide.ContentType, entityTag: new EntityTagHeaderValue(slide.ETag));
    }

    public const string DownloadContentSecurityPolicy = "sandbox; default-src 'none'";

    // R19: a PDF is shown by the browser's own viewer in a frame of the UI (same site), so the frame headers allow our own pages and nothing else.
    // No script, style, image or connection is allowed for the document, and the browser may not guess another type (nosniff); `sandbox` is left out
    // because the browsers' PDF viewers do not start in a sandboxed frame.
    public const string PreviewContentSecurityPolicy = "default-src 'none'; frame-ancestors 'self'";

    private static IResult SendPreview(HttpContext http, FileDownload file)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.XFrameOptions] = "SAMEORIGIN";
        headers[HeaderNames.ContentSecurityPolicy] = PreviewContentSecurityPolicy;
        headers[HeaderNames.CacheControl] = FileCacheControl;
        headers[HeaderNames.ContentDisposition] = new ContentDispositionHeaderValue("inline") { FileNameStar = file.FileName }.ToString();
        return TypedResults.Stream(file.Content, file.ContentType, entityTag: new EntityTagHeaderValue(file.ETag), enableRangeProcessing: file.Content.CanSeek);
    }

    private static IResult SendDownload(HttpContext http, FileDownload file)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = DownloadContentSecurityPolicy;
        headers[HeaderNames.CacheControl] = FileCacheControl;
        return TypedResults.Stream(
            file.Content,
            file.ContentType,
            fileDownloadName: file.FileName,
            entityTag: new EntityTagHeaderValue(file.ETag),
            enableRangeProcessing: file.Content.CanSeek);
    }

    // CE1: the write side. Answers as listed in api-for-ui.md, "Case entry".
    private static void MapCaseEntry(IEndpointRouteBuilder routes, RouteGroupBuilder cases)
    {
        routes.MapPost("/groups/{id:guid}/cases", async (Guid id, CaseFieldsRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var command = new StartCase(id, request.Title, request.AccessionNo, request.CaseType, request.Description, request.BlindOpinions, request.BodySiteCode, request.Subtitle);
                var result = await bus.InvokeAsync<Result<CaseVersionDto, Error>>(command, ct);
                return result.ToHttpResult(created => TypedResults.Created($"/api/cases/{created.Id}", created));
            })
            .WithTags("Cases")
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        cases.MapPut("/{id:guid}", async (Guid id, EditCaseRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var command = new EditCase(id, request.Version, request.Title, request.AccessionNo, request.CaseType, request.Description, request.BlindOpinions, request.Subtitle);
                return (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(command, ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPut("/{id:guid}/body-site", async (Guid id, BodySiteRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var qualifiers = request.Qualifiers?.Select(q => new BodySiteQualifier(q.Axis ?? string.Empty, q.Code ?? string.Empty, q.System ?? string.Empty)).ToList();
                return (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(new SetCaseBodySite(id, request.Version, request.Code, qualifiers), ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapDelete("/{id:guid}/responses/{questionnaireId:guid}", async (Guid id, Guid questionnaireId, int? version, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(new RemoveCaseResponse(id, questionnaireId, version), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapGet("/{id:guid}/responses", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<CaseResponseDto>, Error>>(new GetCaseResponses(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<IReadOnlyList<CaseResponseDto>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        cases.MapPut("/{id:guid}/responses/{questionnaireId:guid}", async (Guid id, Guid questionnaireId, SaveResponseRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var command = new SaveCaseResponse(id, questionnaireId, request.Version, request.VersionId, request.Response?.GetRawText());
                return (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(command, ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // AI1a: suggestions for the sender's own draft from a model; nothing of the answer is stored. At most two calls at once per user.
        var assistConcurrency = routes.ServiceProvider.GetRequiredService<UploadConcurrency>();
        cases.MapPost("/{id:guid}/assist", async (
                Guid id,
                [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] AssistRequest? request,
                Guid? questionnaireId,
                string? lang,
                HttpContext http,
                IMessageBus bus,
                CancellationToken ct) =>
            {
                var user = "assist:" + (http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{http.Connection.RemoteIpAddress}");
                if (!assistConcurrency.TryEnter(user, MaxConcurrentAssist))
                {
                    return ResultHttpMapping.ToProblem(AssistErrors.TooManyAtOnce);
                }

                try
                {
                    var result = await bus.InvokeAsync<Result<AssistDto, Error>>(new RequestCaseAssist(id, request?.ImageIds, questionnaireId, lang), ct);
                    return result.ToHttpResult(TypedResults.Ok);
                }
                finally
                {
                    assistConcurrency.Exit(user);
                }
            })
            .RequireRateLimiting(RateLimits.CaseAssist)
            .Produces<AssistDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        cases.MapPost("/{id:guid}/publish", async (Guid id, PublishRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(new PublishCase(id, request.Version), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPost("/{id:guid}/unpublish", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseVersionDto, Error>>(new UnpublishCase(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseVersionDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapDelete("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new DiscardCase(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The cap itself is checked while streaming (UploadStream); the request limit only has to let a file of the cap
        // and the multipart framing through.
        var limits = routes.ServiceProvider.GetRequiredService<UploadLimits>();
        var concurrency = routes.ServiceProvider.GetRequiredService<UploadConcurrency>();
        cases.MapPost("/{id:guid}/images", async (Guid id, Guid? parentId, HttpContext http, HttpRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var user = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? $"{http.Connection.RemoteIpAddress}";
                if (!concurrency.TryEnter(user, limits.MaxConcurrentPerUser))
                {
                    return ResultHttpMapping.ToProblem(CaseErrors.TooManyUploads);
                }

                try
                {
                    var read = MultipartUpload.Reader(request, CaseErrors.FileRequired, CaseErrors.UploadFormInvalid);
                    var result = await bus.InvokeAsync<Result<CaseImageDto, Error>>(new UploadCaseImage(id, read, parentId), ct);
                    return result.ToHttpResult(image => TypedResults.Created($"/api/images/{image.Id}", image));
                }
                finally
                {
                    concurrency.Exit(user);
                }
            })
            .WithMetadata(new RequestSizeLimitAttribute(limits.MaxBytes + (1024 * 1024)))
            .RequireRateLimiting(RateLimits.Upload)
            .Accepts<IFormFile>("multipart/form-data")
            .AllowedForTokens(ApiScopes.CasesWrite)
            .AllowedForUploadLinks(caseBound: true)
            .Produces<CaseImageDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPut("/{id:guid}/images/order", async (Guid id, ImageOrderRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new ReorderCaseImages(id, request.ImageIds), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPost("/{id:guid}/folders", async (Guid id, FolderRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var result = await bus.InvokeAsync<Result<CaseFolderDto, Error>>(new CreateCaseFolder(id, request.Title), ct);
                return result.ToHttpResult(folder => TypedResults.Created($"/api/cases/{id}", folder));
            })
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<CaseFolderDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPut("/{id:guid}/folders/{folderId:guid}/order", async (Guid id, Guid folderId, ImageOrderRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new ReorderCaseImages(id, request.ImageIds, folderId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapDelete("/{id:guid}/folders/{folderId:guid}", async (Guid id, Guid folderId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new RemoveCaseFolder(id, folderId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapPut("/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, DocumentTextRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<DocumentTextDto, Error>>(new EditDocument(id, documentId, request.Title, request.Description, request.Stain, !request.StainGiven), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces<DocumentTextDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        cases.MapDelete("/{id:guid}/images/{imageId:guid}", async (Guid id, Guid imageId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new RemoveCaseImage(id, imageId), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedForTokens(ApiScopes.CasesWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    // ETag: from the image id (and the thumbnail size); an image never changes under its id.
    internal static IResult Send(HttpContext http, ImageFile file, string etag)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        if (file.IsPlaceholder)
        {
            // Not kept: the real image may arrive later (P1b serves the placeholder until the image source is set up).
            headers[HeaderNames.CacheControl] = "private, no-store";
            headers[PlaceholderHeader] = "missing";
        }
        else
        {
            headers[HeaderNames.CacheControl] = ImageCacheControl;
            headers[HeaderNames.ETag] = etag;
            var tag = new EntityTagHeaderValue(etag);
            if (http.Request.GetTypedHeaders().IfNoneMatch.Any(m => m.Equals(EntityTagHeaderValue.Any) || m.Compare(tag, useStrongComparison: false)))
            {
                file.Content.Dispose();
                return TypedResults.StatusCode(StatusCodes.Status304NotModified);
            }
        }

        return TypedResults.Stream(file.Content, file.ContentType);
    }
}
