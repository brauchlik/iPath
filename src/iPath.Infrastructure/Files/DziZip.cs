using System.Globalization;
using System.Xml;

namespace iPath.Infrastructure.Files;

// What the descriptor says: Prefix is the folder and name the tiles live under ("slide_files/"), TopLevel the level of
// the full-resolution tiles.
public sealed record DziInfo(string Descriptor, string TilePrefix, long Width, long Height, int TileSize, int Overlap, string Format, int TopLevel)
{
    public long LevelWidth(int level) => ScaleDown(Width, TopLevel - level);

    public long LevelHeight(int level) => ScaleDown(Height, TopLevel - level);

    public long Columns(int level) => (LevelWidth(level) + TileSize - 1) / TileSize;

    public long Rows(int level) => (LevelHeight(level) + TileSize - 1) / TileSize;

    private static long ScaleDown(long size, int halvings) => Math.Max(1, (size + (1L << halvings) - 1) >> halvings);
}

// Recognition of a .dzi.zip by its structure (F1; doc 31 §3), never by its name: one descriptor "[folder/]name.dzi" and
// the tile tree "name_files/{level}/{column}_{row}.{jpg|jpeg|webp}" beside it. Only the central directory and the
// descriptor (at most 64 KiB, decompressed with a hard stop) are read; tiles are never opened here, nothing is
// extracted, and the entry count, the total declared size and the descriptor's numbers are all bounded, so a zip bomb
// or a hostile directory costs a few milliseconds. Every entry name must be a plain relative path.
public static class DziZip
{
    public const int MaxEntries = 300_000;
    public const int MaxDescriptorBytes = 64 * 1024;
    public const long MaxDimension = 1_000_000;
    private const string DeepZoomNamespace2008 = "http://schemas.microsoft.com/deepzoom/2008";
    private const string DeepZoomNamespace2009 = "http://schemas.microsoft.com/deepzoom/2009";

    // Null: not a .dzi.zip. maxUncompressed bounds the sum of the declared sizes.
    public static DziInfo? Inspect(Stream zip, long maxUncompressed)
    {
        if (!zip.CanSeek)
        {
            return null;
        }

        try
        {
            return InspectCore(zip, maxUncompressed);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or XmlException or FormatException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    // The tile entries of one level, by column and row.
    public static Dictionary<(int Column, int Row), ZipEntryInfo> LevelTiles(Stream zip, DziInfo info, int level)
    {
        var tiles = new Dictionary<(int, int), ZipEntryInfo>();
        foreach (var entry in ZipDirectory.Entries(zip, MaxEntries))
        {
            if (TryParseTile(entry.Name, info.TilePrefix, out var found, out var column, out var row, out _) && found == level)
            {
                tiles[(column, row)] = entry;
            }
        }

        return tiles;
    }

    // Every tile entry of the slide, with its address.
    public static IEnumerable<(int Level, int Column, int Row, string Extension, ZipEntryInfo Entry)> Tiles(Stream zip, DziInfo info)
    {
        foreach (var entry in ZipDirectory.Entries(zip, MaxEntries))
        {
            if (!entry.IsDirectory && TryParseTile(entry.Name, info.TilePrefix, out var level, out var column, out var row, out var extension))
            {
                yield return (level, column, row, extension, entry);
            }
        }
    }

    private static DziInfo? InspectCore(Stream zip, long maxUncompressed)
    {
        ZipEntryInfo? descriptor = null;
        long total = 0;
        foreach (var entry in ZipDirectory.Entries(zip, MaxEntries))
        {
            if (!IsPlainRelativePath(entry.Name) || entry.Encrypted || entry.UncompressedSize < 0 || entry.CompressedSize < 0)
            {
                return null;
            }

            total += entry.UncompressedSize;
            if (total > maxUncompressed)
            {
                return null;
            }

            if (!entry.IsDirectory && entry.Name.EndsWith(".dzi", StringComparison.OrdinalIgnoreCase) && entry.Name.Count(c => c == '/') <= 1)
            {
                if (descriptor is not null)
                {
                    return null;
                }

                descriptor = entry;
            }
        }

        if (descriptor is null)
        {
            return null;
        }

        var bytes = ZipDirectory.ReadEntry(zip, descriptor, MaxDescriptorBytes);
        if (bytes is null || ParseDescriptor(bytes, descriptor.Name) is not { } info)
        {
            return null;
        }

        return TilesAreConsistent(zip, info) ? info : null;
    }

    private static DziInfo? ParseDescriptor(byte[] bytes, string descriptorName)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDescriptorBytes };
        using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
        if (!reader.ReadToFollowing("Image") || reader.NamespaceURI is not (DeepZoomNamespace2008 or DeepZoomNamespace2009))
        {
            return null;
        }

        var tileSize = ParseInt(reader.GetAttribute("TileSize"));
        var overlap = ParseInt(reader.GetAttribute("Overlap"));
        var format = reader.GetAttribute("Format")?.ToLowerInvariant();
        if (!reader.ReadToDescendant("Size"))
        {
            return null;
        }

        var width = ParseInt(reader.GetAttribute("Width"));
        var height = ParseInt(reader.GetAttribute("Height"));
        if (tileSize is null or < 32 or > 4096 || overlap is null or < 0 || overlap > tileSize / 2
            || format is not ("jpg" or "jpeg" or "webp")
            || width is null or < 1 || height is null or < 1 || width > MaxDimension || height > MaxDimension)
        {
            return null;
        }

        var top = (int)Math.Ceiling(Math.Log2(Math.Max(width.Value, height.Value)));
        var slash = descriptorName.LastIndexOf('/');
        var folder = descriptorName[..(slash + 1)];
        var name = descriptorName[(slash + 1)..^".dzi".Length];
        if (name.Length == 0)
        {
            return null;
        }

        return new DziInfo(descriptorName, $"{folder}{name}_files/", width.Value, height.Value, tileSize.Value, overlap.Value, format, top);
    }

