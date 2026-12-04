using iPath.Api.Cases;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Application.Questionnaires;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Wolverine;

namespace iPath.Api.Questionnaires;

public sealed record SaveQuestionnaireSettingsRequest(int? Revision, string? Name, string? Usage, IReadOnlyList<string>? BodySites, string? TextMode,
    IReadOnlyList<QuestionnaireTemplateInput>? Templates, int? SortOrder = null, IReadOnlyList<string>? AlsoUsages = null);

public sealed record QuestionnaireActiveRequest(bool? Active);

// The questionnaires of the admin section; system admins only, decided in each handler. An upload is multipart/form-data with
// one file part; the file is read by the handler only after the caller is known to be allowed (ReadUpload, X7).
public static class QuestionnaireEndpoints
{
    // The FHIR media type of a downloaded file; sent as an attachment, never rendered in the site's origin (the F1 headers).
    public const string FhirJson = "application/fhir+json";

    private const long RequestFramingBytes = 1024 * 1024;

    public static IEndpointRouteBuilder MapQuestionnaireEndpoints(this IEndpointRouteBuilder routes)
    {
        var limits = routes.ServiceProvider.GetRequiredService<QuestionnaireLimits>();
        var group = routes.MapGroup("/admin/questionnaires").WithTags("Questionnaires");

        group.MapGet("/", async (
                int? page, int? pageSize, string? sort, bool? desc, string? search, string? filter, string? usage, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<QuestionnaireRow>, Error>>(
                    new ListQuestionnaires(new ListRequest(page ?? 1, pageSize ?? 25, sort, desc ?? false, search, filter), usage), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.QuestionnairesRead)
            .Produces<PagedResult<QuestionnaireRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/", async (string? fhirId, string? name, string? usage, HttpRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                try
                {
                    var read = MultipartUpload.Reader(request, QuestionnaireErrors.FileRequired, QuestionnaireErrors.FileRequired);
                    var result = await bus.InvokeAsync<Result<QuestionnaireCreatedDto, Error>>(new CreateQuestionnaire(read, fhirId, name, usage), ct);
                    return result.ToHttpResult(created => TypedResults.Created($"/api/admin/questionnaires/{created.Id}", created));
                }
                catch (Exception e) when (DbExceptions.IsUniqueViolation(e))
                {
                    // Only the FhirId index can reject a new row; the handler's own check lost a race.
                    return ResultHttpMapping.ToProblem(QuestionnaireErrors.FhirIdTaken);
                }
            })
            .WithMetadata(new RequestSizeLimitAttribute(limits.MaxBytes + RequestFramingBytes))
            .RequireRateLimiting(RateLimits.Upload)
            .Accepts<IFormFile>("multipart/form-data")
            .AllowedForTokens(ApiScopes.QuestionnairesWrite)
            .Produces<QuestionnaireCreatedDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireDto, Error>>(new GetQuestionnaire(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.QuestionnairesRead)
            .Produces<QuestionnaireDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/settings", async (Guid id, SaveQuestionnaireSettingsRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var command = new SaveQuestionnaireSettings(id, request.Revision, request.Name, request.Usage, request.BodySites, request.TextMode, request.Templates, request.SortOrder, request.AlsoUsages);
                return (await bus.InvokeAsync<Result<QuestionnaireSettingsDto, Error>>(command, ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForTokens(ApiScopes.QuestionnairesWrite)
            .Produces<QuestionnaireSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}/active", async (Guid id, QuestionnaireActiveRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireSettingsDto, Error>>(new SetQuestionnaireActive(id, request.Active), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.QuestionnairesWrite)
            .Produces<QuestionnaireSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/versions", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<QuestionnaireVersionDto>, Error>>(new ListQuestionnaireVersions(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.QuestionnairesRead)
            .Produces<IReadOnlyList<QuestionnaireVersionDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/versions", async (Guid id, bool? importAnyway, HttpRequest request, IMessageBus bus, CancellationToken ct) =>
            {
                var read = MultipartUpload.Reader(request, QuestionnaireErrors.FileRequired, QuestionnaireErrors.FileRequired);
                var result = await bus.InvokeAsync<Result<QuestionnaireVersionAddedDto, Error>>(new AddQuestionnaireVersion(id, read, importAnyway ?? false), ct);
                return result.ToHttpResult(added => TypedResults.Created($"/api/admin/questionnaires/{id}/versions", added));
            })
            .WithMetadata(new RequestSizeLimitAttribute(limits.MaxBytes + RequestFramingBytes))
            .RequireRateLimiting(RateLimits.Upload)
            .Accepts<IFormFile>("multipart/form-data")
            .AllowedForTokens(ApiScopes.QuestionnairesWrite)
            .Produces<QuestionnaireVersionAddedDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge);

        group.MapGet("/{id:guid}/download", async (Guid id, int? version, HttpContext http, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireFileDto, Error>>(new DownloadQuestionnaire(id, version), ct))
                    .ToHttpResult(file => SendDownload(http, file)))
            .AllowedForTokens(ApiScopes.QuestionnairesRead)
            .Produces<byte[]>(StatusCodes.Status200OK, FhirJson)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static IResult SendDownload(HttpContext http, QuestionnaireFileDto file)
    {
        var headers = http.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = CaseEndpoints.DownloadContentSecurityPolicy;
        headers[HeaderNames.CacheControl] = "private, no-store";
        return TypedResults.File(file.Content, FhirJson, fileDownloadName: file.FileName);
    }
}
