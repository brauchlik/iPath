using System.Security.Cryptography;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Wolverine;

namespace iPath.Api.Accounts;

public sealed record TwoFactorSetupRequest(string? Password, string? Code);

public sealed record TwoFactorCodeRequest(string? Code);

// ADMIN2FA1: a system admin's authenticator app and the once-per-session code (docs/design/admin-2fa.md). Cookie sessions only: no route here carries
// a device or API token scope. Every call that changes something takes the account's turn, so two calls never meet the same row.
public static class TwoFactorEndpoints
{
    public static IEndpointRouteBuilder MapTwoFactorEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/account/two-factor").WithTags("TwoFactor");

        group.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<TwoFactorStatusDto, Error>>(new GetTwoFactorStatus(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<TwoFactorStatusDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/setup", async (TwoFactorSetupRequest request, HttpContext http, UserManager<User> users, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(Caller(http, users)),
                    () => bus.InvokeAsync<Result<TwoFactorOutcome<TwoFactorSetupDto>, Error>>(new StartTwoFactorSetup(request.Password, request.Code), ct),
                    ct);
                return Answer(result, TypedResults.Ok);
            })
            .Produces<TwoFactorSetupDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/confirm", async (TwoFactorCodeRequest request, HttpContext http, UserManager<User> users, SignInManager<User> signIn, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var session = await SessionStart.BeginAsync(http);
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(Caller(http, users)),
                    () => bus.InvokeAsync<Result<TwoFactorOutcome<RecoveryCodesDto>, Error>>(new ConfirmTwoFactor(request.Code), ct),
                    ct);
                if (result is { IsSuccess: true, Value.Refusal: null })
                {
                    await session.CompleteAsync(http, users, signIn);
                }

                return Answer(result, TypedResults.Ok);
            })
            .Produces<RecoveryCodesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The call that marks this session as verified (the sensitive functions then work without a further code, until the mark ends).
        group.MapPost("/verify", async (TwoFactorCodeRequest request, HttpContext http, UserManager<User> users, SignInManager<User> signIn, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var session = await SessionStart.BeginAsync(http);
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(Caller(http, users)),
                    () => bus.InvokeAsync<Result<TwoFactorOutcome<TwoFactorVerifiedDto>, Error>>(new VerifyTwoFactor(request.Code), ct),
                    ct);
                if (result is { IsSuccess: true, Value.Refusal: null })
                {
                    await session.CompleteAsync(http, users, signIn);
                }
                else if (result is { IsSuccess: true, Value.Refusal: { } refusal } && refusal.Code == TwoFactorErrors.CodeInvalid.Code)
                {
                    // SIGNIN1: the second step of an admin's session failed: one entry for the account (reason code only), capped per minute. A code that
                    // works is not a sign-in (the cookie was issued at the password step), so it writes nothing.
                    var accountId = Caller(http, users);
                    await gate.RunAsync(AccountEndpoints.AccountKey(accountId), async () =>
                    {
                        await bus.InvokeAsync(new RecordSignInFailed(accountId, SignInFailureReasons.TwoFactor, SignInAddress.Key(http.Connection.RemoteIpAddress)), ct);
                        return true;
                    }, ct);
                }

                return Answer(result, TypedResults.Ok);
            })
            .Produces<TwoFactorVerifiedDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/disable", async (TwoFactorSetupRequest request, HttpContext http, UserManager<User> users, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                Answer(
                    await gate.RunAsync(
                        AccountEndpoints.AccountKey(Caller(http, users)),
                        () => bus.InvokeAsync<Result<TwoFactorOutcome<Unit>, Error>>(new DisableTwoFactor(request.Password, request.Code), ct),
                        ct),
                    _ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/recovery-codes", async (TwoFactorCodeRequest request, HttpContext http, UserManager<User> users, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Answer(
                    await gate.RunAsync(
                        AccountEndpoints.AccountKey(Caller(http, users)),
                        () => bus.InvokeAsync<Result<TwoFactorOutcome<RecoveryCodesDto>, Error>>(new NewRecoveryCodes(request.Code), ct),
                        ct),
                    TypedResults.Ok);
            })
            .Produces<RecoveryCodesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return routes;
    }

    private static Guid Caller(HttpContext http, UserManager<User> users) => Guid.TryParse(users.GetUserId(http.User), out var id) ? id : Guid.Empty;

    private static IResult Answer<T>(Result<TwoFactorOutcome<T>, Error> result, Func<T, IResult> ok) =>
        result.IsFailure ? ResultHttpMapping.ToProblem(result.Error)
        : result.Value.Refusal is { } refusal ? ResultHttpMapping.ToProblem(refusal)
        : ok(result.Value.Value!);
}

// A cookie from before the session id existed has none: this call gives it one (in the ticket the handler reads) and, on success, re-issues the cookie.
internal sealed class SessionStart
{
    private bool _assigned;

    public static async Task<SessionStart> BeginAsync(HttpContext http)
    {
        var start = new SessionStart();
        var auth = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (auth is { Succeeded: true, Properties: { } properties } && !properties.Items.ContainsKey(SessionKeys.Id))
        {
            properties.Items[SessionKeys.Id] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            start._assigned = true;
        }

        return start;
    }

    public async Task CompleteAsync(HttpContext http, UserManager<User> users, SignInManager<User> signIn)
    {
        if (_assigned && await users.GetUserAsync(http.User) is { } user)
        {
            await signIn.RefreshSignInAsync(user);
        }
    }
}
