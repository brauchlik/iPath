using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.ErrorLog;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Observability;

public static class ErrorLogEndpoints
{
    // ERRLOG1: Developer > Errors. Only a login is required here; the handlers ask the authorizer for the Developer role (not given to an admin).
    public static IEndpointRouteBuilder MapErrorLogEndpoints(this IEndpointRouteBuilder routes)
    {
        var errors = routes.MapGroup("/errors").WithTags("ErrorLog");

        errors.MapPost("/search", async (SearchErrorLog query, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<ErrorLogRow>, Error>>(query, ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<ErrorLogRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        errors.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ErrorLogDetail, Error>>(new GetErrorLogEntry(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<ErrorLogDetail>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }
}
