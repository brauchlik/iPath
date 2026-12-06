using Microsoft.AspNetCore.Builder;

namespace iPath.Api.Security;

// Headers on every response. The microphone is allowed for this origin only (live audio in the case room, AUDIO1; the browser still asks the person). The CSP fits the built UI: everything from the same origin, inline styles (PrimeVue injects
// <style> elements), data: and blob: images and workers (slide viewer, tile decoder). No inline or remote scripts.
public static class SecurityHeaders
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; "
        + "connect-src 'self'; worker-src 'self' blob:; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    public static WebApplication UseIPathSecurityHeaders(this WebApplication app)
    {
        // HSTS from the app because TLS ends at the proxy and UseIPathHosting makes every request carry the public scheme.
        // Not in Development (browsers would pin localhost). The framework default (30 days), this host only, no preload: the test site may move.
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                // An endpoint that sets its own (the questionnaire download: "sandbox; default-src 'none'") keeps it.
                var headers = context.Response.Headers;
                headers.TryAdd("X-Content-Type-Options", "nosniff");
                headers.TryAdd("X-Frame-Options", "DENY");
                headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
                headers.TryAdd("Permissions-Policy", "camera=(), microphone=(self), geolocation=(), payment=()");
                headers.TryAdd("Content-Security-Policy", ContentSecurityPolicy);
                return Task.CompletedTask;
            });
            return next(context);
        });
        return app;
    }
}
