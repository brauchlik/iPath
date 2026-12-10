using System.Globalization;

namespace SlideConverter;

public enum SlideStatus
{
    Ready,
    Waiting,
    Converting,
    Done,
    Failed,
    Cancelled,
}

public sealed class SlideItem
{
    public required int Id { get; init; }
    public required string SourcePath { get; init; }
    public required SlideFormat Format { get; init; }
    public long SourceBytes { get; init; }
    /// <summary>The whole scanner file: for .mrxs and .vsi with the folder next to it. Read when the conversion is done (0 before, and for a file that came back from an earlier run).</summary>
    public long SourceTotalBytes { get; set; }
    /// <summary>The output name without extension, as the user wants it (starts as the original name, decision of 4 Dec 2026; a neutral name is one click).</summary>
    public string OutputName { get; set; } = "";
    public SlideStatus Status { get; set; } = SlideStatus.Ready;
    public int Step { get; set; }
    public int Steps { get; set; }
    public string StepName { get; set; } = "";
    public double? Percent { get; set; }
    public ErrorKind Error { get; set; }
    public string Detail { get; set; } = "";
    public string? OutputPath { get; set; }
    public long OutputBytes { get; set; }
    /// <summary>Write time (UTC ticks) of the finished output: the upload sends only a file that still has the size and time the converter left.</summary>
    public long OutputTicks { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string? Note { get; set; }
    /// <summary>The WebP quality the tiles were written with (0 until it is done).</summary>
    public int WebpQuality { get; set; }
    /// <summary>What the tiles are (known when it is done).</summary>
    public TileFormat ResultFormat { get; set; }
    /// <summary>How the scanner file is compressed, read when it was added (the first bytes of the picture data only); unknown when it could not be read.</summary>
    public SourceInfo Source { get; set; } = SourceInfo.Unknown;
    /// <summary>Said in plain words when the quality had to go below the first choice to keep the result from being bigger than the scanner file.</summary>
    public string? QualityNote { get; set; }
    /// <summary>
    /// The case this Slide Scan goes to (host + case id, <see cref="TargetKeys"/>), fixed when it was added; null: no case, it stays on this PC.
    /// Only the user changes it (move to another case).
    /// </summary>
    public string? TargetKey { get; set; }
    /// <summary>What this row made (set when its conversion starts): the iPath file, or DICOM files that stay on this PC.</summary>
    public ResultKind Result { get; set; }
    /// <summary>A case was set for this row, and it was let go because the row makes DICOM files (which are never sent): the row says so.</summary>
    public bool CaseLetGo { get; set; }
    /// <summary>The preview of the slide (a small picture as a data address), in memory only and only while the setting is on; null when there is none.</summary>
    public string? Thumbnail { get; set; }
    internal bool ThumbnailTried { get; set; }
    internal CancellationTokenSource? Cancel { get; set; }
}

public sealed record AddResult(int Added, IReadOnlyList<string> Rejected);

/// <summary>
/// The list, the options and the one-at-a-time worker. The page shows whatever <see cref="Changed"/> announces;
/// all state lives here (the page keeps nothing), so a reload of the page loses nothing.
/// </summary>
public sealed class ConverterService
{
    private readonly object _gate = new();
    private readonly List<SlideItem> _items = [];
    private readonly ConversionPipeline _pipeline;
    private readonly AppPaths _paths;
    private readonly AppLog _log;
    private Settings _settings;
    private int _nextId = 1;
    private bool _running;
    private CancellationTokenSource _stopAll = new();

    private readonly MacroThumbnails? _thumbnails;
    private readonly SemaphoreSlim _thumbnailTurn = new(1, 1);

    public ConverterService(ConversionPipeline pipeline, AppPaths paths, AppLog log, MacroThumbnails? thumbnails = null)
    {
        _thumbnails = thumbnails;
        _pipeline = pipeline;
        _paths = paths;
        _log = log;
        _settings = Settings.Load(paths.SettingsFile);
    }

