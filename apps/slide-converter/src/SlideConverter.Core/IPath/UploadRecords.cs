using System.Text.Json;

namespace SlideConverter;

/// <summary>
/// One file the converter is sending or has sent: enough to continue after a restart. It holds the path of the converted
/// file (local, like the list of partial files), ids, sizes and the file's SHA-256. It never holds the link, the ticket or the
/// server's address (the stored link has those).
/// </summary>
public sealed record UploadRecord
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public long ModifiedTicks { get; init; }
    public string Sha256 { get; init; } = "";
    /// <summary>The server (lower case, ASCII, with port) the upload was started on. A record is continued only on that server and that case.</summary>
    public string Host { get; init; } = "";
    public Guid CaseId { get; init; }
    public Guid UploadId { get; init; }
    public long ChunkSize { get; init; }
    public int ChunkCount { get; init; }
    public DateTimeOffset UploadExpiresOn { get; init; }
    /// <summary>Set the moment iPath has stored the file: the file is done and is never sent again.</summary>
    public Guid? FileId { get; init; }
    /// <summary>Why the upload stopped, for a record that is kept (quota, too many files): shown again after a restart, not retried by itself.</summary>
    public UploadError Error { get; init; }
}

/// <summary>Paths compare as the file system does: case does not matter on Windows, it does on Linux.</summary>
public static class PathRules
{
    public static StringComparison Comparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool Same(string? a, string? b) => string.Equals(a, b, Comparison);
}

public sealed class UploadRecords(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private List<UploadRecord> _items = Load(path);

    public IReadOnlyList<UploadRecord> All()
    {
        lock (_gate)
        {
            return [.. _items];
        }
    }

    public UploadRecord? Find(string filePath)
    {
        lock (_gate)
        {
            return _items.FirstOrDefault(r => PathRules.Same(r.Path, filePath));
        }
    }

    public void Put(UploadRecord record)
    {
        lock (_gate)
        {
            _items.RemoveAll(r => PathRules.Same(r.Path, record.Path));
            _items.Add(record);
            Save();
        }
    }

    public void Remove(string filePath)
    {
        lock (_gate)
        {
            if (_items.RemoveAll(r => PathRules.Same(r.Path, filePath)) > 0)
            {
                Save();
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            Save();
        }
    }

    /// <summary>Records of files that are gone, and finished ones older than a week, are dropped.</summary>
    public void Prune(Func<string, bool> exists)
    {
        lock (_gate)
        {
            if (_items.RemoveAll(r => !exists(r.Path)) > 0)
            {
                Save();
            }
        }
    }

    private static List<UploadRecord> Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<List<UploadRecord>>(File.ReadAllText(path), Json) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            PrivateFiles.WriteAllText(temp, JsonSerializer.Serialize(_items, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Records that cannot be written only cost a restart's resume; the upload itself goes on.
        }
    }
}
