using System.Security.Claims;
using iPath.Api.Communities;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Wolverine;

namespace iPath.Api.Accounts;

// GOOG3: the terms versions the page showed, for the default community that takes the application (as RegisterAccount's); not asked without one.
public sealed record CompleteExternalRegistrationRequest(
    string? UserName,
    string? FirstName,
    string? FamilyName,
    int? GeneralTermsVersion = null,
    int? CommunityTermsVersion = null);

// GOOG2: what the "Complete your account" page may know about the pending external sign-in: these four values and nothing else (never the
// provider's subject id, never a token). The e-mail is for display only; the account is made from the provider's own claim.
public sealed record PendingExternalSignInDto(string Email, string? GivenName, string? FamilyName, string ProviderDisplayName);

// External sign-in, per provider (Google and the generic OpenIdConnect one). The challenge and the callback are
// browser navigations, so they answer with redirects to UI pages (never to another site); only the completion step is
// an API call. Between callback and completion the external identity waits in Identity's short-lived external cookie.
public static class ExternalLoginEndpoints
{
    public const string LoginPage = "/login";

    // Carried through the round trip to the provider, so an external sign-in follows the same "remember me" rule as a
    // password one.
    private const string RememberMeItem = "rememberMe";

    public static IEndpointRouteBuilder MapExternalLoginEndpoints(this IEndpointRouteBuilder routes)
    {
        MapProvider(routes, "google", LoginProviders.Google);
        MapProvider(routes, "oidc", LoginProviders.Oidc);

        // The sign-in page lists the providers it offers; the answer is an empty list when none is configured.
        routes.MapGet("/account/external-providers", async (SignInProviderCatalog catalog, CancellationToken ct) =>
        {
            var providers = new List<object>();
            foreach (var id in new[] { SignInProviderIds.Google, SignInProviderIds.Oidc })
            {
                if (await catalog.GetAsync(id, ct) is { Active: true } provider)
                {
                    providers.Add(new { id, displayName = provider.DisplayName });
                }
            }

            return TypedResults.Ok(providers);
        })
        .AllowAnonymous();

        return routes;
    }

