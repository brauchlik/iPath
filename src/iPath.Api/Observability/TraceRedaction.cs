using System.Diagnostics;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;

namespace iPath.Api.Observability;

// Query strings carry the one-time code of the Google callback and search text; the client address and the user agent
// identify a person's device. None of them leaves the process. Headers are never captured (no capture option is set).
public static class TraceRedaction
{
    private static readonly string[] DroppedTags =
    [
        "url.query", "user_agent.original", "client.address", "client.port", "network.peer.address", "network.peer.port",
        "http.user_agent", "http.client_ip", "net.peer.ip", "net.sock.peer.addr",
    ];

    public static void Configure(AspNetCoreTraceInstrumentationOptions options) =>
        options.EnrichWithHttpRequest = (activity, _) => Scrub(activity);

    public static void Configure(HttpClientTraceInstrumentationOptions options)
    {
        options.EnrichWithHttpRequestMessage = (activity, _) => Scrub(activity);
        options.EnrichWithHttpResponseMessage = (activity, _) => Scrub(activity);
        options.EnrichWithException = (activity, _) => Scrub(activity);
    }

    public static void Scrub(Activity activity)
    {
        foreach (var tag in DroppedTags)
        {
            activity.SetTag(tag, null);
        }

        foreach (var key in new[] { "url.full", "http.url" })
        {
            if (activity.GetTagItem(key) is string url)
            {
                activity.SetTag(key, WithoutQuery(url));
            }
        }
    }

    public static string WithoutQuery(string url)
    {
        var cut = url.IndexOfAny(['?', '#']);
        return cut < 0 ? url : url[..cut];
    }
}
