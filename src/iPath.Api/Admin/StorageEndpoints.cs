using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Files;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Admin;

// Fields: the non-secret settings of the type by name; Secret: the key or secret, write-only (null keeps the stored one). Version: of the last read.
public sealed record StorageProfileRequest
{
    public string? Version { get; init; }

    public required string? Type { get; init; }

    public IReadOnlyDictionary<string, string>? Fields { get; init; }

    public string? Secret { get; init; }

    public bool ClearSecret { get; init; }

    // The generated print of a record would list the secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Type = ").Append(Type);
        return true;
    }
}

public sealed record StorageDefaultRequest(string? Version, string? ProfileId);

public sealed record StorageCommunitiesRequest(IReadOnlyList<Guid>? CommunityIds);

public sealed record StorageCheckRequest
{
    public string? Id { get; init; }

    public string? Type { get; init; }

    public IReadOnlyDictionary<string, string>? Fields { get; init; }

    public string? Secret { get; init; }

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Type = ").Append(Type);
        return true;
    }
}

// STORE1: Admin > System > Storage. System admins only (the handlers ask the authorizer). Saving, removing, the default and a draft check are
// sensitive functions (the verified session); reading, the check of a saved profile and the assignment of communities are not.
public static class StorageEndpoints
{
    public static IEndpointRouteBuilder MapStorageEndpoints(this IEndpointRouteBuilder routes)
    {
        var storage = routes.MapGroup("/admin/storage").WithTags("Storage");

        storage.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<StorageSettingsDto, Error>>(new GetStorageSettings(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<StorageSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        storage.MapPut("/profiles/{id}", async (string id, StorageProfileRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<StorageSettingsDto, Error>>(new SaveStorageProfile(id, request.Version, request.Type, request.Fields, request.Secret, request.ClearSecret), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("storage.profile.save")
            .Produces<StorageSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        storage.MapDelete("/profiles/{id}", async (string id, string? version, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<StorageSettingsDto, Error>>(new RemoveStorageProfile(id, version), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("storage.profile.remove")
            .Produces<StorageSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        storage.MapPut("/default", async (StorageDefaultRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<StorageSettingsDto, Error>>(new SetDefaultStorageProfile(request.ProfileId, request.Version), ct), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("storage.default")
            .Produces<StorageSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        storage.MapPut("/profiles/{id}/communities", async (string id, StorageCommunitiesRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("settings", () => bus.InvokeAsync<Result<StorageSettingsDto, Error>>(new SetStorageProfileCommunities(id, request.CommunityIds), ct), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<StorageSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        storage.MapPost("/profiles/{id}/check", async (string id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<StorageCheckDto, Error>>(new CheckStorageProfile(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<StorageCheckDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        storage.MapPost("/check", async (StorageCheckRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<StorageCheckDto, Error>>(new CheckStorageDraft(request.Id ?? string.Empty, request.Type, request.Fields, request.Secret), ct)).ToHttpResult(TypedResults.Ok))
            .SensitiveAdminFunction("storage.check")
            .Produces<StorageCheckDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return routes;
    }
}
