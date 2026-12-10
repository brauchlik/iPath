using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;

namespace SlideConverter.Dicom;

/// <summary>What the DICOM files are made from (a pyramidal JPEG TIFF written by vips) and what they say about the slide.</summary>
/// <param name="SpecimenName">The name the person chose for the slide (the only text from the slide's own side that goes into the files; never the scanner's label). Null or empty: a neutral identifier is written.</param>
/// <param name="MicronsPerPixelX">Pixel size of the full-size picture, from the scanner file (micrometres per pixel).</param>
/// <param name="ObjectivePower">The objective magnification, when the scanner file says it (e.g. 20 or 40).</param>
/// <param name="ForceExtendedOffsetTable">For tests: the Extended Offset Table is written even when the Basic Offset Table would do.</param>
internal sealed record DicomJob(
    string TiffPath,
    string OutputFolder,
    string FileBase,
    string? SpecimenName,
    double MicronsPerPixelX,
    double MicronsPerPixelY,
    double? ObjectivePower,
    string SoftwareVersion,
    DateTimeOffset Now,
    bool ForceExtendedOffsetTable = false);

/// <summary>
/// Writes the "VL Whole Slide Microscopy Image" files of one slide (DICOM, one file per zoom level, JPEG tiles as they are, full grid of equal tiles): the form that
/// viewers and archives for pathology slides read. No label picture and no overview picture are written, and no patient data (the patient and study fields are empty).
/// </summary>
internal static class WholeSlideDicom
{
    public const string SopClassUid = "1.2.840.10008.5.1.4.1.1.77.1.6";
    public const string JpegBaselineTransferSyntax = "1.2.840.10008.1.2.4.50";
    // Names this program as the maker of the files (a fixed UID that belongs to this program).
    private const string ImplementationClassUid = "2.25.213404618563917542081365927204339226001";
    private const long MaxBasicOffset = uint.MaxValue;
    /// <summary>The tile size of the DICOM files (a multiple of 16, as JPEG wants).</summary>
    public const int TileSize = 256;
    /// <summary>The most tiles in the biggest zoom level (the reader of the picture file takes no more).</summary>
    /// <summary>The identifier written while the person has not chosen a name of their own (the file name of the scanner can identify a patient).</summary>
    public const string NeutralIdentifier = "SLIDE";
    public const int MaxTilesPerLevel = 3_500_000;

    public static long TileCount(long width, long height) => ((width + TileSize - 1) / TileSize) * ((height + TileSize - 1) / TileSize);

