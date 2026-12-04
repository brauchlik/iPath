using System.Xml.Linq;
using iPath.Application.Files;
using iPath.Domain.Cases;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// The tiles of a stored .dzi.zip (V1a): the zip's central directory is read once per file and kept as a compact index
// (bounded: SizeLimit counts tiles, least recently used go first); a tile is then read by its byte range, with the bytes
// untouched (a deflated entry is inflated, never re-encoded). Only JPEG and WebP bytes leave this class.
public sealed class DziSlides(IBlobStorage blobs, UploadLimits limits, ILogger<DziSlides> logger) : IDziSlides, IDisposable
{
    public const int MaxCachedTiles = 2_000_000;
    private const int MaxTileBytes = 8 * 1024 * 1024;
    private const string DeepZoomNamespace = "http://schemas.microsoft.com/deepzoom/2008";

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Lazy<Task<SlideIndex?>>> _building = new();
    private readonly MemoryCache _indexes = new(new MemoryCacheOptions { SizeLimit = MaxCachedTiles });

    private readonly record struct TileEntry(long Offset, long CompressedSize, long Size, int Method, bool Webp);

    private sealed record SlideIndex(DziInfo Info, Dictionary<long, TileEntry> Tiles);

    public async Task<string?> DescriptorAsync(CaseImage file, string tilesUrl, CancellationToken ct)
    {
        if (await IndexAsync(file, ct) is not { } index)
        {
            return null;
        }

        var info = index.Info;
        var image = new XElement(
            XName.Get("Image", DeepZoomNamespace),
            new XAttribute("Url", tilesUrl),
            new XAttribute("Format", info.Format),
            new XAttribute("Overlap", info.Overlap),
            new XAttribute("TileSize", info.TileSize),
            new XElement(XName.Get("Size", DeepZoomNamespace), new XAttribute("Width", info.Width), new XAttribute("Height", info.Height)));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), image).ToString(SaveOptions.DisableFormatting);
    }

    public async Task<DziTile?> TileAsync(CaseImage file, DziTileAddress address, CancellationToken ct)
    {
        if (await IndexAsync(file, ct) is not { } index)
        {
            return null;
        }

        var info = index.Info;
        if (address.Level > info.TopLevel || address.Column >= info.Columns(address.Level) || address.Row >= info.Rows(address.Level)
            || !index.Tiles.TryGetValue(Key(address.Level, address.Column, address.Row), out var tile)
            || tile.Webp != (address.Extension == "webp"))
        {
            return null;
        }

        await using var content = await blobs.OpenReadAsync(file.StorageProfileId, file.BlobKey, ct);
        if (content is null || !content.CanSeek)
        {
            return null;
        }

        byte[]? bytes;
        try
        {
            bytes = ZipDirectory.ReadEntry(content, new ZipEntryInfo(string.Empty, tile.CompressedSize, tile.Size, tile.Offset, tile.Method, false), MaxTileBytes);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            logger.LogWarning("Tile {Level}/{Column}_{Row} of slide {FileId} is unreadable ({Error})", address.Level, address.Column, address.Row, file.Id, e.GetType().Name);
            return null;
        }

        return bytes is null ? null : SniffType(bytes) is { } type ? new DziTile(bytes, type) : null;
    }

    public void Forget(Guid fileId) => _indexes.Remove(fileId);

    public bool IsCached(Guid fileId) => _indexes.TryGetValue(fileId, out _);

    public void Dispose() => _indexes.Dispose();

    private static string? SniffType(byte[] bytes) => CaseImage.SniffContentType(bytes.AsSpan(0, Math.Min(bytes.Length, CaseImage.SniffLength))) switch
    {
        "image/jpeg" => "image/jpeg",
        "image/webp" => "image/webp",
        _ => null,
    };

    private static long Key(int level, int column, int row) => ((long)level << 42) | ((long)column << 21) | (long)row;

    // Concurrent first requests of one file (a viewer asks for many tiles at once) share one build of the directory.
    private async Task<SlideIndex?> IndexAsync(CaseImage file, CancellationToken ct)
    {
        if (_indexes.TryGetValue(file.Id, out SlideIndex? known))
        {
            return known;
        }

        var building = _building.GetOrAdd(file.Id, _ => new Lazy<Task<SlideIndex?>>(() => BuildAsync(file)));
        try
        {
            return await building.Value.WaitAsync(ct);
        }
        finally
        {
            if (building.Value.IsCompleted)
            {
                _building.TryRemove(new KeyValuePair<Guid, Lazy<Task<SlideIndex?>>>(file.Id, building));
            }
        }
    }

    // Not tied to the request that started it: the others wait for the same result.
    private async Task<SlideIndex?> BuildAsync(CaseImage file)
    {
        await using var content = await blobs.OpenReadAsync(file.StorageProfileId, file.BlobKey, CancellationToken.None);
        if (content is null || !content.CanSeek)
        {
            return null;
        }

        SlideIndex? index;
        try
        {
            index = Build(content, limits.UncompressedLimit);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            logger.LogWarning("Directory of slide {FileId} is unreadable ({Error})", file.Id, e.GetType().Name);
            return null;
        }

        if (index is not null)
        {
            _indexes.Set(file.Id, index, new MemoryCacheEntryOptions { Size = Math.Max(1, index.Tiles.Count), SlidingExpiration = TimeSpan.FromHours(1) });
        }

        return index;
    }

    private static SlideIndex? Build(Stream zip, long maxUncompressed)
    {
        if (DziZip.Inspect(zip, maxUncompressed) is not { } info)
        {
            return null;
        }

        var tiles = new Dictionary<long, TileEntry>();
        foreach (var (level, column, row, extension, entry) in DziZip.Tiles(zip, info))
        {
            if (level <= info.TopLevel && column < info.Columns(level) && row < info.Rows(level))
            {
                tiles[Key(level, column, row)] = new TileEntry(entry.LocalHeaderOffset, entry.CompressedSize, entry.UncompressedSize, entry.Method, extension == "webp");
            }
        }

        return new SlideIndex(info, tiles);
    }
}
