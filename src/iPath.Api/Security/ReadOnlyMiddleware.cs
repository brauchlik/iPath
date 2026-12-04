using iPath.Api.Http;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Security;

// Marks the endpoints that stay open while the site is read-only because they write nothing of the site's: signing in and out, accepting the
// terms (the caller's own consent), a live room's in-memory sync, and the searches that are POST only to keep the text out of the address.
// No endpoint matched counts as not exempt.
public sealed class ReadOnlyExempt
{
    public static readonly ReadOnlyExempt Instance = new();

    private ReadOnlyExempt()
    {
    }
}

public static class ReadOnlyEndpointExtensions
{
    public static TBuilder AllowedWhileReadOnly<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ReadOnlyExempt.Instance);
}

// S1 (rules R1 to R5), the architect: read-only mode is enforced on the server, not only shown as a band. While the system setting is on, every
// write (a method other than GET, HEAD, OPTIONS) to an /api endpoint answers 503 System.ReadOnly with the admin's message, before the
// endpoint runs. Exempt: system admins (an admin who can act, at the keyboard: an API token is not, TOKEN1), and the endpoints marked AllowedWhileReadOnly. The flag is read on each
// write request, so a change counts from the next request. Operator CLI commands and background work do not pass through HTTP and are
// not blocked.
public sealed class ReadOnlyMiddleware(RequestDelegate next)
{
    public static readonly Error ReadOnly = Error.Unavailable("System.ReadOnly", SystemSettings.DefaultReadOnlyMessage);

    public async Task InvokeAsync(HttpContext context, IAppDbContext db, IAuthorizer authorizer)
    {
        if (IsWrite(context.Request.Method)
            && context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            && context.GetEndpoint()?.Metadata.GetMetadata<ReadOnlyExempt>() is null
            && await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(context.RequestAborted) is { ReadOnly: true } settings
            && !await IsSystemAdminAsync(context, authorizer))
        {
            await ResultHttpMapping.ToProblem(ReadOnly with { Description = settings.ReadOnlyMessage }).ExecuteAsync(context);
            return;
        }

        await next(context);
    }

    private static bool IsWrite(string method) =>
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method));

    private static async Task<bool> IsSystemAdminAsync(HttpContext context, IAuthorizer authorizer) =>
        context.User.Identity?.IsAuthenticated == true
        && !context.User.HasClaim(c => c.Type == ApiTokenClaims.TokenId)
        && !context.User.HasClaim(c => c.Type == UploadLinkClaims.LinkId)
        && (await authorizer.AuthorizeAsync(Permission.ManageSettings, null, context.RequestAborted)).IsSuccess;
}