    public static IReadOnlyList<string> Write(DicomJob job, IProgress<double>? progress, CancellationToken cancel)
    {
        if (!(job.MicronsPerPixelX is > 0.01 and < 100) || !(job.MicronsPerPixelY is > 0.01 and < 100))
        {
            throw new InvalidDataException("The pixel size is not usable.");
        }
        var levels = TiffTiles.Read(job.TiffPath);
        var first = levels[0];
        // The levels must get smaller (the pyramid of vips does): a file in any other order is not written.
        for (var i = 1; i < levels.Count; i++)
        {
            if (levels[i].Width > levels[i - 1].Width || levels[i].Height > levels[i - 1].Height)
            {
                throw new InvalidDataException("The zoom levels are not in order.");
            }
        }
        var ids = new Ids();
        var total = levels.Sum(l => (double)l.Offsets.Length);
        double done = 0;
        var files = new List<string>();
        using var tiff = new FileStream(job.TiffPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        for (var index = 0; index < levels.Count; index++)
        {
            var level = levels[index];
            var path = Path.Combine(job.OutputFolder, string.Create(CultureInfo.InvariantCulture, $"{job.FileBase}-level{index:00}.dcm"));
            files.Add(path);
            var sopInstance = DicomElements.NewUid();
            var dataset = Dataset(job, first, level, index, ids, sopInstance);
            WriteFile(path, sopInstance, dataset, tiff, level, job.ForceExtendedOffsetTable, cancel, n =>
            {
                done += n;
                progress?.Report(Math.Min(done / total, 1));
            });
        }
        return files;
    }

    private static DicomElements Code(string value, string scheme, string meaning) =>
        new DicomElements().Text(0x00080100, "SH", value).Text(0x00080102, "SH", scheme).Text(0x00080104, "LO", meaning);

    private static DicomElements Dataset(DicomJob job, TiffLevel first, TiffLevel level, int index, Ids ids, string sopInstance)
    {
        var name = string.IsNullOrWhiteSpace(job.SpecimenName) ? NeutralIdentifier : job.SpecimenName.Trim();
        var date = job.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var time = job.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
        var scale = (double)first.Width / level.Width;
        var scaleY = (double)first.Height / level.Height;
        var frames = level.Offsets.Length;
        var compressed = 0L;
        for (var i = 0; i < frames; i++)
        {
            compressed += level.ByteCounts[i];
        }
        var ratio = compressed > 0 ? (double)frames * level.TileWidth * level.TileHeight * 3 / compressed : 1;
        var photometric = level.Photometric == 2 ? "RGB" : level.SubsampleHorizontal == 1 && level.SubsampleVertical == 1 ? "YBR_FULL" : "YBR_FULL_422";
        var imageType = index == 0 ? new[] { "DERIVED", "PRIMARY", "VOLUME", "NONE" } : ["DERIVED", "PRIMARY", "VOLUME", "RESAMPLED"];
        // Always the built-in standard profile: nothing of the scanner's own colour profile (which has a description text) is copied.
        var icc = SrgbProfile();

        var optical = new DicomElements()
            .Text(0x00480106, "SH", "1")
            .Bytes(0x00282000, "OB", icc)
            .Sequence(0x00220016, Code("111744", "DCM", "Brightfield illumination"))
            .Sequence(0x00480108, Code("414298005", "SCT", "Full Spectrum"));
        if (job.ObjectivePower is > 0 and < 1000)
        {
            optical.Decimals(0x00480112, job.ObjectivePower.Value);
        }

        var d = new DicomElements()
            .Text(0x00080005, "CS", "ISO_IR 192")
            .Multi(0x00080008, "CS", imageType)
            .Uid(0x00080016, SopClassUid)
            .Uid(0x00080018, sopInstance)
            .Text(0x00080020, "DA", date)
            .Text(0x00080023, "DA", date)
            .Text(0x0008002A, "DT", job.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture))
            .Text(0x00080030, "TM", time)
            .Text(0x00080033, "TM", time)
            .Text(0x00080050, "SH", "")
            .Text(0x00080060, "CS", "SM")
            .Text(0x00080070, "LO", "iPath")
            .Text(0x00080090, "PN", "")
            .Text(0x00081090, "LO", "Slide Converter")
            .Text(0x00089206, "CS", "VOLUME")
            .Text(0x00100010, "PN", "")
            .Text(0x00100020, "LO", "")
            .Text(0x00100030, "DA", "")
            .Text(0x00100040, "CS", "")
            .Text(0x00181000, "LO", "0")
            .Text(0x00181020, "LO", job.SoftwareVersion, 64)
            .Uid(0x0020000D, ids.Study)
            .Uid(0x0020000E, ids.Series)
            .Text(0x00200010, "SH", "1")
            .Integer(0x00200011, 1)
            .Integer(0x00200013, index + 1)
            .Uid(0x00200052, ids.FrameOfReference)
            .Text(0x00201040, "LO", "SLIDE_CORNER")
            .Us(0x00280002, 3)
            .Text(0x00280004, "CS", photometric)
            .Us(0x00280006, 0)
            .Integer(0x00280008, frames)
            .Us(0x00280010, (ushort)level.TileHeight)
            .Us(0x00280011, (ushort)level.TileWidth)
            .Us(0x00280100, 8)
            .Us(0x00280101, 8)
            .Us(0x00280102, 7)
            .Us(0x00280103, 0)
            .Text(0x00280301, "CS", "NO")
            .Text(0x00280302, "CS", "NO")
            .Text(0x00282110, "CS", "01")
            .Decimals(0x00282112, Math.Round(ratio, 2))
            .Text(0x00282114, "CS", "ISO_10918_1")
            .Text(0x00400512, "LO", name, 64)
            .Sequence(0x00400513)
            .Sequence(0x00400518, Code("433466003", "SCT", "Microscope slide"))
            .Sequence(0x00400555)
            .Sequence(0x00400560, new DicomElements()
                .Text(0x00400551, "LO", name, 64)
                .Uid(0x00400554, ids.Specimen)
                .Sequence(0x00400562)
                .Sequence(0x00400610))
            .Fl(0x00480001, (float)(first.Width * job.MicronsPerPixelX / 1000))
            .Fl(0x00480002, (float)(first.Height * job.MicronsPerPixelY / 1000))
            .Fl(0x00480003, 0.001f)
            .Ul(0x00480006, (uint)level.Width)
            .Ul(0x00480007, (uint)level.Height)
            .Sequence(0x00480008, new DicomElements().Decimals(0x0040072A, 0).Decimals(0x0040073A, 0))
            .Text(0x00480010, "CS", "NO")
            .Text(0x00480011, "CS", "AUTO")
            .Text(0x00480012, "CS", "NO")
            .Decimals(0x00480102, 0, -1, 0, -1, 0, 0)
            .Sequence(0x00480105, optical)
            .Ul(0x00480302, 1)
            .Ul(0x00480303, 1)
            .Text(0x00209311, "CS", "TILED_FULL")
            .Sequence(0x00209221, new DicomElements().Uid(0x00209164, ids.Dimensions))
            .Sequence(0x00209222,
                new DicomElements().Attribute(0x00209165, 0x0048021E).Attribute(0x00209167, 0x0048021A).Uid(0x00209164, ids.Dimensions)
                    .Text(0x00209421, "LO", "Column Position In Total Image Pixel Matrix"),
                new DicomElements().Attribute(0x00209165, 0x0048021F).Attribute(0x00209167, 0x0048021A).Uid(0x00209164, ids.Dimensions)
                    .Text(0x00209421, "LO", "Row Position In Total Image Pixel Matrix"))
            .Sequence(0x52009229, new DicomElements()
                .Sequence(0x00289110, new DicomElements()
                    .Decimals(0x00280030, job.MicronsPerPixelY / 1000 * scaleY, job.MicronsPerPixelX / 1000 * scale)
                    .Decimals(0x00180050, 0.001))
                .Sequence(0x00400710, new DicomElements().Multi(0x00089007, "CS", imageType))
                .Sequence(0x00480207, new DicomElements().Text(0x00480106, "SH", "1")));
        return d;
    }

