using System.Collections.Concurrent;
using ImageMagick;
using ImageMagick.Drawing;
using ImageMagick.Formats;
using iPath.Application.Files;
using iPath.Domain.Cases;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// Image work with Magick.NET (Apache-2.0): jpg, png, gif, bmp, tif and webp in, JPEG thumbnails out.
public static class MagickSetup
{
    // An original larger than either is served as the placeholder, checked before it is decoded. A slide photo is far
    // below both; whole-slide images are not rendered here.
    public const long MaxOriginalBytes = 64L * 1024 * 1024;

    public const ulong MaxPixels = 100_000_000;

    private static readonly Lazy<bool> Configured = new(() =>
    {
        // ImageMagick's own limits, process-wide, as the backstop behind MaxPixels against decompression bombs.
        ResourceLimits.Width = 30_000;
        ResourceLimits.Height = 30_000;
        ResourceLimits.Area = 256_000_000;
        ResourceLimits.Memory = 1024UL * 1024 * 1024;
        ResourceLimits.Disk = 1024UL * 1024 * 1024;
        ResourceLimits.Time = 60;
        return true;
    });

    // Decoding work (thumbnails, upload inspection) runs at most this many at a time, process-wide.
    public static readonly SemaphoreSlim Decoding = new(Environment.ProcessorCount, Environment.ProcessorCount);

    // Originals held in memory for a thumbnail at one time, process-wide: the bound is what the decode slots allowed (every
    // slot holding an original of MaxOriginalBytes).
    public static readonly OriginalBufferBudget OriginalBuffers = new(Environment.ProcessorCount * (int)(MaxOriginalBytes / OriginalBufferBudget.UnitBytes));

    public static void EnsureConfigured() => _ = Configured.Value;

    // The decoder is chosen from the stored content type, never sniffed, so no other ImageMagick coder (text, svg, msl,
    // …) ever reads a blob.
    public static MagickFormat FormatOf(string contentType) => contentType switch
    {
        "image/jpeg" => MagickFormat.Jpeg,
        "image/png" => MagickFormat.Png,
        "image/gif" => MagickFormat.Gif,
        "image/bmp" => MagickFormat.Bmp,
        "image/tiff" => MagickFormat.Tiff,
        "image/webp" => MagickFormat.WebP,
        _ => throw new ArgumentOutOfRangeException(nameof(contentType), contentType, "Not an allowed image type."),
    };
}

// Thumbnails are made on first request and kept under FileSettings.ThumbnailRoot as {imageId}-{size}.jpg; the name comes
// from the id and the fixed size only. A thumbnail is rebuildable, so there is no queue: concurrent first requests may
// both render, and the second move simply replaces the first file. Rendering is bounded to the processor count.
public sealed class MagickThumbnails(FileSettings settings, IBlobStorage blobs, UploadLimits limits, ILogger<MagickThumbnails> logger) : IThumbnails
{
    // Renders that failed for a reason that will not go away (unreadable, over a limit), per image and size: a broken slide is
    // decoded once, not on every request. Forgotten when the image is deleted and, at the bound, all at once.
    private const int MaxRememberedFailures = 10_000;

    private readonly ConcurrentDictionary<(Guid ImageId, int Size), byte> _failed = new();
    private int _renderAttempts;
    private int _tileDecodes;

    // How many renders and how many slide tiles were decoded since the host started (the tests read them).
    public int RenderAttempts => Volatile.Read(ref _renderAttempts);

    public int TileDecodes => Volatile.Read(ref _tileDecodes);

