using System.Reflection;
using Photino.NET;
using Velopack;

namespace SlideConverter.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Velopack's installer and updater hooks run here and exit; a normal start falls through. After an install or an update the link type
        // ipath-wsi:// is registered for this program file (when the setting allows it), and an uninstall removes it again.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            velopack = velopack
                .OnAfterInstallFastCallback(_ => RegisterLinkType())
                .OnAfterUpdateFastCallback(_ => RegisterLinkType())
                .OnBeforeUninstallFastCallback(_ => UnregisterLinkType());
        }
        velopack.Run();

        // One program per user. This comes before anything that touches the data folder: the work folders of a running conversion must not be
        // cleaned by a second start. A second start (also the one a browser makes for an ipath-wsi:// link) hands its text to the first and leaves.
        // Once an argument is an ipath-wsi: link, every other argument is ignored (a link that reaches the program split in several arguments must
        // never turn into an option).
        var launchText = args.FirstOrDefault(BrowserLinkParser.LooksLikeOne);
#if DEBUG
        var devHttp = launchText is null && args.Contains("--dev-http");
#else
        const bool devHttp = false;
#endif
        using var single = devHttp ? null : new SingleInstance();
        if (single is { IsFirst: false })
        {
            single.Send(launchText ?? "");
            return 0;
        }
        // Listening starts now, before the slow start-up: a link clicked meanwhile waits in a queue until the window can handle it.
        single?.Listen();

        var paths = AppPaths.Default();
        paths.EnsureCreated();
        var adopted = paths.AdoptFrom(AppPaths.EarlierRoot());
        paths.CleanWork();
        var log = new AppLog(paths.Logs);
        log.PruneOldFiles();
        if (adopted > 0)
        {
            log.Info($"took over {adopted} file(s) of an earlier version");
        }

        // Looking for the user's own Java starts programs: not while the first state is drawn.
        _ = Task.Run(() => LocalJava.Default.Find());
        var baseDir = AppContext.BaseDirectory;
        var manifest = EngineManifest.Load(Path.Combine(baseDir, "engines.json")).WithUserOverrides(paths.UserEnginesFile);
        var setup = new EngineSetupService(manifest, new EngineStore(paths.Engines), log);
        // A partial result of an earlier run (the app was killed) holds patient pixels: delete it before anything else.
        var partials = new PartialRegistry(paths.PartialsFile);
        if (partials.DeleteLeftovers() is var leftovers and > 0)
        {
            log.Info($"deleted {leftovers} partial file(s) of an earlier run");
        }
        var pipeline = new ConversionPipeline(() => setup.Current, new ProcessRunner(), paths, log, partials: partials);
        var service = new ConverterService(pipeline, paths, log, new MacroThumbnails(() => setup.Current, new ProcessRunner(), paths, log));
        var version = Version();
        var uploads = new UploadService(service, paths, LinkStores.Create(paths), log, new UploadOptions { AllowLoopbackHttp = HostBridge.AllowLoopbackHttp, AppVersion = version });
        var clipboard = new LinkClipboard(new SystemClipboard(), HostBridge.AllowLoopbackHttp);
        var wwwroot = Path.Combine(baseDir, "wwwroot");

#if DEBUG
        var devAt = devHttp ? Array.IndexOf(args, "--dev-http") : -1;
        if (devAt >= 0)
        {
            return RunDev(devAt + 1 < args.Length && int.TryParse(args[devAt + 1], out var p) ? p : 8765, wwwroot, service, uploads, clipboard, setup, manifest, version);
        }
