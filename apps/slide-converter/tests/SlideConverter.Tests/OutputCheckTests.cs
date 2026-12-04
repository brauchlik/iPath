using System.IO.Compression;
using System.Text;

namespace SlideConverter.Tests;

/// <summary>A zip writer for tests that can write the converter's zip exactly, or the same zip with one thing wrong (an attack the check must refuse).</summary>
public sealed class RawZip
{
    public sealed record Item(string Name, byte[] Data)
    {
        public ushort Flags { get; init; }
        public ushort Method { get; init; }
        public ushort DosTime { get; init; }
        public ushort DosDate { get; init; } = 0x0021;
        public byte[] Extra { get; init; } = [];
        public byte[] Comment { get; init; } = [];
        public byte[]? NameBytes { get; init; }
    }

    public List<Item> Items { get; } = [];
    public byte[] ZipComment { get; set; } = [];
    public byte[] AfterEnd { get; set; } = [];
    public byte[] BetweenLastEntryAndDirectory { get; set; } = [];
    public int GapBeforeEntry { get; set; } = -1;
    public byte[] Gap { get; set; } = [];

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        }
        return c;
    }).ToArray();

    private static uint Crc(byte[] data)
    {
        var c = 0xFFFFFFFF;
        foreach (var b in data)
        {
            c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        }
        return c ^ 0xFFFFFFFF;
    }

    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var offsets = new List<long>();
        for (var i = 0; i < Items.Count; i++)
        {
            if (i == GapBeforeEntry)
            {
                w.Write(Gap);
            }
            var item = Items[i];
            offsets.Add(ms.Position);
            var name = item.NameBytes ?? Encoding.ASCII.GetBytes(item.Name);
            w.Write(0x04034b50);
            w.Write((ushort)20);
            w.Write(item.Flags);
            w.Write(item.Method);
            w.Write(item.DosTime);
            w.Write(item.DosDate);
            w.Write(Crc(item.Data));
            w.Write((uint)item.Data.Length);
            w.Write((uint)item.Data.Length);
            w.Write((ushort)name.Length);
            w.Write((ushort)item.Extra.Length);
            w.Write(name);
            w.Write(item.Extra);
            w.Write(item.Data);
        }
        w.Write(BetweenLastEntryAndDirectory);
        var directoryAt = ms.Position;
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var name = item.NameBytes ?? Encoding.ASCII.GetBytes(item.Name);
            w.Write(0x02014b50);
            w.Write((ushort)20);
            w.Write((ushort)20);
            w.Write(item.Flags);
            w.Write(item.Method);
            w.Write(item.DosTime);
            w.Write(item.DosDate);
            w.Write(Crc(item.Data));
            w.Write((uint)item.Data.Length);
            w.Write((uint)item.Data.Length);
            w.Write((ushort)name.Length);
            w.Write((ushort)item.Extra.Length);
            w.Write((ushort)item.Comment.Length);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write(0u);
            w.Write((uint)offsets[i]);
            w.Write(name);
            w.Write(item.Extra);
            w.Write(item.Comment);
        }
        var directorySize = ms.Position - directoryAt;
        w.Write(0x06054b50);
        w.Write((ushort)0);
        w.Write((ushort)0);
        w.Write((ushort)Items.Count);
        w.Write((ushort)Items.Count);
        w.Write((uint)directorySize);
        w.Write((uint)directoryAt);
        w.Write((ushort)ZipComment.Length);
        w.Write(ZipComment);
        w.Write(AfterEnd);
        return ms.ToArray();
    }

    /// <summary>A lossy WebP in the plain form: RIFF, WEBP, one "VP8 " chunk with a key frame start code, <paramref name="payload"/> bytes (even).</summary>
    public static byte[] Webp(int payload = 40, string chunk = "VP8 ", byte[]? afterPicture = null, bool insideRiff = true)
    {
        var data = new byte[payload];
        data[3] = 0x9D;
        data[4] = 0x01;
        data[5] = 0x2A;
        data[7] = 0x01;      // width 256 and height 256 (the 14-bit fields of the key frame header)
        data[9] = 0x01;
        var after = afterPicture ?? [];
        var body = new List<byte>();
        body.AddRange(Encoding.ASCII.GetBytes("WEBP" + chunk));
        body.AddRange(BitConverter.GetBytes((uint)data.Length));
        body.AddRange(data);
        if (insideRiff)
        {
            body.AddRange(after);
        }
        var all = new List<byte>(Encoding.ASCII.GetBytes("RIFF"));
        all.AddRange(BitConverter.GetBytes((uint)body.Count));
        all.AddRange(body);
        if (!insideRiff)
        {
            all.AddRange(after);
        }
        return [.. all];
    }

    public static byte[] Seg(byte marker, params byte[] body) => [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)((body.Length + 2) & 0xFF), .. body];

    public static byte[] Dqt(byte id, byte value = 8, byte precisionAndId = 255) =>
        Seg(0xDB, [precisionAndId == 255 ? id : precisionAndId, .. Enumerable.Repeat(value, 64)]);

    /// <summary>One Huffman table: counts of codes per length (index 0 = length 1) and the symbols. Default: a small valid prefix code.</summary>
    public static byte[] DhtBody(int cls, int id, int[]? counts = null, byte[]? symbols = null)
    {
        counts ??= cls == 0 ? [0, 2] : [0, 3];
        symbols ??= cls == 0 ? [0, 1] : [0, 1, 2];
        var bytes = new List<byte> { (byte)((cls << 4) | id) };
        for (var k = 0; k < 16; k++)
        {
            bytes.Add((byte)(k < counts.Length ? counts[k] : 0));
        }
        bytes.AddRange(symbols);
        return [.. bytes];
    }

    public static byte[] Dht(int cls, int id, int[]? counts = null, byte[]? symbols = null) => Seg(0xC4, DhtBody(cls, id, counts, symbols));

    /// <summary>
    /// A baseline JPEG tile in the plain form the encoder writes: SOI, two quantisation tables, a baseline frame (ids 1 2 3, luma 2x2), four Huffman tables, one scan, EOI.
    /// The options and <paramref name="edit"/> (which gets the list of segments before the scan data) build the things the check must refuse.
    /// </summary>
    public static byte[] Jpeg(int side = 256, bool reduced = true, byte[]? segmentAfterSoi = null, bool progressive = false, byte[]? afterEoi = null,
        bool secondScan = false, byte[]? markerInData = null, byte[]? thumbnailJfif = null, int components = 3, Action<List<byte[]>>? edit = null, byte[]? entropy = null)
    {
        var segments = new List<byte[]>();
        if (thumbnailJfif is not null)
        {
            segments.Add(thumbnailJfif);
        }
        if (segmentAfterSoi is not null)
        {
            segments.Add(segmentAfterSoi);
        }
        segments.Add(Dqt(0, 8));
        if (components == 3)
        {
            segments.Add(Dqt(1, 9));
        }
        var frame = new List<byte> { 0x08, (byte)(side >> 8), (byte)(side & 0xFF), (byte)(side >> 8), (byte)(side & 0xFF), (byte)components, 0x01, (byte)(components == 3 ? (reduced ? 0x22 : 0x11) : 0x11), 0x00 };
        if (components == 3)
        {
            frame.AddRange([0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
        }
        segments.Add(Seg(progressive ? (byte)0xC2 : (byte)0xC0, [.. frame]));
        segments.Add(Dht(0, 0));
        segments.Add(Dht(1, 0));
        if (components == 3)
        {
            segments.Add(Dht(0, 1));
            segments.Add(Dht(1, 1));
        }
        edit?.Invoke(segments);
        var scan = components == 3
            ? Seg(0xDA, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00)
            : Seg(0xDA, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00);
        var b = new List<byte> { 0xFF, 0xD8 };
        foreach (var segment in segments)
        {
            b.AddRange(segment);
        }
        b.AddRange(scan);
        b.AddRange(entropy ?? [0x12, 0x34, 0xFF, 0x00, 0x56, 0x78, 0x9A, 0xBC]);
        if (markerInData is not null)
        {
            b.AddRange(markerInData);
        }
        if (secondScan)
        {
            b.AddRange(scan);
            b.AddRange([0x12, 0x34]);
        }
        b.AddRange([0xFF, 0xD9]);
        if (afterEoi is not null)
        {
            b.AddRange(afterEoi);
        }
        return [.. b];
    }

    /// <summary>The zip the converter writes for a picture of this size, with the descriptor text it writes.</summary>
    public static RawZip For(long width, long height, int tileSize, string? descriptor = null, TileFormat format = TileFormat.Webp)
    {
        var zip = new RawZip();
        zip.Items.Add(new Item("slide.dzi", Encoding.UTF8.GetBytes(descriptor ?? OutputCheck.DescriptorXml(width, height, tileSize, format))));
        for (var l = 0; l <= DziTiling.TopLevel(width, height); l++)
        {
            var (w, h) = DziTiling.LevelSize(width, height, l);
            for (var x = 0L; x < (w + tileSize - 1) / tileSize; x++)
            {
                for (var y = 0L; y < (h + tileSize - 1) / tileSize; y++)
                {
                    zip.Items.Add(format == TileFormat.Webp
                        ? new Item($"slide_files/{l}/{x}_{y}.webp", Webp())
                        : new Item($"slide_files/{l}/{x}_{y}.jpg", Jpeg(Math.Min(tileSize, 256))));
                }
            }
        }
        return zip;
    }
}

/// <summary>The check step on zips: the allow-list, the structure byte by byte, the descriptor text, and the tile bytes. Every "attack" must fail the check.</summary>
public class OutputCheckTests
{
    private static CheckResult Check(RawZip zip) => OutputCheck.Verify(new MemoryStream(zip.ToBytes()));

    private static RawZip Zip(Action<RawZip>? change = null, string? descriptor = null)
    {
        var zip = RawZip.For(700, 500, 254, descriptor);
        change?.Invoke(zip);
        return zip;
    }

    [Theory]
    [InlineData(700, 500, 254)]
    [InlineData(1, 1, 254)]
    [InlineData(3000, 2000, 510)]
    [InlineData(255, 254, 254)]
    public void A_complete_pyramid_of_plain_WebP_tiles_passes(long w, long h, int tile)
    {
        var result = Check(RawZip.For(w, h, tile));
        result.Ok.Should().BeTrue(result.Detail);
        (result.Width, result.Height).Should().Be((w, h));
        result.Pages.Should().Be(DziTiling.TopLevel(w, h) + 1);
    }

    [Fact]
    public void Any_entry_that_is_not_on_the_list_is_refused()
    {
        foreach (var name in new[] { "slide_files/vips-properties.xml", "notes.txt", "../evil.webp", "other.dzi", "slide_files/0/0_0.webp.bak" })
        {
            Check(Zip(z => z.Items.Add(new RawZip.Item(name, Encoding.ASCII.GetBytes("Barcode 4711-SECRET"))))).Problem
                .Should().Be(CheckProblem.EntryNotAllowed, name);
        }
    }

    [Fact]
    public void A_missing_or_doubled_tile_is_refused()
    {
        Check(Zip(z => z.Items.RemoveAt(z.Items.Count - 1))).Problem.Should().Be(CheckProblem.TilesMissing);
        Check(Zip(z => z.Items.Add(z.Items[^1]))).Problem.Should().Be(CheckProblem.TileBad);
    }

    [Fact]
    public void A_tile_outside_its_level_or_above_the_top_is_refused()
    {
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Name = "slide_files/10/9_0.webp" })).Problem.Should().Be(CheckProblem.TileBad);
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Name = "slide_files/30/0_0.webp" })).Problem.Should().Be(CheckProblem.TileBad);
    }

    [Theory]
    [InlineData("VP8X")]     // the extended form: where EXIF, XMP and a colour profile live
    [InlineData("VP8L")]     // lossless: not what the converter writes
    public void A_tile_that_is_not_a_plain_lossy_WebP_is_refused(string chunk) =>
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Data = RawZip.Webp(40, chunk) })).Problem.Should().Be(CheckProblem.TileBad);

    [Fact]
    public void A_tile_with_a_chunk_after_the_picture_is_refused_whether_or_not_the_RIFF_size_counts_it()
    {
        var exif = Encoding.ASCII.GetBytes("EXIF\x10\0\0\0Barcode 4711-SECRET");
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Data = RawZip.Webp(40, afterPicture: exif, insideRiff: true) })).Problem.Should().Be(CheckProblem.TileBad, "inside the RIFF size");
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Data = RawZip.Webp(40, afterPicture: exif, insideRiff: false) })).Problem.Should().Be(CheckProblem.TileBad, "after the RIFF size");
        Check(Zip(z => z.Items[^1] = z.Items[^1] with { Data = Encoding.ASCII.GetBytes("not a webp at all, but long enough to look like a tile") })).Problem.Should().Be(CheckProblem.TileBad);
    }

    [Fact]
    public void Text_in_the_zip_structure_is_refused_wherever_it_could_hide()
    {
        var secret = Encoding.ASCII.GetBytes("Barcode 4711-SECRET");
        Check(Zip(z => z.ZipComment = secret)).Problem.Should().Be(CheckProblem.ZipStructure, "zip comment");
        Check(Zip(z => z.Items[3] = z.Items[3] with { Comment = secret })).Problem.Should().Be(CheckProblem.ZipStructure, "entry comment");
        Check(Zip(z => z.Items[3] = z.Items[3] with { Extra = [0x99, 0x99, 0x04, 0x00, 1, 2, 3, 4] })).Problem.Should().Be(CheckProblem.ZipStructure, "extra field");
        Check(Zip(z => z.AfterEnd = secret)).Problem.Should().Be(CheckProblem.ZipStructure, "bytes after the end record");
        Check(Zip(z => z.BetweenLastEntryAndDirectory = secret)).Problem.Should().Be(CheckProblem.ZipStructure, "bytes between the last entry and the directory");
        Check(Zip(z => { z.GapBeforeEntry = 4; z.Gap = secret; })).Problem.Should().Be(CheckProblem.ZipStructure, "a gap between two entries");
        Check(Zip(z => z.Items[3] = z.Items[3] with { Flags = 0x0800 })).Problem.Should().Be(CheckProblem.ZipStructure, "flags");
        Check(Zip(z => z.Items[3] = z.Items[3] with { Method = 8 })).Problem.Should().Be(CheckProblem.ZipStructure, "compressed");
        Check(Zip(z => z.Items[3] = z.Items[3] with { DosTime = 0x6000 })).Problem.Should().Be(CheckProblem.ZipStructure, "a time of day");
        Check(Zip(z => z.Items[3] = z.Items[3] with { DosDate = 0x5A21 })).Problem.Should().Be(CheckProblem.ZipStructure, "a date");
    }

    [Fact]
    public void A_name_that_only_looks_right_is_refused_and_never_throws()
    {
        // A final line feed (a regex "$" would let it pass), an Arabic-Indic digit (a "\d" would match it and the number parse would throw), a backslash, a space.
        foreach (var name in new[] { "slide_files/3/0_0.webp\n", "slide_files/3/٠_0.webp", "slide_files\\3\\0_0.webp", "slide_files/3/0_0 .webp" })
        {
            var zip = Zip(z => z.Items[^1] = z.Items[^1] with { NameBytes = Encoding.UTF8.GetBytes(name) });
            var act = () => Check(zip);
            act.Should().NotThrow();
            Check(zip).Ok.Should().BeFalse(name);
        }
    }

    [Fact]
    public void Two_descriptors_are_refused_even_when_the_first_is_free_text()
    {
        Check(Zip(z => z.Items.Insert(0, new RawZip.Item("slide.dzi", Encoding.ASCII.GetBytes("Barcode 4711-SECRET"))))).Problem.Should().Be(CheckProblem.EntryNotAllowed);
        Check(Zip(z => z.Items.Add(new RawZip.Item("slide.dzi", Encoding.ASCII.GetBytes("Barcode 4711-SECRET"))))).Problem.Should().Be(CheckProblem.EntryNotAllowed);
    }

    [Theory]
    [InlineData("<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"jpg\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\" Comment=\"Barcode 4711\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/>Barcode 4711</Image>")]
    [InlineData("<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"2\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"100\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("<Image Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>")]
    [InlineData("not xml")]
    // The cases the independent review found: text that the old check let through.
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/><!-- Barcode 4711-SECRET --></Image>\n")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" xmlns:p=\"urn:Barcode-4711-SECRET\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>\n")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" xmlns:p=\"urn:x\" Format=\"SECRET\" p:Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>\n")]
    [InlineData("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"700\" Height=\"500\"/></Image>\n<!-- Barcode 4711-SECRET -->")]
    public void A_descriptor_that_is_not_exactly_the_one_the_converter_writes_is_refused(string descriptor) =>
        Check(Zip(descriptor: descriptor)).Problem.Should().Be(CheckProblem.DescriptorBad);

    [Fact]
    public void A_file_that_is_not_a_zip_or_is_hostile_is_reported_and_never_throws()
    {
        using var f = new Fixture();
        var path = Path.Combine(f.Root, "x.dzi.zip");
        File.WriteAllText(path, "this is not a zip file at all");
        OutputCheck.Verify(path).Ok.Should().BeFalse();
        foreach (var bytes in new[] { Array.Empty<byte>(), new byte[22], Encoding.ASCII.GetBytes("PK\x05\x06").Concat(new byte[18]).ToArray() })
        {
            var act = () => OutputCheck.Verify(new MemoryStream(bytes));
            act.Should().NotThrow();
            OutputCheck.Verify(new MemoryStream(bytes)).Ok.Should().BeFalse();
        }
        var random = new byte[5000];
        new Random(3).NextBytes(random);
        OutputCheck.Verify(new MemoryStream(random)).Ok.Should().BeFalse();
    }

    [Fact]
    public void A_huge_canvas_gets_bigger_tiles_and_one_that_iPath_cannot_take_is_refused()
    {
        DziTiling.ChooseTileSize(51200, 38144).Should().Be(254);
        var big = DziTiling.ChooseTileSize(200_000, 120_000);        // 24 gigapixels, the MRXS sample's canvas
        big.Should().BeGreaterThan(254);
        (DziTiling.TileCount(200_000, 120_000, big) + 1).Should().BeLessThanOrEqualTo(DziTiling.MaxEntries);
        DziTiling.TileCount(51200, 38144, 254).Should().Be(40800, "what vips wrote for the public NDPI sample (40,801 files with the descriptor)");
        DziTiling.ChooseTileSize(1_000_001, 1000).Should().Be(0, "iPath takes at most a million pixels on a side");
        DziTiling.ChooseTileSize(900_000, 900_000).Should().Be(0, "even the biggest tiles would need more entries than iPath takes");
    }

    [Fact]
    public void The_packager_takes_over_only_tiles_writes_its_own_descriptor_and_a_neutral_fixed_zip_that_passes_the_check()
    {
        using var f = new Fixture();
        var bas = Path.Combine(f.Root, "vipsout");
        var files = bas + "_files";
        Directory.CreateDirectory(Path.Combine(files, "0"));
        File.WriteAllBytes(Path.Combine(files, "0", "0_0.webp"), RawZip.Webp());
        File.WriteAllText(Path.Combine(files, "vips-properties.xml"), "<p>Barcode 4711-SECRET</p>");
        File.WriteAllText(Path.Combine(files, "0", "notes.txt"), "Barcode 4711-SECRET");
        File.WriteAllText(bas + ".dzi", "<?xml version=\"1.0\"?>\n<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\"\n  Format=\"webp\"\n  Overlap=\"1\"\n  TileSize=\"254\"\n  >\n  <Size \n    Height=\"1\"\n    Width=\"1\"\n  />\n</Image>\n");
        var zipPath = Path.Combine(f.Root, "o.dzi.zip");
        DziPackager.Pack(bas, zipPath, CancellationToken.None);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo("slide.dzi", "slide_files/0/0_0.webp");
            zip.Entries.Select(e => e.LastWriteTime.DateTime).Should().OnlyContain(t => t == new DateTime(1980, 1, 1, 0, 0, 0));
            zip.Entries.Select(e => e.ExternalAttributes).Should().OnlyContain(a => a == 0);
        }
        OutputCheck.Verify(zipPath).Ok.Should().BeTrue();
        File.ReadAllText(zipPath).Should().NotContain("SECRET");
    }

    [Fact]
    public void A_zip_with_more_than_65535_entries_uses_zip64_and_passes()
    {
        using var f = new Fixture();
        var bas = Path.Combine(f.Root, "big");
        const long W = 80_000, H = 60_000;
        var tile = RawZip.Webp();
        for (var l = 0; l <= DziTiling.TopLevel(W, H); l++)
        {
            var (w, h) = DziTiling.LevelSize(W, H, l);
            Directory.CreateDirectory(Path.Combine(bas + "_files", l.ToString()));
            for (var x = 0L; x < (w + 253) / 254; x++)
            {
                for (var y = 0L; y < (h + 253) / 254; y++)
                {
                    File.WriteAllBytes(Path.Combine(bas + "_files", l.ToString(), $"{x}_{y}.webp"), tile);
                }
            }
        }
        File.WriteAllText(bas + ".dzi", $"<Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"webp\" Overlap=\"1\" TileSize=\"254\"><Size Width=\"{W}\" Height=\"{H}\"/></Image>");
        var zipPath = Path.Combine(f.Root, "big.dzi.zip");
        DziPackager.Pack(bas, zipPath, CancellationToken.None);
        var result = OutputCheck.Verify(zipPath);
        result.Ok.Should().BeTrue(result.Detail);
        result.Tiles.Should().BeGreaterThan(65_535);
    }
}
