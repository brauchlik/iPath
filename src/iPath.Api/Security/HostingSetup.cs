using System.Net;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using Microsoft.AspNetCore.HttpOverrides;

namespace iPath.Api.Security;

// Behind nginx (TLS ends there): the client address and scheme come from X-Forwarded-* headers, honoured only from
// the proxies and networks named in "Hosting:TrustedProxies" and "Hosting:TrustedNetworks"; with neither, the headers
// are ignored. Every address the app hands out (Google's callback, mail links) is built from App:PublicBaseUrl.
public static class HostingSetup
{
    public const long DefaultMaxRequestBodyBytes = 1024 * 1024;

    public static WebApplicationBuilder AddIPathHosting(this WebApplicationBuilder builder)
    {
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<IRequestCancellation, HttpRequestCancellation>();
        builder.Services.AddSingleton<AccountGate>();
        builder.Services.AddSingleton<iPath.Api.Cases.UploadConcurrency>();

        // Every endpoint keeps a small body limit; only the upload endpoint raises its own (CaseEndpoints, from
        // Files:MaxUploadBytes). Kestrel's default of 30 MB would be far too generous for JSON.
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = DefaultMaxRequestBodyBytes);

        var proxies = builder.Configuration.GetSection("Hosting:TrustedProxies").Get<string[]>() ?? [];
        var networks = builder.Configuration.GetSection("Hosting:TrustedNetworks").Get<string[]>() ?? [];
        builder.Services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            o.KnownProxies.Clear();
            o.KnownIPNetworks.Clear();
            foreach (var proxy in proxies)
            {
                o.KnownProxies.Add(IPAddress.Parse(proxy));
            }

            foreach (var network in networks)
            {
                o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });
        return builder;
    }

    public static WebApplication UseIPathHosting(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<ForwardedHeadersOptions>>().Value;
        if (options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0)
        {
            app.UseForwardedHeaders();
        }
        else if (app.Environment.IsProduction())
        {
            // D1: without a trusted proxy every request behind nginx comes from nginx's address, so the per-address
            // sign-in limit and the rate limits would count all users together. A warning, not a refusal: a host without a
            // proxy in front is valid.
            app.Logger.LogWarning(
                "Hosting:TrustedProxies and Hosting:TrustedNetworks are empty: forwarded headers are ignored, so behind a reverse proxy every client shares the proxy's address for the sign-in limits");
        }

        // The request's own scheme and host are whatever the client or proxy said; handlers that build addresses from
        // the request (the OAuth callback URL) get the public ones instead.
        var publicBase = app.Services.GetRequiredService<AccountSettings>().PublicBaseUrl;
        app.Use((context, next) =>
        {
            context.Request.Scheme = publicBase.Scheme;
            context.Request.Host = new HostString(publicBase.Authority);
            return next(context);
        });
        return app;
    }

    private sealed class HttpRequestCancellation(IHttpContextAccessor accessor) : IRequestCancellation
    {
        public CancellationToken Token => accessor.HttpContext?.RequestAborted ?? CancellationToken.None;
    }
}
