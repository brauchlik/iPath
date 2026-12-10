using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlideConverter.App;

/// <summary>
/// The conversation between the page and the host (plan 6): the page sends small JSON commands, the host answers
/// with the whole state each time it changes. The page keeps no state of its own, so a reload loses nothing.
/// Messages carry ids and words, never file contents.
/// </summary>
public sealed class HostBridge : IDisposable
{
    /// <summary>Plain http for the own computer, in a Debug build only (development and tests against a local iPath).</summary>
    public static readonly bool AllowLoopbackHttp =
#if DEBUG
        true;
#else
        false;
#endif

    /// <summary>The public source code repository (ABOUT1): the one place the converter knows the address. The About dialog's button opens exactly this, chosen here, never by the page.</summary>
    public const string SourceCodeUrl = "https://github.com/brauchlik/iPath";

    /// <summary>The licence list that ships next to the program (ABOUT1); the About dialog's button opens exactly this file, never a path from the page.</summary>
    public static readonly string LicenceListPath = Path.Combine(AppContext.BaseDirectory, "third-party.txt");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ConverterService _service;
    private readonly UploadService _uploads;
    private readonly LinkClipboard _clipboard;
    private readonly EngineSetupService _setup;
    private readonly IDialogs _dialogs;
    private readonly string _version;
    private readonly bool _dev;
    private readonly Action<string> _send;
    private readonly Action<string> _openLink;
    private readonly Action<string> _openFile;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private readonly HashSet<string> _links;
    private bool _dirty;
    private int _messageSeq;
    private string? _message;
    private bool _offer;
    private LinkCheck? _linkProblem;
    private bool _checking;
    private int _linkOkSeq;
    /// <summary>Counts the times a press on "Paste case link…" found no usable link: the page then shows the field to paste into.</summary>
    private int _pasteMissSeq;
    /// <summary>The page has loaded and said "ready": from then on the window may be sent a state.</summary>
    private bool _pageReady;
    /// <summary>The report the person asked for, built here (the page only asks); kept until the page closes it. Shown before it is copied.</summary>
    private string? _reportText;
    private int _reportSeq;
    private readonly Func<IReadOnlyList<string>> _logTail;
    /// <summary>Installs a newer converter (set by the program; null where the program cannot replace itself).</summary>
    public IUpdateInstaller? Installer { get; set; }
    private int? _updateProgress;
    private string? _updateError;
    /// <summary>The program's log (set by the program); only the fixed sentences of the report's allow-list are written to it.</summary>
    public Action<string> Log { get; set; } = _ => { };
    /// <summary>Called when the person switches "Open links from the browser" (true: register the link type, false: remove it).</summary>
    public Action<bool>? BrowserLinksChanged { get; set; }
    /// <summary>
    /// A link from the browser waits for the person: first (only for a server not in the list yet) the question whether the converter may contact
    /// it, then the question "Use this case?". The upload link (a secret) is in memory only. The answers carry the id of the question they answer, so a
    /// later link can never be confirmed by an answer meant for an earlier one; while a question is open a new link is refused.
    /// </summary>
    private string? _browserLink;
    private string _browserHost = "";
    private string _browserStage = "";     // "" none, "contact" asking, "peeking" reading the case, "confirm" asking
    private int _browserId;
    private UploadService.LinkPeek? _browserPeek;

    /// <summary>A short sentence for the person (shown like any other message of the window).</summary>
    public void Notify(string text)
    {
        Say(text);
        MarkDirty();
    }

    /// <summary>
    /// The system started the program with a command-line text (also a second start, handed over by the first). A link of the form
    /// <c>ipath-wsi://open?link=...</c> is read like a pasted link and then waits for the person's "Use this case": nothing is converted,
    /// selected or sent because of it, whoever made the link. A server that is not in the list yet is contacted only after a first question.
    /// </summary>
    public void OnLaunchArgument(string? argument)
    {
        if (!BrowserLinkParser.LooksLikeOne(argument))
        {
            return;
        }
        if (!_service.OpenBrowserLinks)
        {
            Log("browser link switched off");
            Say("Links from the browser are switched off in Settings (Open links from the browser).");
            MarkDirty();
            return;
        }
        var parsed = BrowserLinkParser.Parse(argument, AllowLoopbackHttp);
        if (!parsed.Ok)
        {
            Log($"browser link refused reason={parsed.Problem}");
            Say(parsed.Sentence);
            MarkDirty();
            return;
        }
        var link = parsed.UploadLink!;
        var host = UploadLinkParser.Parse(link, AllowLoopbackHttp)!.Host;
        var known = _uploads.IsKnownHost(host);
        int id;
        lock (_gate)
        {
            if (_browserStage != "")
            {
                Log("browser link refused reason=Busy");
                Say("A link from the browser is already waiting for your answer. Answer it first, then open the other one again.");
                MarkDirty();
                return;
            }
            _browserLink = link;
            _browserHost = host;
            id = ++_browserId;
            _browserStage = known ? "peeking" : "contact";
        }
        Log("browser link received");
        if (known)
        {
            _ = PeekBrowserLinkAsync(link, id);
        }
        MarkDirty();
    }