    // Every tile is inside its level's grid, and the top level is complete and free of duplicates.
    private static bool TilesAreConsistent(Stream zip, DziInfo info)
    {
        var columns = info.Columns(info.TopLevel);
        var rows = info.Rows(info.TopLevel);
        var topTiles = new HashSet<(int, int)>();
        foreach (var entry in ZipDirectory.Entries(zip, MaxEntries))
        {
            if (!entry.Name.StartsWith(info.TilePrefix, StringComparison.Ordinal) || entry.IsDirectory || IsBesideTheLevels(entry.Name, info.TilePrefix))
            {
                continue;
            }

            if (!TryParseTile(entry.Name, info.TilePrefix, out var level, out var column, out var row, out var extension)
                || level < 0 || level > info.TopLevel
                || column >= info.Columns(level) || row >= info.Rows(level)
                || !FormatMatches(info.Format, extension))
            {
                return false;
            }

            if (level == info.TopLevel && !topTiles.Add((column, row)))
            {
                return false;
            }
        }

        return topTiles.Count == columns * rows;
    }

    // Slide scanners and converters put a metadata file directly into "name_files/", beside the level folders; it is never a tile.
    private static bool IsBesideTheLevels(string name, string prefix) => name.IndexOf('/', prefix.Length) < 0;

    private static bool FormatMatches(string format, string extension) =>
        format == extension || (format is "jpg" or "jpeg" && extension is "jpg" or "jpeg");

    // "{prefix}{level}/{column}_{row}.{extension}"
    private static bool TryParseTile(string name, string prefix, out int level, out int column, out int row, out string extension)
    {
        (level, column, row, extension) = (0, 0, 0, string.Empty);
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = name.AsSpan(prefix.Length);
        var slash = rest.IndexOf('/');
        if (slash <= 0)
        {
            return false;
        }

        var file = rest[(slash + 1)..];
        var dot = file.LastIndexOf('.');
        var underscore = file.IndexOf('_');
        if (dot < 0 || underscore <= 0 || underscore > dot)
        {
            return false;
        }

        extension = file[(dot + 1)..].ToString().ToLowerInvariant();
        return int.TryParse(rest[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out level)
            && int.TryParse(file[..underscore], NumberStyles.None, CultureInfo.InvariantCulture, out column)
            && int.TryParse(file[(underscore + 1)..dot], NumberStyles.None, CultureInfo.InvariantCulture, out row);
    }

    // Relative, forward slashes, no empty or dot segments, no drive, no control characters.
    private static bool IsPlainRelativePath(string name)
    {
        if (name.Length == 0 || name[0] == '/' || name.Contains('\\') || name.Any(char.IsControl) || (name.Length > 1 && name[1] == ':'))
        {
            return false;
        }

        var segments = name.TrimEnd('/').Split('/');
        return segments.All(s => s.Length > 0 && s is not ("." or ".."));
    }

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
