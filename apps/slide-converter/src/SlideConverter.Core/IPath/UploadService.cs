using System.Diagnostics;
using System.Security.Cryptography;

namespace SlideConverter;

public enum SendState
{
    Waiting,
    Preparing,
    Sending,
    Interrupted,
    Finishing,
    Done,
    NotSent,
    Stopped,
}

public enum LinkState
{
    /// <summary>No link: nothing is sent.</summary>
    None,
    Checking,
    Ready,
    /// <summary>iPath refused the link (ended, revoked, case gone): open uploads of that case wait for a new link.</summary>
    Ended,
}

public sealed class UploadItem
{
    public required string Path { get; init; }
    public required string FileName { get; init; }
    public long Size { get; set; }
    public SendState State { get; set; } = SendState.Waiting;
    /// <summary>The case this file goes to (host + case id, <see cref="TargetKeys"/>).</summary>
    public string? TargetKey { get; set; }
    /// <summary>0 to 1 of the current step (hashing, then sending).</summary>
    public double? Percent { get; set; }
    public int Piece { get; set; }
    public int Pieces { get; set; }
    public double? BytesPerSecond { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
    public UploadError Error { get; set; }
    public string Detail { get; set; } = "";
    public Guid? FileId { get; set; }
    /// <summary>The converted file was removed from this PC after iPath had it (the setting "delete after upload").</summary>
    public bool LocalDeleted { get; set; }
    /// <summary>iPath holds (or may hold) a half upload of this file: moving it to another case has to drop that one first.</summary>
    public bool HasSession { get; set; }
    /// <summary>What the converter wrote (size and write time of the output file); null for a file that came back from an earlier run.</summary>
    public long? ExpectedBytes { get; init; }
    public long? ExpectedTicks { get; init; }
    internal CancellationTokenSource? Cancel { get; set; }
    internal CancellationTokenSource? Wake { get; set; }
    internal bool CancelRequested { get; set; }
    /// <summary>The user gave up this file: no new link or "resume" brings it back by itself.</summary>
    internal bool Cancelled { get; set; }
    /// <summary>Set while a running upload is being stopped to move the file to another case.</summary>
    internal string? MoveTo { get; set; }
    /// <summary>How many times in a row iPath could not be reached for this file (the wait before the next try grows).</summary>
    internal int Failures { get; set; }
}

public sealed record LinkCheck(bool Ok, UploadError Error, string Title, string Action);

/// <summary>The active case (the one new Slide Scans use) as the older single-link code saw it; tests and small callers use it.</summary>
public sealed record LinkInfo(LinkState State, string? Host, SelfInfo? Self, LimitsInfo? Limits, int ForeignOpen, string StoreKind, string? CaseUrl);

/// <summary>One case the converter can send to (a "box" in the window). Title and group are in memory only.</summary>
public sealed record TargetInfo(string Key, string Host, SelfInfo Self, LinkState State, bool Paused, bool SlideUploadOff, bool Active, LimitsInfo? Limits, string CaseUrl, int Sent, int Pending, bool HasOpenUploads);

public enum MoveResult
{
    Moved,
    /// <summary>iPath holds a half upload of the file for the old case; the person must agree to drop it.</summary>
    NeedsConfirm,
    /// <summary>The file is stored or being finished, or the case is not known: nothing changed.</summary>
    Refused,
}

public sealed class UploadOptions
{
    /// <summary>Plain http for the own computer only (tests, development).</summary>
    public bool AllowLoopbackHttp { get; init; }
    public string AppVersion { get; init; } = "0";
    /// <summary>The wait before the n-th retry after a failure (0, 1, 2, ...): 30 s, then a minute.</summary>
    public Func<int, TimeSpan> RetryDelay { get; init; } = n => n == 0 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(1);
    /// <summary>The wait while iPath says "complete is still running".</summary>
    public TimeSpan BusyPoll { get; init; } = TimeSpan.FromSeconds(5);
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public Func<UploadLink, IPathClient>? ClientFactory { get; init; }
    /// <summary>The chunk size iPath may name: the server allows 1 to 64 MiB. (Tests use tiny pieces.)</summary>
    public long MinChunkBytes { get; init; } = 1L << 20;
    public long MaxChunkBytes { get; init; } = 64L << 20;
    /// <summary>Tests only: awaited at named points ("picked": the worker has taken a file and is about to start it; "released": a stopped upload has let go and is about to be moved), to make a race window deterministic.</summary>
    public Func<string, Task>? TestPause { get; init; }
}

/// <summary>
/// Sends converted files to the cases of upload links, one file at a time across all cases, in the pieces iPath asks for, and
/// checks each file against its SHA-256 (plan 5, briefs CONV3 and CONV4). It lives next to the conversion queue and never holds it
/// back. All state lives here; the page only draws it. Each case with a link is a <see cref="Box"/>; a Slide Scan is bound to
/// one box (its case) when it is added.
/// </summary>
public sealed class UploadService : IDisposable
{
    /// <summary>One case: its link, the answer of "self" and "limits", and whether sending to it is paused or refused.</summary>
    private sealed class Box
    {
        public required string Key { get; init; }
        public required UploadLink Link { get; set; }
        public IPathClient? Client { get; set; }
        public required SelfInfo Self { get; set; }
        public LimitsInfo? Limits { get; set; }
        public LinkState State { get; set; } = LinkState.Ready;
        public bool Paused { get; set; }
        /// <summary>iPath said slide upload is not switched on: nothing is sent to this case until the user tries again.</summary>
        public bool Held { get; set; }
        /// <summary>Cancelled when the box goes (forgotten) so that a running upload of it stops.</summary>
        public CancellationTokenSource Cts { get; set; } = new();
    }

    private readonly object _gate = new();
    /// <summary>One writer of the link store at a time, so a late writer never puts an older list over a newer one. Never taken while <c>_gate</c> is held.</summary>
    private readonly object _saveGate = new();
    private readonly List<UploadItem> _items = [];
    private readonly List<Box> _boxes = [];
    private readonly ConverterService _converter;
    private readonly UploadRecords _records;
    private readonly ILinkStore _store;
    private readonly AppLog _log;
    private readonly UploadOptions _options;
    private string? _activeKey;
    private int _checks;
    private bool _running;
    private bool _disposed;
    /// <summary>Cases the user forgot in this run: the restore of the stored links must never bring them back.</summary>
    private readonly HashSet<string> _forgotten = [];
    /// <summary>Stored links the restore has not decided yet (kept in the store meanwhile, so a restart during a bad network loses none).</summary>
    private readonly List<StoredLink> _restoring = [];

    public UploadService(ConverterService converter, AppPaths paths, ILinkStore store, AppLog log, UploadOptions? options = null)
    {
        _converter = converter;
        _records = new UploadRecords(paths.UploadsFile);
        _store = store;
        _log = log;
        _options = options ?? new UploadOptions();
        _converter.Changed += Sync;
    }

    public event Action? Changed;

    public bool IsBusy
    {
        get { lock (_gate) { return _items.Any(i => i.State is SendState.Waiting or SendState.Preparing or SendState.Sending or SendState.Interrupted or SendState.Finishing); } }
    }