    private static void MapProvider(IEndpointRouteBuilder routes, string segment, string scheme)
    {
        var group = routes.MapGroup($"/account/{segment}").WithTags("Account");

        group.MapGet("/", async (string? returnUrl, bool? rememberMe, SignInManager<User> signIn, IAuthenticationSchemeProvider schemes) =>
            {
                if (await schemes.GetSchemeAsync(scheme) is null)
                {
                    return ResultHttpMapping.ToProblem(Error.NotFound("Account.ExternalProviderUnavailable", "This sign-in is not configured."));
                }

                var callback = $"/api/account/{segment}/callback?returnUrl={Uri.EscapeDataString(LocalPath(returnUrl))}";
                var properties = signIn.ConfigureExternalAuthenticationProperties(scheme, callback);
                properties.Items[RememberMeItem] = (rememberMe == true).ToString();
                return TypedResults.Challenge(properties, [scheme]);
            })
            .AllowAnonymous();

        group.MapGet("/callback", async (
                string? returnUrl,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                ILoggerFactory loggers,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                var info = await signIn.GetExternalLoginInfoAsync();
                if (info is null || info.LoginProvider != scheme)
                {
                    return TypedResults.Redirect(ErrorPage(AccountErrors.ExternalLoginMissing));
                }

                // The one turn of the "new registration" alert: linking a provider to an unconfirmed account confirms its address.
                var result = await gate.RunAsync(
                    AccountEndpoints.RegistrationAlertKey,
                    () => bus.InvokeAsync<Result<ExternalSignInOutcome, Error>>(new ExternalSignIn(IdentityOf(info)), ct),
                    ct);
                if (result.IsFailure)
                {
                    await http.SignOutAsync(IdentityConstants.ExternalScheme);
                    return TypedResults.Redirect(ErrorPage(result.Error));
                }

                var address = SignInAddress.Key(http.Connection.RemoteIpAddress);
                if (result.Value is { Refusal: { } refusal, RefusedUserId: { } refusedId })
                {
                    // SIGNIN1: a known account that may not sign in: one entry (reason code only), the same redirect as before.
                    await SignInEntries.TryRecordFailureAsync(bus, gate, loggers, refusedId, SignInFailureReasons.Of(refusal) ?? SignInFailureReasons.Refused, address, ct);
                    await http.SignOutAsync(IdentityConstants.ExternalScheme);
                    return TypedResults.Redirect(ErrorPage(refusal));
                }

                if (result.Value is not { UserId: { } userId })
                {
                    return TypedResults.Redirect($"/account/register/{segment}?returnUrl={Uri.EscapeDataString(LocalPath(returnUrl))}");
                }

                await http.SignOutAsync(IdentityConstants.ExternalScheme);
                await bus.InvokeAsync(new RecordSignedIn(userId, SignInMethods.ForProvider(scheme), address), ct);
                await signIn.SignInAsync(await AccountEndpoints.FindAsync(users, userId), RememberMe(info), info.LoginProvider);
                return TypedResults.Redirect(LocalPath(returnUrl));
            })
            .AllowAnonymous();

        // GOOG2: the pending external sign-in, for the browser that holds it (Identity's external cookie, the same one the completion reads).
        // Nobody else gets anything: no cookie, a cookie of the other provider or an expired one all answer 401 with no values.
        group.MapGet("/pending", async (HttpContext http, SignInManager<User> signIn) =>
            {
                var info = await signIn.GetExternalLoginInfoAsync();
                var identity = info is null || info.LoginProvider != scheme ? null : IdentityOf(info);
                if (identity is not { EmailVerified: true, Email: { } email } || !EmailAddress.IsValid(email))
                {
                    return ResultHttpMapping.ToProblem(AccountErrors.ExternalLoginMissing);
                }

                http.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(new PendingExternalSignInDto(email, identity.GivenName, identity.Surname, identity.ProviderDisplayName ?? identity.Provider));
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces<PendingExternalSignInDto>()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/complete", async (
                CompleteExternalRegistrationRequest request,
                HttpContext http,
                IMessageBus bus,
                AccountGate gate,
                UserManager<User> users,
                SignInManager<User> signIn,
                CancellationToken ct) =>
            {
                var info = await signIn.GetExternalLoginInfoAsync();
                if (info is null || info.LoginProvider != scheme)
                {
                    return ResultHttpMapping.ToProblem(AccountErrors.ExternalLoginMissing);
                }

                var command = new CompleteExternalRegistration(
                    IdentityOf(info), request.UserName, request.FirstName, request.FamilyName, request.GeneralTermsVersion, request.CommunityTermsVersion);

                // GOOG3: the application's alert has an hourly cap per community, exact only under the community's turn (as confirm-email and apply take it),
                // then the system-wide turn of the "new registration" alert. The handler resolves the community again.
                var page = await bus.InvokeAsync<Result<RegistrationPageDto, Error>>(new GetRegistrationPage(), ct);
                string[] keys = page.IsSuccess && page.Value.Id is { } communityId
                    ? [CommunityEndpoints.CommunityKey(communityId), AccountEndpoints.RegistrationAlertKey]
                    : [AccountEndpoints.RegistrationAlertKey];
                var result = await gate.RunAsync(keys, () => bus.InvokeAsync<Result<Guid, Error>>(command, ct), ct);
                if (result.IsFailure)
                {
                    return ResultHttpMapping.ToProblem(result.Error);
                }

                await http.SignOutAsync(IdentityConstants.ExternalScheme);
                await bus.InvokeAsync(new RecordSignedIn(result.Value, SignInMethods.ForProvider(scheme), SignInAddress.Key(http.Connection.RemoteIpAddress)), ct);
                await signIn.SignInAsync(await AccountEndpoints.FindAsync(users, result.Value), RememberMe(info), info.LoginProvider);
                return TypedResults.NoContent();
            })
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Account)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static ExternalIdentity IdentityOf(ExternalLoginInfo info) => new(
        info.LoginProvider,
        info.ProviderKey,
        info.Principal.FindFirstValue(ClaimTypes.Email),
        bool.TryParse(info.Principal.FindFirstValue(ExternalClaims.EmailVerified), out var verified) && verified,
        info.Principal.FindFirstValue(ClaimTypes.GivenName),
        info.Principal.FindFirstValue(ClaimTypes.Surname),
        info.ProviderDisplayName);

    private static bool RememberMe(ExternalLoginInfo info) =>
        info.AuthenticationProperties?.Items.TryGetValue(RememberMeItem, out var value) == true
        && bool.TryParse(value, out var remember) && remember;

    private static string ErrorPage(Error error) => $"{LoginPage}?error={Uri.EscapeDataString(error.Code)}";

    // Only a path on this site: an absolute or protocol-relative URL would make the callback an open redirect, and
    // browsers drop tabs and line breaks from a URL, so "/<TAB>/evil" is "//evil" to them (as in IsLocalUrl).
    private static string LocalPath(string? returnUrl) =>
        returnUrl is { Length: > 0 } && returnUrl[0] == '/' && !returnUrl.Any(char.IsControl)
        && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.StartsWith("/\\", StringComparison.Ordinal)
            ? returnUrl
            : "/";
}
