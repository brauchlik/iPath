using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace SlideConverter;

public enum CheckProblem
{
    None,
    NotZip,
    /// <summary>The zip is not built the way the converter builds it: comments, extra fields, gaps, bytes after the end, a compressed or oddly flagged entry.</summary>
    ZipStructure,
    EntryNotAllowed,
    DescriptorBad,
    TileBad,
    TilesMissing,
}

/// <param name="Pages">The number of levels of the pyramid.</param>
public sealed record CheckResult(CheckProblem Problem, string Detail, int Pages, long Width, long Height, long Tiles = 0)
{
    public bool Ok => Problem == CheckProblem.None;
}

/// <summary>The Deep Zoom pyramid the converter writes: names, sizes and the number of tiles of every level.</summary>
public static class DziTiling
{
    public const string Name = "slide";
    public const int Overlap = 1;
    /// <summary>iPath's classifier takes at most 300,000 entries in a .dzi.zip; the converter stays well under it.</summary>
    public const long MaxEntries = 250_000;
    /// <summary>iPath takes slides up to a million pixels on a side.</summary>
    public const long MaxSide = 1_000_000;
    /// <summary>iPath's upload limit (Files:MaxUploadBytes, default 4 GB).</summary>
    public const long MaxZipBytes = 4L * 1024 * 1024 * 1024;
    /// <summary>What a stored zip adds to every tile: the two headers and the name twice, about.</summary>
    public const long EntryOverheadBytes = 140;
    public static readonly int[] TileSizes = [254, 510, 1022];

    /// <summary>The highest level number: the level where one pixel is left is 0.</summary>
    public static int TopLevel(long width, long height)
    {
        var longest = Math.Max(width, height);
        var level = 0;
        while ((1L << level) < longest)
        {
            level++;
        }
        return level;
    }

    public static (long Width, long Height) LevelSize(long width, long height, int level)
    {
        var shift = TopLevel(width, height) - level;
        return (Math.Max(1, (width + (1L << shift) - 1) >> shift), Math.Max(1, (height + (1L << shift) - 1) >> shift));
    }

    public static long TileCount(long width, long height, int tileSize)
    {
        long count = 0;
        for (var level = 0; level <= TopLevel(width, height); level++)
        {
            var (w, h) = LevelSize(width, height, level);
            count += ((w + tileSize - 1) / tileSize) * ((h + tileSize - 1) / tileSize);
        }
        return count;
    }

    /// <summary>The smallest tile size that keeps the number of entries within what iPath takes (a huge canvas gets bigger tiles); 0 when even the biggest does not.</summary>
    public static int ChooseTileSize(long width, long height) =>
        width > MaxSide || height > MaxSide ? 0 : TileSizes.FirstOrDefault(t => TileCount(width, height, t) + 1 <= MaxEntries, 0);
}

/// <summary>
/// The ONE file besides the descriptor and the tiles that a .dzi.zip may hold (CONV10): <c>slide.json</c>, the pixel size of the scanner file and, when it is known,
/// the objective magnification, as plain numbers: <c>{"mppX":0.4999,"mppY":0.4999,"magnification":20}</c> (micrometres per pixel, 0.01 to 10; magnification 1 to 200, optional).
/// Nothing else of the scanner's properties is ever written. The converter parses the numbers from the scanner file and writes them in this fixed form; the check accepts exactly
/// this form (the bytes must be the canonical rendering of the numbers they hold) and refuses every other file name.
/// </summary>
public static partial class SlideJson
{
    public const string FileName = "slide.json";
    public const int MaxBytes = 256;
    public const double MinMicronsPerPixel = 0.01;
    public const double MaxMicronsPerPixel = 10;
    public const double MinMagnification = 1;
    public const double MaxMagnification = 200;

