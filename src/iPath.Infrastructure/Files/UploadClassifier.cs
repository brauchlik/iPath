using iPath.Application.Files;
using iPath.Domain.Cases;

namespace iPath.Infrastructure.Files;

// F1: the kind of a stored upload, from its content (TIFF directory, zip directory and descriptor), never its name.
// A TIFF with a pyramid is a Wsi and skips the pixel limit of plain images (its levels are decoded one page at a time,
// see MagickThumbnails); every other known image is inspected as in CE1.
public sealed class UploadClassifier(IBlobStorage blobs, IImageInspector inspector, UploadLimits limits) : IUploadClassifier
{
    public async Task<UploadClassification> ClassifyAsync(string storageProfileId, string blobKey, string? imageType, string fileType, CancellationToken ct)
    {
        if (imageType is not null)
        {
            if (imageType == "image/tiff" && await IsPyramidTiffAsync(storageProfileId, blobKey, ct))
            {
                return new UploadClassification(CaseDocumentKind.Wsi, imageType, ImageInspection.Ok);
            }

            return new UploadClassification(CaseDocumentKind.Image, imageType, await inspector.InspectAsync(storageProfileId, blobKey, imageType, ct));
        }

        if (fileType == "application/zip" && await IsDziZipAsync(storageProfileId, blobKey, ct))
        {
            return new UploadClassification(CaseDocumentKind.Wsi, fileType, ImageInspection.Ok);
        }

        return new UploadClassification(CaseDocumentKind.File, fileType, ImageInspection.Ok);
    }

    public async Task<bool> HoldsSlideScanDataAsync(string storageProfileId, string blobKey, CancellationToken ct)
    {
        await using var content = await blobs.OpenReadAsync(storageProfileId, blobKey, ct);
        if (content is null || !content.CanSeek)
        {
            return false;
        }

        try
        {
            // Only the central directory is read (bounded entry count and name length), nothing is extracted.
            return ZipDirectory.Entries(content, DziZip.MaxEntries).Any(e => !e.IsDirectory && SlideScanFiles.IsScannerDataEntry(e.Name));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or OverflowException)
        {
            return false;
        }
    }

    private async Task<bool> IsPyramidTiffAsync(string profile, string key, CancellationToken ct)
    {
        await using var content = await blobs.OpenReadAsync(profile, key, ct);
        return content is not null && TiffPyramid.Read(content)?.IsPyramid == true;
    }

    private async Task<bool> IsDziZipAsync(string profile, string key, CancellationToken ct)
    {
        await using var content = await blobs.OpenReadAsync(profile, key, ct);
        return content is not null && DziZip.Inspect(content, limits.UncompressedLimit) is not null;
    }
}
