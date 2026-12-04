using iPath.Application.Files;
using iPath.Domain.Cases;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// The files of deleted image rows (CE1: an image removed from a case, a discarded draft): the original in its storage
// profile and the cached thumbnails. Called by AppDbContext only after the delete is committed, so a rolled-back delete
// never loses a file; a failure here leaves an orphan file (logged with the image id), never a row without its file.
public sealed class ImageFileCleanup(IBlobStorage blobs, IThumbnails thumbnails, IDziSlides slides, ILogger<ImageFileCleanup> logger)
{
    public async Task DeleteAsync(IReadOnlyList<CaseImage> images, CancellationToken ct)
    {
        foreach (var image in images)
        {
            try
            {
                thumbnails.Delete(image.Id);
                slides.Forget(image.Id);
                if (image.HasOriginal && !blobs.IsReadOnly(image.StorageProfileId))
                {
                    await blobs.DeleteAsync(image.StorageProfileId, image.BlobKey, ct);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Files of deleted image {ImageId} not deleted ({Error})", image.Id, e.GetType().Name);
            }
        }
    }
}
