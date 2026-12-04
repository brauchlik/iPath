using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Push;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Wolverine;

namespace iPath.Api.Push;

// One request per Save: the switch, the project id, the version of the read. ServiceAccountKey: absent or null keeps the stored key, a text (the key file's JSON) replaces it.
// The key is in the body only; the generated print of a record would list it.
public sealed record PushSettingsRequest
{
    public string? Version { get; init; }

    public bool Enabled { get; init; }

    public string? ProjectId { get; init; }

    public string? ServiceAccountKey { get; init; }

    public bool ClearKey { get; init; }

    public SavePushSettings ToCommand() => new(Version, new PushValues(Enabled, ProjectId), ServiceAccountKey, ClearKey);

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

// PUSH1: the "Push notifications (Firebase)" block of Administration > System (system admins only; the handlers ask the authorizer). Saving is a sensitive admin function.
public static class PushSettingsEndpoints
{
    public static IEndpointRouteBuilder MapPushSettingsEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/admin/push", async (HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<PushSettingsDto, Error>>(new GetPushSettings(), ct)).ToHttpResult(TypedResults.Ok);
            })
            .WithTags("Push")
            .Produces<PushSettingsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        routes.MapPut("/admin/push", async (PushSettingsRequest request, HttpContext http, IMessageBus bus, AccountGate gate, IPushStatus status, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var result = await gate.RunAsync("settings", () => bus.InvokeAsync<Result<PushSettingsDto, Error>>(request.ToCommand(), ct), ct);
                if (result.IsSuccess)
                {
                    // Committed by now: the token endpoint and the sender pick the new state up at once.
                    status.Invalidate();
                }

                return result.ToHttpResult(TypedResults.Ok);
            })
            .WithTags("Push")
            .SensitiveAdminFunction("push.settings.save")
            .Produces<PushSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }
}
