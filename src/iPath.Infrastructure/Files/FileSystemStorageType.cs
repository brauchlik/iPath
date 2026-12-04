using iPath.Application.Files;
using iPath.Domain.Common;
using iPath.Domain.Communities;

namespace iPath.Infrastructure.Files;

// The "FileSystem" profile type: blobs as files under a folder on this machine (LocalFolderBlobStore). A profile made in the admin area names an
// absolute folder; it must lie outside the cache, the thumbnails, the legacy image share and the folders of the profiles of the environment (and not
// contain them), so a sweep or a write of one can never reach another's files.
public sealed class FileSystemStorageType(FileSettings settings) : IStorageProfileType
{
    public const string RootField = "root";

    private static readonly StorageFieldInfo[] FieldList = [new(RootField, Required: true, StorageFieldKind.Path, MaxLength: 400)];

    public string Name => FileSettings.FileSystemType;

    public IReadOnlyList<StorageFieldInfo> Fields => FieldList;

    public bool HasSecret => false;

    public bool NeedsPlacement => false;

    public IReadOnlyList<string> LocationFields { get; } = [RootField];

    public Result<IReadOnlyDictionary<string, string>, Error> Normalize(IReadOnlyDictionary<string, string> fields)
    {
        var root = fields.GetValueOrDefault(RootField)?.Trim();
        if (string.IsNullOrEmpty(root) || root.Length > 400 || root.Any(char.IsControl))
        {
            return StorageErrors.Field(RootField, "Enter the folder, a full path.");
        }

        if (!Path.IsPathFullyQualified(root))
        {
            return StorageErrors.Field(RootField, "The folder must be a full path (it starts at the root of the disk).");
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (full == Path.GetPathRoot(full)?.TrimEnd(Path.DirectorySeparatorChar))
        {
            return StorageErrors.Field(RootField, "A whole disk cannot be a storage folder; use a folder on it.");
        }

        var taken = new List<string> { settings.Cache.Folder, settings.ThumbnailRoot, settings.Root, settings.Spool.Folder };
        taken.AddRange(settings.Profiles.Values.Select(p => p.Root));
        if (settings.LegacyImagesFolder is { } legacy)
        {
            taken.Add(legacy);
        }

        foreach (var other in taken)
        {
            if (FileSettings.IsSameOrInside(full, other) || FileSettings.IsSameOrInside(other, full))
            {
                return StorageErrors.Field(RootField, "This folder overlaps the server's own file area, its cache or another storage folder; choose a separate folder.");
            }
        }

        return new Dictionary<string, string> { [RootField] = full };
    }

    public Result<Unit, Error> ValidateSecret(string secret) => StorageErrors.SecretNotUsed;

    public IBlobStore Create(StorageProfileConfig config) => new LocalFolderBlobStore(new FileSystemProfile(config.Fields[RootField]));
}
