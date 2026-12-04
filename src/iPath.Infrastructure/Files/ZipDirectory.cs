using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace iPath.Infrastructure.Files;

public sealed record ZipEntryInfo(string Name, long CompressedSize, long UncompressedSize, long LocalHeaderOffset, int Method, bool Encrypted)
{
    public bool IsDirectory => Name.EndsWith('/');
}

// A zip's central directory read straight from a seekable stream, one record at a time (F1): names and sizes only. No
// entry is ever extracted or decompressed except through ReadEntry, which is bounded in the bytes it returns. The
// number of entries is checked against the count in the end record before any record is read; a record that does not
// fit the directory, an unknown signature or an oversized name throws InvalidDataException.
public static class ZipDirectory
{
    private const uint EndSignature = 0x06054B50;
    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint Zip64EndSignature = 0x06064B50;
    private const uint CentralSignature = 0x02014B50;
    private const uint LocalSignature = 0x04034B50;
    private const int MaxNameBytes = 1024;
    private const int MaxExtraBytes = 4096;

    public static IEnumerable<ZipEntryInfo> Entries(Stream stream, long maxEntries)
    {
        var (count, offset, size) = ReadEnd(stream);
        if (count > maxEntries)
        {
            throw new InvalidDataException("Too many entries.");
        }

        if (offset < 0 || size < 0 || offset + size > stream.Length)
        {
            throw new InvalidDataException("Directory out of bounds.");
        }

        return Walk(stream, count, offset, size);
    }

