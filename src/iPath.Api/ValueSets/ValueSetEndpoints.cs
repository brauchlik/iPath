using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.ApiTokens;
using iPath.Application.ValueSets;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.ValueSets;

// K1c (rule table V in the K1c report (project archive)): the ICD-O value sets the server loaded, as reference data for the pickers. Any signed-in user
// (the fallback policy); the handlers answer from the catalog and know no user.
public static class ValueSetEndpoints
{
    public static IEndpointRouteBuilder MapValueSetEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/value-sets").WithTags("ValueSets").RequireRateLimiting(RateLimits.ValueSets);

        group.MapGet("/", async (string? lang, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<ValueSetInfo>, Error>>(new ListValueSets(lang), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<IReadOnlyList<ValueSetInfo>>()
            .ProducesValidationProblem();

        group.MapGet("/{id}/codes", async (string id, string? q, string? parent, string? lang, int? skip, int? take, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ValueSetPage, Error>>(new SearchValueSet(id, q, parent, lang, skip, take), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<ValueSetPage>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id}/titles", async (string id, string? codes, string? lang, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyDictionary<string, string>, Error>>(new GetValueSetTitles(id, codes, lang), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<IReadOnlyDictionary<string, string>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapGet("/admin/value-sets", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ValueSetFolderDto, Error>>(new GetValueSetFolder(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("ValueSets")
            .Produces<ValueSetFolderDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return routes;
    }
}
