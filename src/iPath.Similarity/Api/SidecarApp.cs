using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using iPath.Similarity.Embedding;
using iPath.Similarity.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace iPath.Similarity.Api;

// Requests are refused (503) until the bound addresses have been read back and found to be loopback.
public sealed class ReadyGate
{
    public volatile bool Ready;
}

public static class SidecarApp
{
    // customize runs after the configuration is set up and before the settings are read: a test adds in-memory values and
    // registers its own IEmbedder (then no embedding endpoint is configured).
    public static async Task<WebApplication> BuildAsync(string[] args, CancellationToken ct, Action<WebApplicationBuilder>? customize = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        SimConfiguration.Apply(builder.Configuration, args);
        customize?.Invoke(builder);

        var settings = SidecarSettings.FromConfiguration(builder.Configuration);
        DataFolderGuard.CheckDataFolder(settings.DataFolder, settings.FilesRoot);
        builder.Services.AddSingleton(settings);

        if (builder.Services.All(d => d.ServiceType != typeof(IEmbedder)))
        {
            builder.Services.AddEmbedding(EmbeddingSettings.FromConfiguration(builder.Configuration));
        }

        var hasher = new TextHasher(Encoding.UTF8.GetBytes(settings.HashKey));
        var store = await VectorStore.OpenAsync(settings.VectorFile, settings.Model, hasher.Fingerprint(), ct);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(hasher);
        builder.Services.AddSingleton<SimilarityService>();
        builder.Services.AddSingleton<ReadyGate>();
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.Services.AddProblemDetails();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                RateLimitPartition.GetFixedWindowLimiter("all", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.RequestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = settings.MaxBodyBytes;
            kestrel.Listen(IPAddress.Loopback, settings.Port);
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);

        var app = builder.Build();
        var gate = app.Services.GetRequiredService<ReadyGate>();
        app.UseExceptionHandler();
        app.Use(async (context, next) =>
        {
            if (!gate.Ready)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }

            await next(context);
        });
        app.Use(async (context, next) =>
        {
            if (!TokenMatches(context.Request.Headers.Authorization.ToString(), settings.Token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await next(context);
        });
        // After the token check, so a process without the token cannot use up the budget.
        app.UseRateLimiter();
        MapEndpoints(app);
        return app;
    }

    // The Listen call binds loopback only; this reads back what the server really bound and stops if it is anything else.
    public static async Task StartAsync(WebApplication app, CancellationToken ct)
    {
        await app.StartAsync(ct);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        if (addresses.Any(a => !IsLoopback(a)))
        {
            await app.StopAsync(ct);
            throw new InvalidOperationException("The sidecar bound a non-loopback address and was stopped.");
        }

        app.Services.GetRequiredService<ReadyGate>().Ready = true;
    }

    public static string BoundBaseUrl(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    private static bool IsLoopback(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);

    private static bool TokenMatches(string header, string token)
    {
        const string prefix = "Bearer ";
        var presented = header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..] : string.Empty;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(presented)), SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    private static void MapEndpoints(WebApplication app)
    {
        var api = app.MapGroup("/v1");
        api.MapPost("/vectors", async (UpsertRequest request, SimilarityService service, CancellationToken ct) =>
        {
            var (result, error) = await service.UpsertAsync(request, ct);
            return error is null ? Results.Ok(result) : Results.Problem(error.Detail, statusCode: StatusCodes.Status400BadRequest);
        });
        api.MapDelete("/vectors/{caseId:guid}", async (Guid caseId, string? kind, SimilarityService service, CancellationToken ct) =>
        {
            var (_, error) = await service.DeleteAsync(caseId, kind, ct);
            return error is null ? Results.NoContent() : Results.Problem(error.Detail, statusCode: StatusCodes.Status400BadRequest);
        });
        api.MapPost("/search", async (SearchRequest request, SimilarityService service, CancellationToken ct) =>
        {
            var (result, error, notFound) = await service.SearchAsync(request, ct);
            return notFound ? Results.NotFound() : error is null ? Results.Ok(result) : Results.Problem(error.Detail, statusCode: StatusCodes.Status400BadRequest);
        });
        api.MapGet("/entries", async (long? after, int? limit, SimilarityService service, CancellationToken ct) =>
            Results.Ok(await service.EntriesAsync(after ?? 0, limit ?? SimilarityService.MaxList, ct)));
        api.MapPost("/maintenance/compact", async (SimilarityService service, CancellationToken ct) =>
        {
            await service.CompactAsync(ct);
            return Results.NoContent();
        });
        api.MapGet("/status", async (SimilarityService service, CancellationToken ct) => Results.Ok(await service.StatusAsync(ct)));
    }
}

// RFC 9457 for every error; the exception text never reaches the answer or the log (it could echo case text).
public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var status = exception switch
        {
            EmbeddingException => StatusCodes.Status502BadGateway,
            BadHttpRequestException => StatusCodes.Status400BadRequest,
            OperationCanceledException => 499,
            _ => StatusCodes.Status500InternalServerError,
        };
        logger.LogWarning("Request failed with {ExceptionType} (status {Status})", exception.GetType().Name, status);
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new ProblemDetails { Status = status, Title = "The request failed." }, ct);
        return true;
    }
}
