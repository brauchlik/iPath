using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SlideConverter.Tests;

/// <summary>
/// A stand-in for iPath that speaks the upload-link and resumable-upload protocol (api-for-ui 7w and 7x). It is a test
/// helper, not the real server: knobs let a test break the connection, revoke the link, refuse or delay the answers.
/// </summary>
public sealed class StubIPath : IDisposable
{
    public const string Ticket = "ipu_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Session> _sessions = [];
    private readonly ConcurrentQueue<string> _requests = new();
    private string _ticket;
    private int _chunkPuts;
    private int _completeCalls;

    public StubIPath(Guid? caseId = null, string ticket = Ticket)
    {
        CaseId = caseId ?? Guid.NewGuid();
        _ticket = ticket;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(LoopAsync);
    }

    public int Port { get; }
    public Guid CaseId { get; }
    /// <summary>The server accepts only this ticket from now on (a new link of the same case).</summary>
    public void Rotate(string newTicket) => _ticket = newTicket;
    public string Link => $"http://127.0.0.1:{Port}/upload#{_ticket}";

    // Knobs.
    public int ChunkSize { get; set; } = 2048;
    /// <summary>A piece bigger than this is refused with a plain 413 (a proxy with a small body limit).</summary>
    public long? MaxPieceBytes { get; set; }
    /// <summary>An older server: the hint "maxChunkBytes" of the start call is ignored and its own piece size is announced.</summary>
    public bool IgnoreHint { get; set; }
    /// <summary>The hints of the start calls, in order (null: the call had none).</summary>
    public List<long?> Hints { get; } = [];
    private const long MinPieceBytes = 1L << 20;
    /// <summary>Makes every chunk PUT take this long (a test that must stop a running upload).</summary>
    public int ChunkDelayMs { get; set; }
    public long MaxFileBytes { get; set; } = 1L << 40;
    public long? BytesLeftToday { get; set; }
    /// <summary>After this many chunk PUTs every call answers 401 UploadLink.Refused (the link ended).</summary>
    public int RevokeAfterChunkPuts { get; set; }
    /// <summary>Answer the first N chunk PUTs with 409 Upload.ChunkHashMismatch.</summary>
    public int ChunkMismatches { get; set; }
    public int BusyAnswers { get; set; }
    /// <summary>Complete always answers 409 Upload.HashMismatch.</summary>
    public bool AlwaysHashMismatch { get; set; }
    public string? FailCreateWith { get; set; }
    public (int Status, string Code)? FailCompleteWith { get; set; }
    public string StoredKind { get; set; } = "Wsi";
    /// <summary>The "complete" answer names this hash instead of the real one.</summary>
    public string? StoredShaOverride { get; set; }
    /// <summary>The "start" answer names this chunk size (a broken or hostile server).</summary>
    public long? ChunkSizeAnswer { get; set; }
    /// <summary>The first start is answered 429 Upload.TooManyAtOnce with this Retry-After.</summary>
    public string? TooManyAtOnceRetryAfter { get; set; }
    public string? RedirectSelfTo { get; set; }
    public string? SelfOwner { get; set; } = "Dr. A. Example";
    /// <summary>What a current iPath adds to its "self" answer (an older one sends none of them).</summary>
    public string? SelfCaseRef { get; set; }
    public string? SelfCaseTitle { get; set; }
    public string? SelfGroupName { get; set; }
    /// <summary>Half uploads iPath was told to drop (DELETE).</summary>
    public int Aborts => Volatile.Read(ref _aborts);
    private int _selfCalls;
    /// <summary>How often the case's own data was asked for (a link read).</summary>
    public int SelfCalls => Volatile.Read(ref _selfCalls);
    private int _aborts;

    public int Creates { get; private set; }
    public int ChunkPuts => Volatile.Read(ref _chunkPuts);
    public IReadOnlyList<string> Requests => [.. _requests];
    public IReadOnlyList<(Guid Id, string Name)> Stored { get { lock (_gate) { return [.. _sessions.Where(s => s.Value.FileId is not null).Select(s => (s.Value.FileId!.Value, s.Value.Name))]; } } }

