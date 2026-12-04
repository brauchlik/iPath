using System.Net.Http.Headers;
using iPath.Similarity.Api;
using iPath.Similarity.Client;
using iPath.Similarity.Embedding;
using iPath.Similarity.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Similarity.Tests.Support;

// A real sidecar on an OS-chosen loopback port, in a temp folder, with the fake embedder.
public sealed class SidecarHost : IAsyncDisposable
{
    public const string Token = "test-token-0123456789abcdef";
    public const string HashKey = "test-hash-key-0123456789abcdef0123456789";

    private readonly WebApplication app;
    private readonly VectorStore store;

    private SidecarHost(WebApplication app, string folder, FakeEmbedder embedder, HttpClient http, CapturedLogs logs)
    {
        this.app = app;
        store = app.Services.GetRequiredService<VectorStore>();
        Folder = folder;
        Embedder = embedder;
        Http = http;
        Logs = logs;
        Client = new SidecarClient(http);
    }

    public string Folder { get; }

    public FakeEmbedder Embedder { get; }

    public HttpClient Http { get; }

    public SidecarClient Client { get; }

    public CapturedLogs Logs { get; }

    public string BaseUrl => SidecarApp.BoundBaseUrl(app);

    public static string NewTempFolder() => Path.Combine(Path.GetTempPath(), "ipath-sim-tests", Guid.NewGuid().ToString("N"));

    public static async Task<SidecarHost> StartAsync(string? folder = null, string model = "fake-model", Action<Dictionary<string, string?>>? settings = null, CancellationToken ct = default)
    {
        folder ??= Path.Combine(NewTempFolder(), "data");
        var embedder = new FakeEmbedder(model);
        var logs = new CapturedLogs();
        var values = new Dictionary<string, string?>
        {
            ["Sidecar:DataFolder"] = folder,
            ["Sidecar:Port"] = "0",
            ["Sidecar:Token"] = Token,
            ["Sidecar:HashKey"] = HashKey,
            ["Embedding:Model"] = model,
        };
        settings?.Invoke(values);
        var app = await SidecarApp.BuildAsync([], ct, builder =>
        {
            builder.Configuration.AddInMemoryCollection(values);
            builder.Services.AddSingleton<IEmbedder>(embedder);
            builder.Logging.AddProvider(logs);
        });
        await SidecarApp.StartAsync(app, ct);
        var http = new HttpClient { BaseAddress = new Uri(SidecarApp.BoundBaseUrl(app) + "/") };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return new SidecarHost(app, folder, embedder, http, logs);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        store.Dispose();
    }

    public static void DeleteTemp(string folder)
    {
        var root = Path.GetDirectoryName(folder)!;
        if (!Directory.Exists(root) || Path.GetFileName(Path.GetDirectoryName(root)) != "ipath-sim-tests")
        {
            return;
        }

        // Best effort: a virus scanner may still hold a just-closed file for a moment on Windows.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}

public sealed class CapturedLogs : ILoggerProvider
{
    private readonly List<string> lines = [];

    public string All
    {
        get
        {
            lock (lines)
            {
                return string.Join('\n', lines);
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Capture(this);

    public void Dispose()
    {
    }

    private sealed class Capture(CapturedLogs owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.lines)
            {
                owner.lines.Add($"{logLevel}: {formatter(state, exception)} {exception}");
            }
        }
    }
}