    public event Action? Changed;

    public Quality Quality
    {
        get { lock (_gate) { return _settings.Quality; } }
    }

    public string? OutputFolder
    {
        get { lock (_gate) { return _settings.OutputFolder; } }
    }

    public ResultKind Result
    {
        get { lock (_gate) { return _settings.Result; } }
    }

    /// <summary>What the next conversions make. A row that is already converting or done keeps what it made.</summary>
    public void SetResult(ResultKind result)
    {
        if (!Enum.IsDefined(result))
        {
            return;
        }
        lock (_gate)
        {
            _settings = _settings with { Result = result };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    public bool DeleteAfterUpload
    {
        get { lock (_gate) { return _settings.DeleteAfterUpload; } }
    }

    public string? LastSourceFolder
    {
        get { lock (_gate) { return _settings.LastSourceFolder; } }
    }

    public bool ShowPreview
    {
        get { lock (_gate) { return _settings.ShowPreview; } }
    }

    public void SetShowPreview(bool on)
    {
        lock (_gate)
        {
            _settings = _settings with { ShowPreview = on };
            _settings.Save(_paths.SettingsFile);
            if (!on)
            {
                // Off: what is queued or running is cancelled (the vips process ends, its work folder is deleted), and the pictures are
                // dropped from memory at once. The next "on" starts a fresh batch.
                _thumbnailsStop.Cancel();
                _thumbnailsStop = new CancellationTokenSource();
                foreach (var item in _items)
                {
                    item.Thumbnail = null;
                    item.ThumbnailTried = false;
                }
            }
        }
        Raise();
        MakeThumbnails();
    }

    /// <summary>Everything the previews have queued: cancelled (and replaced) when the setting goes off, and at the end of the program.</summary>
    private CancellationTokenSource _thumbnailsStop = new();
    private int _thumbnailRowId;
    private CancellationTokenSource? _thumbnailRow;

    /// <summary>Stops the previews that are being made (the program is closing): the vips process is ended and its work folder deleted.</summary>
    public void StopPreviews()
    {
        lock (_gate)
        {
            _thumbnailsStop.Cancel();
        }
    }

    /// <summary>The row is going away: a preview that is being made for it is cancelled (the caller holds the lock).</summary>
    private void ForgetThumbnailOf(int id)
    {
        if (_thumbnailRowId == id)
        {
            _thumbnailRow?.Cancel();
        }
    }

    /// <summary>Makes the previews of the rows that have none yet, one at a time in the background (only while the setting is on).</summary>
    private void MakeThumbnails()
    {
        if (_thumbnails is null)
        {
            return;
        }
        List<(int Id, string Path)> todo;
        CancellationTokenSource batch;
        lock (_gate)
        {
            if (!_settings.ShowPreview)
            {
                return;
            }
            batch = _thumbnailsStop;
            todo = [.. _items.Where(i => i.Thumbnail is null && !i.ThumbnailTried && i.Format is SlideFormat.Svs or SlideFormat.Ndpi or SlideFormat.Mrxs).Select(i => (i.Id, i.SourcePath))];
            foreach (var (id, _) in todo)
            {
                _items.First(i => i.Id == id).ThumbnailTried = true;
            }
        }
        if (todo.Count == 0)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            foreach (var (id, path) in todo)
            {
                try
                {
                    await _thumbnailTurn.WaitAsync(batch.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                try
                {
                    CancellationTokenSource row;
                    lock (_gate)
                    {
                        // Checked again just before the work starts: the setting may be off, the row gone, the program closing.
                        if (batch.IsCancellationRequested || !_settings.ShowPreview || _items.All(i => i.Id != id))
                        {
                            continue;
                        }
                        row = CancellationTokenSource.CreateLinkedTokenSource(batch.Token);
                        _thumbnailRowId = id;
                        _thumbnailRow = row;
                    }
                    string? url = null;
                    try
                    {
                        url = await _thumbnails.MakeAsync(path, row.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _thumbnailRow = null;
                            _thumbnailRowId = 0;
                        }
                        row.Dispose();
                    }
                    lock (_gate)
                    {
                        // The row may be gone, or the setting switched off, while the picture was made.
                        if (url is not null && !batch.IsCancellationRequested && _settings.ShowPreview && _items.FirstOrDefault(i => i.Id == id) is { } item)
                        {
                            item.Thumbnail = url;
                        }
                    }
                }
                finally
                {
                    _thumbnailTurn.Release();
                }
                Raise();
            }
        });
    }

    public bool OpenBrowserLinks
    {
        get { lock (_gate) { return _settings.OpenBrowserLinks; } }
    }

    /// <summary>True the first time this program file is asked about (then the person is told once that the copy registered itself).</summary>
    public bool NoticeRegistrationOnce(string exePath)
    {
        lock (_gate)
        {
            if (_settings.RegistrationNoticed.Contains(exePath, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
            var list = _settings.RegistrationNoticed.Count >= 8 ? _settings.RegistrationNoticed.Skip(1).ToList() : [.. _settings.RegistrationNoticed];
            list.Add(exePath);
            _settings = _settings with { RegistrationNoticed = list };
            _settings.Save(_paths.SettingsFile);
            return true;
        }
    }

    public void SetOpenBrowserLinks(bool on)
    {
        lock (_gate)
        {
            _settings = _settings with { OpenBrowserLinks = on };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    public bool CheckForUpdates
    {
        get { lock (_gate) { return _settings.CheckForUpdates; } }
    }

    private string? _newerVersion;

    /// <summary>The newer converter version to tell the person about, or null (none found, the check is off, or "Not now" was said to it).</summary>
    public string? UpdateAvailable
    {
        get { lock (_gate) { return _settings.CheckForUpdates && _newerVersion is { } v && v != _settings.DismissedUpdate ? v : null; } }
    }

    public void SetCheckForUpdates(bool on)
    {
        lock (_gate)
        {
            _settings = _settings with { CheckForUpdates = on };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    public void DismissUpdate()
    {
        lock (_gate)
        {
            if (_newerVersion is null)
            {
                return;
            }
            _settings = _settings with { DismissedUpdate = _newerVersion };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    /// <summary>Asks (once, in the background) whether a newer converter exists. Does nothing when the check is switched off.</summary>
    public async Task CheckForUpdateAsync(string currentVersion, HttpMessageHandler? handler = null, string? url = null, CancellationToken cancel = default)
    {
        if (!CheckForUpdates)
        {
            return;
        }
        var newer = await UpdateCheck.NewerAsync(currentVersion, handler, url, cancel).ConfigureAwait(false);
        lock (_gate)
        {
            _newerVersion = newer;
        }
        _log.Info(newer is null ? "update check no newer version" : "update check newer version found");
        Raise();
    }

    public void SetDeleteAfterUpload(bool on)
    {
        lock (_gate)
        {
            _settings = _settings with { DeleteAfterUpload = on };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    /// <summary>Remembers where the person last chose Slide Scans from (a folder that exists; anything else is ignored).</summary>
    public void SetLastSourceFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return;
        }
        lock (_gate)
        {
            if (_settings.LastSourceFolder == folder)
            {
                return;
            }
            _settings = _settings with { LastSourceFolder = folder };
            _settings.Save(_paths.SettingsFile);
        }
    }

    public PictureFormat PictureFormat
    {
        get { lock (_gate) { return _settings.PictureFormat; } }
    }

    public void SetPictureFormat(PictureFormat format)
    {
        lock (_gate)
        {
            _settings = _settings with { PictureFormat = format };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    public void SetQuality(Quality quality)
    {
        lock (_gate)
        {
            _settings = _settings with { Quality = quality };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    public void SetOutputFolder(string? folder)
    {
        lock (_gate)
        {
            _settings = _settings with { OutputFolder = string.IsNullOrWhiteSpace(folder) ? null : folder };
            _settings.Save(_paths.SettingsFile);
        }
        Raise();
    }

    /// <param name="targetKey">The case the new Slide Scans go to (the active one), or null for none.</param>
    public AddResult Add(IEnumerable<string> paths, string? targetKey = null)
    {
        var rejected = new List<string>();
        var added = 0;
        lock (_gate)
        {
            foreach (var path in paths)
            {
                var format = SlideFormats.FromPath(path);
                if (format == SlideFormat.Unknown)
                {
                    rejected.Add("Only .svs, .ndpi, .mrxs and .vsi files can be converted.");
                    continue;
                }
                if (!File.Exists(path))
                {
                    rejected.Add("A file was not found.");
                    continue;
                }
                if (_items.Any(i => string.Equals(i.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
                {
                    rejected.Add("A file is already in the list.");
                    continue;
                }
                _items.Add(new SlideItem
                {
                    Id = _nextId++,
                    SourcePath = path,
                    Format = format,
                    SourceBytes = new FileInfo(path).Length,
                    OutputName = NameRules.OriginalBaseName(path),
                    Source = SourceInspector.Inspect(format, path),
                    TargetKey = _settings.Result == ResultKind.Dicom ? null : targetKey,
                    CaseLetGo = _settings.Result == ResultKind.Dicom && targetKey is not null,
                });
                added++;
            }
        }
        Raise();
        MakeThumbnails();
        return new AddResult(added, rejected);
    }

    /// <summary>A converted file from an earlier run whose upload is still open: it comes back as a finished row, so its sending can be shown.</summary>
    public void AddFinished(string path, bool convertedHere = false, string? targetKey = null)
    {
        lock (_gate)
        {
            if (!File.Exists(path) || _items.Any(i => PathRules.Same(i.OutputPath, path)))
            {
                return;
            }
            var length = new FileInfo(path).Length;
            _items.Add(new SlideItem
            {
                Id = _nextId++,
                SourcePath = path,
                Format = SlideFormat.DziZip,
                SourceBytes = length,
                OutputName = NameRules.OriginalBaseName(path),
                Status = SlideStatus.Done,
                OutputPath = path,
                OutputBytes = length,
                // Only a file this run wrote is known to be what the converter left; one that comes back from an earlier run is not.
                OutputTicks = convertedHere ? SafeWriteTicks(path) : 0,
                Percent = 1,
                TargetKey = targetKey,
            });
        }
        Raise();
    }

    /// <summary>Sends this Slide Scan to another case (or none). The upload side is told separately; this only changes where the row points.</summary>
    public void SetTarget(int id, string? targetKey)
    {
        lock (_gate)
        {
            // A row that makes (or will make) DICOM files has no case: DICOM is never sent.
            if (_items.FirstOrDefault(i => i.Id == id) is { } item && !MakesDicomLocked(item))
            {
                item.TargetKey = targetKey;
            }
        }
        Raise();
    }

    private bool MakesDicomLocked(SlideItem item) => item.Status is SlideStatus.Converting or SlideStatus.Done ? item.Result == ResultKind.Dicom : _settings.Result == ResultKind.Dicom;

    /// <summary>True when this row makes DICOM files, or has made them: such a row is never sent anywhere.</summary>
    public bool MakesDicom(int id)
    {
        lock (_gate)
        {
            return _items.FirstOrDefault(i => i.Id == id) is { } item && MakesDicomLocked(item);
        }
    }

    public void SetName(int id, string name) => Edit(id, i => i.OutputName = name, onlyIdle: true);

    public void UseNeutralName(int id)
    {
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => i.Id == id) is { } item && (IsIdle(item) || item.Status == SlideStatus.Waiting))
            {
                item.OutputName = NameRules.NeutralSuggestion([.. _items.Where(o => o != item).Select(o => o.OutputName)]);
            }
        }
        Raise();
    }

    public void UseOriginalName(int id) => Edit(id, i => i.OutputName = NameRules.OriginalBaseName(i.SourcePath), onlyIdle: true);

    public void UseNeutralNames()
    {
        lock (_gate)
        {
            var taken = new List<string>(_items.Where(i => !IsIdle(i)).Select(i => i.OutputName));
            foreach (var item in _items.Where(IsIdle))
            {
                item.OutputName = NameRules.NeutralSuggestion(taken);
                taken.Add(item.OutputName);
            }
        }
        Raise();
    }

    public void UseOriginalNames()
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(IsIdle))
            {
                item.OutputName = NameRules.OriginalBaseName(item.SourcePath);
            }
        }
        Raise();
    }

    public void Remove(int id)
    {
        lock (_gate)
        {
            if (_items.Any(i => i.Id == id && i.Status != SlideStatus.Converting))
            {
                ForgetThumbnailOf(id);
            }
            _items.RemoveAll(i => i.Id == id && i.Status != SlideStatus.Converting);
        }
        Raise();
    }

    /// <param name="mayClear">Decides for a row that is done or stopped whether it may go; null: all of them.</param>
    public void ClearFinished(Func<SlideItem, bool>? mayClear = null)
    {
        lock (_gate)
        {
            foreach (var gone in _items.Where(i => i.Status is SlideStatus.Done or SlideStatus.Cancelled && (mayClear?.Invoke(i) ?? true)))
            {
                ForgetThumbnailOf(gone.Id);
            }
            _items.RemoveAll(i => i.Status is SlideStatus.Done or SlideStatus.Cancelled && (mayClear?.Invoke(i) ?? true));
        }
        Raise();
    }

    /// <summary>Queues every Slide Scan that is ready (and failed or stopped ones) and starts the worker.</summary>
    public void ConvertAll()
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(i => i.Status is SlideStatus.Ready or SlideStatus.Failed or SlideStatus.Cancelled))
            {
                Queue(item);
            }
        }
        Raise();
        StartWorker();
    }

    public void Retry(int id)
    {
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => i.Id == id) is { Status: SlideStatus.Failed or SlideStatus.Cancelled } item)
            {
                Queue(item);
            }
        }
        Raise();
        StartWorker();
    }

    /// <summary>Stops one slide: the running one is cancelled (its process tree is killed), a waiting one goes back to "ready".</summary>
    public void Cancel(int id)
    {
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => i.Id == id) is not { } item)
            {
                return;
            }
            if (item.Status == SlideStatus.Converting)
            {
                item.Cancel?.Cancel();
            }
            else if (item.Status == SlideStatus.Waiting)
            {
                item.Status = SlideStatus.Ready;
            }
        }
        Raise();
    }

    public void CancelAll()
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(i => i.Status == SlideStatus.Waiting))
            {
                item.Status = SlideStatus.Ready;
            }
            _items.FirstOrDefault(i => i.Status == SlideStatus.Converting)?.Cancel?.Cancel();
        }
        Raise();
    }

