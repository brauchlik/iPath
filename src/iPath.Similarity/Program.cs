using iPath.Similarity;
using iPath.Similarity.Api;
using iPath.Similarity.Client;
using iPath.Similarity.Evaluation;
using iPath.Similarity.Indexing;
using iPath.Similarity.Source;
using iPath.Similarity.Storage;
using Microsoft.Extensions.Configuration;

const string Help = """
    iPath.Similarity: similarity sidecar (indexing and measuring only)

      serve      run the sidecar on 127.0.0.1 (Sidecar:Port, Sidecar:Token, Sidecar:DataFolder, Embedding:*)
      index      read the iPath database read-only and send every case to the running sidecar (Source:*, Index:*).
                 Resumable and idempotent; Ctrl+C stops cleanly. Do NOT run it during an import: it takes no import lock
                 and would read half-imported cases.
      evaluate   print rank, neighbour agreement and near-duplicate numbers (Source:*, Evaluate:*); numbers only.
                 --Evaluate:SpotCheckFile <path> also writes a local HTML page with case text (outside the repo only).

    Settings: appsettings.json defaults, user secrets, IPATH_SIM_* environment (IPATH_SIM_Sidecar__Token), --Key value.
    """;

if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
{
    Console.WriteLine(Help);
    return 0;
}

var command = args[0];
var rest = args[1..];
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

try
{
    switch (command)
    {
        case "serve":
        {
            var app = await SidecarApp.BuildAsync(rest, cts.Token);
            await SidecarApp.StartAsync(app, cts.Token);
            Console.WriteLine($"Sidecar listening on {SidecarApp.BoundBaseUrl(app)} (loopback only). Ctrl+C stops it.");
            await app.WaitForShutdownAsync(cts.Token);
            return 0;
        }

        case "index" or "evaluate":
            return await RunClientCommandAsync(command, rest, cts.Token);

        default:
            Console.Error.WriteLine($"Unknown command '{command}'.");
            Console.WriteLine(Help);
            return 2;
    }
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    Console.WriteLine("Stopped.");
    return 130;
}
catch (Exception e) when (e is InvalidOperationException or HttpRequestException)
{
    Console.Error.WriteLine($"{command} failed: {e.GetType().Name}: {e.Message}");
    return 1;
}

static async Task<int> RunClientCommandAsync(string command, string[] args, CancellationToken ct)
{
    var configuration = new ConfigurationBuilder();
    SimConfiguration.Apply(configuration, args);
    var config = configuration.Build();
    var source = new SqlCaseSource(SourceSettings.FromConfiguration(config));
    var clientSettings = SidecarSettingsForClient.FromConfiguration(config);
    var builder = Host.CreateEmptyApplicationBuilder(null);
    builder.Services.AddHttpClient(SidecarClient.ClientName, client => SidecarClient.Configure(client, clientSettings));
    using var host = builder.Build();
    var sidecar = new SidecarClient(host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(SidecarClient.ClientName));

    if (command == "index")
    {
        var runner = new IndexRunner(source, sidecar, IndexSettings.FromConfiguration(config), Console.WriteLine);
        var summary = await runner.RunAsync(ct);
        Console.WriteLine($"{(summary.Stopped ? "Stopped" : "Done")}: {summary.Cases} cases read, {summary.Sent} texts sent, {summary.Stored} stored, {summary.Unchanged} unchanged, {summary.Deleted} removed from the index, {summary.Clipped} texts clipped.");
        return summary.Stopped ? 130 : 0;
    }

    var settings = EvaluateSettings.FromConfiguration(config);
    var result = await new Evaluator(source, sidecar, settings).RunAsync(ct);
    foreach (var line in result.Report.ToLines())
    {
        Console.WriteLine(line);
    }

    if (settings.SpotCheckFile is { } file)
    {
        foreach (var warning in await SpotCheckPage.WriteAsync(file, config["Sidecar:FilesRoot"], source, result.Samples, ct))
        {
            Console.WriteLine(warning);
        }

        Console.WriteLine($"spot_check_cases: {result.Samples.Count}");
    }

    return 0;
}