    /// <summary>The case new Slide Scans use, or null.</summary>
    public string? ActiveKey
    {
        get { lock (_gate) { return _activeKey; } }
    }

    /// <summary>A link that is being checked right now (for "Checking..." in the window).</summary>
    public bool IsChecking
    {
        get { lock (_gate) { return _checks > 0; } }
    }

    public string StoreKind => _store.Kind;

    /// <summary>The cases, in the order their links were added.</summary>
    public IReadOnlyList<TargetInfo> Targets()
    {
        var expired = false;
        List<TargetInfo> list;
        lock (_gate)
        {
            // A link whose 24 hours are over and that has nothing open goes by itself.
            foreach (var box in _boxes.Where(b => b.Self.ExpiresOn <= _options.Now() && !HasOpen(b.Key)).ToList())
            {
                RemoveBox(box);
                expired = true;
            }
            list = [.. _boxes.Select(b => new TargetInfo(
                b.Key, b.Link.Host, b.Self, b.State, b.Paused, b.Held, b.Key == _activeKey, b.Limits,
                $"{b.Link.BaseAddress}cases/{b.Self.CaseId:D}",
                _items.Count(i => i.TargetKey == b.Key && i.State == SendState.Done),
                _items.Count(i => i.TargetKey == b.Key && i.State != SendState.Done),
                HasOpen(b.Key)))];
        }
        if (expired)
        {
            SaveLinks();
        }
        return list;
    }

    /// <summary>The active case in the form the older single-link code used (tests, small callers).</summary>
    public LinkInfo Info()
    {
        lock (_gate)
        {
            var box = Find(_activeKey);
            var foreign = ForeignOpenCount();
            if (box is null)
            {
                return new LinkInfo(_checks > 0 ? LinkState.Checking : LinkState.None, null, null, null, foreign, _store.Kind, null);
            }
            return new LinkInfo(box.State, box.Link.Host, box.Self, box.Limits, foreign, _store.Kind, $"{box.Link.BaseAddress}cases/{box.Self.CaseId:D}");
        }
    }

    /// <summary>Open uploads (records) of cases that have no box: they continue when the link of that case is pasted again.</summary>
    public int ForeignOpen
    {
        get { lock (_gate) { return ForeignOpenCount(); } }
    }

    public IReadOnlyList<UploadItem> Snapshot()
    {
        lock (_gate)
        {
            return [.. _items.Select(Copy)];
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _converter.Changed -= Sync;
        lock (_gate)
        {
            foreach (var box in _boxes)
            {
                box.Cts.Cancel();
                box.Client?.Dispose();
            }
        }
    }

    /// <summary>Does the converter already hold this very link (same text)? Then the clipboard offer is not made again.</summary>
    public bool IsLinkInUse(string linkText)
    {
        lock (_gate)
        {
            return _boxes.Any(b => b.Link.Text == linkText);
        }
    }

    private Box? Find(string? key) => key is null ? null : _boxes.FirstOrDefault(b => b.Key == key);

    /// <summary>A case that takes new files now: link accepted, not paused, slide upload not refused.</summary>
    private static bool Usable(Box? box) => box is { State: LinkState.Ready, Paused: false, Held: false, Client: not null };

    private int ForeignOpenCount() => _records.All().Count(r => r.FileId is null && Find(TargetKeys.Of(r.Host, r.CaseId)) is null);

    /// <summary>Is something of this case open: a half upload on record, or a file in the queue?</summary>
    private bool HasOpen(string key) =>
        _records.All().Any(r => r.FileId is null && TargetKeys.Of(r.Host, r.CaseId) == key)
        || _items.Any(i => i.TargetKey == key && i.State is SendState.Waiting or SendState.Preparing or SendState.Sending or SendState.Interrupted or SendState.Finishing);

    // ------------------------------------------------------------------ the links

    /// <summary>
    /// Reads and checks a pasted link: the case it belongs to and the limits. The case becomes a box and the active one: Slide Scans
    /// added from now on go there. The same case again replaces the ticket of its box and nothing else. Nothing is stored until a
    /// file is really on its way or the case is the active one.
    /// </summary>
    public Task<LinkCheck> UseLinkAsync(string? text, CancellationToken cancel = default) =>
        CheckAsync(text, restore: false, makeActive: true, cancel);

    /// <summary>Is a case of this server in the list, or an upload of it open? Then a link to it is read at once; any other server is asked about first.</summary>
    public bool IsKnownHost(string host)
    {
        lock (_gate)
        {
            return _boxes.Any(b => string.Equals(b.Link.Host, host, StringComparison.Ordinal))
                || _records.All().Any(r => string.Equals(r.Host, host, StringComparison.Ordinal));
        }
    }

    /// <summary>What a link says about its case, read without taking the case into use (the confirm step of a link from the browser).</summary>
    public sealed record LinkPeek(LinkCheck Check, string Host, string? Title, string? Group, string? OwnerName, bool NewServer);

    /// <summary>
    /// The same checks as <see cref="UseLinkAsync"/> (reading, the call for the case's data), but the case does not become a box and the
    /// active case does not change: the person confirms first. <c>NewServer</c> is true when no case of that server is in the list or open.
    /// </summary>
    public async Task<LinkPeek> PeekLinkAsync(string? text, CancellationToken cancel = default)
    {
        var parsed = UploadLinkParser.TryParse(text, _options.AllowLoopbackHttp, out var link);
        if (parsed != LinkParse.Ok || link is null)
        {
            return new LinkPeek(Refusal(parsed), "", null, null, null, false);
        }
        var client = _options.ClientFactory?.Invoke(link) ?? new IPathClient(link, _options.AppVersion);
        try
        {
            var self = Clean(await client.GetSelfAsync(cancel).ConfigureAwait(false));
            var known = IsKnownHost(link.Host);
            return new LinkPeek(new LinkCheck(true, UploadError.None, "", ""), link.Host, self.CaseTitle, self.GroupName, self.OwnerName, !known);
        }
        catch (IPathException e)
        {
            _log.Info($"upload link not accepted code={e.Code} status={e.Status}");
            var p = UploadWords.Classify(e);
            return new LinkPeek(new LinkCheck(false, p.Kind, p.Title, p.Action), link.Host, null, null, null, false);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static LinkCheck Refusal(LinkParse parsed) => parsed == LinkParse.UnusualCharacters
        ? new LinkCheck(false, UploadError.None, "The address of this link has unusual characters.", "A link from iPath has only plain letters, digits and dots in its address. Do not use it. Copy the link again from the case page.")
        : new LinkCheck(false, UploadError.None, "This is not an iPath upload link.", "It should look like https://…/upload#…. Copy it again from the case page.");

    private async Task<LinkCheck> CheckAsync(string? text, bool restore, bool makeActive, CancellationToken cancel)
    {
        var parsed = UploadLinkParser.TryParse(text, _options.AllowLoopbackHttp, out var link);
        if (parsed == LinkParse.UnusualCharacters)
        {
            return new LinkCheck(false, UploadError.None, "The address of this link has unusual characters.", "A link from iPath has only plain letters, digits and dots in its address. Do not use it. Copy the link again from the case page.");
        }
        if (parsed != LinkParse.Ok || link is null)
        {
            return new LinkCheck(false, UploadError.None, "This is not an iPath upload link.", "It should look like https://…/upload#…. Copy it again from the case page.");
        }
        lock (_gate)
        {
            _checks++;
        }
        Raise();
        var client = _options.ClientFactory?.Invoke(link) ?? new IPathClient(link, _options.AppVersion);
        try
        {
            var self = Clean(await client.GetSelfAsync(cancel).ConfigureAwait(false));
            var limits = await client.GetLimitsAsync(cancel).ConfigureAwait(false);
            if (!Accept(link, client, self, limits, restore, makeActive))
            {
                client.Dispose();
                return new LinkCheck(false, UploadError.None, "", "");
            }
            _log.Info("upload link accepted");
            return new LinkCheck(true, UploadError.None, "", "");
        }
        catch (IPathException e)
        {
            client.Dispose();
            _log.Info($"upload link not accepted code={e.Code} status={e.Status}");
            var p = UploadWords.Classify(e);
            return new LinkCheck(false, p.Kind, p.Title, p.Action);
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _checks--;
            }
            Raise();
        }
    }

    /// <summary>
    /// What the server tells about a case is shown to the person, so it is bounded and made plain: control and direction-changing
    /// characters go (a right-to-left override could turn a title around), and the text is cut (title 200, group and owner 100, reference 16).
    /// </summary>
    internal static SelfInfo Clean(SelfInfo self) => self with
    {
        OwnerName = Plain(self.OwnerName, 100) ?? "",
        CaseTitle = Plain(self.CaseTitle, 200),
        GroupName = Plain(self.GroupName, 100),
        CaseRef = Plain(self.CaseRef, 16),
    };

    private static string? Plain(string? text, int max)
    {
        if (text is null)
        {
            return null;
        }
        var kept = new string([.. text.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator))]).Trim();
        return kept.Length > max ? kept[..max] : kept;
    }

