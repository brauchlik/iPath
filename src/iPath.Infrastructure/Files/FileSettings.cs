using iPath.Domain.Cases;
using Microsoft.Extensions.Configuration;

namespace iPath.Infrastructure.Files;

// A storage profile backed by a folder on this machine.
public sealed record FileSystemProfile(string Root);

public sealed record BlobCacheSettings(string Folder, int DaysAfterLastAccess = BlobCacheSettings.DefaultDays, long MaxBytes = BlobCacheSettings.DefaultMaxBytes)
{
    public const int DefaultDays = 5;
    public const long DefaultMaxBytes = 50L * 1024 * 1024 * 1024;
}

// STORE4: the local spool where a new original of a profile with a remote store (Google Drive) is saved first, before the background upload. Folder (default
// Root/spool); MaxBytes (default 20 GB): what the spool may hold, an upload that would cross it is refused (503, reason SpoolFull) and a spool that is already
// full sends the next upload the direct way; MinFreeBytes (default 2 GB): the free space the spool's disk must keep, same rule. A file leaves the spool only after
// the profile confirmed it, and then it moves into the blob cache.
public sealed record SpoolSettings(string Folder, long MaxBytes = SpoolSettings.DefaultMaxBytes, long MinFreeBytes = SpoolSettings.DefaultMinFreeBytes)
{
    public const long DefaultMaxBytes = 20L * 1024 * 1024 * 1024;
    public const long DefaultMinFreeBytes = 2L * 1024 * 1024 * 1024;
}

// "Files": the local file area and the storage profiles (doc 31 §1).
// Root: the local area; the thumbnail cache lives in "thumbnails" under it. Default: the app's data folder under the
// user's local application data, so a development checkout never writes into the repository.
// Profiles: "Files:Profiles:{id}:Type" (only "FileSystem" for now) and "Files:Profiles:{id}:Root". Without any profile,
// one file-system profile "local" at Root/blobs, today's layout. DefaultProfile (default "local") takes new originals.
// Credentials of later profile types come from configuration or secrets only.
// LegacyImages:Folder (env IPATH_LEGACY_IMAGES_DIR, mapped by the deploy files to Files__LegacyImages__Folder): the old PHP data folder,
// served read-only as the profile "legacy-images". Unset: the feature is off. It is not in Profiles, so nothing that lists the
// writable profiles (uploads, orphan sweep) ever sees it.
// Cache: the whole-file cache in front of a store that cannot read by range (V1a, doc 31). Folder (default Root/cache);
// DaysAfterLastAccess (default 5): the daily sweep removes entries not read for that long; MaxBytes (default 50 GB): a safety
// net, the least recently used entries go first when it is reached.
// Spool: STORE4, see SpoolSettings ("Files:Spool:Folder", "MaxBytes", "MinFreeBytes").
// UploadSessionsFolder (UPRES1, "Files:UploadSessionsFolder", default Root/uploads): the temp area of the resumable chunked upload, one folder per upload. A folder of its own, beside the spool and not inside it:
// the spool counts and sweeps everything under it for the write-behind uploads, and pending chunks must not fill its cap. It obeys the same overlap rule as the spool.
public sealed record FileSettings(string Root, string DefaultProfile, IReadOnlyDictionary<string, FileSystemProfile> Profiles, BlobCacheSettings Cache, string? LegacyImagesFolder = null, SpoolSettings? SpoolOverride = null, string? UploadSessionsOverride = null)
{
    public SpoolSettings Spool => SpoolOverride ?? new SpoolSettings(Path.Combine(Root, "spool"));

    public string UploadSessionsFolder => UploadSessionsOverride ?? Path.Combine(Root, "uploads");

    public const string SectionName = "Files";
    public const string RootKey = "Files:Root";
    public const string LocalProfile = "local";
    public const string FileSystemType = "FileSystem";
    public const string LegacyImagesProfile = "legacy-images";

    public string ThumbnailRoot => Path.Combine(Root, "thumbnails");

