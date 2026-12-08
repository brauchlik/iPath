using System.Diagnostics;
using System.Security.Claims;
using iPath.Api.Communities;
using iPath.Application.Abstractions;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Application.Rooms;
using iPath.Infrastructure.Notifications;
using Microsoft.AspNetCore.Identity;
using Wolverine;

namespace iPath.Api.Accounts;

// Identifier: the email or the user name (A7).
public sealed record LoginRequest(string? Identifier, string? Password, bool RememberMe = false);

public sealed record LegacyPasswordChangeRequest(Guid UserId, string? Proof, string? NewPassword, bool RememberMe = false);

// Each endpoint maps HTTP to one use case; only the cookie (sign-in, sign-out, renewal) is handled here.
public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/account").WithTags("Account");

        // All registrations take one turn each, so two for the same address or name meet the handler's checks, never
        // the unique index.
        group.MapPost("/register", async (RegisterAccount command, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync("register", () => bus.InvokeAsync<Result<Unit, Error>>(command, ct), ct))
                    .ToHttpResult(_ => TypedResults.Accepted((string?)null)))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        // The first confirmation hands the registration's application on (mail and admin alert); it takes the turn of
        // that community after the account's, as applying does, so the alert's hourly cap is exact (and the system-wide turn of the
        // "new registration" alert, last). An unconfirmed
        // account cannot apply, so its pending applications do not change between this lookup and the turn.
        group.MapPost("/confirm-email", async (ConfirmEmail command, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var communities = await bus.InvokeAsync<Result<IReadOnlyList<Guid>, Error>>(new GetPendingApplicationCommunities(command.UserId), ct);
                string[] keys = [AccountKey(command.UserId), .. communities.Value.Select(CommunityEndpoints.CommunityKey), RegistrationAlertKey];
                return (await gate.RunAsync(keys, () => bus.InvokeAsync<Result<Unit, Error>>(command, ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent());
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem();

        group.MapPost("/confirm-email/resend", async (ResendConfirmation command, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(command, ct)).ToHttpResult(_ => TypedResults.Accepted((string?)null)))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status202Accepted)
            .ProducesValidationProblem();

        group.MapPost("/login", async (
                LoginRequest request,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                // D1: the per-address limit comes first, before any lookup, so a blocked address learns nothing about
                // accounts. The address is the remote end as ASP.NET sees it (forwarded only from trusted proxies).
                var address = SignInAddress.Key(http.Connection.RemoteIpAddress);
                if (address is not null)
                {
                    var throttle = await bus.InvokeAsync<Result<Unit, Error>>(new ThrottleSignIn(address), ct);
                    if (throttle.IsFailure)
                    {
                        return ResultHttpMapping.ToProblem(throttle.Error);
                    }
                }

                // The lookup and the hash run outside any turn; only the decision and the failed-count update take the
                // account's turn, so a waiting request learns nothing from how long it waited.
                var check = await bus.InvokeAsync<LoginCheck>(new CheckLogin(request.Identifier, request.Password), ct);
                if (check.UserId is not { } accountId)
                {
                    if (address is not null)
                    {
                        await bus.InvokeAsync(new RecordSignInFailure(address), ct);
                    }

                    return ResultHttpMapping.ToProblem(AccountErrors.InvalidCredentials);
                }

                var result = await gate.RunAsync(
                    AccountKey(accountId),
                    () => bus.InvokeAsync<Result<LoginOutcome, Error>>(new LogIn(accountId, request.Password, check.SecurityStamp, check.Matched, address), ct),
                    ct);
                if (result.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(result.Error);
                }

                if (result.Value.Refusal == AccountErrors.InvalidCredentials && address is not null)
                {
                    await bus.InvokeAsync(new RecordSignInFailure(address), ct);
                }

                if (result.Value.ChangeRequired is { } change)
                {
                    return ResultHttpMapping.ToProblem(result.Value.Refusal!, new Dictionary<string, object?>
                    {
                        ["userId"] = change.UserId,
                        ["proof"] = change.Proof,
                        ["passwordRules"] = change.PasswordRules,
                        ["reason"] = change.Reason.ToString(),
                    });
                }

                if (result.Value is not { UserId: { } userId })
                {
                    return ResultHttpMapping.ToProblem(result.Value.Refusal!);
                }

                // SIGNIN1: the entry comes first, so a sign-in the log could not record does not happen.
                await bus.InvokeAsync(new RecordSignedIn(userId, result.Value.Method ?? SignInMethods.Password, address), ct);
                await signIn.SignInAsync(await FindAsync(users, userId), request.RememberMe);
                return TypedResults.NoContent();
            })
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        // The step after a 403 Account.PasswordChangeRequired: the proof from that answer and a new password. Success
        // signs in, like a login.
        group.MapPost("/password/legacy", async (
                LegacyPasswordChangeRequest request,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                var command = new CompleteLegacyPasswordChange(request.UserId, request.Proof, request.NewPassword);
                var result = await gate.RunAsync(AccountKey(request.UserId), () => bus.InvokeAsync<Result<Guid, Error>>(command, ct), ct);
                if (result.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(result.Error);
                }

                await bus.InvokeAsync(new RecordSignedIn(result.Value, SignInMethods.PasswordChangeProof, SignInAddress.Key(http.Connection.RemoteIpAddress)), ct);
                await signIn.SignInAsync(await FindAsync(users, result.Value), request.RememberMe);
                return TypedResults.NoContent();
            })
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // N1b rule S8: the account's live notification streams end with the sign-out.
        group.MapPost("/logout", async (SignInManager<User> signIn, HttpContext context, NotificationBroadcaster broadcaster, RoomStore rooms, ICurrentUser currentUser, ITwoFactorSessions twoFactor) =>
            {
                var signedIn = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId);

                // ADMIN2FA1: a verified-code mark ends with the session it was made for, even if the cookie is copied.
                if (currentUser.SessionId is { } sessionId)
                {
                    twoFactor.End(sessionId);
                }

                await signIn.SignOutAsync();
                if (signedIn)
                {
                    broadcaster.CloseAll(userId);
                    rooms.RemoveUser(userId);
                }

                return TypedResults.NoContent();
            })
            .AllowAnonymous()
            .AllowedWhileReadOnly()
            .AllowedBeforeTerms()
            .Produces(StatusCodes.Status204NoContent);

        // One address after the other, and every answer takes at least the same time, so neither a burst nor the clock tells a
        // known address from an unknown one. The wait is real time on purpose: it guards against a network observer, not logic.
        // A request waits in the gate for at most the floor: a queued duplicate has nothing to add once the first has run.
        // Whatever goes wrong inside still answers 202 after the floor; the request was well formed and the mail is best effort.
        group.MapPost("/password/forgot", async (
                RequestPasswordReset command,
                IMessageBus bus,
                AccountGate gate,
                ILookupNormalizer normalizer,
                ILoggerFactory loggers,
                IConfiguration configuration,
                CancellationToken ct) =>
            {
                var started = Stopwatch.GetTimestamp();
                var floor = configuration.GetValue("Account:ForgotPasswordMinimumResponse", TimeSpan.FromMilliseconds(400));
                var email = AccountRules.ValidEmail(command.Email);
                IResult answer;
                try
                {
                    if (email.IsFailure)
                    {
                        answer = (await bus.InvokeAsync<Result<Unit, Error>>(command, ct)).ToHttpResult(_ => TypedResults.Accepted((string?)null));
                    }
                    else
                    {
                        using var waitCap = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        if (floor > TimeSpan.Zero)
                        {
                            waitCap.CancelAfter(floor);
                        }

                        await gate.RunAsync(
                            $"forgot:{normalizer.NormalizeEmail(email.Value)}",
                            () => bus.InvokeAsync<Result<Unit, Error>>(command, ct),
                            waitCap.Token);
                        answer = TypedResults.Accepted((string?)null);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    answer = TypedResults.Accepted((string?)null);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    loggers.CreateLogger("iPath.Api.Accounts.ForgotPassword").LogError("Forgot password failed with {ExceptionType}", e.GetType().Name);
                    answer = TypedResults.Accepted((string?)null);
                }

                var remaining = floor - Stopwatch.GetElapsedTime(started);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, ct);
                }

                return answer;
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.PasswordForgot)
            .Produces(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapPost("/password/reset", async (ResetPassword command, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(AccountKey(command.UserId), () => bus.InvokeAsync<Result<Unit, Error>>(command, ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem();

        group.MapPost("/password/change", async (
                ChangePassword command,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                var result = await gate.RunAsync(
                    $"account:{users.GetUserId(http.User)}",
                    () => bus.InvokeAsync<Result<PasswordChangeOutcome, Error>>(command, ct),
                    ct);
                if (result.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(result.Error);
                }

                if (result.Value is not { UserId: { } userId })
                {
                    return ResultHttpMapping.ToProblem(result.Value.Refusal!);
                }

                // The change gave the account a new security stamp; this session gets a cookie that carries it.
                await signIn.RefreshSignInAsync(await FindAsync(users, userId));
                return TypedResults.NoContent();
            })
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem();

        // EMAIL3: the signed-in person asks for a new address: the current password (a system admin also the code of the sensitive-function gate). 202 whether
        // or not the address is free: the old address stays the account's until the link to the new one is used. The change renewed the account's security stamp (it
        // ends the older links and the other sessions); this session gets a cookie that carries the new one.
        group.MapPost("/email/change", async (
                RequestEmailChange command,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                var result = await gate.RunAsync(
                    $"account:{users.GetUserId(http.User)}",
                    () => bus.InvokeAsync<Result<EmailChangeOutcome, Error>>(command, ct),
                    ct);
                if (result.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(result.Error);
                }

                if (result.Value is not { UserId: { } userId })
                {
                    return ResultHttpMapping.ToProblem(result.Value.Refusal!);
                }

                await signIn.RefreshSignInAsync(await FindAsync(users, userId));
                return (IResult)TypedResults.Accepted((string?)null);
            })
            .RequireRateLimiting(RateLimits.OwnEmail)
            .Produces(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // EMAIL3: the link to the new address. Signed in or not (the person may open it on a phone); it never signs anyone in. Takes the turn of the account and
        // the one of the registrations, so the address cannot be taken between the check and the change.
        group.MapPost("/email/confirm", async (ConfirmEmailChange command, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync([AccountKey(command.UserId), "register"], () => bus.InvokeAsync<Result<Unit, Error>>(command, ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem();

        group.MapGet("/password-rules", async (IMessageBus bus, CancellationToken ct) =>
                TypedResults.Ok(await bus.InvokeAsync<IReadOnlyList<PasswordRuleDto>>(new GetPasswordRules(), ct)))
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.EntryPage)
            .Produces<IReadOnlyList<PasswordRuleDto>>();

        group.MapGet("/me", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<MyAccountDto, Error>>(new GetMyAccount(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedBeforeTerms()
            .AllowedForDevices()
            .Produces<MyAccountDto>();

        // Accepting the current general terms (the version the UI showed); lifts the terms gate.
        group.MapPost("/terms", async (AcceptTerms command, HttpContext http, IMessageBus bus, AccountGate gate, UserManager<User> users, CancellationToken ct) =>
                (await gate.RunAsync($"account:{users.GetUserId(http.User)}", () => bus.InvokeAsync<Result<Unit, Error>>(command, ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedBeforeTerms()
            .AllowedWhileReadOnly()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/profile", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<ProfileDto, Error>>(new GetMyProfile(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<ProfileDto>();

        // X10 (H1): the same turn as an admin's edit of this profile (PUT /api/users/{id}/profile), so a first save never meets another.
        group.MapPut("/profile", async (UpdateMyProfile command, HttpContext http, UserManager<User> users, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"account:{users.GetUserId(http.User)}", () => bus.InvokeAsync<Result<ProfileDto, Error>>(command, ct), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<ProfileDto>()
            .ProducesValidationProblem();

        // ACCT1: the tokens that act as the caller (Security page): list and revoke, nothing else. No create (the system admins' call), no token or device mark:
        // a token never lists or revokes tokens. An id that is not the caller's is 404. Revoking ends access, so it also works while the site is read-only.
        group.MapGet("/api-tokens", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<OwnApiTokenDto>, Error>>(new ListMyApiTokens(), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.Account)
            .Produces<IReadOnlyList<OwnApiTokenDto>>();

        group.MapDelete("/api-tokens/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<Unit, Error>>(new RevokeMyApiToken(id), ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .AllowedWhileReadOnly()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    internal static string AccountKey(Guid userId) => $"account:{userId}";

    // REG1: the hourly cap of the "new registration" alert is system-wide, so the callers that may send it take this one turn (after the account's, before no other).
    internal const string RegistrationAlertKey = "registration-alert";

    internal static async Task<User> FindAsync(UserManager<User> users, Guid userId) =>
        await users.FindByIdAsync(userId.ToString())
        ?? throw new InvalidOperationException($"Account {userId} vanished between its use case and its sign-in.");
}
