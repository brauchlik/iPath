using System.Globalization;

namespace SlideConverter;

public sealed record SetupComponent(
    string Id, string Title, string Version, long Size, bool Installed, string[] Needed, string Licence, string Source,
    string? Phase, long BytesDone, long BytesTotal, bool UsesLocal = false);

public sealed record SetupState(
    bool Busy, string? Error, bool SvsReady, bool VsiReady, bool CanDownload, string Platform, IReadOnlyList<SetupComponent> Components, string Folder = "");

/// <summary>
/// First-run setup of the engines (plan 4.4): the parts are downloaded from their own projects, checked against the
/// pinned checksums and kept in the app's data folder. "Install from file" is the offline way.
/// </summary>
public sealed class EngineSetupService
{
    private readonly object _gate = new();
    private readonly EngineManifest _manifest;
    private readonly EngineStore _store;
    private readonly AppLog _log;
    private readonly Func<HttpClient> _http;
    private readonly LocalJava _localJava;
    private bool _busy;
    private string? _error;
    private readonly Dictionary<string, InstallProgress> _progress = [];
    private CancellationTokenSource? _cancel;

    public EngineSetupService(EngineManifest manifest, EngineStore store, AppLog log, Func<HttpClient>? http = null, LocalJava? localJava = null)
    {
        _localJava = localJava ?? LocalJava.Default;
        _manifest = manifest;
        _store = store;
        _log = log;
        _http = http ?? (() => new HttpClient { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "iPathSlideConverter" } } });
    }

    public event Action? Changed;

    public EngineSet Current => EngineSet.Locate(_manifest, _store, localJava: _localJava.Find);

    /// <summary>One plain line for the report: which Java the converter uses (a version, never a path).</summary>
    public string JavaSummary()
    {
        var jre = _manifest.Components.FirstOrDefault(c => c.Id == "jre");
        if (jre is not null && _store.IsInstalled(jre))
        {
            return $"the downloaded Java {jre.Version}";
        }
        return _localJava.Find() is not null ? $"the PC's own Java {_localJava.FoundMajor?.ToString(CultureInfo.InvariantCulture) ?? "?"}" : "none found";
    }

    /// <summary>The Java download is not needed when the user has a suitable Java (and none was downloaded earlier).</summary>
    private bool UsesLocalJava(EngineComponent c) => c.Id == "jre" && !_store.IsInstalled(c) && _localJava.Find() is not null;

    public SetupState Snapshot()
    {
        var engines = Current;
        lock (_gate)
        {
            var parts = _manifest.ForThisPlatform().Select(c =>
            {
                _progress.TryGetValue(c.Id, out var p);
                var local = UsesLocalJava(c);
                return new SetupComponent(c.Id, c.Title, c.Version, c.Size, _store.IsInstalled(c) || local, c.Needed, c.Licence, c.Source,
                    p?.Phase, p?.BytesDone ?? 0, p?.BytesTotal ?? 0, local);
            }).ToList();
            return new SetupState(_busy, _error, engines.CanConvertSvs, engines.CanConvertVsi, parts.Count > 0, EngineManifest.CurrentPlatform(), parts, _store.Root);
        }
    }

    /// <summary>Downloads what is missing. <paramref name="includeVsi"/> false: only the standard scanners (Bio-Formats and Java are skipped).</summary>
    public async Task InstallAsync(bool includeVsi)
    {
        _localJava.Forget();
        var wanted = _manifest.ForThisPlatform().Where(c => (includeVsi || c.Needed.Contains("svs")) && !UsesLocalJava(c)).ToList();
        await RunAsync(async (installer, progress, cancel) => await installer.InstallAsync(wanted, progress, cancel).ConfigureAwait(false)).ConfigureAwait(false);
    }

    public async Task InstallFromFileAsync(string path) =>
        await RunAsync(async (installer, progress, cancel) => await installer.InstallFromFileAsync(path, progress, cancel).ConfigureAwait(false)).ConfigureAwait(false);

    public void Cancel()
    {
        lock (_gate)
        {
            _cancel?.Cancel();
        }
    }

    private async Task RunAsync(Func<EngineInstaller, IProgress<InstallProgress>, CancellationToken, Task> work)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            _error = null;
            _progress.Clear();
            _cancel = cts = new CancellationTokenSource();
        }
        Changed?.Invoke();
        try
        {
            using var http = _http();
            var installer = new EngineInstaller(_manifest, _store, http);
            await work(installer, new Progress<InstallProgress>(p =>
            {
                lock (_gate)
                {
                    _progress[p.ComponentId] = p;
                }
                Changed?.Invoke();
            }), cts.Token).ConfigureAwait(false);
            _log.Info("engines installed");
        }
        catch (EngineException e)
        {
            _log.Error($"engine setup problem={e.Problem}");
            lock (_gate)
            {
                _error = Words(e.Problem);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Error($"engine setup kind={e.GetType().Name}");
            lock (_gate)
            {
                _error = "The parts could not be saved in the app's folder. Check that there is free space and that you may write there.";
            }
        }
        catch (Exception e)
        {
            // Whatever else goes wrong must still reach the screen: this task is never awaited, so an exception would vanish.
            _log.Error($"engine setup kind={e.GetType().Name}");
            lock (_gate)
            {
                _error = e is OperationCanceledException ? Words(EngineProblem.Cancelled) : "The setup stopped with an error. Try again, or install the parts from a file.";
            }
        }
        finally
        {
            lock (_gate)
            {
                _busy = false;
                _progress.Clear();
                _cancel = null;
            }
            cts.Dispose();
            Changed?.Invoke();
        }
    }

    private static string Words(EngineProblem problem) => problem switch
    {
        EngineProblem.DownloadFailed => "The download did not work. Check the internet connection, or install the parts from a file.",
        EngineProblem.HashMismatch => "A downloaded file did not match its checksum and was deleted. Try again, or install the parts from a file.",
        EngineProblem.NotAnExpectedPackage => "This file is not one of the packages the converter expects.",
        EngineProblem.BadArchive => "The package is damaged. Download it again.",
        EngineProblem.Cancelled => "Stopped.",
        _ => "The setup stopped with an error.",
    };

    public static string FormatBytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.#} MB");
}