    // At most maxBytes of one entry's data, decompressed; null when it is larger, encrypted or uses another method.
    public static byte[]? ReadEntry(Stream stream, ZipEntryInfo entry, int maxBytes)
    {
        if (entry.LocalHeaderOffset < 0 || entry.LocalHeaderOffset + 30 > stream.Length)
        {
            throw new InvalidDataException("Bad local header offset.");
        }

        if (entry.Encrypted || entry.UncompressedSize > maxBytes || entry.CompressedSize > maxBytes || entry.Method is not (0 or 8))
        {
            return null;
        }

        var local = new byte[30];
        stream.Position = entry.LocalHeaderOffset;
        stream.ReadExactly(local);
        if (BinaryPrimitives.ReadUInt32LittleEndian(local) != LocalSignature)
        {
            throw new InvalidDataException("Bad local header.");
        }

        var dataAt = entry.LocalHeaderOffset + 30 + BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(26)) + BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(28));
        if (dataAt + entry.CompressedSize > stream.Length)
        {
            throw new InvalidDataException("Entry out of bounds.");
        }

        var raw = new byte[entry.CompressedSize];
        stream.Position = dataAt;
        stream.ReadExactly(raw);
        if (entry.Method == 0)
        {
            return raw;
        }

        using var inflate = new DeflateStream(new MemoryStream(raw), CompressionMode.Decompress);
        // The buffer is the declared size (never more than the cap) plus one byte: more data than declared is refused.
        var limit = (int)Math.Min(entry.UncompressedSize, maxBytes);
        var result = new byte[limit + 1];
        var read = inflate.ReadAtLeast(result, result.Length, throwOnEndOfStream: false);
        return read > limit ? null : result.AsSpan(0, read).ToArray();
    }

    private static (long Count, long Offset, long Size) ReadEnd(Stream stream)
    {
        var length = stream.Length;
        var tailLength = (int)Math.Min(length, 22 + ushort.MaxValue);
        if (tailLength < 22)
        {
            throw new InvalidDataException("Too short.");
        }

        var tail = new byte[tailLength];
        stream.Position = length - tailLength;
        stream.ReadExactly(tail);
        var at = -1;
        for (var i = tailLength - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndSignature
                && i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tailLength)
            {
                at = i;
                break;
            }
        }

        if (at < 0)
        {
            throw new InvalidDataException("No end record.");
        }

        var end = tail.AsSpan(at);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        if (count != 0xFFFF && size != 0xFFFFFFFF && offset != 0xFFFFFFFF)
        {
            return (count, offset, size);
        }

        var endAt = length - tailLength + at;
        if (endAt < 20 + 56)
        {
            throw new InvalidDataException("No zip64 record.");
        }

        var locator = new byte[20];
        stream.Position = endAt - 20;
        stream.ReadExactly(locator);
        if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != Zip64LocatorSignature)
        {
            throw new InvalidDataException("No zip64 locator.");
        }

        var recordAt = BinaryPrimitives.ReadInt64LittleEndian(locator.AsSpan(8));
        if (recordAt < 0 || recordAt + 56 > length)
        {
            throw new InvalidDataException("Zip64 record out of bounds.");
        }

        var record = new byte[56];
        stream.Position = recordAt;
        stream.ReadExactly(record);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != Zip64EndSignature)
        {
            throw new InvalidDataException("Bad zip64 record.");
        }

        return (BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32)), BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(48)), BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(40)));
    }

    private static IEnumerable<ZipEntryInfo> Walk(Stream stream, long count, long offset, long size)
    {
        var end = offset + size;
        var position = offset;
        var fixedPart = new byte[46];
        for (long i = 0; i < count; i++)
        {
            if (position + 46 > end)
            {
                throw new InvalidDataException("Directory ends early.");
            }

            stream.Position = position;
            stream.ReadExactly(fixedPart);
            if (BinaryPrimitives.ReadUInt32LittleEndian(fixedPart) != CentralSignature)
            {
                throw new InvalidDataException("Bad directory record.");
            }

            var flags = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(8));
            var method = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(10));
            long compressed = BinaryPrimitives.ReadUInt32LittleEndian(fixedPart.AsSpan(20));
            long uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(fixedPart.AsSpan(24));
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(32));
            long local = BinaryPrimitives.ReadUInt32LittleEndian(fixedPart.AsSpan(42));
            if (nameLength is 0 or > MaxNameBytes || extraLength > MaxExtraBytes || position + 46 + nameLength + extraLength + commentLength > end)
            {
                throw new InvalidDataException("Bad record lengths.");
            }

            var variable = new byte[nameLength + extraLength];
            stream.ReadExactly(variable);
            if (compressed == 0xFFFFFFFF || uncompressed == 0xFFFFFFFF || local == 0xFFFFFFFF)
            {
                ApplyZip64(variable.AsSpan(nameLength), ref uncompressed, ref compressed, ref local);
            }

            if (compressed < 0 || uncompressed < 0 || local < 0 || local + 30 > stream.Length)
            {
                throw new InvalidDataException("Entry sizes or offset out of range.");
            }

            var utf8 = (flags & 0x0800) != 0;
            var name = (utf8 ? Encoding.UTF8 : Encoding.Latin1).GetString(variable, 0, nameLength);
            yield return new ZipEntryInfo(name, compressed, uncompressed, local, method, (flags & 1) != 0);
            position += 46 + nameLength + extraLength + commentLength;
        }
    }

    private static long NextValue(ReadOnlySpan<byte> data, ref int used)
    {
        if (used + 8 > data.Length)
        {
            throw new InvalidDataException("Short zip64 field.");
        }

        var value = BinaryPrimitives.ReadInt64LittleEndian(data[used..]);
        used += 8;
        return value;
    }

    private static void ApplyZip64(ReadOnlySpan<byte> extra, ref long uncompressed, ref long compressed, ref long local)
    {
        var at = 0;
        while (at + 4 <= extra.Length)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra[at..]);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(extra[(at + 2)..]);
            if (at + 4 + length > extra.Length)
            {
                break;
            }

            if (id == 1)
            {
                var data = extra.Slice(at + 4, length);
                var used = 0;
                if (uncompressed == 0xFFFFFFFF)
                {
                    uncompressed = NextValue(data, ref used);
                }

                if (compressed == 0xFFFFFFFF)
                {
                    compressed = NextValue(data, ref used);
                }

                if (local == 0xFFFFFFFF)
                {
                    local = NextValue(data, ref used);
                }

                return;
            }

            at += 4 + length;
        }

        throw new InvalidDataException("Missing zip64 field.");
    }
}
