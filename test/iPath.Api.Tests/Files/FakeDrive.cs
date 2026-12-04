using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using iPath.Infrastructure.Files.Drive;

namespace iPath.Api.Tests.Files;

// STORE1: a fake of the part of the Drive REST API the adapter uses, behind the real Google client library (so the real request code runs): files.list with
// the query of the adapter, files.get (metadata and alt=media), files.create (a folder, and the resumable upload with chunks), files.update (rename),
// files.delete (a folder takes its content with it). Faults: the next N calls of a kind answer a given status and reason; an upload can be cut. Nothing here
// is the real Google, so the real Drive path is verified by hand (the report's check list).
public sealed partial class FakeDrive : HttpMessageHandler
{
    public const string RootId = "root-folder-0001";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Node> _nodes = [];
    private readonly Dictionary<string, Upload> _uploads = [];
    private readonly List<(string Method, string Kind)> _calls = [];
    private int _counter;

    public FakeDrive()
    {
        _nodes[RootId] = new Node(RootId, "iPath root", null, IsFolder: true, [], 0);
    }

    private sealed record Node(string Id, string Name, string? Parent, bool IsFolder, byte[] Bytes, int Order)
    {
        public string Name { get; set; } = Name;

        public byte[] Bytes { get; set; } = Bytes;

        public bool CanAddChildren { get; set; } = true;
    }

    private sealed class Upload(string name, string parent)
    {
        public string Name { get; } = name;

        public string Parent { get; } = parent;

        public MemoryStream Data { get; } = new();
    }

    // Faults: (kind, status, reason, how many more times). Kinds: list, get, media, create, upload, update, delete.
    private readonly List<Fault> _faults = [];

    private sealed class Fault(string kind, HttpStatusCode status, string reason, int times)
    {
        public string Kind { get; } = kind;

        public HttpStatusCode Status { get; } = status;

        public string Reason { get; } = reason;

        public int Times { get; set; } = times;
    }

    public void Fail(string kind, HttpStatusCode status, string reason, int times = int.MaxValue)
    {
        lock (_gate)
        {
            _faults.Add(new Fault(kind, status, reason, times));
        }
    }

    public void ClearFaults()
    {
        lock (_gate)
        {
            _faults.Clear();
        }
    }

    public int CallCount { get { lock (_gate) { return _calls.Count; } } }

    // STORE4: awaited before an upload request is answered (a test holds a running upload here); null: no wait.
    public Func<CancellationToken, Task>? UploadGate { get; set; }

    public int Calls(string kind) { lock (_gate) { return _calls.Count(c => c.Kind == kind); } }

    public void Tamper(string path, byte[] bytes)
    {
        lock (_gate)
        {
            _nodes[IdOf(path)].Bytes = bytes;
        }
    }

    public void SetRootWritable(bool writable, string? rootId = null)
    {
        lock (_gate)
        {
            _nodes[rootId ?? RootId].CanAddChildren = writable;
        }
    }

    // Another top-level folder to use as the root of a profile (a profile's root is its own: two profiles never share one).
    public string NewRoot() => Add(null, $"root {_counter + 1}", folder: true);

    public string Add(string? parentId, string name, bool folder)
    {
        lock (_gate)
        {
            var id = $"node-{++_counter:D6}";
            _nodes[id] = new Node(id, name, parentId, folder, [], _counter);
            return id;
        }
    }

    // Every file and folder below the root as "a/b/c" paths (folders end without a slash).
    public IReadOnlyList<string> Paths()
    {
        lock (_gate)
        {
            return [.. _nodes.Values.Where(n => n.Parent is not null).Select(PathOf).Order(StringComparer.Ordinal)];
        }
    }

    public byte[]? Read(string path)
    {
        lock (_gate)
        {
            return _nodes.Values.FirstOrDefault(n => n.Parent is not null && !n.IsFolder && PathOf(n) == path)?.Bytes;
        }
    }

    public bool Exists(string path)
    {
        lock (_gate)
        {
            return _nodes.Values.Any(n => n.Parent is not null && PathOf(n) == path);
        }
    }

    public int ChildCount(string parentId)
    {
        lock (_gate)
        {
            return _nodes.Values.Count(n => n.Parent == parentId);
        }
    }

    public int FileCount()
    {
        lock (_gate)
        {
            return _nodes.Values.Count(n => !n.IsFolder);
        }
    }

    public DriveService Service() => new(new BaseClientService.Initializer
    {
        HttpClientFactory = new Factory(this),
        ApplicationName = "iPath tests",
        GZipEnabled = false,
        DefaultExponentialBackOffPolicy = ExponentialBackOffPolicy.None,
    });

    private sealed class Factory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private string PathOf(Node node)
    {
        var parts = new List<string>();
        for (var current = node; current is not null && current.Parent is not null; current = current.Parent is { } p && _nodes.TryGetValue(p, out var parent) ? parent : null)
        {
            parts.Insert(0, current.Name);
        }

        return string.Join('/', parts);
    }

    private string IdOf(string path) => _nodes.Values.First(n => n.Parent is not null && PathOf(n) == path).Id;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var kind = Kind(request, path, query);
        if (kind == "upload" && UploadGate is { } gate)
        {
            await gate(ct);
        }