    public bool IsBusy
    {
        get { lock (_gate) { return _items.Any(i => i.Status is SlideStatus.Waiting or SlideStatus.Converting); } }
    }

    /// <summary>What the person should know about the quality of a finished Slide Scan, in plain words; null when there is nothing to say.</summary>
    internal static string? QualityNote(ConversionResult result)
    {
        var notes = new List<string>();
        if (result.SourceQualityUnknown)
        {
            notes.Add($"The quality of the scanner file could not be read, so a middle quality ({result.Quality}) was used.");
        }
        if (result.OverUploadLimit)
        {
            notes.Add("The result is bigger than 4 GB, which iPath does not take. Convert it again with Smaller, or ask for a smaller area of the slide.");
        }
        else if (result.BiggerThanSource)
        {
            notes.Add($"The result is still bigger than the scanner file after the quality was lowered twice (to {result.Quality}).");
        }
        else if (result.Lowered)
        {
            notes.Add($"The quality was lowered to {result.Quality} so that the result is not bigger than the scanner file.");
        }
        return notes.Count == 0 ? null : string.Join(' ', notes);
    }

    public IReadOnlyList<SlideItem> Snapshot()
    {
        lock (_gate)
        {
            return [.. _items.Select(Copy)];
        }
    }

    /// <summary>Waits until the worker has nothing left to do (tests, shutdown).</summary>
    public async Task WaitIdleAsync(CancellationToken cancel)
    {
        while (IsBusy)
        {
            await Task.Delay(20, cancel).ConfigureAwait(false);
        }
    }