    /// <summary>An open upload belongs to the server and the case it was started on, nothing else (a record names both).</summary>
    private bool Belongs(UploadRecord record, string host, Guid caseId) =>
        string.Equals(record.Host, host, StringComparison.Ordinal) && record.CaseId == caseId;

    /// <summary>Can this file be sent again with the (new) link of its case? Not one the user gave up, not one that is stored.</summary>
    private bool Revivable(UploadItem item, Box box)
    {
        if (item.TargetKey != box.Key || item.Cancelled || item.State is not (SendState.Stopped or SendState.NotSent)
            || item.Error is not (UploadError.LinkRefused or UploadError.None or UploadError.SlideUploadOff))
        {
            return false;
        }
        var record = _records.Find(item.Path);
        return record is null || Belongs(record, box.Link.Host, box.Self.CaseId);
    }

    private bool Accept(UploadLink link, IPathClient client, SelfInfo self, LimitsInfo limits, bool restore, bool makeActive)
    {
        var key = TargetKeys.Of(link.Host, self.CaseId);
        lock (_gate)
        {
            var box = Find(key);
            // The restore of a stored link never replaces a link the user has pasted since, and never brings back a case the user forgot.
            if (restore && (_forgotten.Contains(key) || box is { State: LinkState.Ready }))
            {
                return false;
            }
            if (box is null)
            {
                box = new Box { Key = key, Link = link, Client = client, Self = self, Limits = limits };
                _boxes.Add(box);
            }
            else
            {
                // Same case again: only the ticket changes (a paused case stays paused). A file that is running keeps its old client (the old ticket still works until it ends).
                if (!_items.Any(i => i.TargetKey == key && i.State is SendState.Preparing or SendState.Sending or SendState.Finishing))
                {
                    box.Client?.Dispose();
                }
                box.Client = client;
                box.Link = link;
                box.Self = self;
                box.Limits = limits;
                box.State = LinkState.Ready;
                box.Held = false;
            }
            _restoring.RemoveAll(r => r.Link == link.Text);
            if (makeActive && !restore)
            {
                _activeKey = key;
            }
            // Open uploads of another server or another case are not continued by this link (the person decides).
            if (!box.Paused)
            {
                foreach (var item in _items.Where(i => Revivable(i, box)))
                {
                    item.State = SendState.Waiting;
                    item.Error = UploadError.None;
                    item.Detail = "";
                }
            }
        }
        SaveLinks();
        Raise();
        Sync();
        StartWorker();
        return true;
    }

    /// <summary>Use this case for the Slide Scans added from now on.</summary>
    public void UseForNew(string key)
    {
        lock (_gate)
        {
            if (Find(key) is null)
            {
                return;
            }
            _activeKey = key;
        }
        SaveLinks();
        Raise();
    }

    /// <summary>Stops sending to this case (conversion goes on). Slide Scans of it wait; the running one is stopped and continues later from the last sent piece.</summary>
    public void Pause(string key)
    {
        lock (_gate)
        {
            if (Find(key) is not { } box)
            {
                return;
            }
            box.Paused = true;
            foreach (var item in _items.Where(i => i.TargetKey == key))
            {
                if (item.State is SendState.Waiting or SendState.Interrupted)
                {
                    item.State = SendState.Stopped;
                    item.RetryAt = null;
                    item.Wake?.Cancel();
                }
                else if (item.State is SendState.Preparing or SendState.Sending or SendState.Finishing)
                {
                    // The worker lets go and marks the file stopped; it continues from the last sent piece after "Resume".
                    item.Cancel?.Cancel();
                }
            }
        }
        Raise();
    }

    public void Resume(string key)
    {
        lock (_gate)
        {
            if (Find(key) is not { } box)
            {
                return;
            }
            box.Paused = false;
            foreach (var item in _items.Where(i => Revivable(i, box)))
            {
                item.State = SendState.Waiting;
                item.Error = UploadError.None;
                item.Detail = "";
            }
        }
        Raise();
        StartWorker();
    }

    /// <summary>Forget this case: stop sending to it, remove its link from this PC. Open uploads stay on record, so a new link of the same case continues them.</summary>
    public void Forget(string key)
    {
        lock (_gate)
        {
            _forgotten.Add(key);
            if (Find(key) is { } box)
            {
                foreach (var item in _items.Where(i => i.TargetKey == key && i.State is SendState.Waiting or SendState.Interrupted or SendState.Preparing or SendState.Sending or SendState.Finishing))
                {
                    item.State = SendState.Stopped;
                }
                RemoveBox(box);
            }
        }
        SaveLinks();
        Raise();
    }

    private void RemoveBox(Box box)
    {
        box.Cts.Cancel();
        box.Client?.Dispose();
        box.Client = null;
        _boxes.Remove(box);
        if (_activeKey == box.Key)
        {
            _activeKey = null;
        }
    }

    /// <summary>The records of cases that have no box: forget them (iPath removes the half uploads by itself after 48 hours).</summary>
    public void ForgetForeignOpenUploads()
    {
        lock (_gate)
        {
            foreach (var record in _records.All().Where(r => r.FileId is null && Find(TargetKeys.Of(r.Host, r.CaseId)) is null))
            {
                _records.Remove(record.Path);
                _items.RemoveAll(i => PathRules.Same(i.Path, record.Path));
            }
        }
        Raise();
    }

