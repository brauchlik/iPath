using iPath.Application.Push;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Push;

// Push:Fcm:ProjectId and Push:Fcm:ServiceAccountKeyFile (a path), read per call so a changed file is picked up with the catalog's next refresh. The file is read
// whole up to a small limit; anything wrong with it (missing, too big, unreadable) is "null": the caller says "key unreadable", never why, never the path's content.
public sealed class PushConfiguration(IConfiguration configuration) : IPushConfiguration
{
    public const int MaxKeyFileBytes = 16 * 1024;

    public string? ProjectId => Value("ProjectId");

    public bool KeyFileConfigured => Value("ServiceAccountKeyFile") is not null;

    public string? ReadKeyFile()
    {
        if (Value("ServiceAccountKeyFile") is not { } path)
        {
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length <= MaxKeyFileBytes ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private string? Value(string name) => configuration[$"Push:Fcm:{name}"] is { } text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