    public async Task<Stream?> OpenAsync(Guid imageId, CaseDocumentKind kind, string storageProfileId, string blobKey, string contentType, ThumbnailSize size, CancellationToken ct)
    {
        var path = Path.Combine(settings.ThumbnailRoot, $"{imageId:N}-{(int)size}.jpg");
        if (Open(path) is { } cached)
        {
            return cached;
        }

        if (_failed.ContainsKey((imageId, (int)size)))
        {
            return null;
        }

        await using var original = await blobs.OpenReadAsync(storageProfileId, blobKey, ct);
        if (original is null)
        {
            return null;
        }

        // The original is read from storage (a slow share for the legacy images) before a decode slot is taken, so a slow
        // read never stalls renders that have their bytes. What a buffered original may take is bounded by a byte budget (the
        // memory the decode slots allowed), not by those slots.
        Interlocked.Increment(ref _renderAttempts);
        byte[]? buffer = null;
        var reserved = 0;
        byte[]? thumbnail;
        try
        {
            if (kind != CaseDocumentKind.Wsi)
            {
                reserved = await MagickSetup.OriginalBuffers.ReserveAsync(original.CanSeek ? Math.Min(original.Length, MagickSetup.MaxOriginalBytes) : MagickSetup.MaxOriginalBytes, ct);
                buffer = await BufferAsync(original, ct);
                if (buffer is null)
                {
                    logger.LogWarning("Image {ImageId} is larger than {MaxBytes} bytes; placeholder served", imageId, MagickSetup.MaxOriginalBytes);
                    Remember(imageId, size);
                    return null;
                }
            }

            await MagickSetup.Decoding.WaitAsync(ct);
            try
            {
                if (buffer is null)
                {
                    thumbnail = MagickWsiThumbnail.Render(original, contentType, (uint)size, limits.UncompressedLimit, () => Interlocked.Increment(ref _tileDecodes));
                    if (thumbnail is null)
                    {
                        logger.LogWarning("Slide {ImageId} has no level a thumbnail can be made from; placeholder served", imageId);
                        Remember(imageId, size);
                        return null;
                    }
                }
                else
                {
                    thumbnail = Render(buffer, contentType, (uint)size);
                    if (thumbnail is null)
                    {
                        logger.LogWarning("Image {ImageId} has more than {MaxPixels} pixels; placeholder served", imageId, MagickSetup.MaxPixels);
                        Remember(imageId, size);
                        return null;
                    }
                }
            }
            finally
            {
                MagickSetup.Decoding.Release();
            }
        }
        catch (Exception e) when (e is MagickException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
            logger.LogWarning("Image {ImageId} could not be read as {ContentType} ({Error})", imageId, contentType, e.GetType().Name);
            Remember(imageId, size);
            return null;
        }
        finally
        {
            if (reserved > 0)
            {
                MagickSetup.OriginalBuffers.Release(reserved);
            }
        }

        Directory.CreateDirectory(settings.ThumbnailRoot);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, thumbnail, ct);
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException e)
        {
            // The cache is an optimisation: a failed write still serves the rendered thumbnail.
            logger.LogWarning("Thumbnail of image {ImageId} not cached ({Error})", imageId, e.GetType().Name);
        }
        finally
        {
            File.Delete(temporary);
        }

        return new MemoryStream(thumbnail, writable: false);
    }

    public void Delete(Guid imageId)
    {
        foreach (var size in ThumbnailSizes.All)
        {
            _failed.TryRemove((imageId, (int)size), out _);
        }

        if (!Directory.Exists(settings.ThumbnailRoot))
        {
            return;
        }

        foreach (var size in ThumbnailSizes.All)
        {
            File.Delete(Path.Combine(settings.ThumbnailRoot, $"{imageId:N}-{(int)size}.jpg"));
        }
    }

    private void Remember(Guid imageId, ThumbnailSize size)
    {
        if (_failed.Count >= MaxRememberedFailures)
        {
            _failed.Clear();
        }

        _failed[(imageId, (int)size)] = 0;
    }

    // Null when the original is larger than MaxOriginalBytes.
    private static async Task<byte[]?> BufferAsync(Stream original, CancellationToken ct)
    {
        if (original.CanSeek && original.Length > MagickSetup.MaxOriginalBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await original.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MagickSetup.MaxOriginalBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    // Null when the original declares more than MaxPixels: read from the header before anything is decoded.
    private static byte[]? Render(byte[] original, string contentType, uint size)
    {
        MagickSetup.EnsureConfigured();
        var format = MagickSetup.FormatOf(contentType);
        var info = new MagickImageInfo(original, new MagickReadSettings { Format = format });
        if ((ulong)info.Width * info.Height > MagickSetup.MaxPixels)
        {
            return null;
        }

        var read = new MagickReadSettings { Format = format, FrameIndex = 0, FrameCount = 1 };
        if (format == MagickFormat.Jpeg)
        {
            // libjpeg decodes at 1/2, 1/4 or 1/8 scale, as long as the result still covers the thumbnail box.
            read.Defines = new JpegReadDefines { Size = new MagickGeometry(size, size) };
        }

        using var image = new MagickImage(original, read);
        image.AutoOrient();
        image.Thumbnail(new MagickGeometry(size, size) { Greater = true });
        image.BackgroundColor = MagickColors.White;
        image.Alpha(AlphaOption.Remove);
        image.Strip();
        image.Quality = 85;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static FileStream? Open(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }
}

// The header of a stored upload, read with the decoder of its sniffed type (never another coder): its pixel count
// against MaxPixels, and whether that decoder can read it at all.
public sealed class MagickImageInspector(IBlobStorage blobs) : IImageInspector
{
    public async Task<ImageInspection> InspectAsync(string storageProfileId, string blobKey, string contentType, CancellationToken ct)
    {
        await using var content = await blobs.OpenReadAsync(storageProfileId, blobKey, ct);
        if (content is null)
        {
            return ImageInspection.Unreadable;
        }

        MagickSetup.EnsureConfigured();
        await MagickSetup.Decoding.WaitAsync(ct);
        try
        {
            var info = new MagickImageInfo(content, new MagickReadSettings { Format = MagickSetup.FormatOf(contentType) });
            if (info.Width == 0 || info.Height == 0)
            {
                return ImageInspection.Unreadable;
            }

            return (ulong)info.Width * info.Height > MagickSetup.MaxPixels ? ImageInspection.TooManyPixels : ImageInspection.Ok;
        }
        catch (MagickException)
        {
            return ImageInspection.Unreadable;
        }
        finally
        {
            MagickSetup.Decoding.Release();
        }
    }
}

// The maintainer's finding 7: calm and intentional, not a broken image. A light grey field with a small picture icon in a darker
// grey, the same colours and icon as the UI's "Image not available" tile (CaseGallery.vue). Drawn without text, so it
// needs no font and no language.
public sealed class MagickImagePlaceholder : IImagePlaceholder
{
    public const string Background = "#eef0f3";
    public const string Ink = "#9aa1ab";

    private readonly Lazy<byte[]> _png = new(Render);

    public ReadOnlyMemory<byte> Png => _png.Value;

    private static byte[] Render()
    {
        MagickSetup.EnsureConfigured();
        using var image = new MagickImage(new MagickColor(Background), 320, 240);
        var ink = new MagickColor(Ink);
        new Drawables()
            .StrokeColor(ink)
            .StrokeWidth(4)
            .FillColor(MagickColors.Transparent)
            .RoundRectangle(126, 94, 194, 146, 6, 6)
            .StrokeWidth(0)
            .FillColor(ink)
            .Polygon(new PointD(134, 140), new PointD(152, 118), new PointD(164, 131), new PointD(172, 123), new PointD(186, 140))
            .Circle(176, 108, 176, 102)
            .Draw(image);
        return image.ToByteArray(MagickFormat.Png);
    }
}
