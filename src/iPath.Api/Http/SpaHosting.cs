using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace iPath.Api.Http;

// The built UI (ui/dist) sits in wwwroot of the publish. Served only when index.html is there, so the API alone (tests,
// development behind Vite) is unchanged. Vite names its assets by content hash: those are cached for a year; the index
// and everything else is revalidated on every load, so a release is seen at once.
public static class SpaHosting
{
    private const string FallbackPattern = "/{*path:nonfile:regex(^(?!api(/|$)|health$).*)}";

    public static bool HasBuiltUi(this WebApplication app) =>
        app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists;

    public static WebApplication UseIPathStaticFiles(this WebApplication app)
    {
        if (app.HasBuiltUi())
        {
            app.UseDefaultFiles();
            app.UseStaticFiles(Options());
        }

        return app;
    }

    // UPD1: the id of the served UI build (build-id.txt, written by the UI build); null when the file is not there. The system status sends it
    // so a page that stays open over an update can tell that it runs an older build.
    public static string? ReadUiBuild(IWebHostEnvironment environment)
    {
        var file = environment.WebRootFileProvider.GetFileInfo("build-id.txt");
        if (!file.Exists)
        {
            return null;
        }

        using var reader = new StreamReader(file.CreateReadStream());
        var id = reader.ReadToEnd().Trim();
        return id.Length is > 0 and <= 64 ? id : null;
    }

    // A deep link of the UI (not /api, not /health) gets the index; the router there takes over.
    public static WebApplication MapIPathSpaFallback(this WebApplication app)
    {
        if (app.HasBuiltUi())
        {
            app.MapFallbackToFile(FallbackPattern, "index.html", Options()).AllowAnonymous();
        }

        return app;
    }

    // Source maps are known to the default provider; a build that emitted them must not publish them. Plain text is UTF-8.
    private static readonly FileExtensionContentTypeProvider ContentTypes = CreateContentTypes();

    private static StaticFileOptions Options() => new()
    {
        ContentTypeProvider = ContentTypes,
        OnPrepareResponse = context =>
        {
            var hashed = context.Context.Request.Path.StartsWithSegments("/assets");
            context.Context.Response.Headers[HeaderNames.CacheControl] = hashed ? "public, max-age=31536000, immutable" : "no-cache";
        },
    };

    private static FileExtensionContentTypeProvider CreateContentTypes()
    {
        var provider = new FileExtensionContentTypeProvider();
        provider.Mappings.Remove(".map");
        // The licence notices (third-party-notices.txt, ABOUT1) have signs outside ASCII; without a charset a browser may show them as garbage.
        provider.Mappings[".txt"] = "text/plain; charset=utf-8";
        return provider;
    }
}