    private void ClearBrowserLink()
    {
        _browserLink = null;
        _browserPeek = null;
        _browserHost = "";
        _browserStage = "";
    }

    private async Task PeekBrowserLinkAsync(string link, int id)
    {
        UploadService.LinkPeek peek;
        try
        {
            peek = await _uploads.PeekLinkAsync(link).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (id == _browserId)
                {
                    ClearBrowserLink();
                    _message = "The converter could not read the case. Check the internet connection and open the link again.";
                    _messageSeq++;
                }
            }
            MarkDirty();
            return;
        }
        lock (_gate)
        {
            if (id != _browserId || _browserStage is not ("peeking"))
            {
                return;       // cancelled meanwhile
            }
            if (peek.Check.Ok)
            {
                _browserPeek = peek;
                _browserStage = "confirm";
            }
            else
            {
                ClearBrowserLink();
                _message = peek.Check.Title + " " + peek.Check.Action;
                _messageSeq++;
            }
        }
        MarkDirty();
    }

    private async Task UseBrowserLinkAsync(string link)
    {
        var result = await _uploads.UseLinkAsync(link).ConfigureAwait(false);
        lock (_gate)
        {
            if (result.Ok)
            {
                _linkOkSeq++;
                _message = "The case is in the Target box. New Slide Scans go to it.";
            }
            else
            {
                _message = result.Title + " " + result.Action;
            }
            _messageSeq++;
        }
        if (result.Ok)
        {
            Log("browser link used");
        }
        MarkDirty();
    }

    /// <summary>
    /// The person pressed "Update and restart". The program restarts into the new version; open uploads continue after the start. A running
    /// conversion would be lost, so it is asked to finish first.
    /// </summary>
    private void StartUpdate()
    {
        if (Installer is null || _service.UpdateAvailable is not { } version)
        {
            return;
        }
        if (_service.IsBusy)
        {
            Say("A conversion is running. Let it finish or stop it, then update.");
            return;
        }
        lock (_gate)
        {
            if (_updateProgress is not null)
            {
                return;
            }
            _updateProgress = 0;
            _updateError = null;
        }
        MarkDirty();
        _ = Task.Run(async () =>
        {
            var error = await Installer.InstallAsync(version, p => { lock (_gate) { _updateProgress = p; } MarkDirty(); }).ConfigureAwait(false);
            lock (_gate)
            {
                _updateProgress = null;
                _updateError = error;
            }
            MarkDirty();
        });
    }

    public HostBridge(ConverterService service, UploadService uploads, LinkClipboard clipboard, EngineSetupService setup, EngineManifest manifest, IDialogs dialogs, string version, bool dev, Action<string> send, Action<string>? openLink = null, Action<string>? openFile = null, Func<IReadOnlyList<string>>? logTail = null)
    {
        _logTail = logTail ?? (() => []);
        _service = service;
        _uploads = uploads;
        _clipboard = clipboard;
        _setup = setup;
        _dialogs = dialogs;
        _version = version;
        _dev = dev;
        _send = send;
        _openLink = openLink ?? Opener.OpenLink;
        _openFile = openFile ?? Opener.OpenFile;
        _links = [.. manifest.Components.Select(c => c.Source)];
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _service.Changed += MarkDirty;
        _uploads.Changed += MarkDirty;
        _setup.Changed += MarkDirty;
    }

    /// <summary>Several progress lines per second must not flood the page: one state at most every 100 ms.</summary>
    private void MarkDirty()
    {
        lock (_gate)
        {
            if (_dirty)
            {
                return;
            }
            _dirty = true;
            _timer.Change(100, Timeout.Infinite);
        }
    }

    private void Flush()
    {
        lock (_gate)
        {
            _dirty = false;
            // Nothing goes to the window before its page has said "ready": until then the window's message loop may not be running, and calling it from
            // another thread at that moment can bring the whole program down (System.ExecutionEngineException in SendWebMessage, seen on Windows with 0.5.0).
            if (!_pageReady)
            {
                return;
            }
        }
        _send(BuildState());
    }

    public void Dispose()
    {
        _service.Changed -= MarkDirty;
        _uploads.Changed -= MarkDirty;
        _setup.Changed -= MarkDirty;
        _timer.Dispose();
    }

    public void OnMessage(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var type = root.GetProperty("type").GetString() ?? "";
            if (type == "ready")
            {
                lock (_gate)
                {
                    _pageReady = true;
                }
            }
            Handle(type, root);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            // A message the host does not understand is ignored; the page gets the current state back.
        }
        Flush();
    }

    private void Handle(string type, JsonElement m)
    {
        int Id() => m.GetProperty("id").GetInt32();
        string Key(string name = "key") => m.GetProperty(name).GetString() ?? "";
        switch (type)
        {
            case "ready":
                break;
            case "chooseFiles":
                {
                    var chosen = _dialogs.ChooseSlides(_service.LastSourceFolder);
                    if (chosen.Count > 0)
                    {
                        _service.SetLastSourceFolder(Path.GetDirectoryName(chosen[0]));
                    }
                    AddPaths(chosen);
                }
                break;
            case "chooseFolder":
                if (_dialogs.ChooseFolder("Choose a folder with Slide Scans", _service.LastSourceFolder) is { } folder && Directory.Exists(folder))
                {
                    _service.SetLastSourceFolder(folder);
                    var found = SlideFormats.FindSlides(folder);
                    if (found.Count == 0)
                    {
                        Say("No .svs, .ndpi, .mrxs or .vsi files in that folder.");
                    }
                    AddPaths(found);
                }
                break;
#if DEBUG
            case "addPaths" when _dev:
                AddPaths([.. m.GetProperty("paths").EnumerateArray().Select(p => p.GetString() ?? "")]);
                break;
            case "setOutputFolderText" when _dev:
                _service.SetOutputFolder(m.GetProperty("path").GetString());
                break;
#endif
            case "setPictureFormat":
                if (Enum.TryParse<PictureFormat>(m.GetProperty("format").GetString(), true, out var pf) && Enum.IsDefined(pf))
                {
                    _service.SetPictureFormat(pf);
                }
                break;
            case "browserLinkContact":
                {
                    string? link = null;
                    var id = m.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var n) ? n : -1;
                    lock (_gate)
                    {
                        if (id == _browserId && _browserStage == "contact")
                        {
                            _browserStage = "peeking";
                            link = _browserLink;
                        }
                    }
                    if (link is not null)
                    {
                        _ = PeekBrowserLinkAsync(link, id);
                    }
                }
                break;
            case "browserLinkUse":
                {
                    string? link = null;
                    var id = m.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var n) ? n : -1;
                    lock (_gate)
                    {
                        if (id == _browserId && _browserStage == "confirm")
                        {
                            link = _browserLink;
                            ClearBrowserLink();
                        }
                    }
                    if (link is not null)
                    {
                        _ = UseBrowserLinkAsync(link);
                    }
                }
                break;
            case "browserLinkCancel":
                {
                    var id = m.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var n) ? n : -1;
                    lock (_gate)
                    {
                        if (id == _browserId && _browserStage != "")
                        {
                            Log("browser link cancelled");
                            ClearBrowserLink();
                        }
                    }
                }
                break;
            case "setShowPreview":
                _service.SetShowPreview(m.GetProperty("on").GetBoolean());
                break;
            case "setOpenBrowserLinks":
                {
                    var on = m.GetProperty("on").GetBoolean();
                    _service.SetOpenBrowserLinks(on);
                    BrowserLinksChanged?.Invoke(on);
                }
                break;
            case "installUpdate":
                StartUpdate();
                break;
            case "openUpdatePage":
                // Nothing comes from the page: the host opens the release page of the version it found itself.
                if (_service.UpdateAvailable is { } newest)
                {
                    _openLink(UpdateCheck.ReleasePage(newest));
                }
                break;
            case "dismissUpdate":
                _service.DismissUpdate();
                break;
            case "setCheckForUpdates":
                _service.SetCheckForUpdates(m.GetProperty("on").GetBoolean());
                break;
            case "setDeleteAfterUpload":
                _service.SetDeleteAfterUpload(m.GetProperty("on").GetBoolean());
                break;
            case "setResult":
                if (Enum.TryParse<ResultKind>(m.GetProperty("result").GetString(), true, out var resultKind) && Enum.IsDefined(resultKind))
                {
                    _service.SetResult(resultKind);
                }
                break;
            case "setQuality":
                if (Enum.TryParse<Quality>(m.GetProperty("quality").GetString(), true, out var q) && Enum.IsDefined(q))
                {
                    _service.SetQuality(q);
                }
                break;
            case "chooseOutputFolder":
                if (_dialogs.ChooseFolder("Choose where to save the converted files", _service.OutputFolder) is { } outFolder)
                {
                    _service.SetOutputFolder(outFolder);
                }
                break;
            case "outputNextToOriginal":
                _service.SetOutputFolder(null);
                break;
            case "setName":
                _service.SetName(Id(), m.GetProperty("name").GetString() ?? "");
                break;
            case "useOriginal":
                _service.UseOriginalName(Id());
                break;
            case "allOriginal":
                _service.UseOriginalNames();
                break;
            case "allNeutral":
                _service.UseNeutralNames();
                break;
            case "convert":
                _service.ConvertAll();
                break;
            case "cancel":
                _service.Cancel(Id());
                break;
            case "cancelAll":
                _service.CancelAll();
                break;
            case "retry":
                _service.Retry(Id());
                break;
            case "remove":
                RemoveRow(Id());
                break;
            case "clearFinished":
                ClearFinished();
                break;
            case "showInFolder":
                if (_service.Snapshot().FirstOrDefault(i => i.Id == Id())?.OutputPath is { } path)
                {
                    Opener.ShowInFolder(path);
                }
                break;
            case "useNeutral":
                _service.UseNeutralName(Id());
                break;
            case "linkCheck":
                _ = CheckLinkAsync(m.GetProperty("link").GetString());
                break;
            case "report":
                {
                    // The page may name a Slide Scan by its number; nothing else comes from the page, the text is made here.
                    int? row = m.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number && idElement.TryGetInt32(out var number) ? number : null;
                    var text = BuildReport(row);
                    lock (_gate)
                    {
                        _reportText = text;
                        _reportSeq++;
                    }
                }
                break;
            case "reportClose":
                lock (_gate)
                {
                    _reportText = null;
                }
                break;
            case "pasteCase":
                // The person pressed "Paste case link…": the clipboard is read now (a press is a decision to paste). A link on it is
                // checked at once and, when it is good, the case is added without any further step; otherwise the page shows the field.
                lock (_gate)
                {
                    _offer = false;
                }
                if (_clipboard.Take() is { } pressed)
                {
                    _ = CheckLinkAsync(pressed.Text, showFieldIfNotAccepted: true);
                }
                else
                {
                    lock (_gate)
                    {
                        _linkProblem = null;
                        _pasteMissSeq++;
                    }
                }
                break;
            case "pasteClipboard":
            case "clipboardUse":
                lock (_gate)
                {
                    _offer = false;
                }
                if (_clipboard.Take() is { } fromBoard)
                {
                    _ = CheckLinkAsync(fromBoard.Text);
                }
                else
                {
                    lock (_gate)
                    {
                        _linkProblem = new LinkCheck(false, UploadError.None, "The clipboard does not hold an iPath upload link.", "Copy the link again from the case page, or paste it into the field.");
                    }
                }
                break;
            case "clipboardNo":
                _clipboard.Decline();
                lock (_gate)
                {
                    _offer = false;
                }
                break;
            case "windowFocus":
                {
                    var offer = _clipboard.HasOffer(link => _uploads.IsLinkInUse(link.Text));
                    lock (_gate)
                    {
                        _offer = offer;
                    }
                }
                break;
            case "useTarget":
                _uploads.UseForNew(Key());
                break;
            case "pauseTarget":
                _uploads.Pause(Key());
                break;
            case "resumeTarget":
                _uploads.Resume(Key());
                break;
            case "forgetTarget":
                _uploads.Forget(Key());
                break;
            case "forgetOpenUploads":
                _uploads.ForgetForeignOpenUploads();
                break;
            case "moveSlide":
                MoveSlide(Id(), Key("target"), m.TryGetProperty("confirm", out var confirm) && confirm.ValueKind == JsonValueKind.True);
                break;
            case "retryUpload":
                if (PathOf(Id()) is { } retryPath)
                {
                    _uploads.Retry(retryPath);
                }
                break;
            case "cancelUpload":
                if (PathOf(Id()) is { } cancelPath)
                {
                    _uploads.CancelUpload(cancelPath);
                }
                break;
            case "openCase":
                if (_uploads.Targets().FirstOrDefault(t => t.Key == Key())?.CaseUrl is { } caseUrl)
                {
                    Opener.OpenLink(caseUrl);
                }
                break;
            case "setupInstall":
                _ = _setup.InstallAsync(m.TryGetProperty("includeVsi", out var v) && v.GetBoolean());
                break;
            case "setupFromFile":
                if (_dialogs.ChoosePackage() is { } package)
                {
                    _ = _setup.InstallFromFileAsync(package);
                }
                break;
            case "setupCancel":
                _setup.Cancel();
                break;
            case "openSourceCode":
                // The message carries nothing: the host opens its own constant in the system browser.
                _openLink(SourceCodeUrl);
                break;
            case "openLicences":
                // Same here: the licence list next to the program, if it is there.
                if (File.Exists(LicenceListPath))
                {
                    _openFile(LicenceListPath);
                }
                break;
            case "openLink":
                if (m.GetProperty("url").GetString() is { } url && _links.Contains(url))
                {
                    Opener.OpenLink(url);
                }
                break;
        }
    }

    /// <summary>
    /// Sends a Slide Scan to another case. One that is stored in iPath is never moved; one with an open upload for its old case moves only
    /// after the person agreed (<paramref name="confirm"/>), and the old half upload is dropped first. The row and the queue change together, inside the upload service.
    /// </summary>
    private void MoveSlide(int id, string key, bool confirm)
    {
        switch (_uploads.MoveSlide(id, key, confirm))
        {
            case MoveResult.Refused:
                Say("This Slide Scan cannot be moved: it is already in iPath, it is being finished there, or that case is not listed any more.");
                break;
            case MoveResult.NeedsConfirm:
                Say("Press Send to… again and confirm: the open upload for the other case has to be stopped first.");
                break;
        }
    }

    /// <summary>A row may go from the list when nothing of it is being sent. A Slide Scan that was stopped or not sent is given up with it (its half upload is dropped).</summary>
    private void RemoveRow(int id)
    {
        if (_service.Snapshot().FirstOrDefault(i => i.Id == id) is { OutputPath: { } path } && _uploads.Snapshot().FirstOrDefault(u => PathRules.Same(u.Path, path)) is { } upload)
        {
            if (upload.State is SendState.Waiting or SendState.Preparing or SendState.Sending or SendState.Interrupted or SendState.Finishing)
            {
                Say("This Slide Scan is being sent. Press Cancel upload first, then remove it.");
                return;
            }
            if (upload.State is SendState.Stopped or SendState.NotSent)
            {
                _uploads.CancelUpload(path);
            }
        }
        _service.Remove(id);
    }

    /// <summary>"Clear finished" takes away the rows that are done with: converted and no upload, or in iPath. A Slide Scan that is waiting, sending, stopped or not sent stays: it is not finished.</summary>
    private void ClearFinished()
    {
        var uploads = _uploads.Snapshot();
        _service.ClearFinished(i => i.Status != SlideStatus.Done || i.OutputPath is null
            || uploads.FirstOrDefault(u => PathRules.Same(u.Path, i.OutputPath)) is not { } u || u.State == SendState.Done);
    }

    private string? PathOf(int id) => _service.Snapshot().FirstOrDefault(i => i.Id == id)?.OutputPath;

    /// <summary>Checks a link that was typed, pasted into the field or taken from the clipboard. On success the clipboard is cleared if it still holds exactly that link.</summary>
    private async Task CheckLinkAsync(string? text, bool showFieldIfNotAccepted = false)
    {
        lock (_gate)
        {
            _checking = true;
            _linkProblem = null;
        }
        MarkDirty();
        try
        {
            var result = await _uploads.UseLinkAsync(text).ConfigureAwait(false);
            if (result.Ok)
            {
                lock (_gate)
                {
                    _linkOkSeq++;
                }
                if (UploadLinkParser.Parse(text, AllowLoopbackHttp) is { } link)
                {
                    _clipboard.ClearIfSame(link);
                }
                if (showFieldIfNotAccepted)
                {
                    Say("The link from the clipboard was accepted: the case is in the Target box.");
                }
            }
            else
            {
                lock (_gate)
                {
                    _linkProblem = result;
                    if (showFieldIfNotAccepted)
                    {
                        _pasteMissSeq++;
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _checking = false;
            }
            MarkDirty();
        }
    }

    /// <summary>What the confirm step shows: the server, the case's title and group as the case itself says them, whether the server is new here, and the case that new Slide Scans use now.</summary>
    private object? BrowserLinkState(IReadOnlyList<TargetInfo> targets)
    {
        string stage;
        string host;
        int id;
        UploadService.LinkPeek? peek;
        lock (_gate)
        {
            stage = _browserStage;
            host = _browserHost;
            id = _browserId;
            peek = _browserPeek;
        }
        if (stage == "contact")
        {
            return new { id, stage, host };
        }
        if (stage != "confirm" || peek is null)
        {
            return null;       // nothing to ask (or the case is still being read)
        }
        var active = targets.FirstOrDefault(t => t.Active);
        return new { id, stage, host = peek.Host, title = peek.Title, group = peek.Group, owner = peek.OwnerName, newServer = peek.NewServer, replaces = active is null ? null : TitleOf(targets, active), sending = _uploads.IsBusy };
    }

    private string BuildReport(int? rowId)
    {
        var setup = _setup.Snapshot();
        var items = _service.Snapshot();
        var sends = _uploads.Snapshot();
        var parts = setup.Components
            .Select(c => new ReportPart(c.Title, c.Version, c.UsesLocal ? "not needed: the PC's own Java is used" : c.Installed ? "installed" : "not installed"))
            .ToList();
        var rowLines = new List<string>();
        if (items.Count > 0)
        {
            var counts = items.GroupBy(i => i.Status).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
            rowLines.Add($"Slide Scans in the list: {items.Count} ({string.Join(", ", counts)})");
        }
        string? thisRow = null;
        var detail = new List<string>();
        if (rowId is { } id && items.FirstOrDefault(i => i.Id == id) is { } item)
        {
            var send = item.OutputPath is null ? null : sends.FirstOrDefault(u => PathRules.Same(u.Path, item.OutputPath));
            thisRow = $"{SlideFormats.Label(item.Format)}, {AppLog.SizeBucket(item.SourceBytes)}, status {item.Status.ToString().ToLowerInvariant()}, conversion problem {item.Error}"
                + (send is null ? "" : $", sending {send.State.ToString().ToLowerInvariant()}, sending problem {send.Error}");
            detail.AddRange(item.Detail.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(30));
            if (send is not null && send.Detail.Length > 0)
            {
                detail.Add(send.Detail);
            }
        }
        var input = new ReportInput(
            _version,
            $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}",
            RuntimeInformation.FrameworkDescription,
            Environment.UserName,
            parts,
            _setup.JavaSummary(),
            _service.Quality.ToString().ToLowerInvariant(),
            _service.PictureFormat.ToString().ToLowerInvariant(),
            !string.IsNullOrEmpty(_service.OutputFolder),
            _uploads.Targets().Count,
            rowLines,
            thisRow,
            detail,
            _logTail());
        return DiagnosticReport.Build(input, DateTimeOffset.Now);
    }

    private void AddPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }
        var result = _service.Add(paths, _uploads.ActiveKey);
        if (result.Rejected.Count > 0)
        {
            Say(string.Join(" ", result.Rejected.Distinct()));
        }
    }

    private void Say(string text)
    {
        lock (_gate)
        {
            _message = text;
            _messageSeq++;
        }
    }

    public string BuildState()
    {
        var setup = _setup.Snapshot();
        var items = _service.Snapshot();
        var sends = _uploads.Snapshot();
        var targets = _uploads.Targets();
        var settingsFormat = _service.PictureFormat;
        var showPreview = _service.ShowPreview;
        int seq;
        string? message;
        bool offer;
        bool checking;
        LinkCheck? problem;
        int linkOk;
        int pasteMiss;
        string? reportText;
        int reportSeq;
        lock (_gate)
        {
            reportText = _reportText;
            reportSeq = _reportSeq;
            linkOk = _linkOkSeq;
            pasteMiss = _pasteMissSeq;
            seq = _messageSeq;
            message = _message;
            offer = _offer;
            checking = _checking;
            problem = _linkProblem;
        }
        var state = new
        {
            version = _version,
            dev = _dev,
            about = new { sourceCode = SourceCodeUrl, hasLicences = File.Exists(LicenceListPath) },
            report = reportText is null ? null : new { seq = reportSeq, text = reportText },
            setup = new
            {
                setup.Busy,
                setup.Error,
                setup.SvsReady,
                setup.VsiReady,
                setup.CanDownload,
                setup.Platform,
                folder = setup.Folder,
                components = setup.Components.Select(c => new
                {
                    c.Id,
                    c.Title,
                    c.Version,
                    sizeText = EngineSetupService.FormatBytes(c.Size),
                    c.Installed,
                    c.UsesLocal,
                    c.Needed,
                    c.Licence,
                    c.Source,
                    c.Phase,
                    percent = c.BytesTotal > 0 ? (double?)Math.Min(1.0, (double)c.BytesDone / c.BytesTotal) : null,
                }),
            },
            ipath = new
            {
                checking = checking || _uploads.IsChecking,
                linkOk,
                pasteMiss,
                // Most people work on one server: it is named once, a box names its server only when it is another one.
                server = targets.Count > 0 ? targets[0].Host : null,
                targets = targets.Select(t => new
                {
                    t.Key,
                    title = TitleOf(targets, t),
                    hasTitle = !string.IsNullOrWhiteSpace(t.Self.CaseTitle),
                    group = string.IsNullOrWhiteSpace(t.Self.GroupName) ? null : t.Self.GroupName,
                    caseLine = t.Self.CaseTitle is { Length: > 0 } ? CaseLabel(t.Self) : null,
                    owner = t.Self.OwnerName,
                    validUntil = ValidUntil(t.Self.ExpiresOn),
                    host = t.Host == targets[0].Host ? null : t.Host,
                    state = t.State.ToString().ToLowerInvariant(),
                    t.Paused,
                    t.SlideUploadOff,
                    t.Active,
                    t.Sent,
                    t.Pending,
                    limits = t.Limits is { } l ? $"files up to {ConverterService.FormatBytes(l.MaxFileBytes)}" : null,
                }),
                foreignOpen = _uploads.ForeignOpen,
                storeKind = _uploads.StoreKind,
                offer,
                busy = _uploads.IsBusy,
                problem = problem is null ? null : new { problem.Title, problem.Action },
            },
            quality = _service.Quality.ToString().ToLowerInvariant(),
            result = _service.Result.ToString().ToLowerInvariant(),
            pictureFormat = _service.PictureFormat.ToString().ToLowerInvariant(),
            outputFolder = _service.OutputFolder,
            deleteAfterUpload = _service.DeleteAfterUpload,
            checkForUpdates = _service.CheckForUpdates,
            openBrowserLinks = _service.OpenBrowserLinks,
            showPreview = _service.ShowPreview,
            browserLink = BrowserLinkState(targets),
            update = _service.UpdateAvailable is { } newer ? new { version = newer, canInstall = Installer?.CanInstall ?? false, progress = _updateProgress, error = _updateError } : null,
            busy = _service.IsBusy,
            counts = new
            {
                total = items.Count,
                done = items.Count(i => i.Status == SlideStatus.Done),
                failed = items.Count(i => i.Status == SlideStatus.Failed),
                sending = sends.Count(i => i.State is SendState.Preparing or SendState.Sending or SendState.Finishing),
                sent = sends.Count(i => i.State == SendState.Done),
                waiting = items.Count(i => i.Status == SlideStatus.Waiting),
                converting = items.Count(i => i.Status == SlideStatus.Converting),
                ready = items.Count(i => i.Status is SlideStatus.Ready or SlideStatus.Cancelled or SlideStatus.Failed),
            },
            message = message is null ? null : new { seq, text = message },
            items = items.Select(i =>
            {
                var (title, action) = PlainWords.For(i.Error);
                return new
                {
                    i.Id,
                    fileName = Path.GetFileName(i.SourcePath),
                    format = SlideFormats.Label(i.Format),
                    sizeText = ConverterService.FormatBytes(i.SourceBytes),
                    outputName = i.OutputName,
                    status = i.Status.ToString().ToLowerInvariant(),
                    i.Step,
                    i.Steps,
                    i.StepName,
                    i.Percent,
                    error = i.Error == ErrorKind.None ? null : new { title, action, detail = i.Detail, note = i.Note },
                    // The small preview (about 3 KB) only while the setting is on.
                    thumb = showPreview ? i.Thumbnail : null,
                    resultName = i.OutputPath is null ? null : Path.GetFileName(i.OutputPath),
                    resultSizeText = i.Status == SlideStatus.Done ? ConverterService.FormatBytes(i.OutputBytes) : null,
                    sizeLine = i.Status == SlideStatus.Done ? ConverterService.SizeLine(i.SourceTotalBytes, i.OutputBytes) : null,
                    elapsedText = i.Status == SlideStatus.Done ? Elapsed(i.Elapsed) : null,
                    qualityText = i.Status == SlideStatus.Done && i.WebpQuality > 0 ? $"{TileFormats.Label(i.ResultFormat)} {i.WebpQuality}" : null,
                    // What the tiles will be, with the setting as it is now (a row that is not done yet), and why.
                    formatText = i.Status == SlideStatus.Done ? null : FormatText(settingsFormat, i.Source),
                    qualityNote = i.Status == SlideStatus.Done ? i.QualityNote : null,
                    vsiNeedsParts = i.Format == SlideFormat.Vsi && !setup.VsiReady,
                    result = i.Result.ToString().ToLowerInvariant(),
                    caseNote = i.CaseLetGo ? "This Slide Scan had a case. DICOM files are never sent to iPath, so it stays on this PC." : null,
                    send = SendOf(sends, i.OutputPath),
                    target = TargetOf(targets, i.TargetKey),
                };
            }),
        };
        return JsonSerializer.Serialize(state, Json);
    }

    /// <summary>Where a row goes: its case (title for the line), or "none". A case that is gone or ended is said so; the row never shows a ticket or a link.</summary>
    private static object TargetOf(IReadOnlyList<TargetInfo> targets, string? key)
    {
        if (key is null)
        {
            return new { state = "none" };
        }
        var t = targets.FirstOrDefault(x => x.Key == key);
        return t is null
            ? new { state = "missing", key = (string?)key, title = (string?)null }
            : new { state = t.State == LinkState.Ended ? "ended" : t.Paused ? "paused" : "ok", key = (string?)key, title = (string?)TitleOf(targets, t) };
    }

    /// <summary>The name of a case in the menu, the question and the row: two cases with the same title get their reference (or the group) added, so they can be told apart where the choice is made.</summary>
    private static string TitleOf(IReadOnlyList<TargetInfo> all, TargetInfo t)
    {
        var title = CaseTitle(t.Self);
        if (all.Count(x => string.Equals(CaseTitle(x.Self), title, StringComparison.CurrentCultureIgnoreCase)) < 2)
        {
            return title;
        }
        var reference = string.IsNullOrWhiteSpace(t.Self.CaseRef) ? t.Self.CaseId.ToString("N")[^8..] : t.Self.CaseRef;
        return $"{title} #{reference}";
    }

    /// <summary>The title of a case for the window; an older server sends none, then "case of 4 Dec 2026 #1a2b3c4d" (or without the reference).</summary>
    private static string CaseTitle(SelfInfo self) => string.IsNullOrWhiteSpace(self.CaseTitle) ? CaseLabel(self) : self.CaseTitle;

    private static string CaseLabel(SelfInfo self)
    {
        var date = self.CaseCreatedOn.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(self.CaseRef) ? $"case of {date}" : $"case of {date} #{self.CaseRef}";
    }

    private static string FormatText(PictureFormat choice, SourceInfo source)
    {
        var format = TileFormats.Resolve(choice, source);
        if (choice != PictureFormat.Automatic)
        {
            return $"{TileFormats.Label(format)} tiles";
        }
        return source.Kind == SourceKind.Jpeg ? "JPEG tiles, like the scanner file" : "WebP tiles (the scanner file is not JPEG, or could not be read)";
    }

    private object? SendOf(IReadOnlyList<UploadItem> sends, string? outputPath)
    {
        if (outputPath is null || sends.FirstOrDefault(x => string.Equals(x.Path, outputPath, StringComparison.OrdinalIgnoreCase)) is not { } s)
        {
            return null;
        }
        var problem = s.Error == UploadError.None ? null : UploadWords.For(s.Error);
        return new
        {
            state = s.State.ToString().ToLowerInvariant(),
            s.Percent,
            s.Piece,
            s.Pieces,
            speedText = s.BytesPerSecond is { } bps ? $"{ConverterService.FormatBytes((long)bps)}/s" : null,
            retryInSeconds = s.RetryAt is { } at ? Math.Max(0, (int)Math.Ceiling((at - DateTimeOffset.UtcNow).TotalSeconds)) : (int?)null,
            hasSession = s.HasSession,
            localDeleted = s.LocalDeleted,
            error = problem is null ? null : new { problem.Title, problem.Action, detail = s.Detail },
        };
    }

    private static string ValidUntil(DateTimeOffset end)
    {
        var left = end - DateTimeOffset.UtcNow;
        var text = end.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        return left <= TimeSpan.Zero ? $"{text} (ended)" : left.TotalHours >= 1 ? $"{text} (in {(int)left.TotalHours} h)" : $"{text} (in {Math.Max(1, (int)left.TotalMinutes)} min)";
    }

    private static string Elapsed(TimeSpan t) => t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min {t.Seconds} s" : $"{Math.Max(1, (int)t.TotalSeconds)} s";
}
