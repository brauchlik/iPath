using System.Security.Claims;
using System.Text.Encodings.Web;
using iPath.Api.Http;
using iPath.Application.Accounts;
using iPath.Application.UploadLinks;
using iPath.Domain.Common;
using iPath.Domain.UploadLinks;
using iPath.Infrastructure.UploadLinks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

public static class UploadLinkClaims
{
    public const string LinkId = "ipath.upload_link";
    public const string CaseId = "ipath.upload_link_case";
}

// Marks an endpoint an upload link ("Authorization: Bearer ipu_...") may call (UPLINK1). Without it a link request never reaches the endpoint, whatever the endpoint otherwise
// allows (default deny, like AllowedForDevices and AllowedForTokens). CaseBound: the route's {id} is a case, and it must be the link's case (anything else is 403 UploadLink.WrongCase).
// The committed list in the tests (UploadLinkAllowedEndpoints.txt) names every marked endpoint.
public sealed record UploadLinkAllowed(bool CaseBound);

public static class UploadLinkEndpointExtensions
{
    public static TBuilder AllowedForUploadLinks<TBuilder>(this TBuilder builder, bool caseBound = false)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new UploadLinkAllowed(caseBound));
}

// The fourth sign-in path: "Authorization: Bearer ipu_...". Every request is checked against the database (UploadLinkAuthenticator). The handler only authenticates: it never signs in, so
// no cookie comes out of a link request. The identity is the link's creator plus the link's id and case: no security stamp and no role claims (rights stay the authorizer's, read per request).
public sealed class UploadLinkAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string RefusalKey = "ipath.upload_link.refusal";
    private const string RetryAfterKey = "ipath.upload_link.retry_after";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var clientKey = SignInAddress.Key(Context.Connection.RemoteIpAddress) ?? "unknown";
        if (UploadLinkFormat.FromAuthorizationHeader(Request.Headers.Authorization.ToString()) is not { } secret)
        {
            Context.Items[RefusalKey] = UploadLinkErrors.Refused;
            return AuthenticateResult.Fail("The upload link was refused.");
        }

        var attempt = await Context.RequestServices.GetRequiredService<UploadLinkAuthenticator>().AuthenticateAsync(secret, clientKey, Context.RequestAborted);
        if (attempt.Link is not { } link)
        {
            Context.Items[RefusalKey] = attempt.Refusal;
            Context.Items[RetryAfterKey] = attempt.RetryAfter;
            if (attempt.Refusal == UploadLinkErrors.Refused)
            {
                Logger.LogWarning("A refused upload link from {Client}", clientKey);
            }

            return AuthenticateResult.Fail("The upload link was refused.");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, link.CreatorId.ToString()),
            new(UploadLinkClaims.LinkId, link.LinkId.ToString()),
            new(UploadLinkClaims.CaseId, link.CaseId.ToString()),
        };
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name));
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (Context.Items[RetryAfterKey] is TimeSpan wait)
        {
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (Context.Items[RefusalKey] is Error refusal)
        {
            await ResultHttpMapping.ToProblem(refusal).ExecuteAsync(Context);
        }
    }
}

// The same rule from the principal and after authentication (defence in depth), plus the case: an identity that carries the link claim never reaches an endpoint that is not marked
// AllowedForUploadLinks, whatever scheme produced it and whatever the request's headers and cookies say, and on a case-bound endpoint the route's case must be the link's case.
public sealed class UploadLinkGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.FindFirstValue(UploadLinkClaims.LinkId) is null)
        {
            await next(context);
            return;
        }

        if (context.GetEndpoint()?.Metadata.GetMetadata<UploadLinkAllowed>() is not { } allowed)
        {
            await ResultHttpMapping.ToProblem(UploadLinkErrors.NotAllowed).ExecuteAsync(context);
            return;
        }

        if (allowed.CaseBound
            && !(Guid.TryParse(context.Request.RouteValues["id"]?.ToString(), out var routeCase)
                && Guid.TryParse(context.User.FindFirstValue(UploadLinkClaims.CaseId), out var linkCase)
                && routeCase == linkCase))
        {
            await ResultHttpMapping.ToProblem(UploadLinkErrors.WrongCase).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