    /// <summary>
    /// At the start of the program: open uploads of the last run come back (each with the case it was started for), and the stored
    /// links are checked again, one box for each (in the background, with retries while the network is down).
    /// </summary>
    public async Task RestoreAsync(Action<string, string?> addFinishedFile, CancellationToken cancel = default)
    {
        _records.Prune(File.Exists);
        foreach (var record in _records.All().Where(r => r.FileId is not null))
        {
            _records.Remove(record.Path);
        }
        var open = _records.All();
        lock (_gate)
        {
            foreach (var record in open)
            {
                // An upload that was kept after a refusal (quota, too many files) comes back as "not sent" with its reason; it is not retried by itself.
                _items.Add(new UploadItem
                {
                    Path = record.Path,
                    FileName = System.IO.Path.GetFileName(record.Path),
                    Size = record.Size,
                    State = record.Error == UploadError.None ? SendState.Stopped : SendState.NotSent,
                    Error = record.Error,
                    TargetKey = TargetKeys.Of(record.Host, record.CaseId),
                    HasSession = true,
                    // The record proves what the converter wrote when it started this upload: the file is still that file while size and time are the same.
                    ExpectedBytes = record.Size,
                    ExpectedTicks = record.ModifiedTicks,
                });
            }
        }
        foreach (var record in open)
        {
            addFinishedFile(record.Path, TargetKeys.Of(record.Host, record.CaseId));
        }
        Raise();
        // No case is active after a start: the person always chooses the remote case again (until then Slide Scans stay in the local
        // folder). Only the links of cases with an open upload come back, to continue that upload; none of them becomes the active one.
        var (stored, _) = StoredLinks.Parse(_store.Load());
        var links = stored
            .Where(l => UploadLinkParser.Parse(l.Link, _options.AllowLoopbackHttp) is not null)
            .Where(l => l.Key is null ? open.Count > 0 : HasOpen(l.Key))
            .ToList();
        if (links.Count == 0)
        {
            SaveLinks();
            return;
        }
        lock (_gate)
        {
            _restoring.AddRange(links);
        }
        await Task.WhenAll(links.Select(l => RestoreOneAsync(l, cancel))).ConfigureAwait(false);
        SaveLinks();
    }

