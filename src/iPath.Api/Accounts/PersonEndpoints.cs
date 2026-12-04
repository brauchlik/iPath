using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Accounts;

// A person's card: only for callers who share a group with them (api-for-ui.md §7.11). Everyone else gets 404.
public static class PersonEndpoints
{
    public static IEndpointRouteBuilder MapPersonEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/users/{id:guid}/card", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PersonCardDto, Error>>(new GetPersonCard(id), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Users")
            .Produces<PersonCardDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapGet("/users/{id:guid}/profile", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ProfileDto, Error>>(new GetUserProfile(id), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Users")
            .Produces<ProfileDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapPut("/users/{id:guid}/profile", async (Guid id, UpdateMyProfile values, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"account:{id}", () => bus.InvokeAsync<Result<ProfileDto, Error>>(new UpdateUserProfile(id, values), ct), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Users")
            .Produces<ProfileDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }
}
