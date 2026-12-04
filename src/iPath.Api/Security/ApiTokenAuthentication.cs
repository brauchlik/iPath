using System.Security.Claims;
using System.Text.Encodings.Web;
using iPath.Api.Http;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;
using iPath.Infrastructure.ApiTokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

public static class ApiTokenClaims
{
    public const string TokenId = "ipath.api_token";
    public const string TokenName = "ipath.api_token_name";
    public const string Scope = "ipath.scope";
}

// Marks an endpoint an API token holding this scope may call (TOKEN1). Without it a token request never reaches the endpoint, whatever the
// endpoint otherwise allows (default deny, like AllowedForDevices). One endpoint, one scope. The committed list in the tests names every
// marked endpoint and its scope.
public sealed record ApiTokenScope(string Scope);

public static class ApiTokenEndpointExtensions
{
    public static TBuilder AllowedForTokens<TBuilder>(this TBuilder builder, string scope)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new ApiTokenScope(scope));
}

// The third sign-in path: "Authorization: Bearer ipt_...". Every request is checked against the database (ApiTokenAuthenticator). The
// handler only authenticates: it never signs in, so no cookie comes out of a token request. The identity carries the account, the token's id
// and name and one claim per scope, and no security stamp and no role claims (roles stay the authorizer's, read per request).
public sealed class ApiTokenAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private const string RefusalKey = "ipath.api_token.refusal";
    private const string RetryAfterKey = "ipath.api_token.retry_after";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var clientKey = SignInAddress.Key(Context.Connection.RemoteIpAddress) ?? "unknown";
        if (ApiTokenFormat.FromAuthorizationHeader(Request.Headers.Authorization.ToString()) is not { } secret)
        {
            Context.Items[RefusalKey] = ApiTokenErrors.Refused;
            return AuthenticateResult.Fail("The API token was refused.");
        }

        var attempt = await Context.RequestServices.GetRequiredService<ApiTokenAuthenticator>().AuthenticateAsync(secret, clientKey, Context.RequestAborted);
        if (attempt.Token is not { } token)
        {
            Context.Items[RefusalKey] = attempt.Refusal;
            Context.Items[RetryAfterKey] = attempt.RetryAfter;
            if (attempt.Refusal == ApiTokenErrors.Refused)
            {
                Logger.LogWarning("A refused API token from {Client}", clientKey);
            }

            return AuthenticateResult.Fail("The API token was refused.");
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, token.AccountId.ToString()),
            new(ApiTokenClaims.TokenId, token.TokenId.ToString()),
            new(ApiTokenClaims.TokenName, token.Name),
        };
        claims.AddRange(token.Scopes.Select(s => new Claim(ApiTokenClaims.Scope, s)));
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

// The scope check proper, from the principal after authentication (so it holds whatever produced the principal), and the "Used" audit entry:
// one per token, method, route pattern and status within five minutes (ApiTokenUsedGate), for a request that passed authentication with a token.
// It is written after the endpoint has answered so the status is known, through a context of its own (a failed request is recorded too). The
// entry holds the token's name, the endpoint's scope, the method, the route pattern (never the raw path or the query) and the status; never the secret.
// TOKEN3: every such request is also counted (ApiTokenUsageCounter, in memory): read, write or refused by the status it ended with.
public sealed class ApiTokenScopeGuardMiddleware(RequestDelegate next, ILogger<ApiTokenScopeGuardMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, ApiTokenAuditWriter audit, ApiTokenUsedGate gate, ApiTokenUsageCounter usage)
    {
        if (!Guid.TryParse(context.User.FindFirstValue(ApiTokenClaims.TokenId), out var tokenId))
        {
            await next(context);
            return;
        }

        var endpoint = context.GetEndpoint();
        var scope = endpoint?.Metadata.GetMetadata<ApiTokenScope>()?.Scope;
        var failed = false;
        try
        {
            if (scope is null)
            {
                await ResultHttpMapping.ToProblem(ApiTokenErrors.NotAllowed).ExecuteAsync(context);
            }
            else if (!context.User.HasClaim(ApiTokenClaims.Scope, scope))
            {
                await ResultHttpMapping.ToProblem(ApiTokenErrors.ScopeMissing).ExecuteAsync(context);
            }
            else
            {
                await next(context);
            }
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
            usage.Count(tokenId, context.Request.Method, status);
            await WriteUsedAsync(context, audit, gate, tokenId, scope, status);
        }
    }

    private async Task WriteUsedAsync(HttpContext context, ApiTokenAuditWriter audit, ApiTokenUsedGate gate, Guid tokenId, string? scope, int status)
    {
        try
        {
            _ = Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId);
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.TrimEnd('/');
            if (!gate.ShouldWrite(tokenId, context.Request.Method, route, status))
            {
                return;
            }

            await audit.WriteAsync(
                ApiTokenAuditWriter.UsedAction,
                tokenId,
                accountId,
                new
                {
                    Name = context.User.FindFirstValue(ApiTokenClaims.TokenName),
                    Scope = scope,
                    Method = context.Request.Method,
                    Route = route,
                    Status = status,
                });
        }
        catch (Exception e)
        {
            // The audit must not turn a finished request into an error; the failure is logged (no token characters) and the next request tries again.
            logger.LogError(e, "The Used audit entry of API token {TokenId} could not be written", tokenId);
        }
    }
}