    private sealed record Ids(string Study, string Series, string FrameOfReference, string Dimensions, string Specimen)
    {
        public Ids() : this(DicomElements.NewUid(), DicomElements.NewUid(), DicomElements.NewUid(), DicomElements.NewUid(), DicomElements.NewUid())
        {
        }
    }

    internal static byte[] SrgbProfile()
    {
        using var stream = typeof(WholeSlideDicom).Assembly.GetManifestResourceStream("srgb.icc") ?? throw new InvalidOperationException("The colour profile is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>
    /// Where each frame lies in the pixel data: the offsets from the first item (item header included) and the total. A level with more than 4 GB of frames gets an
    /// Extended Offset Table instead of the Basic Offset Table (whose offsets are 32 bit).
    /// </summary>
    internal static (long[] Offsets, long ItemsTotal, bool Extended) Layout(IReadOnlyList<long> paddedLengths)
    {
        var offsets = new long[paddedLengths.Count];
        long at = 0;
        for (var i = 0; i < paddedLengths.Count; i++)
        {
            offsets[i] = at;
            at += 8 + paddedLengths[i];
        }
        return (offsets, at, paddedLengths.Count > 0 && offsets[^1] > MaxBasicOffset);
    }

    private static void WriteFile(string path, string sopInstance, DicomElements dataset, FileStream tiff, TiffLevel level, bool forceExtended, CancellationToken cancel, Action<int> progress)
    {
        var frames = level.Offsets.Length;
        var padded = new long[frames];
        for (var i = 0; i < frames; i++)
        {
            var length = TiffTiles.FrameLength(level, i);
            padded[i] = length + (length & 1);
        }
        var (offsets, _, needsExtended) = Layout(padded);
        var extended = needsExtended || forceExtended;
        if (extended)
        {
            dataset.Longs(0x7FE00001, offsets).Longs(0x7FE00002, padded);
        }
        var meta = new DicomElements()
            .Bytes(0x00020001, "OB", [0, 1])
            .Uid(0x00020002, SopClassUid)
            .Uid(0x00020003, sopInstance)
            .Uid(0x00020010, JpegBaselineTransferSyntax)
            .Uid(0x00020012, ImplementationClassUid)
            .Text(0x00020013, "SH", "SLIDECONV");
        var metaBytes = meta.ToBytes();
        var lengthElement = new DicomElements().Ul(0x00020000, (uint)metaBytes.Length).ToBytes();

        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        output.Write(new byte[128]);
        output.Write("DICM"u8);
        output.Write(lengthElement);
        output.Write(metaBytes);
        output.Write(dataset.ToBytes());

        // Pixel Data: undefined length, then the offset table item, one item for each frame, then the end of the sequence.
        Span<byte> head = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(head, 0x7FE0);
        BinaryPrimitives.WriteUInt16LittleEndian(head[2..], 0x0010);
        head[4] = (byte)'O';
        head[5] = (byte)'B';
        BinaryPrimitives.WriteUInt32LittleEndian(head[8..], 0xFFFFFFFF);
        output.Write(head);
        WriteItem(output, extended ? [] : OffsetTable(offsets));
        var item = new byte[8];
        for (var i = 0; i < frames; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var frame = TiffTiles.ReadFrame(tiff, level, i);
            BinaryPrimitives.WriteUInt16LittleEndian(item, 0xFFFE);
            BinaryPrimitives.WriteUInt16LittleEndian(item.AsSpan(2), 0xE000);
            BinaryPrimitives.WriteUInt32LittleEndian(item.AsSpan(4), (uint)padded[i]);
            output.Write(item);
            output.Write(frame);
            if (padded[i] != frame.Length)
            {
                output.WriteByte(0);
            }
            if ((i & 255) == 255)
            {
                progress(256);
            }
        }
        progress(frames & 255);
        Span<byte> end = stackalloc byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(end, 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(end[2..], 0xE0DD);
        output.Write(end);
    }

    private static byte[] OffsetTable(long[] offsets)
    {
        var bytes = new byte[offsets.Length * 4];
        for (var i = 0; i < offsets.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), (uint)offsets[i]);
        }
        return bytes;
    }

    private static void WriteItem(Stream output, byte[] content)
    {
        Span<byte> head = stackalloc byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(head, 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(head[2..], 0xE000);
        BinaryPrimitives.WriteUInt32LittleEndian(head[4..], (uint)content.Length);
        output.Write(head);
        output.Write(content);
    }
}