    private async Task RestoreOneAsync(StoredLink stored, CancellationToken cancel)
    {
        for (var attempt = 0; !cancel.IsCancellationRequested && !_disposed; attempt++)
        {
            lock (_gate)
            {
                // The person pasted the link of this case (or forgot it) while the restore was waiting for the network: nothing left to restore.
                if (stored.Key is not null && (_forgotten.Contains(stored.Key) || Find(stored.Key) is { State: LinkState.Ready }))
                {
                    _restoring.RemoveAll(r => r.Link == stored.Link);
                    return;
                }
            }
            LinkCheck result;
            try
            {
                result = await CheckAsync(stored.Link, restore: true, makeActive: false, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (result.Ok || result.Error == UploadError.None)
            {
                return;
            }
            if (result.Error == UploadError.LinkRefused)
            {
                // A link that ended is of no use any more: its entry goes (the open uploads stay on record, a new link of that case continues them).
                lock (_gate)
                {
                    _restoring.RemoveAll(r => r.Link == stored.Link);
                }
                SaveLinks();
                return;
            }
            try
            {
                await Task.Delay(_options.RetryDelay(attempt), cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // ------------------------------------------------------------------ the queue

    /// <summary>Queues every converted file that is not in the queue yet and brings back stopped ones whose case takes files.</summary>
    public void SendNow()
    {
        lock (_gate)
        {
            foreach (var box in _boxes)
            {
                box.Held = false;
            }
        }
        Sync(force: true);
    }

    /// <summary>Stops all sending (closing the window). Nothing is paused: "Send now" or a new link brings it back.</summary>
    public void StopSending()
    {
        lock (_gate)
        {
            foreach (var item in _items.Where(i => i.State is SendState.Waiting or SendState.Interrupted))
            {
                item.State = SendState.Stopped;
                item.Wake?.Cancel();
            }
            foreach (var item in _items.Where(i => i.State is SendState.Preparing or SendState.Sending or SendState.Finishing))
            {
                item.Cancel?.Cancel();
            }
        }
        Raise();
    }

    /// <summary>"Try now": wakes a waiting retry, restarts a stopped or refused file.</summary>
    public void Retry(string path)
    {
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => PathRules.Same(i.Path, path)) is not { } item || item.Error == UploadError.StoredDifferent)
            {
                return;
            }
            var box = Find(item.TargetKey);
            if (box is not null)
            {
                box.Held = false;
            }
            if (item.State == SendState.Interrupted && box is { Paused: false })
            {
                item.Wake?.Cancel();
                item.Wake = null;
                item.RetryAt = null;
                item.State = SendState.Waiting;
            }
            else if (item.State is SendState.NotSent or SendState.Stopped && box is { State: LinkState.Ready, Paused: false })
            {
                item.State = SendState.Waiting;
                item.Error = UploadError.None;
                item.Detail = "";
                item.Cancelled = false;
            }
        }
        Raise();
        StartWorker();
    }

    /// <summary>Gives up one file: the running upload is stopped and iPath is told to drop the half upload.</summary>
    public void CancelUpload(string path)
    {
        UploadRecord? record;
        IPathClient? client;
        lock (_gate)
        {
            if (_items.FirstOrDefault(i => PathRules.Same(i.Path, path)) is not { } item || item.State == SendState.Done)
            {
                return;
            }
            item.CancelRequested = true;
            item.Cancelled = true;
            item.MoveTo = null;
            item.Cancel?.Cancel();
            item.Wake?.Cancel();
            if (item.State is SendState.Waiting or SendState.Interrupted or SendState.NotSent or SendState.Stopped)
            {
                item.State = SendState.Stopped;
            }
            record = _records.Find(path);
            client = Find(item.TargetKey)?.Client;
        }
        if (record is not null && record.FileId is null)
        {
            _records.Remove(path);
            AbortQuietly(client, record.UploadId);
        }
        SaveLinks();
        Raise();
    }

    /// <summary>
    /// Sends a file to another case. Not for a file that is stored or being finished. When iPath holds a half upload for the old case,
    /// the person has to agree (<paramref name="confirmed"/>): the half upload is dropped first (when the old case still has a working
    /// link; otherwise it ends by itself on the server after 48 hours) and the file starts again for the new case.
    /// </summary>
    public MoveResult MoveItem(string path, string targetKey, bool confirmed)
    {
        MoveResult result;
        Action? after;
        lock (_gate)
        {
            result = MoveCore(path, targetKey, confirmed, out after);
        }
        after?.Invoke();
        return result;
    }

    /// <summary>
    /// The one way a Slide Scan changes its case (the window uses it): the file in the queue, if there is one, and the row's own case are
    /// changed together under one lock, so the queue and the list can never say different things.
    /// </summary>
    public MoveResult MoveSlide(int slideId, string targetKey, bool confirmed)
    {
        MoveResult result;
        Action? after = null;
        lock (_gate)
        {
            if (Find(targetKey) is null || _converter.Snapshot().FirstOrDefault(i => i.Id == slideId) is not { } slide || _converter.MakesDicom(slideId))
            {
                // DICOM files are never sent: a row that makes them takes no case.
                return MoveResult.Refused;
            }
            result = slide.OutputPath is { } path && _items.Any(i => PathRules.Same(i.Path, path))
                ? MoveCore(path, targetKey, confirmed, out after)
                : MoveResult.Moved;
            if (result == MoveResult.Moved)
            {
                _converter.SetTarget(slideId, targetKey);
            }
        }
        after?.Invoke();
        return result;
    }

    /// <summary>The part of a move that needs the lock. What must happen outside it (records, the server, the store) comes back as <paramref name="after"/>.</summary>
    private MoveResult MoveCore(string path, string targetKey, bool confirmed, out Action? after)
    {
        after = null;
        if (_items.FirstOrDefault(i => PathRules.Same(i.Path, path)) is not { } item || Find(targetKey) is null)
        {
            return MoveResult.Refused;
        }
        if (item.State is SendState.Done or SendState.Finishing || item.FileId is not null)
        {
            return MoveResult.Refused;
        }
        if (item.MoveTo is not null)
        {
            // A move is already on its way (the upload has not let go yet): the last choice wins. The old half upload was dealt with by the first move.
            item.MoveTo = targetKey;
            return MoveResult.Moved;
        }
        if (item.TargetKey == targetKey)
        {
            return MoveResult.Moved;
        }
        var record = _records.Find(path);
        var running = item.State is SendState.Preparing or SendState.Sending;
        var session = record is { FileId: null } || running || item.State == SendState.Interrupted;
        if (session && !confirmed)
        {
            return MoveResult.NeedsConfirm;
        }
        var oldClient = Find(item.TargetKey)?.Client;
        if (running)
        {
            // The running upload stops; its worker puts the file on the new case when it has let go.
            item.MoveTo = targetKey;
            item.CancelRequested = true;
            item.Cancel?.Cancel();
        }
        else
        {
            item.Wake?.Cancel();
            item.RetryAt = null;
            Rebind(item, targetKey, userChoice: true);
        }
        after = () =>
        {
            if (record is { FileId: null })
            {
                _records.Remove(path);
                AbortQuietly(oldClient, record.UploadId);
            }
            SaveLinks();
            Raise();
            StartWorker();
        };
        return MoveResult.Moved;
    }

    /// <summary>Puts a file on another case: it waits there (or is stopped when that case is paused or refused). A file the person gave up stays given up unless the person chose the move.</summary>
    private void Rebind(UploadItem item, string targetKey, bool userChoice)
    {
        item.TargetKey = targetKey;
        item.MoveTo = null;
        item.CancelRequested = false;
        if (userChoice)
        {
            item.Cancelled = false;
        }
        item.HasSession = false;
        item.Percent = null;
        item.Error = UploadError.None;
        item.Detail = "";
        item.Failures = 0;
        item.State = Usable(Find(targetKey)) ? SendState.Waiting : SendState.Stopped;
    }

    /// <summary>Tells iPath to drop a half upload. "Busy" means a call is still running on it: wait and ask again. Anything else: it ends by itself after 48 hours.</summary>
    private void AbortQuietly(IPathClient? client, Guid uploadId)
    {
        if (client is null)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    await client.AbortAsync(uploadId, CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                catch (IPathException e) when (e.Code == "Upload.Busy")
                {
                    await Task.Delay(_options.BusyPoll).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IPathException or ObjectDisposedException or HttpRequestException)
                {
                    return;
                }
            }
        });
    }

    /// <summary>Called when the converter list changes (and by "send now"): queues finished files that have a case.</summary>
    private void Sync() => Sync(force: false);

    private void Sync(bool force)
    {
        var changed = false;
        lock (_gate)
        {
            // The snapshot is taken under the lock: a move of a Slide Scan (which changes row and queue under the same lock) is never half seen.
            var done = _converter.Snapshot().Where(i => i.Status == SlideStatus.Done && i.Result != ResultKind.Dicom && i.OutputPath is not null && i.TargetKey is not null).ToList();
            foreach (var slide in done)
            {
                var box = Find(slide.TargetKey);
                var existing = _items.FirstOrDefault(i => PathRules.Same(i.Path, slide.OutputPath));
                if (existing is null)
                {
                    // A case that is paused, refused, forgotten or not switched on takes nothing: the file waits for the person.
                    var (state, error) = box is null ? (SendState.Stopped, UploadError.None)
                        : box.State == LinkState.Ended ? (SendState.Stopped, UploadError.LinkRefused)
                        : box.Held ? (SendState.Stopped, UploadError.SlideUploadOff)
                        : box.Paused ? (SendState.Stopped, UploadError.None)
                        : (SendState.Waiting, UploadError.None);
                    _items.Add(new UploadItem
                    {
                        Path = slide.OutputPath!,
                        FileName = System.IO.Path.GetFileName(slide.OutputPath!),
                        Size = slide.OutputBytes,
                        TargetKey = slide.TargetKey,
                        ExpectedBytes = slide.OutputTicks == 0 ? null : slide.OutputBytes,
                        ExpectedTicks = slide.OutputTicks == 0 ? null : slide.OutputTicks,
                        State = state,
                        Error = error,
                    });
                    changed = true;
                }
                else if (force && existing.State == SendState.Stopped && !existing.Cancelled && existing.Error != UploadError.StoredDifferent && Usable(Find(existing.TargetKey)))
                {
                    existing.State = SendState.Waiting;
                    existing.Error = UploadError.None;
                    changed = true;
                }
            }
        }
        if (changed)
        {
            Raise();
        }
        StartWorker();
    }

    private void StartWorker()
    {
        lock (_gate)
        {
            if (_running || _disposed || !_items.Any(i => i.State == SendState.Waiting && Usable(Find(i.TargetKey))))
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
                UploadItem item;
                Box box;
                CancellationTokenSource cts;
                lock (_gate)
                {
                    // One upload at a time across all cases, in the order the files were queued; a file whose case is paused or refused is skipped.
                    if (_items.FirstOrDefault(i => i.State == SendState.Waiting && Usable(Find(i.TargetKey))) is not { } next)
                    {
                        _running = false;
                        return;
                    }
                    item = next;
                    box = Find(item.TargetKey)!;
                    item.State = SendState.Preparing;
                    item.Percent = null;
                    item.Error = UploadError.None;
                    item.Detail = "";
                    item.CancelRequested = false;
                    // The way to stop this upload exists from the moment it counts as running: a pause or a move that comes now finds it.
                    item.Cancel = cts = CancellationTokenSource.CreateLinkedTokenSource(box.Cts.Token);
                }
                Raise();
                if (_options.TestPause is { } pause)
                {
                    await pause("picked").ConfigureAwait(false);
                }
                await SendOneAsync(item, box, cts).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            // The sender must never die silently with files "waiting": say so (class only) and stop them.
            _log.Error($"sender stopped kind={e.GetType().Name}");
            lock (_gate)
            {
                foreach (var i in _items.Where(i => i.State is SendState.Waiting or SendState.Preparing or SendState.Sending or SendState.Finishing or SendState.Interrupted))
                {
                    i.State = SendState.NotSent;
                    i.Error = UploadError.Unexpected;
                }
                _running = false;
            }
            Raise();
        }
    }

    /// <summary>
    /// Runs one file until it is done, stopped or failed. A cause that may pass (no network, iPath busy) does not hold the worker: the file
    /// waits as "interrupted" with its time to try again, and the worker goes on with the next file, so a server that is down never
    /// holds back the other cases.
    /// </summary>
    private async Task SendOneAsync(UploadItem item, Box box, CancellationTokenSource cts)
    {
        var restarts = 0;
        var resumes = 0;
        var mismatches = 0;
        // CHUNK1: a web server in front of iPath may refuse a piece (413 without an answer of iPath's own: the code is then "Http.413") that iPath's own piece size allows. Then the session is dropped and a new one is
        // started with half the piece size as a hint (8, 4, 2, 1 MiB). Never more than MaxSessions sessions for one attempt, and never again when the
        // server announced a piece that is not smaller than the one that was refused (an older server ignores the hint).
        long? pieceHint = null;
        var lastRefused = long.MaxValue;
        var sessions = 1;
        try
        {
            while (true)
            {
                try
                {
                    await RunUploadAsync(item, box, cts.Token, pieceHint).ConfigureAwait(false);
                    item.Failures = 0;
                    return;
                }
                catch (IPathException e)
                {
                    var problem = UploadWords.Classify(e);
                    _log.Info($"upload problem code={e.Code} status={e.Status}");
                    if (e.Code == "Http.413" && _records.Find(item.Path) is { FileId: null } refused && NextPieceSize(refused.ChunkSize, lastRefused, sessions) is { } smaller)
                    {
                        lastRefused = refused.ChunkSize;
                        pieceHint = smaller;
                        sessions++;
                        _log.Info($"piece size lowered to {smaller >> 20} MiB after 413");
                        IPathClient? current;
                        string host;
                        lock (_gate)
                        {
                            current = box.Client;
                            host = box.Link.Host;
                        }
                        DropRecord(current, item.Path, host);
                        Set(item, i => i.HasSession = false);
                        continue;
                    }
                    if (e.Code == "Upload.Incomplete" && resumes++ < 3)
                    {
                        continue;
                    }
                    if ((e.Code is "Upload.NotFound" or "Upload.HashMismatch") && restarts++ < 1)
                    {
                        // The session is gone, or iPath says the whole file did not match (and has dropped it): start again from the beginning, once.
                        _records.Remove(item.Path);
                        continue;
                    }
                    if (e.Code == "Upload.ChunkHashMismatch" && ++mismatches > 3)
                    {
                        // The same piece keeps arriving different: a bad line or disk, not worth another try.
                        Fail(item, box, UploadWords.For(UploadError.ArrivedDifferent), e, drop: true);
                        return;
                    }
                    if (problem.StopsAll)
                    {
                        StopAll(item, box, problem, e);
                        return;
                    }
                    if (problem.Transient)
                    {
                        WaitForRetry(item, box, problem, e);
                        return;
                    }
                    item.Failures = 0;
                    Fail(item, box, problem, e, drop: UploadWords.DropsRecord(problem.Kind));
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (_options.TestPause is { } pause)
            {
                await pause("released").ConfigureAwait(false);
            }
            lock (_gate)
            {
                if (item.MoveTo is { } moveTo && !item.Cancelled)
                {
                    // Moved while it ran: the worker has let go, the file waits on its new case (a "cancel" that came meanwhile wins).
                    Rebind(item, moveTo, userChoice: false);
                }
                else
                {
                    item.MoveTo = null;
                    item.State = SendState.Stopped;
                    item.Percent = null;
                    item.RetryAt = null;
                }
            }
            Raise();
        }
        finally
        {
            lock (_gate)
            {
                item.Cancel = null;
                if (item.State != SendState.Waiting)
                {
                    item.MoveTo = null;
                }
            }
            cts.Dispose();
            SaveLinks();
            DropIdleEndedBoxes();
            StartWorker();
        }
    }

    /// <summary>The file waits as "interrupted"; a timer puts it back in the queue when its time has come (or the person says "try now").</summary>
    private void WaitForRetry(UploadItem item, Box box, UploadProblem problem, IPathException e)
    {
        CancellationTokenSource wake;
        TimeSpan delay;
        lock (_gate)
        {
            delay = e.RetryAfter ?? _options.RetryDelay(item.Failures++);
            item.State = SendState.Interrupted;
            item.Error = problem.Kind;
            item.Detail = $"{e.Code} ({e.Status})";
            item.RetryAt = _options.Now() + delay;
            item.Wake?.Dispose();
            item.Wake = wake = CancellationTokenSource.CreateLinkedTokenSource(box.Cts.Token);
        }
        Raise();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, wake.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;                                    // whoever cancelled it has set the state itself
            }
            lock (_gate)
            {
                if (item.State != SendState.Interrupted || item.Wake != wake)
                {
                    return;
                }
                item.State = SendState.Waiting;
                item.RetryAt = null;
                item.Wake = null;
            }
            Raise();
            StartWorker();
        });
    }

