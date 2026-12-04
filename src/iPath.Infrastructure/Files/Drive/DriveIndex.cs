using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Infrastructure.Files.Drive;

// The mapping of the Drive store: (profile, key) to the Drive file, and the folders of the layout. Every call has its own scope and saves at once: it is
// not part of the request's unit of work (the file is in Drive whether the request commits or not; the pending-blob rule deletes it when it does not).
public sealed class DriveIndex(IServiceScopeFactory scopes)
{
    public async Task<ExternalBlob?> FindBlobAsync(string profileId, string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<ExternalBlob>().AsNoTracking().SingleOrDefaultAsync(b => b.ProfileId == profileId && b.BlobKey == key, ct);
    }

    public async Task SaveBlobAsync(ExternalBlob blob, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.Set<ExternalBlob>().SingleOrDefaultAsync(b => b.ProfileId == blob.ProfileId && b.BlobKey == blob.BlobKey, ct);
        if (existing is null)
        {
            db.Set<ExternalBlob>().Add(blob);
        }
        else
        {
            (existing.FileId, existing.FolderId, existing.Name, existing.Size, existing.Sha256, existing.CreatedOn) = (blob.FileId, blob.FolderId, blob.Name, blob.Size, blob.Sha256, blob.CreatedOn);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveBlobAsync(string profileId, string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Set<ExternalBlob>().Where(b => b.ProfileId == profileId && b.BlobKey == key).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<string>> FileNamesAsync(string profileId, string folderId, string exceptKey, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<ExternalBlob>().AsNoTracking().Where(b => b.ProfileId == profileId && b.FolderId == folderId && b.BlobKey != exceptKey).Select(b => b.Name).ToListAsync(ct);
    }

    public async Task<ExternalFolder?> FindFolderAsync(string profileId, string kind, Guid entityId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<ExternalFolder>().AsNoTracking().SingleOrDefaultAsync(f => f.ProfileId == profileId && f.Kind == kind && f.EntityId == entityId, ct);
    }

    public async Task<IReadOnlyList<string>> FolderNamesAsync(string profileId, string parentFolderId, Guid exceptEntityId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Set<ExternalFolder>().AsNoTracking().Where(f => f.ProfileId == profileId && f.ParentFolderId == parentFolderId && f.EntityId != exceptEntityId).Select(f => f.Name).ToListAsync(ct);
    }

    public async Task SaveFolderAsync(ExternalFolder folder, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var existing = await db.Set<ExternalFolder>().SingleOrDefaultAsync(f => f.ProfileId == folder.ProfileId && f.Kind == folder.Kind && f.EntityId == folder.EntityId, ct);
        if (existing is null)
        {
            db.Set<ExternalFolder>().Add(folder);
        }
        else
        {
            (existing.FolderId, existing.ParentFolderId, existing.Name, existing.SourceName, existing.SyncAttempts, existing.SyncFailedOn, existing.SyncError) =
                (folder.FolderId, folder.ParentFolderId, folder.Name, folder.SourceName, folder.SyncAttempts, folder.SyncFailedOn, folder.SyncError);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveFolderAsync(string profileId, string kind, Guid entityId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Set<ExternalFolder>().Where(f => f.ProfileId == profileId && f.Kind == kind && f.EntityId == entityId).ExecuteDeleteAsync(ct);
    }
}
