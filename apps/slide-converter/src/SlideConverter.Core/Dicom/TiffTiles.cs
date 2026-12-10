using System.Buffers.Binary;

namespace SlideConverter.Dicom;

/// <summary>One picture of a pyramidal tiled TIFF (one zoom level): where its JPEG tiles lie in the file.</summary>
internal sealed record TiffLevel(
    long Width,
    long Height,
    int TileWidth,
    int TileHeight,
    int Photometric,
    int SubsampleHorizontal,
    int SubsampleVertical,
    long[] Offsets,
    long[] ByteCounts,
    byte[]? JpegTables)
{
    public int TilesAcross => (int)((Width + TileWidth - 1) / TileWidth);
    public int TilesDown => (int)((Height + TileHeight - 1) / TileHeight);
}

/// <summary>
/// A small reader for the one kind of TIFF that vips writes for this converter (tiled, JPEG, one picture per zoom level, little-endian, classic or BigTIFF): it finds the tiles, it
/// does not decode anything. Everything it reads is bounded, because the file is a work file of a program on this PC but is still read as untrusted bytes.
/// </summary>
internal static class TiffTiles
{
    private const int MaxLevels = 64;
    private const int MaxTiles = 4_000_000;
    private const int MaxTileBytes = 64 << 20;
    private const int MaxSmallBlob = 4 << 20;

