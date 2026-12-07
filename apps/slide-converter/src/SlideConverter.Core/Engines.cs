using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SlideConverter;

/// <summary>One pinned download of the engine list (engines.json): exact URL, size and SHA-256, licence and source.</summary>
public sealed record EngineComponent
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Version { get; init; }
    public required string Url { get; init; }
    public required string Sha256 { get; init; }
    public long Size { get; init; }
    /// <summary>"zip" (unpacked into a folder) or "file" (kept as it is).</summary>
    public string Kind { get; init; } = "zip";
    /// <summary>The official zips hold one top folder; it is removed so the paths in the list stay short and stable.</summary>
    public bool StripTopFolder { get; init; }
    /// <summary>Program inside the unpacked folder (zip) or the file name (file).</summary>
    public required string Main { get; init; }
    public required string Licence { get; init; }
    public required string Source { get; init; }
    public string[] Platforms { get; init; } = ["win-x64"];
    /// <summary>"svs", "vsi": which slide formats need this component.</summary>
    public string[] Needed { get; init; } = [];

    public string FileName => Uri.UnescapeDataString(Path.GetFileName(new Uri(Url).AbsolutePath));
}

public sealed record EngineManifest
{
    public int Schema { get; init; } = 1;
    /// <summary>An internal web server that holds the same files under the same names. Kept in the user's own file, never in the repository.</summary>
    public string? Mirror { get; init; }
    public required IReadOnlyList<EngineComponent> Components { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static EngineManifest Load(string path) =>
        JsonSerializer.Deserialize<EngineManifest>(File.ReadAllText(path), Json)
        ?? throw new InvalidDataException("engines.json is empty");

    /// <summary>Applies the user's own engines.user.json (the mirror) if there is one.</summary>
    public EngineManifest WithUserOverrides(string userFile)
    {
        if (!File.Exists(userFile))
        {
            return this;
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(userFile));
            if (doc.RootElement.TryGetProperty("mirror", out var m) && m.ValueKind == JsonValueKind.String && IsAcceptableMirror(m.GetString()))
            {
                return this with { Mirror = m.GetString() };
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // A broken or unreadable user file is ignored; the pinned list stays in charge.
        }
        return this;
    }

    /// <summary>An absolute https address. Plain http only for this PC itself (tests): anything else could be changed on the way.</summary>
    public static bool IsAcceptableMirror(string? mirror) =>
        Uri.TryCreate(mirror, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        && string.IsNullOrEmpty(uri.UserInfo);

    public string UrlFor(EngineComponent component) =>
        IsAcceptableMirror(Mirror) ? Mirror!.TrimEnd('/') + "/" + component.FileName : component.Url;

    public static string CurrentPlatform() =>
        OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx" : "linux-x64";

    public IEnumerable<EngineComponent> ForThisPlatform() =>
        Components.Where(c => c.Platforms.Contains(CurrentPlatform(), StringComparer.OrdinalIgnoreCase));
}

public sealed class EngineException(string message, EngineProblem problem) : Exception(message)
{
    public EngineProblem Problem { get; } = problem;
}

public enum EngineProblem
{
    DownloadFailed,
    HashMismatch,
    NotAnExpectedPackage,
    BadArchive,
    Cancelled,
}

public sealed record InstallProgress(string ComponentId, string Title, long BytesDone, long BytesTotal, string Phase);

/// <summary>The engines folder: one sub-folder per component and a small marker saying which pinned version is in it.</summary>
public sealed class EngineStore(string root)
{
    private const string Marker = "installed.json";

    public string Root { get; } = root;

    public string FolderOf(EngineComponent c) => Path.Combine(Root, c.Id);

    public string MainPathOf(EngineComponent c) => Path.Combine(FolderOf(c), c.Main.Replace('/', Path.DirectorySeparatorChar));

    public bool IsInstalled(EngineComponent c)
    {
        var marker = Path.Combine(FolderOf(c), Marker);
        if (!File.Exists(MainPathOf(c)) || !File.Exists(marker))
        {
            return false;
        }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(marker));
            return doc.RootElement.GetProperty("sha256").GetString() == c.Sha256.ToLowerInvariant();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or IOException)
        {
            return false;
        }
    }

