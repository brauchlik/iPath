using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.SignIn;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Wolverine;

namespace iPath.Api.SignIn;

// One request per Save of a provider's block: every field present (null = empty), the version of the read. ClientSecret: absent or null keeps the stored one,
// a text replaces it.
public sealed record GoogleSignInRequest
{
    public string? Version { get; init; }

    public bool Enabled { get; init; }

    public required string? ClientId { get; init; }

    public string? ClientSecret { get; init; }

    public bool ClearSecret { get; init; }

    public SaveGoogleSignIn ToCommand() => new(Version, new GoogleSignInValues(Enabled, ClientId), ClientSecret, ClearSecret);

    // The generated print of a record would list the secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public sealed record OidcSignInRequest
{
    public string? Version { get; init; }

    public bool Enabled { get; init; }

    public required string? Authority { get; init; }

    public required string? ClientId { get; init; }

    public string? DisplayName { get; init; }

    public string? ClientSecret { get; init; }

    public bool ClearSecret { get; init; }

    public SaveOidcSignIn ToCommand() => new(Version, new OidcSignInValues(Enabled, Authority, ClientId, DisplayName), ClientSecret, ClearSecret);

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

// GOOGLE1: the "Sign-in providers" block of Admin > System (system admins only; the handlers ask the authorizer). Saving is a sensitive admin function.
public static class SignInProviderEndpoints
{
    public static IEndpointRouteBuilder MapSignInProviderEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/admin/sign-in-providers").WithTags("SignInProviders");

        // On the route builder, not the group: an empty pattern in a group maps with a trailing slash.
        routes.MapGet("/admin/sign-in-providers", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<SignInProvidersDto, Error>>(new GetSignInProviders(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("SignInProviders")
            .Produces<SignInProvidersDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPut("/google", async (GoogleSignInRequest request, IMessageBus bus, AccountGate gate, SignInProviderCatalog catalog, CancellationToken ct) =>
                await Saved(await gate.RunAsync("settings", () => bus.InvokeAsync<Result<SignInProvidersDto, Error>>(request.ToCommand(), ct), ct), catalog))
            .SensitiveAdminFunction("sign-in.google.save")
            .Produces<SignInProvidersDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/oidc", async (OidcSignInRequest request, IMessageBus bus, AccountGate gate, SignInProviderCatalog catalog, CancellationToken ct) =>
                await Saved(await gate.RunAsync("settings", () => bus.InvokeAsync<Result<SignInProvidersDto, Error>>(request.ToCommand(), ct), ct), catalog))
            .SensitiveAdminFunction("sign-in.oidc.save")
            .Produces<SignInProvidersDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // Opens a connection to the provider: per signed-in admin and route, the same budget as the test mail.
        group.MapPost("/{provider}/check", async (string provider, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<SignInCheckResult, Error>>(new CheckSignInProvider(provider), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MailAdmin)
            .Produces<SignInCheckResult>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return routes;
    }

    // The settings are committed when the bus call returns: only now may the sign-in pick them up.
    private static Task<IResult> Saved(Result<SignInProvidersDto, Error> result, SignInProviderCatalog catalog)
    {
        if (result.IsSuccess)
        {
            catalog.Invalidate();
        }

        return Task.FromResult(result.ToHttpResult(TypedResults.Ok));
    }
}
