using System.Buffers.Binary;
using System.Text;

namespace iPath.Api.Tests.Infrastructure;

// Hostile zips made by rewriting one record of a good zip's central directory (no comment, no zip64 end record).
public static class ZipCraft
{
    // patch gets the 46 fixed bytes of the entry's record and its extra field; it may change both.
    public static byte[] PatchCentral(byte[] zip, string entryName, Action<byte[], List<byte>> patch)
    {
        var end = zip.Length - 22;
        if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end)) != 0x06054B50)
        {
            throw new InvalidOperationException("Expected an end record without a comment.");
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(end + 10));
        var directoryAt = (int)BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(end + 16));
        var result = new List<byte>(zip.AsSpan(0, directoryAt).ToArray());
        var rebuilt = new List<byte>();
        var at = directoryAt;
        var patched = false;
        for (var i = 0; i < count; i++)
        {
            var fixedPart = zip.AsSpan(at, 46).ToArray();
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedPart.AsSpan(32));
            var name = zip.AsSpan(at + 46, nameLength).ToArray();
            var extra = zip.AsSpan(at + 46 + nameLength, extraLength).ToArray().ToList();
            var comment = zip.AsSpan(at + 46 + nameLength + extraLength, commentLength).ToArray();
            if (Encoding.UTF8.GetString(name) == entryName)
            {
                patch(fixedPart, extra);
                BinaryPrimitives.WriteUInt16LittleEndian(fixedPart.AsSpan(30), (ushort)extra.Count);
                patched = true;
            }

            rebuilt.AddRange(fixedPart);
            rebuilt.AddRange(name);
            rebuilt.AddRange(extra);
            rebuilt.AddRange(comment);
            at += 46 + nameLength + extraLength + commentLength;
        }

        if (!patched)
        {
            throw new InvalidOperationException($"No entry {entryName}.");
        }

        result.AddRange(rebuilt);
        var endRecord = zip.AsSpan(end, 22).ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(endRecord.AsSpan(12), (uint)rebuilt.Count);
        result.AddRange(endRecord);
        return result.ToArray();
    }

    // The local header offset 0xFFFFFFFF with a zip64 field saying -1.
    public static void NegativeZip64Offset(byte[] fixedPart, List<byte> extra)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(fixedPart.AsSpan(42), 0xFFFFFFFF);
        extra.AddRange([0x01, 0x00, 0x08, 0x00]);
        extra.AddRange(BitConverter.GetBytes(-1L));
    }

    public static void OffsetPastTheEnd(byte[] fixedPart, List<byte> extra) =>
        BinaryPrimitives.WriteUInt32LittleEndian(fixedPart.AsSpan(42), 0x7FFFFF00);

    public static void DeclaredSize(byte[] fixedPart, List<byte> extra, uint size) =>
        BinaryPrimitives.WriteUInt32LittleEndian(fixedPart.AsSpan(24), size);
}
