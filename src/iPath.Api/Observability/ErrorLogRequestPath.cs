using System.Text;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;

namespace iPath.Api.Observability;

// ERRLOG1, the one place of the rule for the request path an error log row shows. The path is the ROUTE TEMPLATE of the endpoint that matched
// (for example /api/cases/{id}), never the raw path: a raw path can carry a reset or invite token, an e-mail address, a name, a slug. A parameter
// shows as {name} (constraints and catch-all marks dropped); a parameter whose name says it holds a secret shows as {token}. A request that
// matched nothing shows the fixed placeholder, not its path. The query string is never part of it.
public static class ErrorLogRequestPath
{
    public const string Unmatched = "(unmatched)";
    public const string TokenPlaceholder = "{token}";
    public const int MaxLength = 300;

    private static readonly string[] SecretNames = ["token", "code", "secret", "key", "invite", "pairing", "pair", "ticket", "otp", "password", "hash", "signature", "link", "guest", "join"];

    public static string Of(HttpContext? http)
    {
        if (http is null)
        {
            return Unmatched;
        }

        // The exception handler clears the endpoint of the request before it logs; it keeps it in this feature.
        var endpoint = http.Features.Get<IExceptionHandlerFeature>()?.Endpoint ?? http.GetEndpoint();
        return Of(endpoint);
    }

    public static string Of(Endpoint? endpoint) => endpoint is RouteEndpoint route ? FromPattern(route.RoutePattern) : Unmatched;

    public static string FromTemplate(string template) => FromPattern(RoutePatternFactory.Parse(template));

    private static string FromPattern(RoutePattern pattern)
    {
        var text = new StringBuilder();
        foreach (var segment in pattern.PathSegments)
        {
            text.Append('/');
            foreach (var part in segment.Parts)
            {
                text.Append(part switch
                {
                    RoutePatternParameterPart parameter => IsSecret(parameter.Name) ? TokenPlaceholder : "{" + parameter.Name + "}",
                    RoutePatternLiteralPart literal => literal.Content,
                    RoutePatternSeparatorPart separator => separator.Content,
                    _ => string.Empty,
                });
            }
        }

        var path = text.Length == 0 ? "/" : text.ToString();
        return path.Length > MaxLength ? path[..MaxLength] : path;
    }

    private static bool IsSecret(string name) =>
        SecretNames.Any(secret => name.Contains(secret, StringComparison.OrdinalIgnoreCase));
}