    [GeneratedRegex(@"\A\{""mppX"":([0-9]{1,2}(?:\.[0-9]{1,6})?),""mppY"":([0-9]{1,2}(?:\.[0-9]{1,6})?)(?:,""magnification"":([0-9]{1,3}(?:\.[0-9]{1,2})?))?\}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shape();

    /// <summary>The file's bytes for these numbers, or null when a number is missing, not finite or outside what is plausible (a magnification outside its range is left out, the pixel size stays).</summary>
    public static byte[]? Render(double? micronsPerPixelX, double? micronsPerPixelY, double? magnification)
    {
        if (micronsPerPixelX is not { } x || micronsPerPixelY is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
        {
            return null;
        }
        x = Math.Round(x, 6, MidpointRounding.AwayFromZero);
        y = Math.Round(y, 6, MidpointRounding.AwayFromZero);
        if (x is < MinMicronsPerPixel or > MaxMicronsPerPixel || y is < MinMicronsPerPixel or > MaxMicronsPerPixel)
        {
            return null;
        }
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{{\"mppX\":{Number(x, "0.######")},\"mppY\":{Number(y, "0.######")}");
        if (magnification is { } m && double.IsFinite(m))
        {
            m = Math.Round(m, 2, MidpointRounding.AwayFromZero);
            if (m is >= MinMagnification and <= MaxMagnification)
            {
                text.Append(CultureInfo.InvariantCulture, $",\"magnification\":{Number(m, "0.##")}");
            }
        }
        text.Append('}');
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    /// <summary>The numbers of a slide.json made by <see cref="Render"/> (the pixel size of x and y, and the magnification when there is one).</summary>
    public static bool TryRead(byte[] bytes, out double micronsPerPixelX, out double micronsPerPixelY, out double? magnification)
    {
        (micronsPerPixelX, micronsPerPixelY, magnification) = (0, 0, null);
        if (bytes.Length > MaxBytes || Encoding.ASCII.GetString(bytes) is not { } text || Shape().Match(text) is not { Success: true } m
            || !double.TryParse(m.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out micronsPerPixelX)
            || !double.TryParse(m.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out micronsPerPixelY))
        {
            return false;
        }
        if (m.Groups[3].Success && double.TryParse(m.Groups[3].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var power))
        {
            magnification = power;
        }
        return true;
    }

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// True only when the bytes are exactly what <see cref="Render"/> writes: the fixed key order, no space, plain decimal numbers in range, no extra key, nothing before or after,
    /// not longer than <see cref="MaxBytes"/>; the numbers are read from the text and written again, and the two texts must be the same (so "0.50", "00.5", "5e-1" and the like fail).
    /// </summary>
    public static bool IsValid(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxBytes)
        {
            return false;
        }
        foreach (var b in bytes)
        {
            if (b is < 0x20 or > 0x7E)
            {
                return false;
            }
        }
        var text = Encoding.ASCII.GetString(bytes);
        if (Shape().Match(text) is not { Success: true } m)
        {
            return false;
        }
        double? magnification = m.Groups[3].Success ? double.Parse(m.Groups[3].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : null;
        var again = Render(
            double.Parse(m.Groups[1].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture),
            double.Parse(m.Groups[2].ValueSpan, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture),
            magnification);
        return again is not null && again.AsSpan().SequenceEqual(bytes);
    }
}

/// <summary>
/// The check step: "done" only when the zip is exactly what the converter builds and iPath takes as a Deep Zoom slide, and carries nothing else.
/// It is also the privacy check, as an allow-list and as a second line of defence behind the packager: the zip structure is read byte by byte
/// (no comments, no extra fields, no gaps, nothing after the end record, one fixed timestamp), the names are exactly <c>slide.dzi</c>, optionally
/// <c>slide.json</c> (CONV10, the pixel size, in its one canonical form: <see cref="SlideJson"/>) and <c>slide_files/{level}/{x}_{y}.webp</c> (or .jpg), the descriptor is the very text the converter writes, and every tile is one plain lossy WebP picture
/// and nothing else. Nothing is decompressed or extracted.
/// </summary>
public static partial class OutputCheck
{
    private const long MaxDescriptorBytes = 4096;
    private const int FixedDosDate = 0x0021;      // 1980-01-01
    private const int FixedDosTime = 0;

    [GeneratedRegex(@"\Aslide_files/([0-9]{1,2})/([0-9]{1,6})_([0-9]{1,6})\.(webp|jpg)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TileName();

    public static CheckResult Verify(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Verify(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The exception text carries the path of the file: only its class goes on.
            return new CheckResult(CheckProblem.NotZip, e.GetType().Name, 0, 0, 0);
        }
    }

    public static CheckResult Verify(Stream stream)
    {
        try
        {
            return VerifyCore(stream);
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or InvalidOperationException or IOException or XmlException or IndexOutOfRangeException)
        {
            return new CheckResult(CheckProblem.NotZip, e.GetType().Name, 0, 0, 0);
        }
    }

    private static CheckResult VerifyCore(Stream stream)
    {
        CheckResult Fail(CheckProblem p, string detail, long w = 0, long h = 0) => new(p, detail, 0, w, h);

        var layout = ReadLayout(stream, out var problem);
        if (layout is null)
        {
            return Fail(CheckProblem.ZipStructure, problem);
        }

        Entry? descriptor = null;
        Entry? slideJson = null;
        var tiles = new List<(Entry Entry, int Level, long Column, long Row, string Extension)>();
        foreach (var entry in layout)
        {
            if (entry.Name == DziTiling.Name + ".dzi")
            {
                if (descriptor is not null)
                {
                    return Fail(CheckProblem.EntryNotAllowed, "two descriptors");
                }
                descriptor = entry;
            }
            else if (entry.Name == SlideJson.FileName)
            {
                // The one approved extra file (CONV10); its content is checked below, byte for byte.
                if (slideJson is not null)
                {
                    return Fail(CheckProblem.EntryNotAllowed, "two slide.json");
                }
                slideJson = entry;
            }
            else if (TileName().Match(entry.Name) is { Success: true } m)
            {
                tiles.Add((entry, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), m.Groups[4].Value));
            }
            else
            {
                return Fail(CheckProblem.EntryNotAllowed, "an entry that is not on the list");
            }
        }
        if (descriptor is null)
        {
            return Fail(CheckProblem.DescriptorBad, "no descriptor");
        }
        if (descriptor.Length > MaxDescriptorBytes)
        {
            return Fail(CheckProblem.DescriptorBad, "descriptor too long");
        }
        var text = new byte[descriptor.Length];
        stream.Seek(descriptor.DataOffset, SeekOrigin.Begin);
        stream.ReadExactly(text);
        if (!ReadDescriptorLenient(new MemoryStream(text), out var width, out var height, out var tileSize, out var format)
            || width > DziTiling.MaxSide || height > DziTiling.MaxSide)
        {
            return Fail(CheckProblem.DescriptorBad, "descriptor numbers");
        }
        // The very text the converter writes, byte for byte: no comment, no second namespace, no attribute that hides behind another.
        if (!text.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(DescriptorXml(width, height, tileSize, format))))
        {
            return Fail(CheckProblem.DescriptorBad, "descriptor is not the one the converter writes");
        }

        if (slideJson is not null)
        {
            if (slideJson.Length > SlideJson.MaxBytes)
            {
                return Fail(CheckProblem.EntryNotAllowed, "slide.json too long");
            }
            var json = new byte[slideJson.Length];
            stream.Seek(slideJson.DataOffset, SeekOrigin.Begin);
            stream.ReadExactly(json);
            if (!SlideJson.IsValid(json))
            {
                return Fail(CheckProblem.EntryNotAllowed, "slide.json is not the file the converter writes");
            }
        }

        // Every tile of every level, once, and nothing outside the grid.
        var top = DziTiling.TopLevel(width, height);
        var seen = new HashSet<(int, long, long)>();
        foreach (var (entry, level, column, row, extension) in tiles)
        {
            if (extension != TileFormats.Extension(format))
            {
                return Fail(CheckProblem.TileBad, "a tile of another format than the descriptor says", width, height);
            }
            if (level > top)
            {
                return Fail(CheckProblem.TileBad, "a level above the top", width, height);
            }
            var (w, h) = DziTiling.LevelSize(width, height, level);
            if (column >= (w + tileSize - 1) / tileSize || row >= (h + tileSize - 1) / tileSize)
            {
                return Fail(CheckProblem.TileBad, "a tile outside its level", width, height);
            }
            if (!seen.Add((level, column, row)))
            {
                return Fail(CheckProblem.TileBad, "a tile twice", width, height);
            }
            if (format == TileFormat.Webp ? !IsPlainWebp(stream, entry, tileSize) : !IsPlainJpeg(stream, entry, tileSize))
            {
                return Fail(CheckProblem.TileBad, $"a tile is not a plain {TileFormats.Label(format)} picture", width, height);
            }
        }
        var expected = DziTiling.TileCount(width, height, tileSize);
        if (tiles.Count != expected)
        {
            return Fail(CheckProblem.TilesMissing, $"{tiles.Count} of {expected} tiles", width, height);
        }
        return new CheckResult(CheckProblem.None, "", top + 1, width, height, tiles.Count);
    }

    /// <summary>
    /// A lossy WebP in its simplest form and nothing else: "RIFF", the size, "WEBP", one "VP8 " chunk that fills the file to its (even) end, and a
    /// key frame. The extended form (a "VP8X" header) carries EXIF, XMP and a colour profile, and any chunk after the picture could carry text:
    /// neither is accepted.
    /// </summary>
    private static bool IsPlainWebp(Stream stream, Entry entry, int tileSize)
    {
        if (entry.Length is < 30 or > 2L * 1024 * 1024)
        {
            return false;
        }
        Span<byte> head = stackalloc byte[30];
        stream.Seek(entry.DataOffset, SeekOrigin.Begin);
        stream.ReadExactly(head);
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
        var vp8Size = BinaryPrimitives.ReadUInt32LittleEndian(head[16..]);
        // The key frame header: start code, then 14-bit width and height. The picture data cannot be longer than the raw picture (plus a little).
        var width = BinaryPrimitives.ReadUInt16LittleEndian(head[26..]) & 0x3FFF;
        var height = BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) & 0x3FFF;
        return head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) && head[12..16].SequenceEqual("VP8 "u8)
            && riffSize + 8L == entry.Length
            && 20L + vp8Size + (vp8Size & 1) == entry.Length
            && head[23] == 0x9D && head[24] == 0x01 && head[25] == 0x2A     // the start code of a VP8 key frame
            && width >= 1 && height >= 1 && width <= tileSize + 2 * DziTiling.Overlap && height <= tileSize + 2 * DziTiling.Overlap
            && vp8Size <= (long)width * height * 3 + 4096;
    }

    /// <summary>
    /// A baseline JPEG in the exact form the encoder writes and nothing else. Every segment is read, not only counted: the quantisation tables (8 bit, each id
    /// once, exactly 64 values each), the frame (8 bit, components 1, 2, 3 with fixed sampling and table numbers), the Huffman tables (valid code lengths, distinct
    /// plausible symbols, each table once, exactly the tables the scan uses), the scan header, and the entropy data (bounded by the size of the picture, with
    /// nothing but stuffed bytes). A JFIF header is accepted only with the encoder's default values; EXIF, XMP, colour profile, Adobe header, comment, restart
    /// interval, progressive frame, a second scan and anything after EOI are refused. What cannot be known without decoding: the bytes inside the picture data
    /// and the symbol bytes of the Huffman tables (at most a few hundred per tile, and only values a table may hold) can be anything.
    /// </summary>
    private static bool IsPlainJpeg(Stream stream, Entry entry, int tileSize)
    {
        if (entry.Length is < 100 or > 2L * 1024 * 1024)
        {
            return false;
        }
        var d = new byte[entry.Length];
        stream.Seek(entry.DataOffset, SeekOrigin.Begin);
        stream.ReadExactly(d);
        if (d[0] != 0xFF || d[1] != 0xD8 || d[^2] != 0xFF || d[^1] != 0xD9)
        {
            return false;
        }
        var i = 2;
        var quantisation = new bool[4];
        var huffman = new bool[2, 2];
        int sof = 0, components = 0, width = 0, height = 0;
        var first = true;
        while (true)
        {
            if (i + 4 > d.Length || d[i] != 0xFF)
            {
                return false;
            }
            var marker = d[i + 1];
            var length = (d[i + 2] << 8) | d[i + 3];
            if (length < 2 || i + 2 + length > d.Length)
            {
                return false;
            }
            var seg = d.AsSpan(i + 4, length - 2);
            switch (marker)
            {
                case 0xE0 when first:
                    // The encoder's default JFIF header: version 1.01, no units, density 1:1, no thumbnail. Every other value could carry bytes.
                    if (!seg.SequenceEqual(new byte[] { (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 }))
                    {
                        return false;
                    }
                    break;
                case 0xDB:
                    if (!ReadQuantisationTables(seg, quantisation))
                    {
                        return false;
                    }
                    break;
                case 0xC0:
                    if (++sof > 1 || seg.Length < 6 || seg[0] != 8)
                    {
                        return false;
                    }
                    height = (seg[1] << 8) | seg[2];
                    width = (seg[3] << 8) | seg[4];
                    components = seg[5];
                    if (height < 1 || width < 1 || height > tileSize + 2 * DziTiling.Overlap || width > tileSize + 2 * DziTiling.Overlap
                        || components is not (1 or 3) || seg.Length != 6 + 3 * components)
                    {
                        return false;
                    }
                    // Fixed like libjpeg writes them: ids 1, 2, 3; luma 2x2 (colour) or 1x1 (grey), chroma 1x1; table 0 for luma, 1 for chroma.
                    for (var k = 0; k < components; k++)
                    {
                        var at = 6 + 3 * k;
                        var sampling = k == 0 ? (components == 3 ? 0x22 : 0x11) : 0x11;
                        if (seg[at] != k + 1 || seg[at + 1] != sampling || seg[at + 2] != (k == 0 ? 0 : 1))
                        {
                            return false;
                        }
                    }
                    break;
                case 0xC4:
                    if (!ReadHuffmanTables(seg, huffman))
                    {
                        return false;
                    }
                    break;
                case 0xDA:
                    if (sof != 1 || seg.Length != 1 + 2 * components + 3 || seg[0] != components || seg[^3] != 0 || seg[^2] != 63 || seg[^1] != 0)
                    {
                        return false;
                    }
                    for (var k = 0; k < components; k++)
                    {
                        if (seg[1 + 2 * k] != k + 1 || seg[2 + 2 * k] != (k == 0 ? 0x00 : 0x11))
                        {
                            return false;
                        }
                    }
                    // Exactly the tables that the frame and the scan use: none missing, none more.
                    var wantQuantisation = components == 3 ? new[] { true, true, false, false } : new[] { true, false, false, false };
                    if (!quantisation.AsSpan().SequenceEqual(wantQuantisation))
                    {
                        return false;
                    }
                    for (var cls = 0; cls < 2; cls++)
                    {
                        for (var id = 0; id < 2; id++)
                        {
                            if (huffman[cls, id] != (id == 0 || components == 3))
                            {
                                return false;
                            }
                        }
                    }
                    var dataStart = i + 2 + length;
                    // The picture data cannot be longer than the raw picture (plus a little); text in it is not told from the picture without decoding.
                    return d.Length - 2 - dataStart <= (long)width * height * 3 + 4096 && EntropyDataIsPlain(d.AsSpan(dataStart, d.Length - 2 - dataStart));
                default:
                    return false;
            }
            first = false;
            i += 2 + length;
        }
    }

    /// <summary>One or more 8-bit tables of exactly 64 values: each id 0 to 3 once in the whole file, the segment exactly as long as its tables.</summary>
    private static bool ReadQuantisationTables(ReadOnlySpan<byte> seg, bool[] defined)
    {
        var j = 0;
        if (seg.Length == 0)
        {
            return false;
        }
        while (j < seg.Length)
        {
            var precision = seg[j] >> 4;
            var id = seg[j] & 15;
            if (precision != 0 || id > 3 || defined[id] || j + 65 > seg.Length)
            {
                return false;
            }
            for (var k = 1; k <= 64; k++)
            {
                if (seg[j + k] == 0)
                {
                    return false;
                }
            }
            defined[id] = true;
            j += 65;
        }
        return j == seg.Length;
    }

    /// <summary>
    /// One or more Huffman tables, each (class, id) once with class 0 or 1 and id 0 or 1: sixteen code length counts that are a possible prefix code and add up to at
    /// most 256 (12 for a DC table), then exactly that many distinct symbols a table of that class may hold (DC: 0 to 11; AC: a run in the high and a size of 0 to 10 in the low nibble).
    /// </summary>
    private static bool ReadHuffmanTables(ReadOnlySpan<byte> seg, bool[,] defined)
    {
        var j = 0;
        if (seg.Length == 0)
        {
            return false;
        }
        while (j < seg.Length)
        {
            if (j + 17 > seg.Length)
            {
                return false;
            }
            var cls = seg[j] >> 4;
            var id = seg[j] & 15;
            if (cls > 1 || id > 1 || defined[cls, id])
            {
                return false;
            }
            var total = 0;
            long space = 0;
            for (var k = 1; k <= 16; k++)
            {
                total += seg[j + k];
                space += (long)seg[j + k] << (16 - k);
            }
            if (total is < 1 or > 256 || (cls == 0 && total > 12) || space > 1 << 16 || j + 17 + total > seg.Length)
            {
                return false;
            }
            var seen = new bool[256];
            for (var k = 0; k < total; k++)
            {
                var symbol = seg[j + 17 + k];
                if (seen[symbol] || (cls == 0 ? symbol > 11 : (symbol & 15) > 10))
                {
                    return false;
                }
                seen[symbol] = true;
            }
            defined[cls, id] = true;
            j += 17 + total;
        }
        return j == seg.Length;
    }

    /// <summary>After the scan header: only data bytes (a 0xFF is always a stuffed 0xFF 0x00; there is no restart interval, so no restart mark), then the EOI as the last two bytes.</summary>
    private static bool EntropyDataIsPlain(ReadOnlySpan<byte> data)
    {
        var at = 0;
        while (true)
        {
            var ff = data[at..].IndexOf((byte)0xFF);
            if (ff < 0)
            {
                return true;
            }
            at += ff + 1;
            if (at >= data.Length || data[at] != 0x00)
            {
                return false;
            }
            at++;
        }
    }

    // ------------------------------------------------------------------ the zip, byte by byte

    private sealed record Entry(string Name, long DataOffset, long Length);

    /// <summary>
    /// Reads the zip the way the converter writes it and refuses anything else: the end record is the very last thing (empty comment), the central
    /// directory ends where it starts, every entry is stored, has flags 0, no extra field, no comment, the fixed timestamp, a plain ASCII name, and the
    /// local headers follow one another without a gap from the first byte of the file to the start of the central directory.
    /// </summary>
    private static List<Entry>? ReadLayout(Stream s, out string problem)
    {
        problem = "zip structure";
        var length = s.Length;
        if (length < 22)
        {
            problem = "too short";
            return null;
        }
        var end = new byte[22];
        s.Seek(length - 22, SeekOrigin.Begin);
        s.ReadExactly(end);
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(20)) != 0)
        {
            problem = "no end record at the very end, or a zip comment";
            return null;
        }
        if (BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(4)) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(6)) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(8)) != BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(10)))
        {
            problem = "more than one disk";
            return null;
        }
        long count = BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(10));
        long directorySize = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(12));
        long directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(16));
        var tail = 22L;
        if (count == 0xFFFF || directorySize == 0xFFFFFFFF || directoryOffset == 0xFFFFFFFF)
        {
            // Zip64: record, locator, end record, nothing in between and nothing else.
            if (length < 22 + 20 + 56)
            {
                problem = "zip64 parts missing";
                return null;
            }
            var locator = new byte[20];
            s.Seek(length - 42, SeekOrigin.Begin);
            s.ReadExactly(locator);
            var recordAt = (long)BinaryPrimitives.ReadUInt64LittleEndian(locator.AsSpan(8));
            if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50 || BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(4)) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(locator.AsSpan(16)) != 1 || recordAt != length - 42 - 56)
            {
                problem = "zip64 locator";
                return null;
            }
            var record = new byte[56];
            s.Seek(recordAt, SeekOrigin.Begin);
            s.ReadExactly(record);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50 || BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(4)) != 44
                || BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(16)) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(20)) != 0
                || BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(24)) != BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(32)))
            {
                problem = "zip64 record";
                return null;
            }
            count = (long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(32));
            directorySize = (long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(40));
            directoryOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(48));
            tail = 22 + 20 + 56;
        }
        if (count is < 1 or > 400_000 || directorySize < 0 || directoryOffset < 0 || directorySize > count * 128 || directoryOffset + directorySize != length - tail)
        {
            problem = "the directory does not end where the end record starts";
            return null;
        }

        var directory = new byte[directorySize];
        s.Seek(directoryOffset, SeekOrigin.Begin);
        s.ReadExactly(directory);
        var entries = new List<(string Name, long Offset, long Size, uint Crc)>((int)count);
        var at = 0;
        for (long i = 0; i < count; i++)
        {
            if (at + 46 > directory.Length)
            {
                problem = "directory too short";
                return null;
            }
            var h = directory.AsSpan(at);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(h[28..]);
            var compressed = BinaryPrimitives.ReadUInt32LittleEndian(h[20..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(h[24..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != 0x02014b50
                || BinaryPrimitives.ReadUInt16LittleEndian(h[8..]) != 0               // general purpose flags (no data descriptor, no UTF-8 flag, no encryption)
                || BinaryPrimitives.ReadUInt16LittleEndian(h[10..]) != 0              // stored
                || BinaryPrimitives.ReadUInt16LittleEndian(h[12..]) != FixedDosTime
                || BinaryPrimitives.ReadUInt16LittleEndian(h[14..]) != FixedDosDate
                || compressed != size || size == 0xFFFFFFFF
                || BinaryPrimitives.ReadUInt16LittleEndian(h[30..]) != 0              // extra field
                || BinaryPrimitives.ReadUInt16LittleEndian(h[32..]) != 0              // entry comment
                || BinaryPrimitives.ReadUInt16LittleEndian(h[34..]) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(h[36..]) != 0
                || BinaryPrimitives.ReadUInt32LittleEndian(h[38..]) != 0
                || nameLength is 0 or > 64 || at + 46 + nameLength > directory.Length)
            {
                problem = "an entry is not built the way the converter builds it";
                return null;
            }
            var nameBytes = directory.AsSpan(at + 46, nameLength);
            foreach (var b in nameBytes)
            {
                if (b is < 0x21 or > 0x7E)
                {
                    problem = "a name with an unusual character";
                    return null;
                }
            }
            entries.Add((Encoding.ASCII.GetString(nameBytes), BinaryPrimitives.ReadUInt32LittleEndian(h[42..]), size, BinaryPrimitives.ReadUInt32LittleEndian(h[16..])));
            at += 46 + nameLength;
        }
        if (at != directory.Length)
        {
            problem = "bytes after the last directory entry";
            return null;
        }

        // The local headers: in the order of the directory, from the first byte of the file, with no gap and nothing between the last data and the directory.
        var result = new List<Entry>(entries.Count);
        var expected = 0L;
        var local = new byte[30];
        foreach (var (name, offset, size, crc) in entries)
        {
            if (offset != expected || offset + 30 > directoryOffset)
            {
                problem = "a gap or a different order between the entries";
                return null;
            }
            s.Seek(offset, SeekOrigin.Begin);
            s.ReadExactly(local);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(26));
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != 0x04034b50
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(6)) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(8)) != 0
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(10)) != FixedDosTime
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(12)) != FixedDosDate
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(14)) != crc
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(18)) != size
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(22)) != size
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(28)) != 0
                || nameLength != name.Length)
            {
                problem = "a local header is not built the way the converter builds it";
                return null;
            }
            var nameBytes = new byte[nameLength];
            s.ReadExactly(nameBytes);
            if (Encoding.ASCII.GetString(nameBytes) != name)
            {
                problem = "a local name differs from the directory";
                return null;
            }
            result.Add(new Entry(name, offset + 30 + nameLength, size));
            expected = offset + 30 + nameLength + size;
        }
        if (expected != directoryOffset)
        {
            problem = "bytes between the last entry and the directory";
            return null;
        }
        return result;
    }

    // ------------------------------------------------------------------ the descriptor

    /// <summary>
    /// Reads the numbers from a descriptor (the converter's own, or the one vips wrote, which has line breaks and spacing): only the size, the tile size and the
    /// overlap are taken. The check compares the converter's descriptor byte for byte afterwards, so nothing else can be in it.
    /// </summary>
    public static bool ReadDescriptorLenient(Stream stream, out long width, out long height, out int tileSize, out TileFormat tileFormat)
    {
        width = height = 0;
        tileSize = 0;
        tileFormat = TileFormat.Webp;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxDescriptorBytes };
            using var reader = XmlReader.Create(stream, settings);
            var overlap = -1;
            var format = "";
            while (reader.Read())
            {
                if (reader is { NodeType: XmlNodeType.Element, LocalName: "Image" })
                {
                    int.TryParse(reader.GetAttribute("TileSize"), NumberStyles.None, CultureInfo.InvariantCulture, out tileSize);
                    int.TryParse(reader.GetAttribute("Overlap"), NumberStyles.None, CultureInfo.InvariantCulture, out overlap);
                    format = reader.GetAttribute("Format") ?? "";
                }
                else if (reader is { NodeType: XmlNodeType.Element, LocalName: "Size" })
                {
                    long.TryParse(reader.GetAttribute("Width"), NumberStyles.None, CultureInfo.InvariantCulture, out width);
                    long.TryParse(reader.GetAttribute("Height"), NumberStyles.None, CultureInfo.InvariantCulture, out height);
                }
            }
            if (format == "jpg")
            {
                tileFormat = TileFormat.Jpeg;
            }
            return width > 0 && height > 0 && DziTiling.TileSizes.Contains(tileSize) && overlap == DziTiling.Overlap && format is "webp" or "jpg";
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>The descriptor text the converter writes itself (never one taken over from vips).</summary>
    public static string DescriptorXml(long width, long height, int tileSize, TileFormat format = TileFormat.Webp) =>
        string.Create(CultureInfo.InvariantCulture,
            $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"{TileFormats.Extension(format)}\" Overlap=\"{DziTiling.Overlap}\" TileSize=\"{tileSize}\"><Size Width=\"{width}\" Height=\"{height}\"/></Image>\n");
}