        lock (_gate)
        {
            _calls.Add((request.Method.Method, kind));
            var fault = _faults.FirstOrDefault(f => f.Kind == kind && f.Times > 0);
            if (fault is not null)
            {
                fault.Times--;
                return Error(fault.Status, fault.Reason);
            }

            return Handle(request, path, query, kind, body);
        }
    }

    private static string Kind(HttpRequestMessage request, string path, System.Collections.Specialized.NameValueCollection query)
    {
        if (path.StartsWith("/upload/", StringComparison.Ordinal))
        {
            return "upload";
        }

        return request.Method.Method switch
        {
            "GET" when path.EndsWith("/files", StringComparison.Ordinal) => "list",
            "GET" when query["alt"] == "media" => "media",
            "GET" => "get",
            "POST" => "create",
            "PATCH" => "update",
            "DELETE" => "delete",
            _ => "other",
        };
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string path, System.Collections.Specialized.NameValueCollection query, string kind, byte[] body)
    {
        switch (kind)
        {
            case "list":
                var q = query["q"] ?? string.Empty;
                var parent = ParentPattern().Match(q).Groups["v"].Value;
                var name = NamePattern().Match(q) is { Success: true } m ? Unescape(m.Groups["v"].Value) : null;
                var found = _nodes.Values.Where(n => n.Parent == parent && n.IsFolder && (name is null || n.Name == name)).OrderBy(n => n.Order)
                    .Select(n => new { id = n.Id, createdTime = DateTime.UnixEpoch.AddSeconds(n.Order) });
                return Json(HttpStatusCode.OK, new { files = found });
            case "get":
            case "media":
                var id = path[(path.LastIndexOf('/') + 1)..];
                if (!_nodes.TryGetValue(id, out var node))
                {
                    return Error(HttpStatusCode.NotFound, "notFound");
                }

                return kind == "media"
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(node.Bytes) }
                    : Json(HttpStatusCode.OK, new { id = node.Id, name = node.Name, mimeType = node.IsFolder ? GoogleDriveBlobStore.FolderMimeType : "application/octet-stream", trashed = false, capabilities = new { canAddChildren = node.CanAddChildren } });
            case "create":
                var meta = JsonDocument.Parse(body).RootElement;
                var created = Add(meta.GetProperty("parents")[0].GetString()!, meta.GetProperty("name").GetString()!, meta.TryGetProperty("mimeType", out var mime) && mime.GetString() == GoogleDriveBlobStore.FolderMimeType);
                return Json(HttpStatusCode.OK, new { id = created });
            case "update":
                var target = path[(path.LastIndexOf('/') + 1)..];
                if (!_nodes.TryGetValue(target, out var renamed))
                {
                    return Error(HttpStatusCode.NotFound, "notFound");
                }

                renamed.Name = JsonDocument.Parse(body).RootElement.GetProperty("name").GetString()!;
                return Json(HttpStatusCode.OK, new { id = renamed.Id });
            case "delete":
                var doomed = path[(path.LastIndexOf('/') + 1)..];
                if (!_nodes.ContainsKey(doomed))
                {
                    return Error(HttpStatusCode.NotFound, "notFound");
                }

                Remove(doomed);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                return HandleUpload(request, query, body);
        }
    }

    private void Remove(string id)
    {
        foreach (var child in _nodes.Values.Where(n => n.Parent == id).ToList())
        {
            Remove(child.Id);
        }

        _nodes.Remove(id);
    }

    // The resumable protocol: the first POST names the file and answers a session address; each PUT carries a chunk with Content-Range; the last one makes the file.
    private HttpResponseMessage HandleUpload(HttpRequestMessage request, System.Collections.Specialized.NameValueCollection query, byte[] body)
    {
        if (request.Method == HttpMethod.Post)
        {
            var meta = JsonDocument.Parse(body).RootElement;
            var opened = Guid.NewGuid().ToString("N");
            _uploads[opened] = new Upload(meta.GetProperty("name").GetString()!, meta.GetProperty("parents")[0].GetString()!);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.Location = new Uri($"https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id={opened}");
            return response;
        }

        var session = query["upload_id"]!;
        var upload = _uploads[session];
        var range = request.Content!.Headers.ContentRange;
        if (body.Length > 0)
        {
            upload.Data.Write(body);
        }

        if (range?.Length is { } total && upload.Data.Length >= total)
        {
            return Complete(upload, session);
        }

        var incomplete = new HttpResponseMessage((HttpStatusCode)308);
        if (upload.Data.Length > 0)
        {
            incomplete.Headers.TryAddWithoutValidation("Range", $"bytes=0-{upload.Data.Length - 1}");
        }

        return incomplete;
    }

    private HttpResponseMessage Complete(Upload upload, string session)
    {
        var id = Add(upload.Parent, upload.Name, folder: false);
        _nodes[id].Bytes = upload.Data.ToArray();
        _uploads.Remove(session);
        return Json(HttpStatusCode.OK, new { id, size = _nodes[id].Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), sha256Checksum = Convert.ToHexStringLower(SHA256.HashData(_nodes[id].Bytes)) });
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object value) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string reason) =>
        Json(status, new { error = new { code = (int)status, message = reason, errors = new[] { new { reason, message = reason, domain = "global" } } } });

    private static string Unescape(string text) => text.Replace("\\'", "'", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);

    [GeneratedRegex("'(?<v>[^']*)' in parents")]
    private static partial Regex ParentPattern();

    [GeneratedRegex(@"name = '(?<v>(?:[^'\\]|\\.)*)'")]
    private static partial Regex NamePattern();
}

public sealed class FakeDriveClients(FakeDrive drive) : IDriveClientFactory
{
    // A key text with "no-key" in it stands for a key the Google library cannot read.
    public DriveService Create(string serviceAccountKeyJson, string userToActAs) =>
        serviceAccountKeyJson.Contains("unreadable-key", StringComparison.Ordinal) ? throw new InvalidOperationException("The key cannot be read.") : drive.Service();
}
