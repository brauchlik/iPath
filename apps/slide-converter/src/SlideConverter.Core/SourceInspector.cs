using System.Buffers.Binary;

namespace SlideConverter;

public enum SourceKind
{
    /// <summary>The scanner stored JPEG; its quality and colour sampling were read from the JPEG headers.</summary>
    Jpeg,
    /// <summary>Nothing was lost by the scanner's own compression (the VSI path unpacks to a lossless intermediate).</summary>
    Lossless,
    /// <summary>Could not be told (JPEG 2000, an unusual file): the user's choice stands.</summary>
    Unknown,
}

/// <param name="JpegQuality">An estimate on the usual libjpeg scale (1 to 100), only for <see cref="SourceKind.Jpeg"/>.</param>
/// <param name="ChromaReduced">The colour is stored at a lower resolution than the brightness (4:2:0 or 4:2:2).</param>
public sealed record SourceInfo(SourceKind Kind, int? JpegQuality = null, bool? ChromaReduced = null)
{
    public static SourceInfo Lossless { get; } = new(SourceKind.Lossless);
    public static SourceInfo Unknown { get; } = new(SourceKind.Unknown);
}

/// <summary>
/// Looks at how the scanner file is compressed, so that the result never gets a higher quality than the source had (the maintainer, 4 Dec 2026:
/// "the details are not in the source anyway"). Reads only the first bytes of the picture data (a few hundred KB), never the whole file.
/// Any problem means "unknown": the inspection must never stop a conversion.
/// </summary>
public static class SourceInspector
{
    private const int HeadBytes = 256 * 1024;
    private const int MrxsScanBytes = 8 * 1024 * 1024;

