using System.Text.Json;
using iPath.Application.Devices;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace iPath.Api.Http;

// The anonymous health answer: the overall status and the server version, nothing else (no check names, durations, exception text or machine details).
// The HTTP status stays the health middleware's: 200 for Healthy and Degraded, 503 for Unhealthy.
public static class HealthResponse
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return JsonSerializer.SerializeAsync(context.Response.Body, new Answer(report.Status.ToString(), ServerVersion.Current), Json, context.RequestAborted);
    }

    private sealed record Answer(string Status, string Version);
}
