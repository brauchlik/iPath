using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SlideConverter;

/// <summary>
/// Looks once at start whether a newer converter exists: the converter releases are the tags <c>slide-converter-vX.Y.Z</c> of the public
/// repository, and GitHub lists the tags that start with a given text in one small answer. Nothing is sent but a plain request, nothing
/// is installed; the person is pointed to the release page of that version (an address built here from the checked version number,
/// never one taken from the answer). The check is a setting that can be switched off.
/// </summary>
public static partial class UpdateCheck
{
    /// <summary>The tags of the converter releases (the repository has other parts with their own tags).</summary>
    public const string TagsUrl = "https://api.github.com/repos/brauchlik/iPath/git/matching-refs/tags/slide-converter-v";

    /// <summary>
    /// Where the files of one release are (the feed <c>releases.win.json</c> and the update package), built only from a plain version
    /// number. The repository holds several parts with their own releases, so the newest release of the repository is of no use here.
    /// </summary>
    public static string ReleaseBase(string version) =>
        Plain().IsMatch(version) ? $"https://github.com/brauchlik/iPath/releases/download/slide-converter-v{version}/" : throw new ArgumentException("not a plain version", nameof(version));

    /// <summary>The page of the release of this version (notes, files): where a copy that cannot update itself sends the person.</summary>
    public static string ReleasePage(string version) =>
        Plain().IsMatch(version) ? $"https://github.com/brauchlik/iPath/releases/tag/slide-converter-v{version}" : throw new ArgumentException("not a plain version", nameof(version));

    private const int MaxBytes = 64 * 1024;
    private const string TagPrefix = "refs/tags/slide-converter-v";

    [GeneratedRegex(@"^\d{1,3}\.\d{1,3}\.\d{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();

    /// <summary>The highest version among the tags in the answer; only tags that are exactly <c>slide-converter-v</c> and three numbers count (a test tag such as <c>-rc1</c> never does).</summary>
    public static Version? ParseAnswer(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            Version? best = null;
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("ref", out var r) && r.ValueKind == JsonValueKind.String
                    && r.GetString() is { } name && name.StartsWith(TagPrefix, StringComparison.Ordinal)
                    && name[TagPrefix.Length..] is var text && Plain().IsMatch(text) && Version.TryParse(text, out var v) && (best is null || v > best))
                {
                    best = v;
                }
            }
            return best;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The newer version text, or null when the program is current, the network is not there or the answer is not what is expected. Never throws.</summary>
    public static async Task<string?> NewerAsync(string current, HttpMessageHandler? handler = null, string? url = null, CancellationToken cancel = default)
    {
        if (!Plain().IsMatch(current) || !Version.TryParse(current, out var mine))
        {
            return null;
        }
        try
        {
            using var client = handler is null
                ? new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }, disposeHandler: true)
                : new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(10);
            using var request = new HttpRequestMessage(HttpMethod.Get, url ?? TagsUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", $"iPathSlideConverter/{current}");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is > MaxBytes)
            {
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
            var buffer = new byte[MaxBytes + 1];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), cancel).ConfigureAwait(false)) > 0)
            {
                read += n;
            }
            if (read > MaxBytes)
            {
                return null;
            }
            return ParseAnswer(System.Text.Encoding.UTF8.GetString(buffer, 0, read)) is { } newest && newest > mine ? newest.ToString(3) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or OperationCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
