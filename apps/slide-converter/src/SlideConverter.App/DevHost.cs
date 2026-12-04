#if DEBUG
using System.Net;
using System.Text;

namespace SlideConverter.App;

/// <summary>
/// Development only (<c>--dev-http</c>, compiled into Debug builds only, never into an installer): the same page and the
/// same bridge in an ordinary browser on 127.0.0.1, for trying the screens on a machine without a window system or
/// WebView2. The page talks to it with POST and long polling. Any other web page open in the same browser must not be
/// able to drive it: every request needs this server's own address as Host (no DNS rebinding) and a POST needs it as
/// Origin (no cross-site form or fetch).
/// </summary>
public sealed class DevHost(int port, string wwwroot, Func<string, string?> onMessage, Func<string> state, Func<long> version, CancellationToken stop)
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".png"] = "image/png", [".ico"] = "image/x-icon", [".json"] = "application/json",
    };

    /// <summary>The Host header of a request: only this server's own address.</summary>
    internal static bool HostAllowed(string? host, int port) =>
        host is not null && (host.Equals($"127.0.0.1:{port}", StringComparison.Ordinal) || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase));

    /// <summary>The Origin header of a POST: must be present and be this server's own address.</summary>
    internal static bool OriginAllowed(string? origin, int port) =>
        origin is not null && (origin.Equals($"http://127.0.0.1:{port}", StringComparison.Ordinal) || origin.Equals($"http://localhost:{port}", StringComparison.OrdinalIgnoreCase));

    public async Task RunAsync()
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        stop.Register(listener.Stop);
        while (!stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url!.AbsolutePath;
            if (!HostAllowed(ctx.Request.Headers["Host"], port)
                || (ctx.Request.HttpMethod == "POST" && !OriginAllowed(ctx.Request.Headers["Origin"], port)))
            {
                ctx.Response.StatusCode = 403;
            }
            else if (ctx.Request.HttpMethod == "POST" && path == "/api/message")
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                onMessage(await reader.ReadToEndAsync().ConfigureAwait(false));
                ctx.Response.StatusCode = 204;
            }
            else if (path == "/api/state")
            {
                // Long poll: answer when the state is newer than the page's last version, or after 20 s.
                _ = long.TryParse(ctx.Request.QueryString["since"], out var since);
                var until = DateTime.UtcNow.AddSeconds(20);
                while (version() <= since && DateTime.UtcNow < until && !stop.IsCancellationRequested)
                {
                    await Task.Delay(50).ConfigureAwait(false);
                }
                var body = Encoding.UTF8.GetBytes($"{{\"version\":{version()},\"state\":{state()}}}");
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(body).ConfigureAwait(false);
            }
            else
            {
                var relative = path == "/" ? "index.html" : path.TrimStart('/');
                var file = Path.GetFullPath(Path.Combine(wwwroot, relative));
                if (!file.StartsWith(Path.GetFullPath(wwwroot) + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(file))
                {
                    ctx.Response.StatusCode = 404;
                }
                else
                {
                    ctx.Response.ContentType = Types.GetValueOrDefault(Path.GetExtension(file), "application/octet-stream");
                    await ctx.Response.OutputStream.WriteAsync(await File.ReadAllBytesAsync(file).ConfigureAwait(false)).ConfigureAwait(false);
                }
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The browser went away.
        }
        finally
        {
            ctx.Response.Close();
        }
    }
}
#endif