    /// <summary>The most sessions one attempt may start while it lowers the size of the pieces (8, 4, 2, 1 MiB).</summary>
    private const int MaxSessions = 4;

    /// <summary>
    /// Half of the piece size that was refused, as long as it is still worth trying: not below the smallest piece, not after too many sessions, and only when the
    /// refused size is smaller than the one refused before (a server that ignores the hint announces the same size again: then the plain message is shown).
    /// </summary>
    private long? NextPieceSize(long refusedChunk, long lastRefused, int sessions) =>
        sessions < MaxSessions && refusedChunk < lastRefused && refusedChunk / 2 >= _options.MinChunkBytes ? refusedChunk / 2 : null;

    /// <summary>The piece size that worked for a server in this run, so the next upload to it starts there (in memory only).</summary>
    private readonly Dictionary<string, long> _workingPiece = [];

    private async Task RunUploadAsync(UploadItem item, Box box, CancellationToken cancel, long? pieceHint = null)
    {
        IPathClient client;
        SelfInfo self;
        string host;
        lock (_gate)
        {
            client = box.Client ?? throw new OperationCanceledException();
            self = box.Self;
            host = box.Link.Host;
        }
        var info = new FileInfo(item.Path);
        if (!info.Exists)
        {
            DropRecord(client, item.Path, host);
            Fail(item, box, UploadWords.For(UploadError.FileGone), null, drop: true);
            return;
        }
        // Only the file the converter wrote in this run is ever started as a new upload. A file that changed since (or one that came
        // back from an earlier run and no longer matches its record) could be anything, even the original with its label picture.
        var writtenByConverter = item.ExpectedBytes == info.Length && item.ExpectedTicks == info.LastWriteTimeUtc.Ticks;
        var record = _records.Find(item.Path);
        var recordMatches = record is not null && record.Size == info.Length && record.ModifiedTicks == info.LastWriteTimeUtc.Ticks
            && Belongs(record, host, self.CaseId) && record.UploadExpiresOn > _options.Now();
        if (record is not null && !recordMatches)
        {
            if (!writtenByConverter)
            {
                Fail(item, box, UploadWords.For(UploadError.FileChanged), null, drop: true);
                return;
            }
            DropRecord(client, item.Path, host);
            record = null;
        }
        if (record is null)
        {
            if (!writtenByConverter)
            {
                Fail(item, box, UploadWords.For(UploadError.FileChanged), null, drop: true);
                return;
            }
            var limits = await client.GetLimitsAsync(cancel).ConfigureAwait(false);
            lock (_gate)
            {
                box.Limits = limits;
            }
            // What other open uploads of the same server already count against the day's and the stored quota (the quota is that server's).
            var declaredElsewhere = _records.All().Where(r => r.FileId is null && r.Host == host && !PathRules.Same(r.Path, item.Path)).Sum(r => r.Size);
            if (Refuse(limits, info.Length, declaredElsewhere) is { } refusal)
            {
                Fail(item, box, UploadWords.For(refusal), null, drop: false);
                return;
            }
            Set(item, i => { i.State = SendState.Preparing; i.Percent = 0; i.Size = info.Length; });
            var sha = await HashFileAsync(item, info.FullName, cancel).ConfigureAwait(false);
            var hint = pieceHint;
            lock (_gate)
            {
                hint ??= _workingPiece.TryGetValue(host, out var known) ? known : null;
            }
            var start = await client.StartUploadAsync(self.CaseId, System.IO.Path.GetFileName(item.Path), info.Length, sha, cancel, hint).ConfigureAwait(false);
            if (!ChunkPlanIsSane(start.ChunkSize, start.ChunkCount, info.Length))
            {
                throw new IPathException("Answer.Invalid", 201);
            }
            if (item.CancelRequested)
            {
                // The user gave up (or moved the file) between iPath's "started" and our record: drop the half upload, keep nothing.
                AbortQuietly(client, start.UploadId);
                throw new OperationCanceledException();
            }
            record = new UploadRecord
            {
                Path = item.Path,
                Size = info.Length,
                ModifiedTicks = info.LastWriteTimeUtc.Ticks,
                Sha256 = sha,
                Host = host,
                CaseId = self.CaseId,
                UploadId = start.UploadId,
                ChunkSize = start.ChunkSize,
                ChunkCount = start.ChunkCount,
                UploadExpiresOn = start.ExpiresOn,
            };
            _records.Put(record);
            if (item.CancelRequested)
            {
                // The cancel came in between: it removed (or could not find) the record; make sure none is left.
                _records.Remove(item.Path);
                AbortQuietly(client, start.UploadId);
                throw new OperationCanceledException();
            }
            Set(item, i => i.HasSession = true);
            SaveLinks();
            _log.Info($"upload started size={AppLog.SizeBucket(info.Length)} pieces={record.ChunkCount}");
        }

        var status = await client.GetStatusAsync(record.UploadId, cancel).ConfigureAwait(false);
        if (status.ChunkSize != record.ChunkSize || status.ChunkCount != record.ChunkCount || status.Size != record.Size
            || status.Received.Any(i => i < 0 || i >= record.ChunkCount))
        {
            throw new IPathException("Answer.Invalid", 200);
        }
        var received = status.Received.ToHashSet();
        cancel.ThrowIfCancellationRequested();
        if (item.CancelRequested)
        {
            throw new OperationCanceledException();
        }
        Set(item, i => { i.State = SendState.Sending; i.HasSession = true; i.Pieces = record.ChunkCount; i.Piece = received.Count; i.Percent = (double)received.Count / Math.Max(1, record.ChunkCount); });
        if (!status.Completed)
        {
            await SendPiecesAsync(item, client, record, received, cancel).ConfigureAwait(false);
        }

        Set(item, i => { i.State = SendState.Finishing; i.Percent = 1; i.BytesPerSecond = null; });
        var stored = await CompleteAsync(client, record.UploadId, cancel).ConfigureAwait(false);
        // Keep the id of the stored file at once: the status says it only until the upload's own expiry, and a restart must never send the file again.
        _records.Put(record with { FileId = stored.Id });
        Set(item, i => { i.FileId = stored.Id; i.HasSession = false; });
        if (!string.Equals(stored.Sha256, record.Sha256, StringComparison.OrdinalIgnoreCase) || !string.Equals(stored.Kind, "Wsi", StringComparison.OrdinalIgnoreCase))
        {
            // iPath answered "stored" but the file is not what was sent. It IS in the case now and a link cannot remove it:
            // sending again would only add a second copy. Stop here and tell the user to look at the case.
            _log.Info("upload stored but differs");
            Fail(item, box, UploadWords.For(UploadError.StoredDifferent), null, drop: false);
            return;
        }
        Set(item, i => { i.State = SendState.Done; i.Percent = 1; });
        DeleteLocalIfAsked(item, info);
        if (pieceHint is not null)
        {
            lock (_gate)
            {
                _workingPiece[host] = record.ChunkSize;
            }
        }
        _log.Info($"upload done size={AppLog.SizeBucket(info.Length)}");
    }