#endif

        if (OperatingSystem.IsWindows() && !WebView2Check.IsInstalled())
        {
            WebView2Check.ShowMissingMessage();
            return 1;
        }

        log.Info($"start version={version}");
        PhotinoWindow window = null!;
        using var bridge = new HostBridge(service, uploads, clipboard, setup, manifest, new PhotinoDialogs(() => window), version, dev: false,
            json =>
            {
                // The window is sent to only after the page said "ready" (see HostBridge); a window that is closing may still refuse.
                try
                {
                    window.Invoke(() => window.SendWebMessage(json));
                }
                catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or NullReferenceException)
                {
                    log.Error($"state not sent to the window kind={e.GetType().Name}");
                }
            }, logTail: () => log.Tail(60));
        bridge.Installer = new VelopackUpdater(log);
        bridge.Log = log.Info;
        var thisExe = Environment.ProcessPath ?? "";
        bridge.BrowserLinksChanged = on => SetLinkType(on, thisExe, log);
        if (OperatingSystem.IsWindows() && thisExe.Length > 0 && service.OpenBrowserLinks)
        {
            // Installed copies were registered by the install hook; this finds a missing key (a copy from the portable zip, a moved folder) and says so once.
            if (new ProtocolRegistration(new WindowsProtocolStore(), log.Info).Ensure(thisExe) != RegistrationChange.None && service.NoticeRegistrationOnce(thisExe))
            {
                bridge.Notify("The converter registered itself for links from the browser (one key in your own part of the Windows registry). You can switch this off in Settings under Open links from the browser.");
            }
        }
        window = new PhotinoWindow()
            .SetTitle("iPath Slide Converter")
            .SetUseOsDefaultSize(false)
            .SetSize(1060, 780)
            .SetMinSize(480, 560)
            .Center()
            .SetDevToolsEnabled(false)
            .SetLogVerbosity(0)
            .RegisterWebMessageReceivedHandler((_, message) => bridge.OnMessage(message))
            .RegisterWindowClosingHandler((_, _) => !ConfirmClose(window, service, uploads));
        var icon = Path.Combine(baseDir, "app.ico");
        if (OperatingSystem.IsWindows() && File.Exists(icon))
        {
            window.SetIconFile(icon);
        }
        window.Load(Path.Combine(wwwroot, "index.html"));
        // A later start hands its text over: an ipath-wsi:// link waits for the person's confirmation, anything else only brings the window forward.
        single?.Handle(text =>
        {
            bridge.OnLaunchArgument(text);
            try
            {
                window.Invoke(() =>
                {
                    window.Minimized = false;
                    window.Topmost = true;
                    window.Topmost = false;
                });
            }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or NullReferenceException)
            {
                // A window that is closing cannot be brought forward.
            }
        });
        // The first start with a link: the app opens and handles it as the second step (the page reads the state once it says ready).
        bridge.OnLaunchArgument(launchText);
        // Open uploads of the last run come back, and the stored link is checked again (in the background).
        _ = uploads.RestoreAsync((p, key) => service.AddFinished(p, targetKey: key));
        // Is there a newer converter? One small request in the background (a setting can switch it off); nothing is installed unless the person presses the button.
        _ = service.CheckForUpdateAsync(version);
        window.WaitForClose();
        service.StopPreviews();
        uploads.Dispose();
        return 0;
    }

    private static void RegisterLinkType()
    {
        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe && Settings.Load(AppPaths.Default().SettingsFile).OpenBrowserLinks)
        {
            new ProtocolRegistration(new WindowsProtocolStore(), _ => { }).Ensure(exe);
        }
    }

    private static void UnregisterLinkType()
    {
        if (OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe)
        {
            new ProtocolRegistration(new WindowsProtocolStore(), _ => { }).RemoveIfOurs(exe);
        }
    }

    private static void SetLinkType(bool on, string exe, AppLog log)
    {
        if (!OperatingSystem.IsWindows() || exe.Length == 0)
        {
            return;
        }
        var registration = new ProtocolRegistration(new WindowsProtocolStore(), log.Info);
        if (on)
        {
            registration.Ensure(exe);
        }
        else
        {
            registration.Remove();
        }
    }

    /// <summary>Closing while slides are converting would leave work half done: ask, and stop the engines before leaving.</summary>
    private static bool ConfirmClose(PhotinoWindow window, ConverterService service, UploadService uploads)
    {
        if (!service.IsBusy)
        {
            if (!uploads.IsBusy)
            {
                return true;
            }
            var stop = window.ShowMessage("Stop sending?", "Slide Scans are still being sent to iPath. If you close the window now, sending stops and continues from where it stopped the next time you open the program (the link is kept while an upload is open; if it has ended, paste a new link for the same case).", PhotinoDialogButtons.YesNo, PhotinoDialogIcon.Question);
            if (stop != PhotinoDialogResult.Yes)
            {
                return false;
            }
            uploads.StopSending();
            try
            {
                uploads.WaitIdleAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(15));
            }
            catch (AggregateException)
            {
            }
            return true;
        }
        var answer = window.ShowMessage("Stop converting?", "Slide Scans are still being converted. If you close the window now, they are stopped and nothing is saved for them.", PhotinoDialogButtons.YesNo, PhotinoDialogIcon.Question);
        if (answer != PhotinoDialogResult.Yes)
        {
            return false;
        }
        service.CancelAll();
        uploads.StopSending();
        // Wait until the engines are really gone (the kill is quick; the minute is only a safety net against a stuck process).
        try
        {
            service.WaitIdleAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(60));
        }
        catch (AggregateException)
        {
        }
        return true;
    }

