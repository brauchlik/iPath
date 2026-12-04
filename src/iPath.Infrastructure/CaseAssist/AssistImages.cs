using ImageMagick;
using iPath.Application.CaseAssist;
using iPath.Application.Files;
using iPath.Infrastructure.Files;

namespace iPath.Infrastructure.CaseAssist;

// The picture a model sees: the cached "large" thumbnail (a JPEG), cut to the edge, quality 80, every profile and tag removed (EXIF may hold a place,
// a device or a name). Made in memory and never written.
public sealed class AssistImages(IThumbnails thumbnails) : IAssistImages
{
    private const uint Quality = 80;

    public async Task<ReadOnlyMemory<byte>?> PrepareAsync(AssistImageSource image, int edge, CancellationToken ct)
    {
        await using var stream = await thumbnails.OpenAsync(image.ImageId, image.Kind, image.StorageProfileId, image.BlobKey, image.ContentType, ThumbnailSize.Large, ct);
        if (stream is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        MagickSetup.EnsureConfigured();
        await MagickSetup.Decoding.WaitAsync(ct);
        try
        {
            using var picture = new MagickImage(buffer.ToArray(), new MagickReadSettings { Format = MagickFormat.Jpeg });
            picture.Resize(new MagickGeometry((uint)edge, (uint)edge) { Greater = true });
            picture.Strip();
            picture.Quality = Quality;
            picture.Format = MagickFormat.Jpeg;
            return picture.ToByteArray();
        }
        catch (MagickException)
        {
            return null;
        }
        finally
        {
            MagickSetup.Decoding.Release();
        }
    }
}