    /// <summary>
    /// With the setting on, the converted file leaves this PC once iPath has it: stored, same SHA-256 and kind. Only the file the converter
    /// wrote and that is unchanged since the upload began (size and write time as when it was read); never the scanner file. A file that
    /// cannot be deleted (open elsewhere) stays and the row says nothing more: it is only a convenience.
    /// </summary>
    private void DeleteLocalIfAsked(UploadItem item, FileInfo started)
    {
        if (!_converter.DeleteAfterUpload)
        {
            return;
        }
        try
        {
            var now = new FileInfo(item.Path);
            if (!now.Exists || now.Length != started.Length || now.LastWriteTimeUtc.Ticks != started.LastWriteTimeUtc.Ticks)
            {
                return;
            }
            now.Delete();
            Set(item, i => i.LocalDeleted = true);
            _log.Info("local file deleted after upload");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Info("local file could not be deleted");
        }
    }

    /// <summary>Whether iPath's answer about the pieces is something to rely on: a size within the limits and exactly as many pieces as the file needs.</summary>
    private bool ChunkPlanIsSane(long chunkSize, int chunkCount, long fileSize) =>
        chunkSize >= _options.MinChunkBytes && chunkSize <= _options.MaxChunkBytes && fileSize > 0
        && chunkCount > 0 && chunkCount == (fileSize + chunkSize - 1) / chunkSize;


    /// <summary>Forgets the record of a file; the half upload on the server is told to go only when the record is of the server this client talks to (an upload id is never shown to another server).</summary>
    private void DropRecord(IPathClient? client, string path, string host)
    {
        if (_records.Find(path) is { } record)
        {
            _records.Remove(path);
            if (record.FileId is null && string.Equals(record.Host, host, StringComparison.Ordinal))
            {
                AbortQuietly(client, record.UploadId);
            }
        }
    }