#if DEBUG
    private static int RunDev(int port, string wwwroot, ConverterService service, UploadService uploads, LinkClipboard clipboard, EngineSetupService setup, EngineManifest manifest, string version)
    {
        var current = "{}";
        long stateVersion = 1;
        var gate = new object();
        using var bridge = new HostBridge(service, uploads, clipboard, setup, manifest, new NoDialogs(), version, dev: true, json =>
        {
            lock (gate)
            {
                current = json;
                stateVersion++;
            }
        });
        bridge.OnMessage("""{"type":"ready"}""");
        _ = uploads.RestoreAsync((p, key) => service.AddFinished(p, targetKey: key));
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        var host = new DevHost(port, wwwroot,
            raw =>
            {
                bridge.OnMessage(raw);
                return null;
            },
            () =>
            {
                lock (gate)
                {
                    return current;
                }
            },
            () =>
            {
                lock (gate)
                {
                    return stateVersion;
                }
            },
            stop.Token);
        Console.WriteLine($"Development server: http://127.0.0.1:{port}/  (Ctrl+C to stop)");
        host.RunAsync().GetAwaiter().GetResult();
        return 0;
    }
#endif

    private static string Version()
    {
        var assembly = Assembly.GetExecutingAssembly();
        // The informational version carries the label of a test build ("0.7.0-test1"); the "+commit" the SDK may add is cut off.
        if (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { Length: > 0 } info)
        {
            var plus = info.IndexOf('+', StringComparison.Ordinal);
            var text = plus >= 0 ? info[..plus] : info;
            if (text.Length is > 0 and <= 40 && char.IsAsciiDigit(text[0]) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            {
                return text;
            }
        }
        var v = assembly.GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
    }
}

internal sealed class PhotinoDialogs(Func<PhotinoWindow> window) : IDialogs
{
    public IReadOnlyList<string> ChooseSlides(string? startFolder) =>
        window().ShowOpenFile("Choose Slide Scan files", defaultPath: startFolder, multiSelect: true,
            filters: [("Slide Scan files", ["svs", "ndpi", "mrxs", "vsi"]), ("All files", ["*"])]) ?? [];

    public string? ChooseFolder(string title, string? startFolder) => window().ShowOpenFolder(title, defaultPath: startFolder, multiSelect: false)?.FirstOrDefault();

    public string? ChoosePackage() =>
        window().ShowOpenFile("Choose a downloaded part (zip or jar)", multiSelect: false,
            filters: [("Converter parts", ["zip", "jar"]), ("All files", ["*"])])?.FirstOrDefault();
}

#if DEBUG
internal sealed class NoDialogs : IDialogs
{
    public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
    public string? ChooseFolder(string title, string? startFolder) => null;
    public string? ChoosePackage() => null;
}
#endif
