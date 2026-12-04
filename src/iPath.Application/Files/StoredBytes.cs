using iPath.Application.Abstractions;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Files;

// The one definition of which files count against a storage quota: those whose bytes are in iPath's own store (an upload,
// an imported image with an attached original, a Moved one). OnShare, NotChecked, Missing and NeedsConversion rows
// are share files or placeholders; their Size is no cost to iPath, whatever it says.
public static class StoredBytes
{
    public static IQueryable<CaseImage> InStore(this IQueryable<CaseImage> images) =>
        images.Where(i => i.ContentHash != null || i.ImportStatus == LegacyImageStatus.Moved);

    public static Task<long> OfUserAsync(IAppDbContext db, string userKey, CancellationToken ct) =>
        db.CaseImages.InStore().Where(i => i.CreatedBy == userKey).SumAsync(i => i.Size, ct);
}