    public static SourceInfo Inspect(SlideFormat format, string path)
    {
        try
        {
            return format switch
            {
                SlideFormat.Svs or SlideFormat.Ndpi => InspectTiff(path),
                SlideFormat.Mrxs => InspectMrxs(path),
                SlideFormat.Vsi => SourceInfo.Lossless,
                _ => SourceInfo.Unknown,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return SourceInfo.Unknown;
        }
    }

    /// <summary>The size of everything the scanner file consists of: the file, and for .vsi and .mrxs the folder next to it. What the result is compared with.</summary>
    public static long TotalBytes(SlideFormat format, string path)
    {
        var total = new FileInfo(path).Length;
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            var name = Path.GetFileNameWithoutExtension(path);
            var folder = format switch
            {
                SlideFormat.Vsi => Path.Combine(dir, "_" + name + "_"),
                SlideFormat.Mrxs => Path.Combine(dir, name),
                _ => null,
            };
            if (folder is not null && Directory.Exists(folder))
            {
                total += Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return total;
    }

    // ------------------------------------------------------------------ TIFF based (SVS, NDPI)

    private static SourceInfo InspectTiff(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var header = new byte[16];
        if (stream.Read(header, 0, 8) < 8)
        {
            return SourceInfo.Unknown;
        }
        var little = header[0] == 'I' && header[1] == 'I';
        if (!little && !(header[0] == 'M' && header[1] == 'M'))
        {
            return SourceInfo.Unknown;
        }
        ushort U16(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
        uint U32(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
        ulong U64(ReadOnlySpan<byte> b) => little ? BinaryPrimitives.ReadUInt64LittleEndian(b) : BinaryPrimitives.ReadUInt64BigEndian(b);
        var version = U16(header.AsSpan(2));
        var big = version == 43;
        long ifd;
        if (big)
        {
            stream.ReadExactly(header, 0, 8);
            ifd = (long)U64(header);
        }
        else if (version == 42)
        {
            ifd = U32(header.AsSpan(4));
        }
        else
        {
            return SourceInfo.Unknown;
        }

        stream.Seek(ifd, SeekOrigin.Begin);
        var countBytes = new byte[8];
        stream.ReadExactly(countBytes, 0, big ? 8 : 2);
        var count = big ? (long)U64(countBytes) : U16(countBytes);
        if (count is <= 0 or > 4096)
        {
            return SourceInfo.Unknown;
        }
        var entrySize = big ? 20 : 12;
        var entries = new byte[count * entrySize];
        stream.ReadExactly(entries);

        var compression = 0;
        long dataOffset = -1, tablesOffset = -1, tablesLength = 0;
        for (var i = 0; i < count; i++)
        {
            var e = entries.AsSpan((int)(i * entrySize), entrySize);
            var tag = U16(e);
            var type = U16(e[2..]);
            var n = big ? (long)U64(e[4..]) : U32(e[4..]);
            var valueField = big ? e[12..20] : e[8..12];
            switch (tag)
            {
                case 259:
                    compression = type == 3 ? U16(valueField) : (int)U32(valueField);
                    break;
                case 273 or 324:
                    dataOffset = FirstNumber(stream, little, big, type, n, valueField);
                    break;
                case 347:
                    tablesLength = n;
                    tablesOffset = big ? (long)U64(valueField) : U32(valueField);
                    if (n <= (big ? 8 : 4))
                    {
                        tablesOffset = -2;                       // stored inside the entry itself
                    }
                    break;
            }
        }
        if (compression != 7 || dataOffset < 0)
        {
            return SourceInfo.Unknown;                          // JPEG 2000 and the like: no JPEG headers to read
        }

        var probe = new JpegProbe();
        if (tablesOffset >= 0 && tablesLength is > 0 and < 65536)
        {
            var tables = new byte[tablesLength];
            stream.Seek(tablesOffset, SeekOrigin.Begin);
            stream.ReadExactly(tables);
            probe.Feed(tables);
        }
        var head = new byte[HeadBytes];
        stream.Seek(dataOffset, SeekOrigin.Begin);
        var read = stream.Read(head, 0, head.Length);
        probe.Feed(head.AsSpan(0, read));
        return probe.Result();
    }

    private static long FirstNumber(Stream stream, bool little, bool big, int type, long count, ReadOnlySpan<byte> valueField)
    {
        var size = type switch { 3 => 2, 4 => 4, 16 => 8, _ => 0 };
        if (size == 0 || count <= 0)
        {
            return -1;
        }
        ReadOnlySpan<byte> first;
        var buffer = new byte[8];
        if (size * count <= (big ? 8 : 4))
        {
            first = valueField;
        }
        else
        {
            var at = big
                ? (long)(little ? BinaryPrimitives.ReadUInt64LittleEndian(valueField) : BinaryPrimitives.ReadUInt64BigEndian(valueField))
                : (little ? BinaryPrimitives.ReadUInt32LittleEndian(valueField) : BinaryPrimitives.ReadUInt32BigEndian(valueField));
            var saved = stream.Position;
            stream.Seek(at, SeekOrigin.Begin);
            stream.ReadExactly(buffer, 0, size);
            stream.Seek(saved, SeekOrigin.Begin);
            first = buffer;
        }
        return size switch
        {
            2 => little ? BinaryPrimitives.ReadUInt16LittleEndian(first) : BinaryPrimitives.ReadUInt16BigEndian(first),
            4 => little ? BinaryPrimitives.ReadUInt32LittleEndian(first) : BinaryPrimitives.ReadUInt32BigEndian(first),
            _ => (long)(little ? BinaryPrimitives.ReadUInt64LittleEndian(first) : BinaryPrimitives.ReadUInt64BigEndian(first)),
        };
    }

    // ------------------------------------------------------------------ MIRAX

    /// <summary>The picture tiles are JPEG pieces in the .dat files of the folder next to the .mrxs: the first piece with headers in the biggest file tells.</summary>
    private static SourceInfo InspectMrxs(string path)
    {
        var folder = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        if (!Directory.Exists(folder))
        {
            return SourceInfo.Unknown;
        }
        // The label and overview pictures sit in small data files (with their own quality); the slide's tiles are in the biggest ones.
        foreach (var dat in Directory.EnumerateFiles(folder, "Data*.dat").OrderByDescending(f => new FileInfo(f).Length).Take(2))
        {
            using var stream = new FileStream(dat, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[MrxsScanBytes];
            var read = stream.Read(buffer, 0, buffer.Length);
            var span = buffer.AsSpan(0, read);
            for (var from = 0; from < span.Length - 4;)
            {
                var at = span[from..].IndexOf(new byte[] { 0xFF, 0xD8, 0xFF });
                if (at < 0)
                {
                    break;
                }
                var probe = new JpegProbe();
                probe.Feed(span[(from + at)..Math.Min(span.Length, from + at + 64 * 1024)]);
                if (probe.Result() is { Kind: SourceKind.Jpeg } found)
                {
                    return found;
                }
                from += at + 3;
            }
        }
        return SourceInfo.Unknown;
    }
}

/// <summary>Reads the quantisation tables and the sampling out of JPEG headers (one stream, or a tables stream followed by a tile).</summary>
public sealed class JpegProbe
{
    // The standard luminance table of the JPEG standard (Annex K), in the zigzag order the file stores it. Quality n scales it.
    private static readonly int[] StandardLuminance =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40,
        26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87,
        95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99,
    ];

    private int[]? _luminance;
    private (int H, int V)? _luma;
    private (int H, int V)? _chroma;

    /// <summary>Reads the markers of one stream (until the picture data starts). Streams fed one after the other add up.</summary>
    public void Feed(ReadOnlySpan<byte> data)
    {
        var i = 0;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8)
        {
            i = 2;
        }
        while (i + 4 <= data.Length)
        {
            if (data[i] != 0xFF)
            {
                return;
            }
            var marker = data[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }
            if (marker == 0xD9 || marker == 0xDA)
            {
                return;
            }
            var length = (data[i + 2] << 8) | data[i + 3];
            if (length < 2 || i + 2 + length > data.Length)
            {
                return;
            }
            var segment = data.Slice(i + 4, length - 2);
            if (marker == 0xDB)
            {
                ReadQuantisation(segment);
            }
            else if (marker is 0xC0 or 0xC1 or 0xC2 && segment.Length >= 6 + 3 * 3)
            {
                var components = segment[5];
                if (components >= 3)
                {
                    _luma = (segment[7] >> 4, segment[7] & 15);
                    _chroma = (segment[10] >> 4, segment[10] & 15);
                }
            }
            i += 2 + length;
        }
    }

    private void ReadQuantisation(ReadOnlySpan<byte> segment)
    {
        var j = 0;
        while (j < segment.Length)
        {
            var precision = segment[j] >> 4;
            var id = segment[j] & 15;
            j++;
            var size = precision == 0 ? 64 : 128;
            if (j + size > segment.Length)
            {
                return;
            }
            if (id == 0 && _luminance is null)
            {
                var table = new int[64];
                for (var k = 0; k < 64; k++)
                {
                    table[k] = precision == 0 ? segment[j + k] : (segment[j + 2 * k] << 8) | segment[j + 2 * k + 1];
                }
                _luminance = table;
            }
            j += size;
        }
    }

    public SourceInfo Result()
    {
        // A table with a zero entry is not a real quantisation table (it would read as the best quality there is): unknown.
        if (_luminance is null || _luminance.Any(v => v <= 0))
        {
            return SourceInfo.Unknown;
        }
        var scale = _luminance.Sum() * 100.0 / StandardLuminance.Sum();
        var quality = scale <= 100 ? (200 - scale) / 2 : 5000 / scale;
        bool? reduced = _luma is { } l && _chroma is { } c ? l.H * l.V > c.H * c.V : null;
        return new SourceInfo(SourceKind.Jpeg, (int)Math.Clamp(Math.Round(quality), 1, 100), reduced);
    }
}

/// <summary>What quality (the WebP number) the converter writes, from the user's choice and what the source had.</summary>
public static class WebpQuality
{
    public const int Highest = 90;      // the setting the pathologists accepted with the old tool (the maintainer, 4 Dec 2026)
    public const int Lowest = 40;       // the guard never goes below this on its own
    /// <summary>How far "Smaller" goes below "Same as the source".</summary>
    public const int SmallerBy = 10;
    /// <summary>When the source's quality could not be read: a conservative middle value, never the highest (the rule is "never more detail than the source").</summary>
    public const int UnknownSame = 75;
    public const int UnknownSmaller = 70;

    public static int Choose(Quality choice, SourceInfo source)
    {
        if (source.Kind == SourceKind.Unknown)
        {
            return choice == Quality.Smaller ? UnknownSmaller : UnknownSame;
        }
        // Never more than the source had: the detail is not in the file, more quality would only be more bytes (and never more than the accepted 90).
        var same = source.Kind == SourceKind.Jpeg ? Math.Min(Highest, source.JpegQuality ?? Highest) : Highest;
        if (choice != Quality.Smaller)
        {
            return same;
        }
        // "Smaller" takes 10 off, but not below 50 unless the source itself is lower than that (then it stays at the source's own number).
        return Math.Min(same, Math.Max(50, same - SmallerBy));
    }
}

/// <summary>
/// The quality number and the colour sampling for the tiles of one file, from the person's choice, the format and what the source had. The number is on
/// the scale of the format that is written (WebP or JPEG). Never more than the source had; the highest WebP is 90 (accepted with the old tool).
/// </summary>
public static class TileQuality
{
    /// <summary>The highest JPEG quality the converter writes.</summary>
    public const int HighestJpeg = 95;
    /// <summary>A JPEG tile from a lossless source (the VSI path), "Same" and "Smaller".</summary>
    public const int LosslessJpegSame = 85;
    public const int LosslessJpegSmaller = 75;

    public static int Choose(TileFormat format, Quality choice, SourceInfo source)
    {
        if (format == TileFormat.Webp)
        {
            return WebpQuality.Choose(choice, source);
        }
        // JPEG tiles: a JPEG source is written at its own number, a lossless one at a fixed good value, an unknown one conservatively.
        int same;
        switch (source.Kind)
        {
            case SourceKind.Jpeg:
                same = Math.Min(HighestJpeg, source.JpegQuality ?? WebpQuality.UnknownSame);
                break;
            case SourceKind.Lossless:
                return choice == Quality.Smaller ? LosslessJpegSmaller : LosslessJpegSame;
            default:
                return choice == Quality.Smaller ? WebpQuality.UnknownSmaller : WebpQuality.UnknownSame;
        }
        return choice == Quality.Smaller ? Math.Min(same, Math.Max(50, same - WebpQuality.SmallerBy)) : same;
    }

    /// <summary>
    /// JPEG only: the colour is always stored at half resolution (4:2:0), whatever the source had (the maintainer, 4 Dec 2026: "color reduction is acceptable"). That is
    /// never finer than a source with reduced colour, and for a source with full colour it makes smaller files at the same visible quality. Lossy WebP stores 4:2:0 as well.
    /// </summary>
    public static bool ReducedColour(SourceInfo source) => true;
}
