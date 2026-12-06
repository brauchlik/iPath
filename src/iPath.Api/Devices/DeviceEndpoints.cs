using System.Security.Claims;
using iPath.Api.Accounts;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.Devices;
using iPath.Application.Push;
using iPath.Domain.Common;
using iPath.Domain.Devices;
using iPath.Infrastructure.Notifications;
using Wolverine;

namespace iPath.Api.Devices;

public sealed record PairRequest(string? Code, string? DeviceName);

// PUSH1: the phone's Firebase registration token. In the body only; the generated print of a record would list it.
public sealed record PushTokenRequest(string? Token)
{
    private bool PrintMembers(System.Text.StringBuilder builder) => false;
}

// MOB1: pairing a phone with an account. Creating a code, listing and removing devices are for the signed-in web session only: none of them
// carries the device marker, so a bearer token never reaches them. The pairing call itself is anonymous (the app has no token yet); the
// code is the proof. Codes and tokens travel in bodies only, and the answers that hold one are never cached.
public static class DeviceEndpoints
{
    public static IEndpointRouteBuilder MapDeviceEndpoints(this IEndpointRouteBuilder routes)
    {
        var devices = routes.MapGroup("/devices").WithTags("Devices");

        devices.MapPost("/pairing-codes", async (HttpContext http, IMessageBus bus, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return (await bus.InvokeAsync<Result<PairingCodeDto, Error>>(new CreatePairingCode(), ct)).ToHttpResult(TypedResults.Ok);
            })
            .RequireRateLimiting(RateLimits.PairingCreate)
            .Produces<PairingCodeDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // The code names the account whose turn the pairing takes (the limit is counted inside it). A code that is not there answers at
        // once, the same as one that was used or has expired.
        devices.MapPost("/pair", async (PairRequest request, HttpContext http, PairingCodes codes, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (codes.Peek(request.Code) is not { } accountId)
                {
                    return ResultHttpMapping.ToProblem(DeviceErrors.CodeInvalid);
                }

                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(accountId),
                    () => bus.InvokeAsync<Result<PairedDeviceDto, Error>>(new RedeemPairingCode(request.Code, request.DeviceName), ct),
                    ct);

                // SIGNIN1: handing out the device token is the sign-in (later requests with it are not).
                if (result.IsSuccess)
                {
                    await bus.InvokeAsync(new RecordSignedIn(accountId, SignInMethods.DevicePairing, SignInAddress.Key(http.Connection.RemoteIpAddress)), ct);
                }

                return result.ToHttpResult(TypedResults.Ok);
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.PairingRedeem)
            .Produces<PairedDeviceDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        devices.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<DeviceDto>, Error>>(new ListMyDevices(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<DeviceDto>>();

        devices.MapGet("/self", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<DeviceDto, Error>>(new GetMyDeviceInfo(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<DeviceDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The app's own "unpair": the device named by the token, nothing else. There is no way to name another device here.
        devices.MapDelete("/self", async (HttpContext http, IMessageBus bus, AccountGate gate, NotificationBroadcaster broadcaster, CancellationToken ct) =>
            {
                var userId = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? Guid.Empty.ToString());
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(userId),
                    () => bus.InvokeAsync<Result<Guid, Error>>(new RemoveOwnDevice(), ct),
                    ct);
                if (result.IsSuccess)
                {
                    broadcaster.CloseSource(userId, result.Value);
                }

                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .AllowedForDevices()
            .AllowedWhileReadOnly()
            .AllowedBeforeTerms()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // PUSH1: the phone's push registration. The device named by the token only, nothing else: no id in the route (ADR 0002). With push off the answer is 409
        // Push.Off and nothing is stored. The token is never returned.
        devices.MapPut("/self/push-token", async (PushTokenRequest request, HttpContext http, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var userId = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? Guid.Empty.ToString());
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(userId),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new SetOwnPushToken(request.Token), ct),
                    ct);
                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .AllowedForDevices()
            .RequireRateLimiting(RateLimits.PushToken)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // Clearing is always allowed (the app does it when it is unpaired or signed out), also while the site is read-only or push is off.
        devices.MapDelete("/self/push-token", async (HttpContext http, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var userId = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? Guid.Empty.ToString());
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(userId),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new ClearOwnPushToken(), ct),
                    ct);
                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .AllowedForDevices()
            .AllowedWhileReadOnly()
            .RequireRateLimiting(RateLimits.PushToken)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        devices.MapDelete("/{id:guid}", async (Guid id, HttpContext http, IMessageBus bus, AccountGate gate, NotificationBroadcaster broadcaster, CancellationToken ct) =>
            {
                var userId = Guid.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? Guid.Empty.ToString());
                var result = await gate.RunAsync(
                    AccountEndpoints.AccountKey(userId),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new RemoveMyDevice(id), ct),
                    ct);
                if (result.IsSuccess)
                {
                    broadcaster.CloseSource(userId, id);
                }

                return result.ToHttpResult(_ => TypedResults.NoContent());
            })
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapGet("/version", async (IMessageBus bus, CancellationToken ct) =>
                TypedResults.Ok(await bus.InvokeAsync<ApiVersionDto>(new GetApiVersion(), ct)))
            .WithTags("Devices")
            .AllowAnonymous()
            .AllowedForDevices()
            .RequireRateLimiting(RateLimits.EntryPage)
            .Produces<ApiVersionDto>();

        return routes;
    }
}
