using System.Buffers.Binary;
using System.Text;

namespace iPath.Infrastructure.Files;

// One page (IFD) of a TIFF, from its directory only; no pixel is decoded.
public sealed record TiffPage(int Index, long Width, long Height, int Compression, int Photometric, bool Tiled, string? Description)
{
    public long LongestEdge => Math.Max(Width, Height);
}

// The directory structure of a TIFF or BigTIFF (F1): enough to tell a whole-slide pyramid (SVS, pyramidal TIFF) from a
// plain image, and to pick the page a thumbnail is made from. Reads only directory entries from a seekable stream,
// bounded in pages, entries and offsets, with loops refused; a malformed file is simply "not a pyramid".
public sealed class TiffPyramid
{
    public const int MaxPages = 1024;
    public const int MaxEntriesPerPage = 2048;
    private const int DescriptionBytes = 256;

    private const ushort TagWidth = 256;
    private const ushort TagHeight = 257;
    private const ushort TagCompression = 259;
    private const ushort TagPhotometric = 262;
    private const ushort TagDescription = 270;
    private const ushort TagTileWidth = 322;

    private TiffPyramid(IReadOnlyList<TiffPage> pages) => Pages = pages;

    public IReadOnlyList<TiffPage> Pages { get; }

    // Several pages with a reduced tiled one after a tiled first page, or the Aperio description on the first page.
    // A multi-page scan of strips is not a pyramid.
    public bool IsPyramid =>
        Pages.Count > 0
        && (IsAperio || (Pages.Count >= 2 && Pages[0].Tiled && Pages.Skip(1).Any(p => p.Tiled && p.Width > 0 && p.Width < Pages[0].Width)));

    public bool IsAperio => Pages.Count > 0 && Pages[0].Description?.StartsWith("Aperio", StringComparison.Ordinal) == true;

    // The pages a thumbnail may be made from, best first: the smallest page that still covers the box, then each larger one
    // (for when a page cannot be decoded); else only the largest. Only the tiled pyramid levels count: the stripped pages
    // after them (Aperio's own thumbnail, label and macro) are not tissue levels and can carry wrong sampling tags, which
    // libtiff refuses. Without any tiled page (not a pyramid) the pages other than label and macro are used.
    public IReadOnlyList<TiffPage> ThumbnailPages(int edge)
    {
        var sized = Pages.Where(p => p.Width > 0 && p.Height > 0).ToList();
        var tiled = sized.Where(p => p.Tiled).OrderBy(p => p.LongestEdge).ToList();
        var pool = tiled.Count > 0 ? tiled : sized.Where(p => !IsLabelOrMacro(p)).OrderBy(p => p.LongestEdge).ToList();
        if (pool.Count == 0)
        {
            return [];
        }

        var first = pool.FindIndex(p => p.LongestEdge >= edge);
        return first < 0 ? [pool[^1]] : pool.Skip(first).ToList();
    }

    public TiffPage? ThumbnailPage(int edge) => ThumbnailPages(edge).FirstOrDefault();

