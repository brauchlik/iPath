using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace SlideConverter.Dicom;

/// <summary>
/// A set of DICOM data elements, written as explicit VR little endian (the format of the files this program makes). Elements are kept sorted by tag, as the standard wants;
/// a sequence is built from item sets and written with defined lengths. Small on purpose: only the value kinds the whole-slide files need.
/// </summary>
internal sealed class DicomElements
{
    private readonly SortedDictionary<uint, byte[]> _elements = [];

    public static uint Tag(ushort group, ushort element) => ((uint)group << 16) | element;

    private static bool LongForm(string vr) => vr is "OB" or "OD" or "OF" or "OL" or "OV" or "OW" or "SQ" or "SV" or "UC" or "UN" or "UR" or "UT" or "UV";

    private DicomElements Put(uint tag, string vr, ReadOnlySpan<byte> value, byte pad)
    {
        var length = value.Length + (value.Length & 1);
        var longForm = LongForm(vr);
        var bytes = new byte[(longForm ? 12 : 8) + length];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)(tag >> 16));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)tag);
        bytes[4] = (byte)vr[0];
        bytes[5] = (byte)vr[1];
        int at;
        if (longForm)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)length);
            at = 12;
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)length);
            at = 8;
        }
        value.CopyTo(bytes.AsSpan(at));
        if ((value.Length & 1) == 1)
        {
            bytes[at + value.Length] = pad;
        }
        _elements[tag] = bytes;
        return this;
    }

    /// <summary>A text value. Names, identifiers and the like are cut to <paramref name="maxChars"/> characters (the standard's limit for the VR) and written as UTF-8.</summary>
    public DicomElements Text(uint tag, string vr, string value, int maxChars = 0)
    {
        if (maxChars > 0 && value.Length > maxChars)
        {
            value = value[..maxChars];
        }
        return Put(tag, vr, Encoding.UTF8.GetBytes(value), vr == "UI" ? (byte)0 : (byte)' ');
    }

    public DicomElements Uid(uint tag, string value) => Text(tag, "UI", value);

    /// <summary>A value with several parts (for example the four values of an image type), joined with a backslash.</summary>
    public DicomElements Multi(uint tag, string vr, params string[] values) => Text(tag, vr, string.Join('\\', values));

    public DicomElements Decimals(uint tag, params double[] values) =>
        Text(tag, "DS", string.Join('\\', values.Select(FormatDecimal)));

    public DicomElements Integer(uint tag, long value) => Text(tag, "IS", value.ToString(CultureInfo.InvariantCulture));

    public DicomElements Us(uint tag, params ushort[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        }
        return Put(tag, "US", bytes, 0);
    }

    public DicomElements Ul(uint tag, uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return Put(tag, "UL", bytes, 0);
    }

    public DicomElements Sl(uint tag, int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return Put(tag, "SL", bytes, 0);
    }

    public DicomElements Fl(uint tag, float value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(bytes, value);
        return Put(tag, "FL", bytes, 0);
    }

    public DicomElements Attribute(uint tag, uint pointed)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)(pointed >> 16));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)pointed);
        return Put(tag, "AT", bytes, 0);
    }

    public DicomElements Bytes(uint tag, string vr, ReadOnlySpan<byte> value) => Put(tag, vr, value, 0);

    public DicomElements Longs(uint tag, IReadOnlyList<long> values)
    {
        var bytes = new byte[values.Count * 8];
        for (var i = 0; i < values.Count; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * 8), values[i]);
        }
        return Put(tag, "OV", bytes, 0);
    }

    /// <summary>A sequence of items, each a set of elements. An empty list is an empty sequence (a value the standard asks for even when there is nothing to say).</summary>
    public DicomElements Sequence(uint tag, params DicomElements[] items)
    {
        using var body = new MemoryStream();
        Span<byte> head = stackalloc byte[8];
        foreach (var item in items)
        {
            var content = item.ToBytes();
            BinaryPrimitives.WriteUInt16LittleEndian(head, 0xFFFE);
            BinaryPrimitives.WriteUInt16LittleEndian(head[2..], 0xE000);
            BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)content.Length);
            body.Write(head);
            body.Write(content);
        }
        return Put(tag, "SQ", body.ToArray(), 0);
    }

    public byte[] ToBytes()
    {
        using var all = new MemoryStream();
        foreach (var bytes in _elements.Values)
        {
            all.Write(bytes);
        }
        return all.ToArray();
    }

    /// <summary>A number in the form of the DS value representation (at most 16 characters).</summary>
    internal static string FormatDecimal(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Length <= 16 && !text.Contains('E'))
        {
            return text;
        }
        // Very small or long values: fixed notation, cut to 16 characters.
        text = value.ToString("0.###############", CultureInfo.InvariantCulture);
        return text.Length > 16 ? text[..16].TrimEnd('.') : text;
    }

    /// <summary>A UID made from a random 128-bit number (the "2.25." form, which needs no registered root).</summary>
    public static string NewUid() => "2.25." + new BigInteger(Guid.NewGuid().ToByteArray(), isUnsigned: true).ToString(CultureInfo.InvariantCulture);
}
