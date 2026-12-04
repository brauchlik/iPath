using System.Globalization;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.LegacyImport;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.LegacyImport;

// The legacy group import from /dev (P1b). Only a login is required here; the handlers ask the authorizer for Developer
// and Admin. Starting an import of one group takes turns with other starts of that group (the gate), so two clicks queue
// one run.
public static class LegacyImportEndpoints
{
    public static IEndpointRouteBuilder MapLegacyImportEndpoints(this IEndpointRouteBuilder routes)
    {
        var legacy = routes.MapGroup("/dev/legacy-import").WithTags("Legacy import");

        legacy.MapGet("/groups", async (string? search, int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<LegacyGroupDto>, Error>>(new ListLegacyGroups(search, page ?? 1, pageSize ?? 25), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<PagedResult<LegacyGroupDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        legacy.MapPost("/groups/{legacyId:int}/import", async (int legacyId, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var key = $"legacy-group:{legacyId.ToString(CultureInfo.InvariantCulture)}";
                var result = await gate.RunAsync(key, () => bus.InvokeAsync<Result<LegacyImportRunDto, Error>>(new StartLegacyGroupImport(legacyId), ct), ct);
                return result.ToHttpResult(run => TypedResults.Accepted($"/api/dev/legacy-import/runs/{run.Id}", run));
            })
            .Produces<LegacyImportRunDto>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        legacy.MapGet("/runs", async (int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<LegacyImportRunDto>, Error>>(new ListLegacyImportRuns(page ?? 1, pageSize ?? 25), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<PagedResult<LegacyImportRunDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        legacy.MapGet("/runs/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<LegacyImportRunDetailsDto, Error>>(new GetLegacyImportRun(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<LegacyImportRunDetailsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }
}
