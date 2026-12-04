using System.Security.Claims;
using System.Text.Encodings.Web;
using iPath.Api.Http;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using iPath.Domain.Devices;
using iPath.Domain.UploadLinks;
using iPath.Application.UploadLinks;
using iPath.Infrastructure.Devices;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

public static class DeviceClaims
{
    public const string DeviceId = "ipath.device";
}

// Marks an endpoint a paired device (bearer token) may call. Without it a bearer request never reaches the endpoint, whatever the endpoint
// otherwise allows (default deny, MOB1). The committed list in the tests names every marked endpoint.
public sealed class DeviceAllowed
{
    public static readonly DeviceAllowed Instance = new();

    private DeviceAllowed()
    {
    }
}

public static class DeviceAllowedEndpointExtensions
{
    public static TBuilder AllowedForDevices<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(DeviceAllowed.Instance);
}

public enum BearerKind
{
    None,
    Device,
    ApiToken,
    UploadLink,
}

public static class BearerRequest
{
    // A request with a cookie and a bearer token is a cookie request: the token is ignored. The one rule behind the scheme selection,
    // the origin check and the scope guards. An "ipt_" value is an API token (TOKEN1); every other bearer value is a device token (MOB1), so a
    // malformed or unknown value behaves exactly as it did before API tokens existed.
    public static BearerKind KindOf(HttpRequest request)
    {
        if (request.Cookies.ContainsKey(AuthenticationSetup.CookieName) || BearerTokens.ValueOf(request.Headers.Authorization.ToString()) is not { } value)
        {
            return BearerKind.None;
        }

        // The prefix picks the kind: "ipt_" an API token (TOKEN1), "ipu_" an upload link (UPLINK1), anything else a device token.
        return value.StartsWith(ApiTokenFormat.Prefix, StringComparison.Ordinal) ? BearerKind.ApiToken
            : value.StartsWith(UploadLinkFormat.Prefix, StringComparison.Ordinal) ? BearerKind.UploadLink
            : BearerKind.Device;
    }

    public static bool Is(HttpRequest request) => KindOf(request) != BearerKind.None;
}

// The second sign-in path: "Authorization: Bearer <device token>". Every request is checked against the database (DeviceAuthenticator);
// the identity carries the account and the device id and no security stamp, so a new password does not end a device. Failure texts are
// fixed: nothing of the token is ever put into a message.
public sealed class DeviceAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (DeviceTokens.FromAuthorizationHeader(Request.Headers.Authorization.ToString()) is not { } token)
        {
            return AuthenticateResult.NoResult();
        }

        var attempt = await Context.RequestServices.GetRequiredService<DeviceAuthenticator>().AuthenticateAsync(token, Context.RequestAborted);
        if (attempt.Device is not { } device)
        {
            Context.Items[RefusalKey] = attempt.Refusal;
            return AuthenticateResult.Fail("The device token was refused.");
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, device.AccountId.ToString()), new Claim(DeviceClaims.DeviceId, device.DeviceId.ToString())],
            Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private const string RefusalKey = "ipath.device.refusal";

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (Context.Items[RefusalKey] is Error refusal)
        {
            await ResultHttpMapping.ToProblem(refusal).ExecuteAsync(Context);
        }
    }
}

// Default deny: a bearer-only request to anything not marked for its kind (AllowedForDevices, AllowedForTokens, AllowedForUploadLinks) is refused here, before
// authentication, whether the endpoint needs a login or not (so a token never reaches the sign-out, the registration or anything else, and
// nothing about the token is checked: a valid and a wrong token get the same answer). No endpoint matched counts as not marked.
public sealed class BearerScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            var refusal = BearerRequest.KindOf(context.Request) switch
            {
                BearerKind.Device when context.GetEndpoint()?.Metadata.GetMetadata<DeviceAllowed>() is null => DeviceErrors.NotAllowed,
                BearerKind.ApiToken when context.GetEndpoint()?.Metadata.GetMetadata<ApiTokenScope>() is null => ApiTokenErrors.NotAllowed,
                BearerKind.UploadLink when context.GetEndpoint()?.Metadata.GetMetadata<UploadLinkAllowed>() is null => UploadLinkErrors.NotAllowed,
                _ => null,
            };
            if (refusal is not null)
            {
                await ResultHttpMapping.ToProblem(refusal).ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }
}

public static class DeviceSecurity
{
    public const string PolicyScheme = "iPath";
    public const string DeviceScheme = "Device";
    public const string ApiTokenScheme = "ApiToken";
    public const string UploadLinkScheme = "UploadLink";
    public const string CorsPolicy = "mobile-app";

    // The app's web view: its origins only, the two headers it needs, no credentials mode (the bearer token is not a cookie).
    public static void AddDeviceCors(this IServiceCollection services) =>
        services.AddCors().AddOptions<CorsOptions>().Configure<MobileSettings>((cors, mobile) =>
            cors.AddPolicy(CorsPolicy, policy => policy
                .WithOrigins([.. mobile.AllowedOrigins])
                .WithMethods("GET", "POST", "DELETE")
                // Range: the viewer reads a pyramid TIFF by byte range; Content-Range and Accept-Ranges must be readable by the page for that, and Retry-After for the stream's back-off.
                .WithHeaders("Authorization", "Content-Type", "Range")
                .WithExposedHeaders("Content-Range", "Accept-Ranges", "Retry-After")
                .SetPreflightMaxAge(TimeSpan.FromHours(1))));

    public static bool IsAllowedOrigin(MobileSettings mobile, string origin) =>
        mobile.AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase);
}

// The same rule, from the principal and after authentication (defence in depth): an identity that carries the device claim never reaches an
// endpoint that is not marked AllowedForDevices, whatever scheme produced it and whatever the request's headers and cookies say.
public sealed class DevicePrincipalGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.HasClaim(c => c.Type == DeviceClaims.DeviceId) && context.GetEndpoint()?.Metadata.GetMetadata<DeviceAllowed>() is null)
        {
            await ResultHttpMapping.ToProblem(DeviceErrors.NotAllowed).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