    public static FileSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var root = section["Root"];
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPath", "files");
        }

        root = Path.GetFullPath(root);
        var profiles = new Dictionary<string, FileSystemProfile>(StringComparer.Ordinal);
        foreach (var profile in section.GetSection("Profiles").GetChildren())
        {
            if (!CaseImage.IsValidStorageProfileId(profile.Key))
            {
                throw new InvalidOperationException(
                    $"'{SectionName}:Profiles:{profile.Key}': a profile id is lower-case letters, digits and '-' (at most {CaseImage.StorageProfileIdMaxLength}).");
            }

            var type = profile["Type"] ?? FileSystemType;
            if (type != FileSystemType)
            {
                throw new InvalidOperationException($"'{SectionName}:Profiles:{profile.Key}:Type' must be '{FileSystemType}'.");
            }

            if (string.IsNullOrWhiteSpace(profile["Root"]))
            {
                throw new InvalidOperationException($"'{SectionName}:Profiles:{profile.Key}:Root' is required.");
            }

            profiles[profile.Key] = new FileSystemProfile(Path.GetFullPath(profile["Root"]!));
        }

        if (profiles.Count == 0)
        {
            profiles[LocalProfile] = new FileSystemProfile(Path.Combine(root, "blobs"));
        }

        var defaultProfile = section["DefaultProfile"] is { Length: > 0 } named ? named : LocalProfile;
        if (!profiles.ContainsKey(defaultProfile))
        {
            throw new InvalidOperationException($"'{SectionName}:DefaultProfile' names '{defaultProfile}', which is not a configured profile.");
        }

        var cache = section.GetSection("Cache");
        var folder = cache["Folder"] is { Length: > 0 } configured ? Path.GetFullPath(configured) : Path.Combine(root, "cache");
        var days = cache.GetValue("DaysAfterLastAccess", BlobCacheSettings.DefaultDays);
        var maxBytes = cache.GetValue("MaxBytes", BlobCacheSettings.DefaultMaxBytes);
        if (days < 1 || maxBytes < 1)
        {
            throw new InvalidOperationException($"'{SectionName}:Cache:DaysAfterLastAccess' and '{SectionName}:Cache:MaxBytes' must be positive.");
        }

        var spoolSection = section.GetSection("Spool");
        var spool = new SpoolSettings(
            spoolSection["Folder"] is { Length: > 0 } spoolFolder ? Path.GetFullPath(spoolFolder) : Path.Combine(root, "spool"),
            spoolSection.GetValue("MaxBytes", SpoolSettings.DefaultMaxBytes),
            spoolSection.GetValue("MinFreeBytes", SpoolSettings.DefaultMinFreeBytes));
        if (spool.MaxBytes < 1 || spool.MinFreeBytes < 0)
        {
            throw new InvalidOperationException($"'{SectionName}:Spool:MaxBytes' must be positive and '{SectionName}:Spool:MinFreeBytes' must not be negative.");
        }

        var overlapping = new[] { folder, Path.Combine(root, "thumbnails") }.Concat(profiles.Values.Select(p => p.Root))
            .Any(other => IsSameOrInside(spool.Folder, other) || IsSameOrInside(other, spool.Folder));
        if (overlapping)
        {
            throw new InvalidOperationException($"'{SectionName}:Spool:Folder' must be a folder of its own: it must not lie inside or contain the cache, the thumbnails or a profile root (those are swept; the spool holds files that are not stored anywhere else yet).");
        }

        var sessionsFolder = section["UploadSessionsFolder"] is { Length: > 0 } configuredSessions && !string.IsNullOrWhiteSpace(configuredSessions) ? Path.GetFullPath(configuredSessions) : Path.Combine(root, "uploads");
        var overlappingSessions = new[] { folder, Path.Combine(root, "thumbnails"), spool.Folder }.Concat(profiles.Values.Select(p => p.Root))
            .Any(other => IsSameOrInside(sessionsFolder, other) || IsSameOrInside(other, sessionsFolder));
        if (overlappingSessions)
        {
            throw new InvalidOperationException($"'{SectionName}:UploadSessionsFolder' must be a folder of its own: it must not lie inside or contain the cache, the thumbnails, the spool or a profile root (those are swept or counted; this folder holds uploads that are not stored anywhere else yet).");
        }

        var legacyImages = section["LegacyImages:Folder"] is { Length: > 0 } share && !string.IsNullOrWhiteSpace(share) ? Path.GetFullPath(share) : null;
        var settings = new FileSettings(root, defaultProfile, profiles, new BlobCacheSettings(folder, days, maxBytes), legacyImages, spool, sessionsFolder);
        settings.RefuseWritableFoldersOnTheShare();
        return settings;
    }

    // Thumbnails, converted versions, the cache and every writable profile live outside the read-only share, so nothing of
    // ours can ever be written onto it; a configuration that puts one there does not start. The other way round as well: the
    // share inside a folder that is swept (cache, thumbnails, a profile root) would have its files deleted by age or as orphans.
    private void RefuseWritableFoldersOnTheShare()
    {
        if (LegacyImagesFolder is not { } share)
        {
            return;
        }

        var writable = new[] { Root, ThumbnailRoot, Cache.Folder, Spool.Folder, UploadSessionsFolder }.Concat(Profiles.Values.Select(p => p.Root));
        var swept = new[] { ThumbnailRoot, Cache.Folder, Spool.Folder, UploadSessionsFolder }.Concat(Profiles.Values.Select(p => p.Root));
        if (writable.Any(path => IsSameOrInside(path, share)) || swept.Any(path => IsSameOrInside(share, path)))
        {
            throw new InvalidOperationException(
                $"'{SectionName}:LegacyImages:Folder' is read-only: {SectionName}:Root, the cache folder and every profile root must lie outside it, and it must not lie inside the cache folder, the thumbnail folder or a profile root.");
        }
    }

    internal static bool IsSameOrInside(string path, string folder)
    {
        var inside = Resolved(path);
        var outer = Resolved(folder);
        var prefix = Path.EndsInDirectorySeparator(outer) ? outer : outer + Path.DirectorySeparatorChar;
        return string.Equals(inside, outer, StringComparison.OrdinalIgnoreCase) || inside.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // The folder a link points at, when the folder itself is a link; links higher up the path are not followed.
    private static string Resolved(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            return new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true) is { } target ? Path.TrimEndingDirectorySeparator(target.FullName) : full;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }
}