    public static List<TiffLevel> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var reader = new Reader(stream);
        return reader.ReadLevels();
    }

    /// <summary>The bytes of one tile as a complete JPEG stream (the shared tables put in front of the tile data), the form DICOM wants for a frame.</summary>
    public static byte[] ReadFrame(Stream stream, TiffLevel level, int index)
    {
        var count = level.ByteCounts[index];
        var offset = level.Offsets[index];
        // No sum of two numbers from the file: it could wrap around.
        if (count < 4 || count > MaxTileBytes || offset < 0 || offset > stream.Length || count > stream.Length - offset)
        {
            throw new InvalidDataException("A tile of the picture file lies outside the file.");
        }
        var tile = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(tile);
        if (tile[0] != 0xFF || tile[1] != 0xD8)
        {
            throw new InvalidDataException("A tile of the picture file is not a JPEG picture.");
        }
        var tables = level.JpegTables;
        if (tables is null || tables.Length < 6)
        {
            return tile;
        }
        // Tables: SOI .. EOI. Tile: SOI + the rest. Together: SOI + tables + the rest of the tile.
        if (tables[0] != 0xFF || tables[1] != 0xD8 || tables[^2] != 0xFF || tables[^1] != 0xD9)
        {
            throw new InvalidDataException("The JPEG tables of the picture file are not as expected.");
        }
        var joined = new byte[tile.Length + tables.Length - 4];
        joined[0] = 0xFF;
        joined[1] = 0xD8;
        Buffer.BlockCopy(tables, 2, joined, 2, tables.Length - 4);
        Buffer.BlockCopy(tile, 2, joined, tables.Length - 2, tile.Length - 2);
        return joined;
    }

    /// <summary>The size a frame has once the tables are in front of it (so that the DICOM file can be laid out before any tile is read).</summary>
    public static long FrameLength(TiffLevel level, int index) =>
        level.ByteCounts[index] + (level.JpegTables is { Length: >= 6 } t ? t.Length - 4 : 0);

    private sealed class Reader(FileStream stream)
    {
        private readonly byte[] _buffer = new byte[8];

        public List<TiffLevel> ReadLevels()
        {
            var header = new byte[16];
            if (stream.Read(header, 0, 8) < 8 || header[0] != (byte)'I' || header[1] != (byte)'I')
            {
                throw new InvalidDataException("The picture file is not a little-endian TIFF.");
            }
            var magic = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
            long next;
            bool big;
            if (magic == 42)
            {
                big = false;
                next = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
            }
            else if (magic == 43)
            {
                big = true;
                stream.ReadExactly(header, 8, 8);
                next = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
            }
            else
            {
                throw new InvalidDataException("The picture file is not a TIFF.");
            }
            var levels = new List<TiffLevel>();
            var seen = new HashSet<long>();
            while (next != 0 && levels.Count < MaxLevels && seen.Add(next))
            {
                levels.Add(ReadIfd(next, big, out next));
            }
            if (levels.Count == 0)
            {
                throw new InvalidDataException("The picture file holds no picture.");
            }
            return levels;
        }

        private TiffLevel ReadIfd(long offset, bool big, out long next)
        {
            if (offset < 8 || offset >= stream.Length)
            {
                throw new InvalidDataException("The picture file is damaged.");
            }
            stream.Seek(offset, SeekOrigin.Begin);
            long count;
            if (big)
            {
                stream.ReadExactly(_buffer, 0, 8);
                count = BinaryPrimitives.ReadInt64LittleEndian(_buffer);
            }
            else
            {
                stream.ReadExactly(_buffer, 0, 2);
                count = BinaryPrimitives.ReadUInt16LittleEndian(_buffer);
            }
            if (count is < 1 or > 512)
            {
                throw new InvalidDataException("The picture file is damaged.");
            }
            var entrySize = big ? 20 : 12;
            var raw = new byte[count * entrySize];
            stream.ReadExactly(raw);
            var nextBytes = new byte[big ? 8 : 4];
            stream.ReadExactly(nextBytes);
            next = big ? BinaryPrimitives.ReadInt64LittleEndian(nextBytes) : BinaryPrimitives.ReadUInt32LittleEndian(nextBytes);

            long width = 0, height = 0, tileW = 0, tileH = 0, compression = 0, photometric = 0, samples = 0, bits = 8, planar = 1;
            long subH = 2, subV = 2;
            long[]? offsets = null, counts = null;
            byte[]? tables = null;
            for (var i = 0; i < count; i++)
            {
                var e = raw.AsSpan(i * entrySize, entrySize);
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(e);
                var type = BinaryPrimitives.ReadUInt16LittleEndian(e[2..]);
                var n = big ? BinaryPrimitives.ReadInt64LittleEndian(e[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
                var value = big ? e[12..20] : e[8..12];
                var size = TypeSize(type);
                if (size == 0 || n < 0 || n > int.MaxValue / 8)
                {
                    continue;
                }
                switch (tag)
                {
                    case 256: width = Numbers(type, n, value, big, 1)[0]; break;
                    case 257: height = Numbers(type, n, value, big, 1)[0]; break;
                    case 258: bits = Numbers(type, n, value, big, 3)[0]; break;
                    case 259: compression = Numbers(type, n, value, big, 1)[0]; break;
                    case 262: photometric = Numbers(type, n, value, big, 1)[0]; break;
                    case 277: samples = Numbers(type, n, value, big, 1)[0]; break;
                    case 284: planar = Numbers(type, n, value, big, 1)[0]; break;
                    case 322: tileW = Numbers(type, n, value, big, 1)[0]; break;
                    case 323: tileH = Numbers(type, n, value, big, 1)[0]; break;
                    case 324: offsets = Numbers(type, n, value, big, MaxTiles); break;
                    case 325: counts = Numbers(type, n, value, big, MaxTiles); break;
                    case 347: tables = Blob(type, n, value, big, MaxSmallBlob); break;
                    case 530:
                        var sub = Numbers(type, n, value, big, 2);
                        (subH, subV) = (sub[0], sub.Length > 1 ? sub[1] : 2);
                        break;
                }
            }
            if (width < 1 || height < 1 || tileW < 16 || tileH < 16 || tileW > 4096 || tileH > 4096 || tileW % 16 != 0 || tileH % 16 != 0
                || compression != 7 || samples != 3 || bits != 8 || planar != 1 || photometric is not (2 or 6) || offsets is null || counts is null)
            {
                throw new InvalidDataException("The picture file is not tiled JPEG colour.");
            }
            // Sizes that fit 32 bits only (so the arithmetic below cannot wrap), and every offset and length a plain, non-negative number.
            if (width > int.MaxValue || height > int.MaxValue)
            {
                throw new InvalidDataException("The picture file is too big.");
            }
            var across = (width + tileW - 1) / tileW;
            var down = (height + tileH - 1) / tileH;
            if (across * down > MaxTiles || offsets.Length != across * down || counts.Length != offsets.Length
                || offsets.Any(o => o < 8) || counts.Any(c => c < 0 || c > MaxTileBytes))
            {
                throw new InvalidDataException("The tiles of the picture file do not match its size.");
            }
            return new TiffLevel(width, height, (int)tileW, (int)tileH, (int)photometric, (int)subH, (int)subV, offsets, counts, tables);
        }

        private static int TypeSize(int type) => type switch
        {
            1 or 2 or 6 or 7 => 1,
            3 or 8 => 2,
            4 or 9 or 11 => 4,
            16 or 17 or 18 or 12 or 5 or 10 => 8,
            _ => 0,
        };

        private long[] Numbers(int type, long n, ReadOnlySpan<byte> value, bool big, int max)
        {
            if (n < 1 || n > max || type is not (3 or 4 or 16 or 1))
            {
                throw new InvalidDataException("A number list of the picture file is not as expected.");
            }
            var size = TypeSize(type);
            var bytes = Blob(type, n, value, big, (int)(n * size));
            var result = new long[n];
            for (var i = 0; i < n; i++)
            {
                result[i] = size switch
                {
                    1 => bytes[i],
                    2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2)),
                    4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i * 4)),
                    _ => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i * 8)),
                };
            }
            return result;
        }

        private byte[] Blob(int type, long n, ReadOnlySpan<byte> value, bool big, int max)
        {
            var length = n * TypeSize(type);
            if (length > max)
            {
                throw new InvalidDataException("A part of the picture file is bigger than expected.");
            }
            if (length <= (big ? 8 : 4))
            {
                return value[..(int)length].ToArray();
            }
            var at = big ? BinaryPrimitives.ReadInt64LittleEndian(value) : BinaryPrimitives.ReadUInt32LittleEndian(value);
            if (at < 8 || at > stream.Length || length > stream.Length - at)
            {
                throw new InvalidDataException("A part of the picture file lies outside the file.");
            }
            var here = stream.Position;
            stream.Seek(at, SeekOrigin.Begin);
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            stream.Seek(here, SeekOrigin.Begin);
            return bytes;
        }
    }
}