    private static bool IsIdle(SlideItem i) => i.Status is SlideStatus.Ready or SlideStatus.Failed or SlideStatus.Cancelled;

    private static SlideItem Copy(SlideItem i) => new()
    {
        Id = i.Id, SourcePath = i.SourcePath, Format = i.Format, SourceBytes = i.SourceBytes, SourceTotalBytes = i.SourceTotalBytes, OutputName = i.OutputName,
        Status = i.Status, Step = i.Step, Steps = i.Steps, StepName = i.StepName, Percent = i.Percent, Error = i.Error,
        Detail = i.Detail, OutputPath = i.OutputPath, OutputBytes = i.OutputBytes, OutputTicks = i.OutputTicks, Elapsed = i.Elapsed, Thumbnail = i.Thumbnail, Note = i.Note, WebpQuality = i.WebpQuality, ResultFormat = i.ResultFormat, Source = i.Source, QualityNote = i.QualityNote, TargetKey = i.TargetKey, Result = i.Result, CaseLetGo = i.CaseLetGo,
    };

    private void Edit(int id, Action<SlideItem> change, bool onlyIdle)
    {
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => i.Id == id) is { } item && (!onlyIdle || IsIdle(item) || item.Status == SlideStatus.Waiting))
            {
                change(item);
            }
        }
        Raise();
    }

    private void Queue(SlideItem item)
    {
        item.Status = SlideStatus.Waiting;
        item.Error = ErrorKind.None;
        item.Detail = "";
        item.Note = null;
        item.Percent = null;
        item.Step = 0;
    }

    private void StartWorker()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }
            _running = true;
        }
        _ = Task.Run(WorkAsync);
    }

    private async Task WorkAsync()
    {
        try
        {
            while (true)
            {
                SlideItem? item;
                ConversionRequest request;
                CancellationTokenSource cts;
                lock (_gate)
                {
                    item = _items.FirstOrDefault(i => i.Status == SlideStatus.Waiting);
                    if (item is null)
                    {
                        _running = false;
                        return;
                    }
                    var baseName = NameRules.Clean(item.OutputName);
                    if (baseName.Length == 0)
                    {
                        item.Status = SlideStatus.Failed;
                        item.Error = ErrorKind.CouldNotWrite;
                        item.Detail = "";
                        item.Note = "Type a file name for this Slide Scan, then try again.";
                        continue;
                    }
                    var folder = _settings.OutputFolder ?? Path.GetDirectoryName(item.SourcePath)!;
                    var taken = _items.Where(o => o != item && o.OutputPath is not null && o.Status is SlideStatus.Converting or SlideStatus.Done)
                        .Select(o => o.OutputPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var kind = _settings.Result;
                    var output = kind == ResultKind.Dicom ? NameRules.UniqueDicomFolder(folder, baseName, taken.Contains) : NameRules.UniquePath(folder, baseName, taken.Contains);
                    item.OutputPath = output;
                    item.Result = kind;
                    if (kind == ResultKind.Dicom)
                    {
                        // DICOM files stay on this PC: the row has no case to send to (a case that was set before the switch is let go, and the row says so).
                        item.CaseLetGo |= item.TargetKey is not null;
                        item.TargetKey = null;
                    }
                    item.Status = SlideStatus.Converting;
                    item.Cancel = cts = new CancellationTokenSource();
                    // The name goes into a DICOM file only when the person changed it: the scanner file's own name can identify a patient.
                    var chosen = !string.Equals(baseName, NameRules.Clean(NameRules.OriginalBaseName(item.SourcePath)), StringComparison.OrdinalIgnoreCase);
                    request = new ConversionRequest(item.SourcePath, output, _settings.Quality, _settings.PictureFormat, kind, chosen ? baseName : null);
                }
                Raise();
                var result = await _pipeline.RunAsync(request, new Progress<StepInfo>(s => OnStep(item, s)), cts.Token).ConfigureAwait(false);
                var sourceTotal = result.Outcome == Outcome.Done ? ScannerBytes(item) : 0;
                lock (_gate)
                {
                    item.Cancel = null;
                    item.Elapsed = result.Elapsed;
                    switch (result.Outcome)
                    {
                        case Outcome.Done:
                            item.Status = SlideStatus.Done;
                            item.OutputBytes = result.OutputBytes;
                            item.SourceTotalBytes = sourceTotal;
                            item.WebpQuality = result.Quality;
                            item.ResultFormat = result.TileFormat;
                            item.QualityNote = QualityNote(result);
                            item.OutputTicks = SafeWriteTicks(item.OutputPath);
                            item.Percent = 1;
                            break;
                        case Outcome.Cancelled:
                            item.Status = SlideStatus.Cancelled;
                            item.OutputPath = null;
                            item.Error = ErrorKind.Cancelled;
                            break;
                        default:
                            item.Status = SlideStatus.Failed;
                            item.OutputPath = null;
                            item.Error = result.Error;
                            item.Detail = result.Detail;
                            break;
                    }
                }
                Raise();
            }
        }
        catch (Exception e)
        {
            // The worker must never die silently with slides left "waiting": mark them and say so in the log (class only).
            _log.Error($"worker stopped kind={e.GetType().Name}");
            lock (_gate)
            {
                foreach (var i in _items.Where(i => i.Status is SlideStatus.Waiting or SlideStatus.Converting))
                {
                    i.Status = SlideStatus.Failed;
                    i.Error = ErrorKind.EngineFailed;
                }
                _running = false;
            }
            Raise();
        }
    }

    private static long SafeWriteTicks(string? path)
    {
        try
        {
            return path is null ? 0 : File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private void OnStep(SlideItem item, StepInfo step)
    {
        lock (_gate)
        {
            item.Step = step.Step;
            item.Steps = step.Steps;
            item.StepName = step.Name;
            item.Percent = step.Percent;
        }
        Raise();
    }

    private void Raise() => Changed?.Invoke();

    /// <summary>The size of the scanner file with its folder; the size of the file alone when the folder cannot be read.</summary>
    private static long ScannerBytes(SlideItem item)
    {
        try
        {
            return SourceInspector.TotalBytes(item.Format, item.SourcePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return item.SourceBytes;
        }
    }

    /// <summary>
    /// "1.86 GB → 1.27 GB (68 %)": the scanner file, the result, and the result as a share of the scanner file. A result that is
    /// bigger says "+12 %" (more than the scanner file). Null when the size of the scanner file is not known.
    /// </summary>
    public static string? SizeLine(long scanner, long result)
    {
        if (scanner <= 0 || result < 0)
        {
            return null;
        }
        var share = result <= scanner
            ? $"{Math.Round(100.0 * result / scanner, MidpointRounding.AwayFromZero):0} %"
            : $"+{Math.Max(1, Math.Round(100.0 * (result - scanner) / scanner, MidpointRounding.AwayFromZero)):0} %";
        return string.Create(CultureInfo.InvariantCulture, $"{FormatBytes(scanner)} → {FormatBytes(result)} ({share})");
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, bytes / 1024)} KB"),
        < 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1073741824.0:0.##} GB"),
    };
}