    internal void WriteMarker(EngineComponent c) =>
        File.WriteAllText(Path.Combine(FolderOf(c), Marker),
            JsonSerializer.Serialize(new { c.Id, c.Version, sha256 = c.Sha256.ToLowerInvariant() }));
}

/// <summary>
/// First-run download: official URL (or the mirror), SHA-256 check against the pinned list, unpack, then move into
/// place in one step. A file that does not match is deleted and reported; nothing half-installed stays.
/// </summary>
public sealed class EngineInstaller(EngineManifest manifest, EngineStore store, HttpClient http, TimeSpan? idleTimeout = null)
{
    private readonly TimeSpan _idle = idleTimeout ?? TimeSpan.FromSeconds(60);

    public async Task InstallAsync(IEnumerable<EngineComponent> components, IProgress<InstallProgress>? progress, CancellationToken cancel)
    {
        foreach (var component in components)
        {
            if (store.IsInstalled(component))
            {
                continue;
            }
            Directory.CreateDirectory(store.Root);
            var download = Path.Combine(store.Root, component.Id + ".download");
            try
            {
                var hash = await DownloadAsync(component, download, progress, cancel).ConfigureAwait(false);
                if (!string.Equals(hash, component.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new EngineException($"Checksum of {component.Id} does not match the pinned list", EngineProblem.HashMismatch);
                }
                Unpack(component, download, progress);
            }
            finally
            {
                TryDeleteFile(download);
            }
        }
    }

    /// <summary>
    /// Offline: the user took the package from a USB stick. The file is matched by its checksum, never by its name.
    /// It is copied first and the copy is hashed and unpacked, so the file cannot change between the check and the use.
    /// </summary>
    public async Task<EngineComponent> InstallFromFileAsync(string path, IProgress<InstallProgress>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(store.Root);
        var copy = Path.Combine(store.Root, "fromfile.copy");
        try
        {
            try
            {
                await using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
                await using (var target = new FileStream(copy, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await source.CopyToAsync(target, cancel).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw new EngineException("Cancelled", EngineProblem.Cancelled);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new EngineException("The file could not be read", EngineProblem.NotAnExpectedPackage);
            }
            var hash = await Sha256Async(copy, cancel).ConfigureAwait(false);
            var component = manifest.ForThisPlatform().FirstOrDefault(c => string.Equals(c.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                ?? throw new EngineException("This file is not one of the expected packages", EngineProblem.NotAnExpectedPackage);
            Unpack(component, copy, progress);
            return component;
        }
        finally
        {
            TryDeleteFile(copy);
        }
    }

    /// <summary>
    /// Downloads into <paramref name="target"/> and returns the SHA-256 computed while the bytes arrive. Stops as soon as
    /// more bytes than the pinned size have come, refuses a Content-Length that differs from it, and gives up when
    /// nothing arrives for the idle time. Every failure that is not the user pressing Stop is "download failed".
    /// </summary>
    private async Task<string> DownloadAsync(EngineComponent c, string target, IProgress<InstallProgress>? progress, CancellationToken cancel)
    {
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            idle.CancelAfter(_idle);
            using var response = await http.GetAsync(manifest.UrlFor(c), HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } announced && announced != c.Size)
            {
                throw new EngineException($"{c.Id}: the server announces another size than the pinned list", EngineProblem.DownloadFailed);
            }
            await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0;
            var lastReport = Environment.TickCount64;
            while (true)
            {
                idle.CancelAfter(_idle);
                var read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }
                done += read;
                if (done > c.Size)
                {
                    throw new EngineException($"{c.Id}: more data than the pinned size", EngineProblem.DownloadFailed);
                }
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), idle.Token).ConfigureAwait(false);
                if (Environment.TickCount64 - lastReport > 150)
                {
                    lastReport = Environment.TickCount64;
                    progress?.Report(new InstallProgress(c.Id, c.Title, done, c.Size, "Downloading"));
                }
            }
            progress?.Report(new InstallProgress(c.Id, c.Title, done, c.Size, "Checking"));
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (EngineException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            throw new EngineException("Cancelled", EngineProblem.Cancelled);
        }
        catch (Exception e)
        {
            // Timeout (a cancelled task that was not the user's), a bad address, a dropped connection, a full disk.
            throw new EngineException($"Could not download {c.Id}: {e.GetType().Name}", EngineProblem.DownloadFailed);
        }
    }

    private void Unpack(EngineComponent c, string package, IProgress<InstallProgress>? progress)
    {
        progress?.Report(new InstallProgress(c.Id, c.Title, c.Size, c.Size, "Unpacking"));
        var target = store.FolderOf(c);
        var staging = target + ".unpack";
        AppPaths.TryDelete(staging);
        Directory.CreateDirectory(staging);
        try
        {
            if (c.Kind == "file")
            {
                File.Copy(package, Path.Combine(staging, c.Main), overwrite: true);
            }
            else
            {
                ExtractZip(package, staging, c.StripTopFolder);
            }
            var expected = Path.Combine(staging, c.Main.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(expected))
            {
                throw new EngineException($"{c.Id}: the package does not hold {c.Main}", EngineProblem.BadArchive);
            }
            AppPaths.TryDelete(target);
            Directory.Move(staging, target);
            store.WriteMarker(c);
        }
        catch (InvalidDataException)
        {
            throw new EngineException($"{c.Id}: the package is damaged", EngineProblem.BadArchive);
        }
        finally
        {
            AppPaths.TryDelete(staging);
        }
    }

    internal static void ExtractZip(string zipPath, string targetFolder, bool stripTopFolder)
    {
        var full = Path.GetFullPath(targetFolder) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (stripTopFolder)
            {
                var slash = name.IndexOf('/');
                if (slash < 0)
                {
                    continue;
                }
                name = name[(slash + 1)..];
            }
            if (name.Length == 0)
            {
                continue;
            }
            var destination = Path.GetFullPath(Path.Combine(targetFolder, name));
            if (!destination.StartsWith(full, StringComparison.Ordinal))
            {
                throw new InvalidDataException("entry leaves the target folder");
            }
            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    internal static async Task<string> Sha256Async(string path, CancellationToken cancel)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancel).ConfigureAwait(false));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>The programs the pipelines call. Missing pieces are null; the pipeline then says which one is missing.</summary>
public sealed record EngineSet(string? Vips, string? VipsHeader, string? Java, string? BioFormatsJar)
{
    public bool CanConvertSvs => Vips is not null && VipsHeader is not null;
    public bool CanConvertVsi => CanConvertSvs && Java is not null && BioFormatsJar is not null;