    private async Task SendPiecesAsync(UploadItem item, IPathClient client, UploadRecord record, HashSet<int> received, CancellationToken cancel)
    {
        await using var file = new FileStream(record.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[record.ChunkSize];
        double? speed = null;
        for (var index = 0; index < record.ChunkCount; index++)
        {
            if (received.Contains(index))
            {
                continue;
            }
            cancel.ThrowIfCancellationRequested();
            var offset = index * record.ChunkSize;
            var length = (int)Math.Min(record.ChunkSize, record.Size - offset);
            file.Seek(offset, SeekOrigin.Begin);
            await file.ReadExactlyAsync(buffer.AsMemory(0, length), cancel).ConfigureAwait(false);
            var timer = Stopwatch.StartNew();
            await client.PutChunkAsync(record.UploadId, index, buffer.AsMemory(0, length), cancel).ConfigureAwait(false);
            var perSecond = length / Math.Max(0.001, timer.Elapsed.TotalSeconds);
            speed = speed is null ? perSecond : (speed * 0.7) + (perSecond * 0.3);
            received.Add(index);
            Set(item, i =>
            {
                i.State = SendState.Sending;
                i.Piece = received.Count;
                i.Pieces = record.ChunkCount;
                i.Percent = (double)received.Count / record.ChunkCount;
                i.BytesPerSecond = speed;
                i.Error = UploadError.None;
                i.Detail = "";
            });
        }
    }

    /// <summary>
    /// "complete" can run long. "Busy" means a call is still joining the file: wait and ask again. A lost connection is not
    /// handled here: the caller starts over from the status, which says what iPath has, and asks again (the answer for a
    /// finished upload is the same file, never a second copy).
    /// </summary>
    private async Task<StoredFile> CompleteAsync(IPathClient client, Guid uploadId, CancellationToken cancel)
    {
        while (true)
        {
            try
            {
                return await client.CompleteAsync(uploadId, cancel).ConfigureAwait(false);
            }
            catch (IPathException e) when (e.Code == "Upload.Busy")
            {
                await Task.Delay(_options.BusyPoll, cancel).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The file, together with the files of open uploads that iPath already counts or will count, must fit what is left today and in the store.</summary>
    private static UploadError? Refuse(LimitsInfo limits, long size, long declaredElsewhere)
    {
        if (size > limits.MaxFileBytes)
        {
            return UploadError.OverFileLimit;
        }
        var needed = size + declaredElsewhere;
        if ((limits.BytesLeftToday is { } today && needed > today) || (limits.StoredBytesLeft is { } stored && needed > stored))
        {
            return UploadError.OverQuota;
        }
        return null;
    }

    private async Task<string> HashFileAsync(UploadItem item, string path, CancellationToken cancel)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        long done = 0;
        var lastStep = -1;
        int read;
        while ((read = await file.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            var step = file.Length == 0 ? 0 : (int)(done * 100 / file.Length);
            if (step != lastStep)
            {
                lastStep = step;
                Set(item, i => i.Percent = step / 100.0);
            }
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }


    // ------------------------------------------------------------------ small helpers

    /// <summary>
    /// The upload stops for this file. With <paramref name="drop"/> its record goes too (and the half upload is told to go):
    /// the server has removed it or it is useless, so a restart must not send the file again. Without it the record stays
    /// with its reason, for the causes where iPath keeps the session (quota, too many files).
    /// </summary>
    private void Fail(UploadItem item, Box box, UploadProblem problem, IPathException? e, bool drop)
    {
        _log.Info($"upload not sent reason={problem.Kind}");
        IPathClient? client;
        lock (_gate)
        {
            client = box.Client;
        }
        if (drop)
        {
            DropRecord(client, item.Path, box.Link.Host);
        }
        else if (_records.Find(item.Path) is { FileId: null } kept)
        {
            _records.Put(kept with { Error = problem.Kind });
        }
        Set(item, i =>
        {
            i.State = SendState.NotSent;
            i.Error = problem.Kind;
            i.Detail = e is null ? "" : $"{e.Code} ({e.Status})";
            i.Percent = null;
            i.BytesPerSecond = null;
            if (drop)
            {
                i.HasSession = false;
            }
        });
    }

    /// <summary>The answer is against this case only: its files stop, the other cases go on.</summary>
    private void StopAll(UploadItem current, Box box, UploadProblem problem, IPathException e)
    {
        var ended = problem.Kind == UploadError.LinkRefused;
        lock (_gate)
        {
            current.State = SendState.Stopped;
            current.Error = problem.Kind;
            current.Detail = $"{e.Code} ({e.Status})";
            current.Percent = null;
            foreach (var other in _items.Where(i => i != current && i.TargetKey == box.Key && i.State is SendState.Waiting or SendState.Interrupted))
            {
                other.State = SendState.Stopped;
                other.Error = problem.Kind;
                other.Wake?.Cancel();
            }
            if (ended)
            {
                // A link that ended is of no use: the box stays only while something of it is open (a new link of the same case continues it).
                box.State = LinkState.Ended;
                box.Client?.Dispose();
                box.Client = null;
            }
            else if (problem.Kind == UploadError.SlideUploadOff)
            {
                // Nothing more is hashed and sent to this case against this answer until the user tries again.
                box.Held = true;
            }
        }
        _log.Info($"sending stopped reason={problem.Kind}");
        SaveLinks();
        Raise();
    }

    /// <summary>A case whose link ended and that has nothing open goes from the window.</summary>
    private void DropIdleEndedBoxes()
    {
        bool removed;
        lock (_gate)
        {
            var idle = _boxes.Where(b => b.State == LinkState.Ended && !HasOpen(b.Key)).ToList();
            foreach (var box in idle)
            {
                RemoveBox(box);
            }
            removed = idle.Count > 0;
        }
        if (removed)
        {
            SaveLinks();
            Raise();
        }
    }

    /// <summary>
    /// Writes the links worth keeping to the store: those of the active case and of every case that has something open. A link
    /// that is still being restored stays in. Nothing to keep: the store is emptied.
    /// </summary>
    private void SaveLinks()
    {
        lock (_saveGate)
        {
            SaveLinksLocked();
        }
    }

    private void SaveLinksLocked()
    {
        List<StoredLink> keep;
        lock (_gate)
        {
            // Only the links of cases with an open upload are kept (to continue it after a restart); the active case is not stored.
            keep = [.. _boxes.Where(b => b.State == LinkState.Ready && HasOpen(b.Key)).Select(b => new StoredLink(b.Key, b.Link.Text))];
            keep.AddRange(_restoring.Where(r => keep.All(k => k.Link != r.Link)));
        }
        try
        {
            if (keep.Count == 0)
            {
                _store.Delete();
            }
            else
            {
                _store.Save(StoredLinks.Serialize(keep, null));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _log.Error("could not keep the upload links");
        }
    }

    private void Set(UploadItem item, Action<UploadItem> change)
    {
        lock (_gate)
        {
            change(item);
        }
        Raise();
    }

    private static UploadItem Copy(UploadItem i) => new()
    {
        Path = i.Path, FileName = i.FileName, Size = i.Size, State = i.State, Percent = i.Percent, Piece = i.Piece, Pieces = i.Pieces,
        BytesPerSecond = i.BytesPerSecond, RetryAt = i.RetryAt, Error = i.Error, Detail = i.Detail, FileId = i.FileId,
        TargetKey = i.TargetKey, HasSession = i.HasSession, LocalDeleted = i.LocalDeleted,
    };

    private void Raise() => Changed?.Invoke();

    /// <summary>Waits until nothing is queued or running (tests, shutdown).</summary>
    public async Task WaitIdleAsync(CancellationToken cancel)
    {
        while (IsBusy)
        {
            await Task.Delay(20, cancel).ConfigureAwait(false);
        }
    }
}
