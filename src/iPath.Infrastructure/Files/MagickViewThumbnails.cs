using ImageMagick;
using iPath.Application.Files;
using iPath.Domain.Cases;

namespace iPath.Infrastructure.Files;

// VIEW1: the small picture a comment carries of its view. The browser sends a JPEG of what the viewer showed; this checks it (base64,
// at most 24 KB, a JPEG, at most 200 x 200 px), fits it into 150 x 150 px and encodes it again without metadata, so only bytes made here
// are stored. The decoder is JPEG whatever the bytes say, and runs in a decode slot like every other decode.
public sealed class MagickViewThumbnails : IViewThumbnails
{
    public const uint MaxAcceptedSide = 200;

    public const uint StoredSide = 150;

    private const int Quality = 80;

    public async Task<string?> NormalizeAsync(string base64, CancellationToken ct)
    {
        // 4 characters carry 3 bytes: more than this cannot be 24 KB.
        if (base64.Length > ViewRegion.MaxThumbnailChars)
        {
            return null;
        }

        var bytes = new byte[ViewRegion.MaxThumbnailBytes + 3];
        if (!Convert.TryFromBase64String(base64, bytes, out var length) || length is 0 or > ViewRegion.MaxThumbnailBytes)
        {
            return null;
        }

        if (length < 3 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
        {
            return null;
        }

        MagickSetup.EnsureConfigured();
        await MagickSetup.Decoding.WaitAsync(ct);
        try
        {
            var picture = bytes.AsSpan(0, length).ToArray();
            var settings = new MagickReadSettings { Format = MagickFormat.Jpeg };
            var info = new MagickImageInfo(picture, settings);
            if (info.Width == 0 || info.Height == 0 || info.Width > MaxAcceptedSide || info.Height > MaxAcceptedSide)
            {
                return null;
            }

            using var image = new MagickImage(picture, settings);
            image.AutoOrient();
            image.Resize(new MagickGeometry(StoredSide, StoredSide) { Greater = true });
            image.Strip();
            image.Quality = Quality;
            var result = image.ToByteArray(MagickFormat.Jpeg);
            return result.Length > ViewRegion.MaxThumbnailBytes ? null : Convert.ToBase64String(result);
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