    // Null: not a TIFF, or a directory that cannot be read within the bounds.
    public static TiffPyramid? Read(Stream stream)
    {
        if (!stream.CanSeek || stream.Length < 8)
        {
            return null;
        }

        try
        {
            return ReadPages(stream);
        }
        catch (Exception e) when (e is EndOfStreamException or IOException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    private static TiffPyramid? ReadPages(Stream stream)
    {
        var header = new byte[16];
        stream.Position = 0;
        var headerLength = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (headerLength < 8)
        {
            return null;
        }

        var little = header[0] == 0x49 && header[1] == 0x49;
        if (!little && !(header[0] == 0x4D && header[1] == 0x4D))
        {
            return null;
        }

        var version = ReadU16(header, 2, little);
        var big = version == 43;
        if (version != 42 && !big)
        {
            return null;
        }

        if (big && (headerLength < 16 || ReadU16(header, 4, little) != 8))
        {
            return null;
        }

        var next = big ? (long)ReadU64(header, 8, little) : ReadU32(header, 4, little);
        var length = stream.Length;
        var pages = new List<TiffPage>();
        var seen = new HashSet<long>();
        while (next != 0)
        {
            if (next < 8 || next >= length || pages.Count >= MaxPages || !seen.Add(next))
            {
                return null;
            }

            next = ReadDirectory(stream, next, little, big, pages.Count, length, out var page);
            pages.Add(page);
        }

        return new TiffPyramid(pages);
    }

    private static long ReadDirectory(Stream stream, long offset, bool little, bool big, int index, long length, out TiffPage page)
    {
        var countSize = big ? 8 : 2;
        var entrySize = big ? 20 : 12;
        var valueSize = big ? 8 : 4;
        var head = new byte[8];
        stream.Position = offset;
        stream.ReadExactly(head, 0, countSize);
        var count = big ? (long)ReadU64(head, 0, little) : ReadU16(head, 0, little);
        if (count is < 0 or > MaxEntriesPerPage || offset + countSize + (count * entrySize) + valueSize > length)
        {
            throw new ArgumentException("Directory out of bounds.");
        }

        var block = new byte[(count * entrySize) + valueSize];
        stream.ReadExactly(block);
        long width = 0, height = 0;
        int compression = 0, photometric = 0;
        var tiled = false;
        string? description = null;
        for (var i = 0; i < count; i++)
        {
            var entry = block.AsSpan(i * entrySize, entrySize);
            var tag = ReadU16(entry, 0, little);
            var type = ReadU16(entry, 2, little);
            var items = big ? (long)ReadU64(entry, 4, little) : ReadU32(entry, 4, little);
            var value = entry[(big ? 12 : 8)..];
            switch (tag)
            {
                case TagWidth:
                    width = ScalarOf(type, value, little);
                    break;
                case TagHeight:
                    height = ScalarOf(type, value, little);
                    break;
                case TagCompression:
                    compression = (int)ScalarOf(type, value, little);
                    break;
                case TagPhotometric:
                    photometric = (int)ScalarOf(type, value, little);
                    break;
                case TagTileWidth:
                    tiled = true;
                    break;
                case TagDescription when type == 2 && items > 0:
                    description = ReadAscii(stream, value, items, little, big, length);
                    break;
            }
        }

        page = new TiffPage(index, width, height, compression, photometric, tiled, description);
        var nextOffset = block.AsSpan((int)(count * entrySize), valueSize);
        return big ? (long)ReadU64(nextOffset, 0, little) : ReadU32(nextOffset, 0, little);
    }

    private static string ReadAscii(Stream stream, ReadOnlySpan<byte> value, long items, bool little, bool big, long length)
    {
        var inline = big ? 8 : 4;
        var take = (int)Math.Min(items, DescriptionBytes);
        byte[] bytes;
        if (items <= inline)
        {
            bytes = value[..take].ToArray();
        }
        else
        {
            var at = big ? (long)ReadU64(value, 0, little) : ReadU32(value, 0, little);
            if (at < 0 || at + take > length)
            {
                throw new ArgumentException("Value out of bounds.");
            }

            var position = stream.Position;
            stream.Position = at;
            bytes = new byte[take];
            stream.ReadExactly(bytes);
            stream.Position = position;
        }

        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    private static long ScalarOf(int type, ReadOnlySpan<byte> value, bool little) => type switch
    {
        3 => ReadU16(value, 0, little),
        4 => ReadU32(value, 0, little),
        16 => (long)ReadU64(value, 0, little),
        _ => 0,
    };

    private static bool IsLabelOrMacro(TiffPage page) =>
        page.Description is { } d && (d.Contains("\nlabel ", StringComparison.Ordinal) || d.Contains("\nmacro ", StringComparison.Ordinal)
            || d.StartsWith("label ", StringComparison.Ordinal) || d.StartsWith("macro ", StringComparison.Ordinal));

    private static ushort ReadU16(ReadOnlySpan<byte> b, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt16BigEndian(b[at..]);

    private static uint ReadU32(ReadOnlySpan<byte> b, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt32BigEndian(b[at..]);

    private static ulong ReadU64(ReadOnlySpan<byte> b, int at, bool little) =>
        little ? BinaryPrimitives.ReadUInt64LittleEndian(b[at..]) : BinaryPrimitives.ReadUInt64BigEndian(b[at..]);
}
