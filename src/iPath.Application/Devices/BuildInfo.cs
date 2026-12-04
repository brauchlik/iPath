using System.Globalization;

namespace iPath.Application.Devices;

// VERSION2: which build runs. Version from the assembly (ServerVersion), the short commit and the build time as the image build passed them
// (Dockerfile build arguments IPATH_COMMIT and IPATH_BUILT_ON, environment IPATH_BUILD_COMMIT and IPATH_BUILD_TIME). Read once at start.
// Only a plain hex commit (1..40 characters) and an ISO 8601 time are accepted; anything else is dropped, so no free text from the environment reaches a page.
public sealed record BuildInfo(string Version, string Commit, DateTimeOffset? BuiltOn)
{
    public const string UnknownCommit = "unknown";
    public const int MaxCommitLength = 40;

    private static readonly string[] TimeFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
    ];

    public static BuildInfo From(string? commit, string? builtOn) =>
        new(ServerVersion.Current, ValidCommit(commit) ?? UnknownCommit, ValidTime(builtOn));

    // The commit as people quote it: lower case, trimmed; null when it is not hex or too long.
    public static string? ValidCommit(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > MaxCommitLength || !text.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        return text.ToLowerInvariant();
    }

    // A strict ISO 8601 date and time with Z or an offset (what `date -u +%FT%TZ` writes); kept as UTC. Null for anything else.
    public static DateTimeOffset? ValidTime(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 40)
        {
            return null;
        }

        return DateTimeOffset.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time) ? time : null;
    }
}
