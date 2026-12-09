using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace SlideConverter;

/// <summary>
/// What a link says about its case (api-for-ui 7w). <see cref="CaseTitle"/> and <see cref="GroupName"/> are shown to the person who holds
/// the link (decision of 4 Dec 2026) and are only ever kept in memory and sent to the page: never to a log, a file or the upload records.
/// An older server sends neither them nor <see cref="CaseRef"/>.
/// </summary>
public sealed record SelfInfo(Guid CaseId, DateTimeOffset CaseCreatedOn, string OwnerName, DateTimeOffset ExpiresOn, string? CaseRef = null, string? CaseTitle = null, string? GroupName = null)
{
    /// <summary>A text from the case must never reach a log by accident (a record prints all its properties).</summary>
    public override string ToString() => "SelfInfo";
}

public sealed record LimitsInfo(long MaxFileBytes, int MaxFilesPerCase, int MaxConcurrentUploads, long? BytesLeftToday, long? StoredBytesLeft, long ChunkBytes);

public sealed record UploadStart(Guid UploadId, long ChunkSize, int ChunkCount, DateTimeOffset ExpiresOn);

public sealed record UploadStatus(long Size, long ChunkSize, int ChunkCount, IReadOnlyList<int> Received, DateTimeOffset ExpiresOn, bool Completed, Guid? FileId);

public sealed record StoredFile(Guid Id, string? Sha256, string Kind);

