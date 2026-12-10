using Velopack;

namespace SlideConverter.App;

/// <summary>Installs a newer converter: the part the page's "Update and restart" button starts.</summary>
public interface IUpdateInstaller
{
    /// <summary>This copy was put on the PC by the installer (or is the portable folder): it can replace itself. A copy run from the source cannot.</summary>
    bool CanInstall { get; }

    /// <summary>
    /// Downloads the update of this version and restarts into it (the call does not return then). Returns the sentence to show when it did not
    /// work; nothing has been changed in that case.
    /// </summary>
    Task<string?> InstallAsync(string version, Action<int> progress, CancellationToken cancel = default);
}

/// <summary>
/// The update with Velopack: the feed and the package come from the GitHub release of that version (<see cref="UpdateCheck.ReleaseBase"/>), the
/// package is checked against the feed by Velopack. The settings and the downloaded parts live in the data folder, so the update leaves them alone.
/// </summary>
public sealed class VelopackUpdater(AppLog log, Func<string, UpdateManager>? make = null, Action<UpdateManager, UpdateInfo>? apply = null) : IUpdateInstaller
{
    private readonly Func<string, UpdateManager> _make = make ?? (url => new UpdateManager(url));
    private readonly Action<UpdateManager, UpdateInfo> _apply = apply ?? ((m, info) => m.ApplyUpdatesAndRestart(info.TargetFullRelease));

    public bool CanInstall
    {
        get
        {
            try
            {
                return _make(UpdateCheck.ReleaseBase("0.0.0")).IsInstalled;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public async Task<string?> InstallAsync(string version, Action<int> progress, CancellationToken cancel = default)
    {
        log.Info("update install started");
        try
        {
            var manager = _make(UpdateCheck.ReleaseBase(version));
            if (!manager.IsInstalled)
            {
                return "This copy was not put here by the installer. Download the new version and install it.";
            }
            var info = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null)
            {
                log.Info("update install failed");
                return "The update files are not there (yet). Try again later, or download the new version.";
            }
            await manager.DownloadUpdatesAsync(info, progress, cancel).ConfigureAwait(false);
            _apply(manager, info);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Not the text of the exception: it may hold addresses. The person gets the plain sentence.
            log.Info("update install failed");
            return "The update could not be downloaded. Check the internet connection and try again, or download the new version.";
        }
    }
}
