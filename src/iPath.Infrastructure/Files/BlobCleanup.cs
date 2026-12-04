using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// One per DI scope (one message): the blobs a handler wrote whose rows are not committed yet. AppDbContext forgets
// them after a committed save and deletes them when the save fails.
public sealed class PendingBlobs(IBlobStorage blobs, ILogger<PendingBlobs> logger) : IPendingBlobs
{
    private readonly List<(string ProfileId, string Key)> _pending = [];

    public void Add(string storageProfileId, string blobKey) => _pending.Add((storageProfileId, blobKey));

    public async Task DeleteAllAsync()
    {
        var pending = _pending.ToList();
        _pending.Clear();
        foreach (var (profileId, key) in pending)
        {
            if (blobs.IsReadOnly(profileId))
            {
                continue;
            }

            try
            {
                await blobs.DeleteAsync(profileId, key, CancellationToken.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The daily sweep (OrphanBlobCleanup) removes it later.
                logger.LogWarning("Uncommitted blob in storage profile {StorageProfileId} not deleted ({Error})", profileId, e.GetType().Name);
            }
        }
    }

    internal void Forget() => _pending.Clear();
}

// The daily sweep (CE1 fix round): blobs under "cases/" in the file-system profiles that no image row names. Files
// younger than a day are left alone, so an upload in flight is never touched; temporary files of an interrupted write
// are swept too.
internal sealed class OrphanBlobCleanup(FileSettings settings, TimeProvider time, ILogger<OrphanBlobCleanup> logger) : IDailyCleanup
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(1);

    public string Name => "OrphanBlobs";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var cutoff = (time.GetUtcNow() - MinimumAge).UtcDateTime;
        foreach (var (profileId, profile) in settings.Profiles)
        {
            var root = Path.GetFullPath(profile.Root);
            var cases = Path.Combine(root, "cases");
            if (!Directory.Exists(cases))
            {
                continue;
            }

            var known = (await db.CaseImages.AsNoTracking()
                    .Where(i => i.StorageProfileId == profileId)
                    .Select(i => i.BlobKey)
                    .ToListAsync(ct))
                .ToHashSet(StringComparer.Ordinal);
            var deleted = 0;
            foreach (var file in Directory.EnumerateFiles(cases, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var key = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
                if (File.GetLastWriteTimeUtc(file) > cutoff || (CaseImage.IsValidBlobKey(key) && known.Contains(key)))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                    deleted++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Orphan blob not deleted in storage profile {StorageProfileId} ({Error})", profileId, e.GetType().Name);
                }
            }

            logger.LogInformation("Orphan blob sweep deleted {Count} files in storage profile {StorageProfileId}", deleted, profileId);
        }
    }
}
