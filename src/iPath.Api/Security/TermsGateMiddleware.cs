using iPath.Api.Http;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Security;

// Marks the signed-in endpoints an account that must accept the terms may still call: /me, the current terms, the
// acceptance and logout. Anonymous endpoints are exempt as well (see the middleware). Everything else under /api answers
// 403 Account.TermsRequired for it.
public sealed class TermsGateExempt
{
    public static readonly TermsGateExempt Instance = new();

    private TermsGateExempt()
    {
    }
}

public static class TermsGateEndpointExtensions
{
    public static TBuilder AllowedBeforeTerms<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(TermsGateExempt.Instance);
}

// The terms gate (A6 default): asked on every request of a signed-in caller, from the database, so it also holds for a
// session that existed before. The rule itself is the Application's (TermsGate); an account that cannot act at all is
// left to the handlers' authorizer, which refuses it with its own reason. The account is read without tracking: the
// request's UserManager must not hold a copy from before the use case (a sign-in refresh after a password change
// would put the old security stamp into the new cookie). Endpoints that allow anonymous callers (login, password reset,
// Google, registration, the entry page) are not gated: dropping the cookie reaches them anyway, so the gate would only
// break signing in as another account or a reset link opened in a browser that holds a gated session (A6 fix 4).
public sealed class TermsGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, UserManager<User> users, IAppDbContext db)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && context.GetEndpoint()?.Metadata is { } metadata
            && metadata.GetMetadata<TermsGateExempt>() is null
            && metadata.GetMetadata<IAllowAnonymous>() is null
            && Guid.TryParse(users.GetUserId(context.User), out var id)
            && await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, context.RequestAborted) is { } user
            && await TermsGate.RefusalAsync(user, db, context.RequestAborted) is { } refusal)
        {
            // UPLINK1: the holder of an upload link is not the account and may not learn that the link is alive but its creator has terms to accept: the link is refused like a dead one.
            await ResultHttpMapping.ToProblem(context.User.HasClaim(c => c.Type == UploadLinkClaims.LinkId) ? iPath.Domain.UploadLinks.UploadLinkErrors.Refused : refusal).ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
