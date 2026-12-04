using System.Security.Claims;
using iPath.Application.Abstractions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace iPath.Api.Security;

// Singleton: reads the request's user on every call. Outside a request (the job worker, startup) there is no
// HttpContext, and the acting user is the system.
public sealed class HttpCurrentUser(IHttpContextAccessor accessor, IOptions<IdentityOptions> identity) : ICurrentUser
{
    public string UserId => AccountId?.ToString() ?? (accessor.HttpContext is null ? ActingUser.System : ActingUser.Anonymous);

    // EMAILIN1: only where there is no request (the mail import makes a case as its sender); a request is always its own user.
    public Guid? AccountId
    {
        get
        {
            if (accessor.HttpContext is null)
            {
                return ActingAs.AccountId;
            }

            return accessor.HttpContext.User is { Identity.IsAuthenticated: true } user
                && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
                    ? id
                    : null;
        }
    }

    public string? SecurityStamp => accessor.HttpContext?.User.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType);

    public Guid? DeviceId =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } user
        && Guid.TryParse(user.FindFirstValue(DeviceClaims.DeviceId), out var id)
            ? id
            : null;

    public Guid? ApiTokenId =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } user
        && Guid.TryParse(user.FindFirstValue(ApiTokenClaims.TokenId), out var id)
            ? id
            : null;

    public string? ApiTokenName => ApiTokenId is null ? null : accessor.HttpContext?.User.FindFirstValue(ApiTokenClaims.TokenName);

    public Guid? UploadLinkId =>
        accessor.HttpContext?.User is { Identity.IsAuthenticated: true } user
        && Guid.TryParse(user.FindFirstValue(UploadLinkClaims.LinkId), out var id)
            ? id
            : null;

    public Guid? UploadLinkCaseId =>
        UploadLinkId is not null && accessor.HttpContext?.User is { } user
        && Guid.TryParse(user.FindFirstValue(UploadLinkClaims.CaseId), out var id)
            ? id
            : null;

    // The cookie ticket's own item (SessionKeys.Id): the same object the cookie handler produced for this request. A bearer principal has none.
    public string? SessionId =>
        accessor.HttpContext is { } http && http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is { Succeeded: true } result
        && ApiTokenId is null && DeviceId is null && UploadLinkId is null
        && result.Properties?.Items.TryGetValue(SessionKeys.Id, out var id) == true
            ? id
            : null;
}

public static class SessionKeys
{
    public const string Id = "ipath.session";
}