    /// <summary>
    /// Developer overrides (SLIDECONV_VIPS, SLIDECONV_VIPSHEADER, SLIDECONV_JAVA, SLIDECONV_BFJAR) win. Then the
    /// installed engines. Java: the downloaded one, else one the user has (version 17 or newer, see LocalJava). On Linux and macOS the vips programs on the PATH are used (no download exists for libvips there).
    /// </summary>
    public static EngineSet Locate(EngineManifest manifest, EngineStore store, Func<string, string?>? env = null, Func<string, string?>? onPath = null, Func<string?>? localJava = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        onPath ??= FindOnPath;
        string? Installed(string id)
        {
            var c = manifest.Components.FirstOrDefault(x => x.Id == id);
            return c is not null && store.IsInstalled(c) ? store.MainPathOf(c) : null;
        }

        var vips = Existing(env("SLIDECONV_VIPS")) ?? Installed("vips") ?? (OperatingSystem.IsWindows() ? null : onPath("vips"));
        var header = Existing(env("SLIDECONV_VIPSHEADER"))
            ?? Sibling(vips, "vipsheader")
            ?? (OperatingSystem.IsWindows() ? null : onPath("vipsheader"));
        var java = Existing(env("SLIDECONV_JAVA")) ?? Installed("jre") ?? (localJava ?? LocalJava.Default.Find)();
        var jar = Existing(env("SLIDECONV_BFJAR")) ?? Installed("bioformats");
        return new EngineSet(vips, header, java, jar);
    }

    private static string? Existing(string? path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;

    private static string? Sibling(string? exe, string name)
    {
        if (exe is null)
        {
            return null;
        }
        var dir = Path.GetDirectoryName(exe)!;
        foreach (var candidate in new[] { name + ".exe", name })
        {
            var p = Path.Combine(dir, candidate);
            if (File.Exists(p))
            {
                return p;
            }
        }
        return null;
    }

    private static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p))
            {
                return p;
            }
        }
        return null;
    }
}
