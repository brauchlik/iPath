using ImageMagick;

namespace iPath.Infrastructure.Files;

// The thumbnail of a stored whole-slide image (F1), made from its smallest level that still covers the box, never from
// the full-resolution level: a TIFF page chosen from the directory, or the tiles of one .dzi.zip level. Called inside
// MagickSetup.Decoding with the original's seekable stream; null when no level can be read within the limits.
public static class MagickWsiThumbnail
{
    // A level is assembled from at most this many tiles.
    private const int MaxTiles = 64;
    private const int MaxTileBytes = 16 * 1024 * 1024;

    // maxUncompressed: UploadLimits.UncompressedLimit, the same limit as the slide's classification and tile index.
    public static byte[]? Render(Stream original, string contentType, uint size, long maxUncompressed, Action? tileDecoded = null)
    {
        MagickSetup.EnsureConfigured();
        return contentType switch
        {
            "image/tiff" => RenderTiff(original, size),
            "application/zip" => RenderDzi(original, size, maxUncompressed, tileDecoded),
            _ => null,
        };
    }

    private static byte[]? RenderTiff(Stream original, uint size)
    {
        if (!original.CanSeek || TiffPyramid.Read(original) is not { } pyramid)
        {
            return null;
        }

        // The best level first; one that cannot be decoded gives way to the next larger, within the pixel limit.
        foreach (var page in pyramid.ThumbnailPages((int)size))
        {
            if ((ulong)page.Width * (ulong)page.Height > MagickSetup.MaxPixels)
            {
                return null;
            }

            original.Position = 0;
            try
            {
                var settings = new MagickReadSettings { Format = MagickFormat.Tiff, FrameIndex = (uint)page.Index, FrameCount = 1 };
                using var image = new MagickImage(original, settings);
                image.AutoOrient();
                image.Thumbnail(new MagickGeometry(size, size) { Greater = true });
                image.BackgroundColor = MagickColors.White;
                image.Alpha(AlphaOption.Remove);
                return Finish(image);
            }
            catch (MagickException)
            {
            }
        }

        return null;
    }

    private static byte[]? RenderDzi(Stream original, uint size, long maxUncompressed, Action? tileDecoded)
    {
        if (DziZip.Inspect(original, maxUncompressed) is not { } info)
        {
            return null;
        }

        var level = info.TopLevel;
        for (var candidate = 0; candidate <= info.TopLevel; candidate++)
        {
            if (Math.Max(info.LevelWidth(candidate), info.LevelHeight(candidate)) >= size)
            {
                level = candidate;
                break;
            }
        }

        if (info.Columns(level) * info.Rows(level) > MaxTiles)
        {
            return null;
        }

        var tiles = DziZip.LevelTiles(original, info, level);
        using var canvas = new MagickImage(MagickColors.White, (uint)info.LevelWidth(level), (uint)info.LevelHeight(level));
        var format = info.Format == "webp" ? MagickFormat.WebP : MagickFormat.Jpeg;
        foreach (var ((column, row), entry) in tiles)
        {
            if (ZipDirectory.ReadEntry(original, entry, MaxTileBytes) is not { } bytes)
            {
                return null;
            }

            var settings = new MagickReadSettings { Format = format };
            var declared = new MagickImageInfo(bytes, settings);
            var largest = (uint)(info.TileSize + (2 * info.Overlap));
            if (declared.Width > largest || declared.Height > largest)
            {
                return null;
            }

            tileDecoded?.Invoke();
            using var tile = new MagickImage(bytes, settings);
            var trimLeft = column > 0 ? (uint)info.Overlap : 0;
            var trimTop = row > 0 ? (uint)info.Overlap : 0;
            if (trimLeft >= tile.Width || trimTop >= tile.Height)
            {
                return null;
            }

            tile.Crop(new MagickGeometry((int)trimLeft, (int)trimTop, Math.Min(tile.Width - trimLeft, (uint)info.TileSize), Math.Min(tile.Height - trimTop, (uint)info.TileSize)));
            tile.ResetPage();
            canvas.Composite(tile, column * info.TileSize, row * info.TileSize, CompositeOperator.Over);
        }

        canvas.Thumbnail(new MagickGeometry(size, size) { Greater = true });
        return Finish(canvas);
    }

    private static byte[] Finish(MagickImage image)
    {
        image.Strip();
        image.Quality = 85;
        return image.ToByteArray(MagickFormat.Jpeg);
    }
}