/// <summary>
/// What went wrong in a call to iPath: the server's error code (never its text, which could name things) and the HTTP
/// status. Status 0 with <see cref="Network"/> means no answer came at all.
/// </summary>
public sealed class IPathException(string code, int status, bool network = false, TimeSpan? retryAfter = null) : Exception($"{code} ({status})")
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Network { get; } = network;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// The calls the converter makes to iPath with an upload link (api-for-ui 7w and 7x). The ticket goes in the
/// Authorization header only. No redirect is followed (a redirect must never carry the ticket elsewhere), there are no
/// cookies, and the system's own certificate checks apply.
/// </summary>
public sealed class IPathClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly TimeSpan _short;
    private readonly TimeSpan _chunk;
    private readonly TimeSpan _complete;

    public IPathClient(UploadLink link, string appVersion, HttpMessageHandler? handler = null, TimeSpan? shortTimeout = null, TimeSpan? chunkTimeout = null, TimeSpan? completeTimeout = null)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }, disposeHandler: true)
        {
            BaseAddress = link.BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan,
            // Every answer of iPath here is small JSON. A server (or whatever answers in its place) that sends gigabytes must not fill the memory.
            MaxResponseContentBufferSize = 1 << 20,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", link.Ticket);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"SlideConverter/{appVersion}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _short = shortTimeout ?? TimeSpan.FromSeconds(60);
        _chunk = chunkTimeout ?? TimeSpan.FromMinutes(10);
        // "complete" joins and stores a multi-GB file before it answers.
        _complete = completeTimeout ?? TimeSpan.FromHours(3);
    }

    public void Dispose() => _http.Dispose();

    public Task<SelfInfo> GetSelfAsync(CancellationToken cancel) =>
        GetAsync<SelfInfo>("api/upload-link/self", _short, cancel);

    public Task<LimitsInfo> GetLimitsAsync(CancellationToken cancel) =>
        GetAsync<LimitsInfo>("api/upload-limits", _short, cancel);

    /// <param name="maxChunkBytes">
    /// A hint for the size of the pieces (CHUNK1): the server uses the smaller of its own size and the hint (never below 1 MiB), and tells the size it uses in the answer.
    /// Only sent when the converter has had a piece refused (HTTP 413) before; without it the request is exactly what it was. An older server ignores the member.
    /// </param>
    public async Task<UploadStart> StartUploadAsync(Guid caseId, string fileName, long size, string sha256, CancellationToken cancel, long? maxChunkBytes = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/cases/{caseId:D}/uploads")
        {
            Content = maxChunkBytes is { } hint
                ? JsonContent.Create(new { fileName, size, sha256, maxChunkBytes = hint }, options: Json)
                : JsonContent.Create(new { fileName, size, sha256 }, options: Json),
        };
        return await ReadAsync<UploadStart>(request, _short, cancel).ConfigureAwait(false);
    }

    public async Task PutChunkAsync(Guid uploadId, int index, ReadOnlyMemory<byte> data, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/uploads/{uploadId:D}/chunks/{index.ToString(CultureInfo.InvariantCulture)}")
        {
            Content = new ReadOnlyMemoryContent(data),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentLength = data.Length;
        request.Headers.TryAddWithoutValidation("X-Chunk-Sha256", Convert.ToHexStringLower(SHA256.HashData(data.Span)));
        using var response = await SendAsync(request, _chunk, cancel).ConfigureAwait(false);
    }

    public Task<UploadStatus> GetStatusAsync(Guid uploadId, CancellationToken cancel) =>
        GetAsync<UploadStatus>($"api/uploads/{uploadId:D}", _short, cancel);

    public async Task<StoredFile> CompleteAsync(Guid uploadId, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/uploads/{uploadId:D}/complete");
        return await ReadAsync<StoredFile>(request, _complete, cancel).ConfigureAwait(false);
    }

    public async Task AbortAsync(Guid uploadId, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/uploads/{uploadId:D}");
        using var response = await SendAsync(request, _short, cancel).ConfigureAwait(false);
    }

    private async Task<T> GetAsync<T>(string path, TimeSpan timeout, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await ReadAsync<T>(request, timeout, cancel).ConfigureAwait(false);
    }

    private async Task<T> ReadAsync<T>(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancel)
    {
        using var response = await SendAsync(request, timeout, cancel).ConfigureAwait(false);
        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(Json, cancel).ConfigureAwait(false);
            return value ?? throw new IPathException("Answer.Unreadable", (int)response.StatusCode);
        }
        catch (JsonException)
        {
            throw new IPathException("Answer.Unreadable", (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            throw new IPathException("Network.Lost", 0, network: true);
        }
    }

    /// <summary>Sends, and turns every failure into an <see cref="IPathException"/> that holds no address and no text of the server.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancel)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(timeout);
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new IPathException("Network.Timeout", 0, network: true);
        }
        catch (HttpRequestException)
        {
            throw new IPathException("Network.Unreachable", 0, network: true);
        }
        catch (IOException)
        {
            throw new IPathException("Network.Lost", 0, network: true);
        }
        if (response.IsSuccessStatusCode)
        {
            return response;
        }
        using (response)
        {
            throw await ErrorAsync(response, cancel).ConfigureAwait(false);
        }
    }

    private static async Task<IPathException> ErrorAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        var status = (int)response.StatusCode;
        var retry = RetryAfter(response);
        if (status is >= 300 and < 400)
        {
            return new IPathException("Network.Redirect", status);
        }
        string? code = null;
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: cancel).ConfigureAwait(false);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String)
            {
                code = c.GetString();
            }
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException or InvalidOperationException)
        {
        }
        // The code reaches the log and the screen: only the plain shape of iPath's codes is taken (a line break could forge a log line).
        // The plain 401 (no code) is the same answer as a refused link for this client.
        if (code is null || !CodePattern.IsMatch(code))
        {
            code = status == (int)HttpStatusCode.Unauthorized ? "UploadLink.Refused" : $"Http.{status}";
        }
        return new IPathException(code, status, retryAfter: retry);
    }

    private static readonly System.Text.RegularExpressions.Regex CodePattern = new("^[A-Za-z][A-Za-z0-9.]{0,79}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>"Retry-After" as seconds or as a date, never more than an hour (a huge value must not break the wait).</summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var wait = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
        if (wait is null)
        {
            return null;
        }
        return wait.Value < TimeSpan.Zero ? TimeSpan.Zero : wait.Value > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : wait.Value;
    }
}