/// <summary>Packs the tile folder that vips wrote into the stored zip, taking over only what is on the allow-list.</summary>
public static partial class DziPackager
{
    [GeneratedRegex(@"\A([0-9]{1,2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex LevelFolder();

    [GeneratedRegex(@"\A([0-9]{1,6})_([0-9]{1,6})\.(webp|jpg)\z", RegexOptions.CultureInvariant)]
    private static partial Regex TileFile();

    /// <summary>The same time for every entry: the time of the conversion says when the person worked, and is no business of the zip.</summary>
    private static readonly DateTimeOffset FixedTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The total size of the tile files vips wrote (what the "not bigger than the source" guard compares).</summary>
    public static long TileBytes(string vipsBase, TileFormat format, out long tiles)
    {
        tiles = 0;
        var folder = vipsBase + "_files";
        if (!Directory.Exists(folder))
        {
            return 0;
        }
        long bytes = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*." + TileFormats.Extension(format), SearchOption.AllDirectories))
        {
            bytes += new FileInfo(file).Length;
            tiles++;
        }
        return bytes;
    }

    /// <summary>
    /// The size in pixels of the tile at (<paramref name="column"/>, <paramref name="row"/>) of a level the way vips cuts it: the tile grid of
    /// <paramref name="tileSize"/> with the overlap added on every inner side, clipped to the level.
    /// </summary>
    public static (int Width, int Height) TileDimensions(long levelWidth, long levelHeight, int tileSize, long column, long row)
    {
        static int Side(long length, int tileSize, long index)
        {
            var start = (index * tileSize) - (index > 0 ? DziTiling.Overlap : 0);
            var end = Math.Min(length, ((index + 1) * tileSize) + DziTiling.Overlap);
            return (int)(end - start);
        }
        return (Side(levelWidth, tileSize, column), Side(levelHeight, tileSize, row));
    }

    /// <summary>
    /// The tiles of the full grid (the one the descriptor names) that vips did not write because it skipped them as blank, counted by their size in pixels
    /// (an inner tile, a tile on the edge and a tiny tile of a low level differ, and so does what a blank one costs in the zip).
    /// </summary>
    public static IReadOnlyDictionary<(int Width, int Height), long> MissingTileSizes(string vipsBase)
    {
        var sizes = new Dictionary<(int, int), long>();
        using var descriptor = File.OpenRead(vipsBase + ".dzi");
        if (!OutputCheck.ReadDescriptorLenient(descriptor, out var width, out var height, out var tileSize, out var format))
        {
            return sizes;
        }
        var extension = TileFormats.Extension(format);
        for (var level = 0; level <= DziTiling.TopLevel(width, height); level++)
        {
            var present = PresentTiles(Path.Combine(vipsBase + "_files", level.ToString(CultureInfo.InvariantCulture)), extension);
            var (levelWidth, levelHeight) = DziTiling.LevelSize(width, height, level);
            for (var column = 0L; column < (levelWidth + tileSize - 1) / tileSize; column++)
            {
                for (var row = 0L; row < (levelHeight + tileSize - 1) / tileSize; row++)
                {
                    if (!present.Contains((column << 32) | row))
                    {
                        var size = TileDimensions(levelWidth, levelHeight, tileSize, column, row);
                        sizes[size] = sizes.GetValueOrDefault(size) + 1;
                    }
                }
            }
        }
        return sizes;
    }

    private static HashSet<long> PresentTiles(string levelDir, string extension)
    {
        var present = new HashSet<long>();
        if (!Directory.Exists(levelDir))
        {
            return present;
        }
        foreach (var name in Directory.EnumerateFiles(levelDir).Select(Path.GetFileName))
        {
            if (TileFile().Match(name!) is { Success: true } m && m.Groups[3].Value == extension
                && long.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var column) && long.TryParse(m.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var row))
            {
                present.Add((column << 32) | row);
            }
        }
        return present;
    }

    /// <summary>
    /// <paramref name="vipsBase"/> is the path vips was given (no extension): it wrote "base.dzi" and the folder "base_files". The zip gets
    /// "slide.dzi" (written here, from the numbers only) and "slide_files/{level}/{x}_{y}.webp"; vips' own "vips-properties.xml"
    /// (every property of the source, even with metadata switched off) and anything else is left out; <paramref name="slideJson"/> (the pixel size, CONV10) is the one other file. <paramref name="blankTiles"/>: a tile vips did not
    /// write (it skipped it as blank) gets the shared tile of its size from this list instead, so that the zip holds every tile of the grid.
    /// </summary>
    public static void Pack(string vipsBase, string zipPath, CancellationToken cancel, IReadOnlyDictionary<(int Width, int Height), string>? blankTiles = null, byte[]? slideJson = null)
    {
        using var descriptor = File.OpenRead(vipsBase + ".dzi");
        if (!OutputCheck.ReadDescriptorLenient(descriptor, out var width, out var height, out var tileSize, out var format))
        {
            throw new InvalidDataException("the descriptor of the tiles could not be read");
        }
        var blanks = blankTiles?.ToDictionary(p => p.Key, p => File.ReadAllBytes(p.Value));
        var extension = TileFormats.Extension(format);
        using var file = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: false);
        Add(zip, DziTiling.Name + ".dzi", Encoding.UTF8.GetBytes(OutputCheck.DescriptorXml(width, height, tileSize, format)));
        if (slideJson is not null)
        {
            // The pixel size file (CONV10): only bytes that SlideJson itself wrote are ever given here.
            if (!SlideJson.IsValid(slideJson))
            {
                throw new InvalidDataException("slide.json is not valid");
            }
            Add(zip, SlideJson.FileName, slideJson);
        }
        var folder = vipsBase + "_files";
        var existing = Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).Where(d => LevelFolder().IsMatch(Path.GetFileName(d))).ToDictionary(d => int.Parse(Path.GetFileName(d), CultureInfo.InvariantCulture)) : [];
        var top = blanks is null ? existing.Keys.DefaultIfEmpty(-1).Max() : DziTiling.TopLevel(width, height);
        for (var level = 0; level <= top; level++)
        {
            var present = new HashSet<long>();
            if (existing.TryGetValue(level, out var levelDir))
            {
                foreach (var tile in Directory.EnumerateFiles(levelDir).Where(f => TileFile().Match(Path.GetFileName(f)) is { Success: true } m && m.Groups[3].Value == extension))
                {
                    cancel.ThrowIfCancellationRequested();
                    var entry = zip.CreateEntry($"{DziTiling.Name}_files/{level}/{Path.GetFileName(tile)}", System.IO.Compression.CompressionLevel.NoCompression);
                    Neutral(entry);
                    using var source = File.OpenRead(tile);
                    using var target = entry.Open();
                    source.CopyTo(target);
                    if (TileFile().Match(Path.GetFileName(tile)) is { Success: true } named
                        && long.TryParse(named.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var column) && long.TryParse(named.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var row))
                    {
                        present.Add((column << 32) | row);
                    }
                }
            }
            if (blanks is null)
            {
                continue;
            }
            var (levelWidth, levelHeight) = DziTiling.LevelSize(width, height, level);
            for (var column = 0L; column < (levelWidth + tileSize - 1) / tileSize; column++)
            {
                for (var row = 0L; row < (levelHeight + tileSize - 1) / tileSize; row++)
                {
                    if (present.Contains((column << 32) | row))
                    {
                        continue;
                    }
                    if (!blanks.TryGetValue(TileDimensions(levelWidth, levelHeight, tileSize, column, row), out var blank))
                    {
                        throw new InvalidDataException("a tile is missing and there is no white tile of its size");
                    }
                    cancel.ThrowIfCancellationRequested();
                    var entry = zip.CreateEntry($"{DziTiling.Name}_files/{level}/{column}_{row}.{extension}", System.IO.Compression.CompressionLevel.NoCompression);
                    Neutral(entry);
                    using var target = entry.Open();
                    target.Write(blank);
                }
            }
        }
    }

    private static void Add(System.IO.Compression.ZipArchive zip, string name, byte[] data)
    {
        var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
        Neutral(entry);
        using var stream = entry.Open();
        stream.Write(data);
    }

    private static void Neutral(System.IO.Compression.ZipArchiveEntry entry)
    {
        entry.LastWriteTime = FixedTime;
        entry.ExternalAttributes = 0;
    }
}
