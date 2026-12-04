using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Google.Apis.Drive.v3;
using Google.Apis.Upload;
using iPath.Application.Files;
using Microsoft.Extensions.Logging;
using DriveFile = Google.Apis.Drive.v3.Data.File;

namespace iPath.Infrastructure.Files.Drive;

// How the store waits and how often it tries: the defaults are for Drive's rate limits (exponential, bounded); tests pass no waiting.
public sealed record DriveStoreOptions(int MaxTries = 6, int ChunkSizeBytes = 8 * 1024 * 1024, Func<TimeSpan, CancellationToken, Task>? Delay = null)
{
    public Func<TimeSpan, CancellationToken, Task> Wait => Delay ?? ((span, ct) => Task.Delay(span, ct));
}

// The adapter of a Google Drive profile (STORE1): files are stored under  root folder / community / group / "yyyy-MM-dd - case title" / original file name,
// so Workspace members can read them in Drive. The key stays the application's (cases/{case}/{file}); the Drive file id is kept in the index (ExternalBlob)
// and a read goes by that id, so a rename of a folder never breaks a read. iPath is the only writer: nothing is imported, scanned or trusted from Drive
// (a read checks the stored size and SHA-256). The adapter creates no sharing: access inside Drive is Google's, not iPath's.
// Folders are made on demand under a lock per folder and found in Drive first (a crashed earlier attempt), so a folder is never made twice. A file name is
// unique inside its case folder (short id suffix), a folder name inside its parent. Delete is for good (files.delete), never the trash.
public sealed class GoogleDriveBlobStore(
    string profileId,
    DriveService service,
    string rootFolderId,
    DriveIndex index,
    DriveStoreOptions options,
    ThrottledLog throttle,
    TimeProvider time,
    ILogger logger) : IPlacedBlobStore, IStorageSelfCheck, IBlobPresence
{
    public const string FolderMimeType = "application/vnd.google-apps.folder";

    private static readonly Regex KeyPattern = new("^cases/(?<case>[0-9a-f]{32})/(?<file>[0-9a-f]{32})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public string ProfileId => profileId;

    public DriveIndex Index => index;

    // STORE4: what the index holds for the key (Drive's own id, size and hash as iPath stored them), without a call to Drive.
    public async Task<BlobWritten?> FindAsync(string key, CancellationToken ct) =>
        await index.FindBlobAsync(profileId, key, ct) is { } held ? new BlobWritten(held.Size, held.Sha256) : null;

    public Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct) =>
        throw new InvalidOperationException("A Google Drive profile keeps files by community, group and case and needs a placement.");

    public async Task<BlobWritten> WriteAsync(string key, BlobPlacement placement, Stream content, CancellationToken ct)
    {
        var parsed = KeyPattern.Match(key);
        if (!parsed.Success || parsed.Groups["case"].Value != placement.CaseId.ToString("N"))
        {
            throw new ArgumentException("Not a blob key.", nameof(key));
        }

        var fileId = Guid.ParseExact(parsed.Groups["file"].Value, "N");

        // STORE3: the backup file of a case has the key of an image whose id is the case's own id (CaseImage.CaseJsonKeyFor); it keeps the reserved name.
        var isCaseJson = fileId == placement.CaseId;
        var caseFolder = await EnsureCaseFolderAsync(placement, ct);
        var wanted = DriveNames.Safe(placement.FileName, DriveNames.ShortId(fileId));
        var taken = DriveNames.Set((await index.FileNamesAsync(profileId, caseFolder, key, ct)).Append(DriveNames.CaseJsonName));
        var name = isCaseJson ? DriveNames.CaseJsonName : DriveNames.Unique(wanted, fileId, isFile: true, taken);
        var previous = await index.FindBlobAsync(profileId, key, ct);

        var uploaded = await UploadAsync(caseFolder, name, content, ct);
        try
        {
            await index.SaveBlobAsync(
                new ExternalBlob { ProfileId = profileId, BlobKey = key, FileId = uploaded.FileId, FolderId = caseFolder, Name = name, Size = uploaded.Size, Sha256 = uploaded.Sha256, CreatedOn = time.GetUtcNow() },
                ct);
        }
        catch
        {
            // A file without an index row can never be read or deleted again: remove it now.
            await TryDeleteFileAsync(uploaded.FileId);
            throw;
        }

        if (previous is not null && previous.FileId != uploaded.FileId)
        {
            // An overwrite of the same key replaced the content: the old file goes once the new one is in place.
            await TryDeleteFileAsync(previous.FileId);
        }

        return new BlobWritten(uploaded.Size, uploaded.Sha256);
    }

    public async Task<Stream?> OpenReadAsync(string key, CancellationToken ct)
    {
        CheckKey(key);
        var row = await index.FindBlobAsync(profileId, key, ct);
        if (row is null)
        {
            return null;
        }

        try
        {
            var stream = await CallAsync(
                async () =>
                {
                    var request = service.Files.Get(row.FileId);
                    request.SupportsAllDrives = true;
                    request.Alt = DriveBaseServiceRequest<DriveFile>.AltEnum.Media;
                    return await request.ExecuteAsStreamAsync(ct);
                },
                ct);
            return new VerifyingReadStream(stream, row.Size, row.Sha256);
        }
        catch (StorageException e) when (e.Reason == "NotFound")
        {
            throttle.Warn(logger, profileId, "FileMissing", "A file iPath stored is no longer in Drive");
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        CheckKey(key);
        var row = await index.FindBlobAsync(profileId, key, ct);
        if (row is null)
        {
            return;
        }

        try
        {
            await CallAsync(
                async () =>
                {
                    var request = service.Files.Delete(row.FileId);
                    request.SupportsAllDrives = true;
                    return await request.ExecuteAsync(ct);
                },
                ct);
        }
        catch (StorageException e) when (e.Reason == "NotFound")
        {
            // Gone already: nothing to delete.
        }

        await index.RemoveBlobAsync(profileId, key, ct);
    }

    // The admin's "Check profile": sign in, find the root folder, write a tiny object into it, read it back, delete it; the reason is named.
    public async Task<StorageCheckResult> CheckAsync(CancellationToken ct)
    {
        try
        {
            var root = await CallAsync(
                async () =>
                {
                    var request = service.Files.Get(rootFolderId);
                    request.Fields = "id,mimeType,trashed,capabilities(canAddChildren)";
                    request.SupportsAllDrives = true;
                    return await request.ExecuteAsync(ct);
                },
                ct);
            if (root.MimeType != FolderMimeType || root.Trashed == true)
            {
                return StorageCheckResult.Failure("FolderNotFound", "The root folder id is not a folder (or it is in the trash).");
            }

            if (root.Capabilities?.CanAddChildren == false)
            {
                return StorageCheckResult.Failure("FolderNotWritable", "The user to act as may not add files to the root folder.");
            }

            var payload = System.Text.Encoding.ASCII.GetBytes("iPath storage check");
            var test = await UploadAsync(rootFolderId, $".ipath-check-{Guid.NewGuid():N}", new MemoryStream(payload), ct);
            try
            {
                var request = service.Files.Get(test.FileId);
                request.SupportsAllDrives = true;
                request.Alt = DriveBaseServiceRequest<DriveFile>.AltEnum.Media;
                await using var read = await CallAsync(async () => await request.ExecuteAsStreamAsync(ct), ct);
                using var copy = new MemoryStream();
                await read.CopyToAsync(copy, ct);
                if (!copy.ToArray().AsSpan().SequenceEqual(payload))
                {
                    return StorageCheckResult.Failure("ReadMismatch", "The test file read back differs from what was written.");
                }
            }
            finally
            {
                await TryDeleteFileAsync(test.FileId);
            }

            return StorageCheckResult.Success;
        }
        catch (StorageException e) when (e.Reason == "NotFound")
        {
            return StorageCheckResult.Failure("FolderNotFound", "The root folder was not found (wrong id, or the user to act as cannot see it).");
        }
        catch (StorageException e)
        {
            return StorageCheckResult.Failure(e.Reason, e.Message);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Text.Json.JsonException or Newtonsoft.Json.JsonException)
        {
            return StorageCheckResult.Failure("KeyInvalid", "The service account key could not be used.");
        }
    }

    // Renames a folder; the caller records the result.
    public Task RenameFolderAsync(string folderId, string newName, CancellationToken ct) =>
        CallAsync(
            async () =>
            {
                var request = service.Files.Update(new DriveFile { Name = newName }, folderId);
                request.SupportsAllDrives = true;
                request.Fields = "id";
                return await request.ExecuteAsync(ct);
            },
            ct);

    // A folder with everything in it, for good. Gone already: no error.
    public async Task DeleteFolderAsync(string folderId, CancellationToken ct)
    {
        try
        {
            await CallAsync(
                async () =>
                {
                    var request = service.Files.Delete(folderId);
                    request.SupportsAllDrives = true;
                    return await request.ExecuteAsync(ct);
                },
                ct);
        }
        catch (StorageException e) when (e.Reason == "NotFound")
        {
        }
    }

    public async Task DeleteFileAsync(string fileId, CancellationToken ct) => await DeleteFolderAsync(fileId, ct);

    private static void CheckKey(string key)
    {
        if (!KeyPattern.IsMatch(key))
        {
            throw new ArgumentException("Not a blob key.", nameof(key));
        }
    }

    private async Task<string> EnsureCaseFolderAsync(BlobPlacement p, CancellationToken ct)
    {
        var community = await EnsureFolderAsync(ExternalFolder.CommunityKind, p.CommunityId, p.CommunityName, DriveNames.Safe(p.CommunityName, DriveNames.ShortId(p.CommunityId)), rootFolderId, ct);
        var group = await EnsureFolderAsync(ExternalFolder.GroupKind, p.GroupId, p.GroupName, DriveNames.Safe(p.GroupName, DriveNames.ShortId(p.GroupId)), community, ct);
        return await EnsureFolderAsync(ExternalFolder.CaseKind, p.CaseId, p.CaseTitle, DriveNames.CaseFolder(p.CaseDate, p.CaseTitle, p.CaseId), group, ct);
    }

    // The folder of an entity: the indexed one, else one found in Drive under the wanted name (the oldest; a crashed attempt may have made it), else a new one.
    private async Task<string> EnsureFolderAsync(string kind, Guid entityId, string sourceName, string wantedName, string parentId, CancellationToken ct)
    {
        var gate = _locks.GetOrAdd($"{kind}:{entityId:N}", _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (await index.FindFolderAsync(profileId, kind, entityId, ct) is { } known)
            {
                return known.FolderId;
            }

            var name = DriveNames.Unique(wantedName, entityId, isFile: false, DriveNames.Set(await index.FolderNamesAsync(profileId, parentId, entityId, ct)));
            var folderId = await FindFolderAsync(parentId, name, ct) ?? await CreateFolderAsync(parentId, name, ct);
            await index.SaveFolderAsync(
                new ExternalFolder { ProfileId = profileId, Kind = kind, EntityId = entityId, FolderId = folderId, ParentFolderId = parentId, Name = name, SourceName = DriveNames.Source(sourceName), CreatedOn = time.GetUtcNow() },
                ct);
            return folderId;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<string?> FindFolderAsync(string parentId, string name, CancellationToken ct)
    {
        var found = await CallAsync(
            async () =>
            {
                var request = service.Files.List();
                request.Q = $"'{Escape(parentId)}' in parents and name = '{Escape(name)}' and mimeType = '{FolderMimeType}' and trashed = false";
                request.Fields = "files(id,createdTime)";
                request.OrderBy = "createdTime";
                request.PageSize = 10;
                request.SupportsAllDrives = true;
                request.IncludeItemsFromAllDrives = true;
                return await request.ExecuteAsync(ct);
            },
            ct);
        if (found.Files is { Count: > 1 })
        {
            throttle.Warn(logger, profileId, "DuplicateFolder", "Two folders of one name were found in Drive; the oldest is used");
        }

        return found.Files?.FirstOrDefault()?.Id;
    }

    private async Task<string> CreateFolderAsync(string parentId, string name, CancellationToken ct)
    {
        var created = await CallAsync(
            async () =>
            {
                var request = service.Files.Create(new DriveFile { Name = name, MimeType = FolderMimeType, Parents = [parentId] });
                request.Fields = "id";
                request.SupportsAllDrives = true;
                return await request.ExecuteAsync(ct);
            },
            ct);
        return created.Id;
    }

    private sealed record Uploaded(string FileId, long Size, string Sha256);

    // A resumable upload. A seekable source (the copy in the cache) is hashed first and can be sent again after a failure; any other source is hashed as it
    // is sent and is sent once (the client library still resumes a chunk). A failed or cancelled upload leaves no file: Drive makes the file only when the
    // last chunk has arrived; a file that arrived but does not match is deleted again.
    private async Task<Uploaded> UploadAsync(string parentId, string name, Stream content, CancellationToken ct)
    {
        string? knownSha = null;
        var knownSize = 0L;
        if (content.CanSeek)
        {
            (knownSha, knownSize) = await HashAsync(content, ct);
        }

        for (var attempt = 1; ; attempt++)
        {
            content.Position = content.CanSeek ? 0 : content.Position;
            var hashing = content.CanSeek ? null : new HashingReadStream(content);
            try
            {
                var upload = service.Files.Create(new DriveFile { Name = name, Parents = [parentId] }, hashing ?? content, ContentTypeOf(name));
                upload.Fields = "id,size,sha256Checksum";
                upload.SupportsAllDrives = true;
                upload.ChunkSize = options.ChunkSizeBytes;
                var progress = await upload.UploadAsync(ct);
                if (progress.Status != UploadStatus.Completed)
                {
                    ct.ThrowIfCancellationRequested();
                    throw progress.Exception ?? new IOException("The upload did not complete.");
                }

                var file = upload.ResponseBody;
                var size = hashing?.Count ?? knownSize;
                var sha = hashing?.Sha256Hex ?? knownSha!;
                if ((file.Size is { } reported && reported != size) || (!string.IsNullOrEmpty(file.Sha256Checksum) && !string.Equals(file.Sha256Checksum, sha, StringComparison.OrdinalIgnoreCase)))
                {
                    await TryDeleteFileAsync(file.Id);
                    throw new StorageException("UploadMismatch", "Google Drive did not keep the bytes it was given.");
                }

                return new Uploaded(file.Id, size, sha);
            }
            catch (Exception e) when (DriveErrors.IsDriveCallFailure(e, ct))
            {
                var failure = DriveErrors.Classify(e);
                if (failure.Kind == DriveFailureKind.Transient && content.CanSeek && attempt < options.MaxTries)
                {
                    await options.Wait(Backoff(attempt), ct);
                    continue;
                }

                throw failure.ToException(e);
            }
        }
    }

    private static async Task<(string Sha256, long Size)> HashAsync(Stream content, CancellationToken ct)
    {
        content.Position = 0;
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        var size = 0L;
        int read;
        while ((read = await content.ReadAsync(buffer, ct)) > 0)
        {
            sha.AppendData(buffer, 0, read);
            size += read;
        }

        content.Position = 0;
        return (Convert.ToHexStringLower(sha.GetHashAndReset()), size);
    }

    // One call to Drive with the bounded retry: rate limits and 5xx are waited out (exponential), others fail at once with a named reason.
    private async Task<T> CallAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await call();
            }
            catch (Exception e) when (DriveErrors.IsDriveCallFailure(e, ct))
            {
                var failure = DriveErrors.Classify(e);
                if (failure.Kind == DriveFailureKind.Transient && attempt < options.MaxTries)
                {
                    await options.Wait(Backoff(attempt), ct);
                    continue;
                }

                if (failure.Kind != DriveFailureKind.NotFound)
                {
                    throttle.Warn(logger, profileId, failure.Reason, "Google Drive reported an error");
                }

                throw failure.ToException(e);
            }
        }
    }

    private async Task TryDeleteFileAsync(string fileId)
    {
        try
        {
            await DeleteFileAsync(fileId, CancellationToken.None);
        }
        catch (StorageException)
        {
            // Left in Drive; the sweep of orphans (DriveFolderSync) finds it by its missing index row only if it was indexed: logged, not hidden.
            throttle.Warn(logger, profileId, "DeleteFailed", "A file could not be deleted in Drive");
        }
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt - 1))) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    private static string ContentTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };
}