    /// <summary>How many times each chunk index was received (a resume sends only the missing ones).</summary>
    public Dictionary<int, int> PutsPerIndex { get; } = [];

    private sealed class Session
    {
        public required string Name { get; init; }
        public long Size { get; init; }
        public string Sha { get; init; } = "";
        public Dictionary<int, byte[]> Chunks { get; } = [];
        public Guid? FileId { get; set; }
        public string? StoredSha { get; set; }
        public int ChunkSize { get; init; }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Close();
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            var path = req.Url!.AbsolutePath;
            _requests.Enqueue($"{req.HttpMethod} {req.Url!.PathAndQuery}");
            if (req.Headers["Authorization"] != "Bearer " + _ticket || (RevokeAfterChunkPuts > 0 && ChunkPuts >= RevokeAfterChunkPuts))
            {
                await Problem(res, 401, "UploadLink.Refused");
                return;
            }
            if (req.HttpMethod == "GET" && path == "/api/upload-link/self")
            {
                if (RedirectSelfTo is not null)
                {
                    res.StatusCode = 302;
                    res.Headers["Location"] = RedirectSelfTo;
                    res.Close();
                    return;
                }
                Interlocked.Increment(ref _selfCalls);
                await Json(res, 200, new { caseId = CaseId, caseCreatedOn = new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero), ownerName = SelfOwner, expiresOn = DateTimeOffset.UtcNow.AddHours(20), canUpload = true, caseRef = SelfCaseRef, caseTitle = SelfCaseTitle, groupName = SelfGroupName });
                return;
            }
            if (req.HttpMethod == "GET" && path == "/api/upload-limits")
            {
                await Json(res, 200, new { maxFileBytes = MaxFileBytes, maxFilesPerCase = 100, maxConcurrentUploads = 2, bytesLeftToday = BytesLeftToday, storedBytesLeft = (long?)null, chunkBytes = ChunkSize });
                return;
            }
            if (req.HttpMethod == "POST" && path == $"/api/cases/{CaseId:D}/uploads")
            {
                if (FailCreateWith is not null)
                {
                    await Problem(res, FailCreateWith == "Slides.NotEnabled" ? 403 : 413, FailCreateWith);
                    return;
                }
                using var doc = await JsonDocument.ParseAsync(req.InputStream);
                var size = doc.RootElement.GetProperty("size").GetInt64();
                if (TooManyAtOnceRetryAfter is { } retry)
                {
                    TooManyAtOnceRetryAfter = null;
                    res.Headers["Retry-After"] = retry;
                    await Problem(res, 429, "Upload.TooManyAtOnce");
                    return;
                }
                var id = Guid.NewGuid();
                long? hint = doc.RootElement.TryGetProperty("maxChunkBytes", out var hintElement) && hintElement.ValueKind == JsonValueKind.Number ? hintElement.GetInt64() : null;
                var pieces = ChunkSize;
                if (!IgnoreHint && hint is { } wanted)
                {
                    pieces = (int)Math.Max(MinPieceBytes, Math.Min(ChunkSize, wanted));
                }
                lock (_gate)
                {
                    Creates++;
                    Hints.Add(hint);
                    _sessions[id] = new Session { Name = doc.RootElement.GetProperty("fileName").GetString()!, Size = size, Sha = doc.RootElement.GetProperty("sha256").GetString()!, ChunkSize = pieces };
                }
                await Json(res, 201, new { uploadId = id, chunkSize = ChunkSizeAnswer ?? pieces, chunkCount = (int)((size + pieces - 1) / pieces), expiresOn = DateTimeOffset.UtcNow.AddHours(48) });
                return;
            }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && parts[0] == "api" && parts[1] == "uploads" && Guid.TryParse(parts[2], out var uploadId))
            {
                Session? session;
                lock (_gate)
                {
                    _sessions.TryGetValue(uploadId, out session);
                }
                if (session is null)
                {
                    await Problem(res, 404, "Upload.NotFound");
                    return;
                }
                await UploadCallAsync(req, res, session, parts);
                return;
            }
            await Problem(res, 404, "Http.404");
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
        {
        }
    }

    private async Task UploadCallAsync(HttpListenerRequest req, HttpListenerResponse res, Session session, string[] parts)
    {
        var chunkCount = (int)((session.Size + session.ChunkSize - 1) / session.ChunkSize);
        if (req.HttpMethod == "PUT" && parts.Length == 5 && parts[3] == "chunks")
        {
            var index = int.Parse(parts[4]);
            using var memory = new MemoryStream();
            await req.InputStream.CopyToAsync(memory);
            if (ChunkDelayMs > 0)
            {
                await Task.Delay(ChunkDelayMs);
            }
            var n = Interlocked.Increment(ref _chunkPuts);
            if (MaxPieceBytes is { } cap && memory.Length > cap)
            {
                res.StatusCode = 413;
                res.Close();
                return;
            }
            if (n <= ChunkMismatches)
            {
                await Problem(res, 409, "Upload.ChunkHashMismatch");
                return;
            }
            var data = memory.ToArray();
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), req.Headers["X-Chunk-Sha256"], StringComparison.OrdinalIgnoreCase))
            {
                await Problem(res, 409, "Upload.ChunkHashMismatch");
                return;
            }
            lock (_gate)
            {
                session.Chunks[index] = data;
                PutsPerIndex[index] = PutsPerIndex.GetValueOrDefault(index) + 1;
            }
            res.StatusCode = 204;
            res.Close();
            return;
        }
        if (req.HttpMethod == "GET" && parts.Length == 3)
        {
            int[] received;
            lock (_gate)
            {
                received = [.. session.Chunks.Keys.Order()];
            }
            var completed = session.FileId is not null;
            await Json(res, 200, new { size = session.Size, chunkSize = session.ChunkSize, chunkCount, received = completed ? Enumerable.Range(0, chunkCount).ToArray() : received, expiresOn = DateTimeOffset.UtcNow.AddHours(47), completed, fileId = session.FileId });
            return;
        }
        if (req.HttpMethod == "POST" && parts.Length == 4 && parts[3] == "complete")
        {
            var call = Interlocked.Increment(ref _completeCalls);
            if (BusyAnswers >= call)
            {
                await Problem(res, 409, "Upload.Busy");
                return;
            }
            if (FailCompleteWith is { } fail)
            {
                await Problem(res, fail.Status, fail.Code);
                return;
            }
            if (AlwaysHashMismatch)
            {
                await Problem(res, 409, "Upload.HashMismatch");
                return;
            }
            if (session.FileId is null)
            {
                lock (_gate)
                {
                    if (session.Chunks.Count != chunkCount)
                    {
                        res.StatusCode = 409;
                        res.Close();
                        return;
                    }
                    var all = Enumerable.Range(0, chunkCount).SelectMany(i => session.Chunks[i]).ToArray();
                    session.StoredSha = Convert.ToHexStringLower(SHA256.HashData(all));
                    if (!string.Equals(session.StoredSha, session.Sha, StringComparison.OrdinalIgnoreCase))
                    {
                        _ = Problem(res, 409, "Upload.HashMismatch");
                        return;
                    }
                    session.FileId = Guid.NewGuid();
                }
            }
            await Json(res, 201, new { id = session.FileId, sha256 = StoredShaOverride ?? session.StoredSha, kind = StoredKind });
            return;
        }
        if (req.HttpMethod == "DELETE" && parts.Length == 3)
        {
            lock (_gate)
            {
                _sessions.Remove(Guid.Parse(parts[2]));
            }
            Interlocked.Increment(ref _aborts);
            res.StatusCode = 204;
            res.Close();
            return;
        }
        await Problem(res, 404, "Http.404");
    }

    private static async Task Json(HttpListenerResponse res, int status, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        res.StatusCode = status;
        res.ContentType = "application/json";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private static Task Problem(HttpListenerResponse res, int status, string code)
    {
        var bytes = Encoding.UTF8.GetBytes($$"""{"status":{{status}},"code":"{{code}}","title":"x"}""");
        res.StatusCode = status;
        res.ContentType = "application/problem+json";
        res.ContentLength64 = bytes.Length;
        res.OutputStream.Write(bytes);
        res.Close();
        return Task.CompletedTask;
    }
}
