using iPath.Application.Accounts;
using iPath.Application.Devices;
using Microsoft.Extensions.Primitives;

namespace iPath.Api.Security;

// CSRF, together with SameSite=Lax on the cookie: a state-changing request whose Origin is not App:PublicBaseUrl's is
// refused. Browsers always send Origin on cross-origin POST, PUT, PATCH and DELETE; a request without one comes from a
// non-browser client, which a forged page cannot make carry our cookie. The request's own Host is not trusted.
//
// MOB1, two exceptions, both for a request with no cookie (there is no session a forged page could ride on):
// a device bearer token (API tokens get no exemption: they are for scripts, which send no Origin; a page cannot add that header to a cross-origin request without a CORS preflight that only the app's origins pass), and
// the app's pairing call, which has no token yet, from an origin in Mobile:AllowedOrigins. A request with a cookie is judged as before.
public sealed class OriginCheckMiddleware(RequestDelegate next, AccountSettings settings, MobileSettings mobile)
{
    public const string PairingPath = "/api/devices/pair";

    private readonly string _publicOrigin = settings.PublicBaseUrl.GetLeftPart(UriPartial.Authority);

    public async Task InvokeAsync(HttpContext context)
    {
        var origin = context.Request.Headers.Origin;
        if (IsSafe(context.Request.Method) || StringValues.IsNullOrEmpty(origin) || IsPublicOrigin(origin.ToString()) || IsAppRequest(context.Request, origin.ToString()))
        {
            await next(context);
            return;
        }

        await TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Forbidden",
                detail: "Cross-origin requests that change state are not allowed.",
                extensions: new Dictionary<string, object?> { ["code"] = "Request.CrossOrigin" })
            .ExecuteAsync(context);
    }

    private static bool IsSafe(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);

    private bool IsPublicOrigin(string origin) => string.Equals(origin, _publicOrigin, StringComparison.OrdinalIgnoreCase);

    private bool IsAppRequest(HttpRequest request, string origin) =>
        !request.Cookies.ContainsKey(AuthenticationSetup.CookieName)
        && DeviceSecurity.IsAllowedOrigin(mobile, origin)
        && (BearerRequest.KindOf(request) == BearerKind.Device || (HttpMethods.IsPost(request.Method) && string.Equals(request.Path.Value, PairingPath, StringComparison.OrdinalIgnoreCase)));
}
