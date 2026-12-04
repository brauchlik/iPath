using System.Security.Claims;
using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Admin;

public sealed record CreateApiTokenRequest(string? Name, IReadOnlyList<string>? Scopes, int? ExpiresInDays, Guid? AccountId = null);

// TOKEN1: the system admin's API tokens. Signed-in web session only: none of these carries a token scope, so a token never reaches them (a
// token cannot list, create or revoke tokens). Creating takes the caller's account turn (the limit and the name check are counted inside it).
// The answer that holds the secret is never cached. Revoking is a security action that ends access, so it works while the site is read-only.
public static class ApiTokenEndpoints
{
    public static IEndpointRouteBuilder MapApiTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        var tokens = routes.MapGroup("/admin/api-tokens").WithTags("ApiTokens");

        tokens.MapGet("/scopes", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<ApiScopeInfo>, Error>>(new ListApiScopes(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<ApiScopeInfo>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        tokens.MapGet("/", async (bool? includeRevoked, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<ApiTokenDto>, Error>>(new ListApiTokens(includeRevoked ?? false), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<ApiTokenDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // TOKEN3: how the tokens are used. Read only, so no step-up; like the rest, no token scope.
        tokens.MapGet("/usage", async (string? period, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ApiTokenUsageDto, Error>>(new GetApiTokenUsage(period), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<ApiTokenUsageDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        tokens.MapGet("/{id:guid}/log", async (Guid id, int? page, int? pageSize, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<ApiTokenLogRow>, Error>>(new GetApiTokenLog(id, page ?? 1, pageSize ?? 25), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<PagedResult<ApiTokenLogRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        tokens.MapPost("/", async (CreateApiTokenRequest request, HttpContext http, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var command = new CreateApiToken(request.Name, request.Scopes, request.ExpiresInDays, request.AccountId);
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(CallerId(http)),
                    () => bus.InvokeAsync<Result<ApiTokenCreatedDto, Error>>(command, ct),
                    ct);
                return result.ToHttpResult(created => TypedResults.Created($"/api/admin/api-tokens/{created.Id}", created));
            })
            .SensitiveAdminFunction("api-tokens.create")
            .Produces<ApiTokenCreatedDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        tokens.MapDelete("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new RevokeApiToken(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    private static Guid CallerId(HttpContext http) =>
        Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;
}
