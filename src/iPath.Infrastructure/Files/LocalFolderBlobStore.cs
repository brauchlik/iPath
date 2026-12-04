using System.Security.Cryptography;
using iPath.Application.Files;
using iPath.Domain.Cases;

namespace iPath.Infrastructure.Files;

// The adapter of a file-system profile: blobs as files under the profile's root, one file per key. Keys are checked against the one shape the application
// makes (CaseImage.IsValidBlobKey), and the resolved path must stay under the root, so no key reaches another folder.
public sealed class LocalFolderBlobStore(FileSystemProfile profile, string fileSuffix = "") : IBlobStore
{
    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            return Task.FromResult<Stream?>(null);
        }

        try
        {
            return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    // Written to a temporary file first and then moved, so a reader never sees half a blob. Hashed while writing, so the
    // hash is of exactly the bytes that were stored.
    public async Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var size = 0L;
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    sha256.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    size += read;
                }
            }

            File.Move(temporary, path, overwrite: true);
            return new BlobWritten(size, Convert.ToHexStringLower(sha256.GetHashAndReset()));
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        File.Delete(PathOf(key));
        return Task.CompletedTask;
    }

    public string PathOf(string key)
    {
        if (!CaseImage.IsValidBlobKey(key))
        {
            throw new ArgumentException("Not a blob key.", nameof(key));
        }

        var root = Path.GetFullPath(profile.Root);
        var path = Path.GetFullPath(Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar) + fileSuffix));
        // A root given with a trailing separator, or a drive root, already ends in one.
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new ArgumentException("Not a blob key.", nameof(key));
        }

        return path;
    }
}
