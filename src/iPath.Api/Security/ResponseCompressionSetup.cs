using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace iPath.Api.Security;

// Response compression of authenticated JSON that holds secrets next to text an attacker can write is a BREACH-style leak over TLS. So compression
// is off everywhere except one answer: POST /api/sync of a bearer request (the MOB3 design note (project archive), ADR 0003). That answer carries no
// per-response secret, reflects no request text and is asked for by the app with a header no page can set. Do not widen it, and do not switch the
// proxy's gzip on for /api.
public static class ResponseCompressionSetup
{
    public const string SyncPath = "/api/sync";

    public static IServiceCollection AddIPathResponseCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(o =>
        {
            o.EnableForHttps = true;
            o.MimeTypes = ["application/json"];
            o.Providers.Clear();
            o.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }

    public static IApplicationBuilder UseIPathResponseCompression(this IApplicationBuilder app) =>
        app.UseWhen(
            context => HttpMethods.IsPost(context.Request.Method)
                && context.Request.Path.Equals(SyncPath, StringComparison.OrdinalIgnoreCase)
                && BearerRequest.Is(context.Request),
            branch => branch.UseResponseCompression());
}
