using ImageMagick;
using System.Buffers.Binary;
using System.Text;
using iPath.Api.Tests.Infrastructure;
using iPath.Infrastructure.Files;

namespace iPath.Api.Tests.Files;

// F1: the TIFF directory and zip directory readers on hand-made and hostile bytes; no host needed.
public sealed class WsiParserTests
{
    [Fact(Timeout = 60_000)]
    public void TiffPyramid_DirectoryLoop_IsNotAPyramidAndReturns()
    {
        var bytes = new byte[8 + 2 + 4];
        bytes[0] = 0x49;
        bytes[1] = 0x49;
        bytes[2] = 42;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), 8);

        TiffPyramid.Read(new MemoryStream(bytes)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void TiffPyramid_DirectoryPointingPastTheEnd_IsRefused()
    {
        var bytes = new byte[16];
        bytes[0] = 0x4D;
        bytes[1] = 0x4D;
        bytes[3] = 42;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 4000);

        TiffPyramid.Read(new MemoryStream(bytes)).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void TiffPyramid_BigTiffWithTheAperioDescription_IsAPyramid()
    {
        const string description = "Aperio Image Library v12.0.0 1000x800";
        var text = Encoding.ASCII.GetBytes(description + "\0");
        var stream = new MemoryStream();
        var header = new byte[16];
        header[0] = 0x49;
        header[1] = 0x49;
        header[2] = 43;
        header[4] = 8;
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), 16);
        stream.Write(header);
        var directory = new byte[8 + (3 * 20) + 8];
        BinaryPrimitives.WriteUInt64LittleEndian(directory, 3);
        WriteEntry(directory, 0, tag: 256, type: 4, count: 1, value: 1000);
        WriteEntry(directory, 1, tag: 257, type: 4, count: 1, value: 800);
        WriteEntry(directory, 2, tag: 270, type: 2, count: (ulong)text.Length, value: (ulong)(16 + directory.Length));
        stream.Write(directory);
        stream.Write(text);

        var pyramid = TiffPyramid.Read(stream);

        pyramid.Should().NotBeNull();
        pyramid!.IsAperio.Should().BeTrue();
        pyramid.IsPyramid.Should().BeTrue();
        pyramid.Pages.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Width = 1000L, Height = 800L, Description = description });
    }

    [Fact(Timeout = 60_000)]
    public void TiffPyramid_NotATiff_Null()
    {
        TiffPyramid.Read(new MemoryStream(Encoding.ASCII.GetBytes("this is plain text, long enough to hold a header"))).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(30)]
    public void DziZip_GarbageAndTruncatedZips_AreNotSlides(int keep)
    {
        var zip = Infrastructure.WsiContent.DziZip();
        var bytes = keep == 0 ? Encoding.ASCII.GetBytes("PK-not-really-a-zip-file-at-all") : zip[..(zip.Length - keep)];

        DziZip.Inspect(new MemoryStream(bytes), long.MaxValue).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void DziZip_ValidSlide_ReadsTheDescriptor()
    {
        var info = DziZip.Inspect(new MemoryStream(Infrastructure.WsiContent.DziZip()), long.MaxValue);

        info.Should().BeEquivalentTo(new { Descriptor = "slide.dzi", TilePrefix = "slide_files/", Width = 600L, Height = 400L, TileSize = 254, Overlap = 1, Format = "jpeg", TopLevel = 10 });
    }

    [Theory(Timeout = 60_000)]
    [InlineData("meta.xml")]
    [InlineData("Thumbs.db")]
    public void DziZip_FileBesideTheLevelFolders_IsIgnoredNotAReasonToRefuseTheSlide(string beside)
    {
        var plain = WsiContent.DziZip();
        var withFile = WsiContent.DziZip(new WsiContent.DziOptions(BesideTheLevels: beside));

        var info = DziZip.Inspect(new MemoryStream(withFile), long.MaxValue);

        info.Should().NotBeNull();
        DziZip.Tiles(new MemoryStream(withFile), info!).Select(t => (t.Level, t.Column, t.Row))
            .Should().BeEquivalentTo(DziZip.Tiles(new MemoryStream(plain), DziZip.Inspect(new MemoryStream(plain), long.MaxValue)!).Select(t => (t.Level, t.Column, t.Row)));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("10/readme.txt")]
    [InlineData("10/0_0_extra.jpeg")]
    [InlineData("11/0_0.jpeg")]
    public void DziZip_UnknownFileInsideTheLevelFolders_IsStillNotASlide(string entry)
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(BesideTheLevels: entry));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("slide_files\\9\\0_0.jpeg")]
    [InlineData("..\\outside.txt")]
    [InlineData("slide_files\\..\\..\\outside.txt")]
    public void DziZip_BackslashEntryName_IsNotASlide(string name)
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(EvilEntry: name));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("../outside.txt")]
    [InlineData("slide_files/../../outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/Windows/system.ini")]
    [InlineData("a//b.txt")]
    [InlineData("./dot.txt")]
    public void DziZip_UnsafeEntryName_IsNotASlide(string name)
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(EvilEntry: name));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE Image [<!ENTITY x \"y\">]><Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"jpeg\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"400\" Width=\"600\"/></Image>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE Image [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"jpeg\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"400\" Width=\"600\"/></Image>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE Image SYSTEM \"http://localhost:1/x.dtd\"><Image xmlns=\"http://schemas.microsoft.com/deepzoom/2008\" Format=\"jpeg\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"400\" Width=\"600\"/></Image>")]
    public void DziZip_DtdOrEntityInTheDescriptor_IsNotASlide(string xml)
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(DescriptorXml: xml));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Fact(Timeout = 120_000)]
    public void DziZip_MoreEntriesThanTheLimit_IsNotASlideAndNothingIsRead()
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(ManyEntries: DziZip.MaxEntries + 1));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void DziZip_DeclaredSizesOverTheCap_IsNotASlide()
    {
        var zip = WsiContent.DziZip();
        var total = ZipDirectory.Entries(new MemoryStream(zip), DziZip.MaxEntries).Sum(e => e.UncompressedSize);

        DziZip.Inspect(new MemoryStream(zip), total).Should().NotBeNull("the cap is met exactly");
        DziZip.Inspect(new MemoryStream(zip), total - 1).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void DziZip_DescriptorThatInflatesFarBeyondItsDeclaredSize_IsNotASlide()
    {
        var honest = WsiContent.DziZip(new WsiContent.DziOptions(DescriptorPadding: 20 * 1024 * 1024));
        var lying = ZipCraft.PatchCentral(honest, "slide.dzi", (f, e) => ZipCraft.DeclaredSize(f, e, 1000));

        DziZip.Inspect(new MemoryStream(honest), long.MaxValue).Should().BeNull("it declares more than the 64 KiB bound");
        DziZip.Inspect(new MemoryStream(lying), long.MaxValue).Should().BeNull("it declares little but inflates past the bound");
    }

    [Fact(Timeout = 60_000)]
    public void DziZip_TwoDescriptors_IsNotASlide()
    {
        var zip = WsiContent.DziZip(new WsiContent.DziOptions(EvilEntry: "other.dzi"));

        DziZip.Inspect(new MemoryStream(zip), long.MaxValue).Should().BeNull();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("negative")]
    [InlineData("past-the-end")]
    public void DziZip_CraftedDescriptorOffset_IsNotASlideAndDoesNotThrow(string variant)
    {
        var zip = WsiContent.DziZip();
        Action<byte[], List<byte>> patch = variant == "negative" ? ZipCraft.NegativeZip64Offset : ZipCraft.OffsetPastTheEnd;

        var crafted = ZipCraft.PatchCentral(zip, "slide.dzi", patch);

        DziZip.Inspect(new MemoryStream(crafted), long.MaxValue).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void ZipDirectory_NegativeZip64Offset_IsRefusedWhileWalking()
    {
        var crafted = ZipCraft.PatchCentral(WsiContent.DziZip(), "slide_files/10/0_0.jpeg", ZipCraft.NegativeZip64Offset);

        var walk = () => ZipDirectory.Entries(new MemoryStream(crafted), DziZip.MaxEntries).ToList();

        walk.Should().Throw<InvalidDataException>();
    }

    private static void WriteEntry(byte[] directory, int index, ushort tag, ushort type, ulong count, ulong value)
    {
        var at = 8 + (index * 20);
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(at), tag);
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(at + 2), type);
        BinaryPrimitives.WriteUInt64LittleEndian(directory.AsSpan(at + 4), count);
        BinaryPrimitives.WriteUInt64LittleEndian(directory.AsSpan(at + 12), value);
    }
}

// V1a fix round: the thumbnail of a pyramid TIFF comes from a tiled level only, and a level that cannot be decoded gives way
// to the next larger one (real Aperio files carry a stripped thumbnail page with sampling tags libtiff refuses).
public sealed class TiffThumbnailPageTests
{
    private static byte[] PyramidWithStrippedPage()
    {
        using var pages = new MagickImageCollection();
        foreach (var (width, height) in new[] { (512u, 384u), (256u, 192u), (128u, 96u) })
        {
            var tiled = new MagickImage(new MagickColor(200, 100, 140), width, height);
            tiled.Settings.Compression = CompressionMethod.JPEG;
            tiled.Settings.SetDefine(MagickFormat.Tiff, "tile-geometry", "64x64");
            pages.Add(tiled);
        }

        // Aperio's own thumbnail: stripped, not tiled, and in the size window of a 160 or 480 pixel box.
        pages.Add(new MagickImage(new MagickColor(10, 200, 10), 200u, 150u));
        var bytes = pages.ToByteArray(MagickFormat.Tiff);
        UntileLastPage(bytes);
        return bytes;
    }

    // Zeroes the start of every JPEG tile of one page (classic little-endian TIFF), so that page cannot be decoded.
    private static void DamageTiles(byte[] tiff, int pageIndex)
    {
        var directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4));
        for (var i = 0; i < pageIndex; i++)
        {
            int skipped = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));
            directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(directory + 2 + (skipped * 12)));
        }

        int entries = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));
        for (var i = 0; i < entries; i++)
        {
            var entry = directory + 2 + (i * 12);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(entry)) != 324)
            {
                continue;
            }

            var count = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(entry + 4));
            var at = count == 1 ? entry + 8 : (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(entry + 8));
            for (var tile = 0; tile < count; tile++)
            {
                var start = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(at + (tile * 4)));
                Array.Clear(tiff, start, 64);
            }
        }
    }

    // Magick writes every page with the same geometry: the last page's tile width tag (322) is renamed to an unknown tag,
    // so the directory reads as a page of strips, as Aperio's thumbnail page does. Little-endian classic TIFF.
    private static void UntileLastPage(byte[] tiff)
    {
        var directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4));
        var last = directory;
        while (directory != 0)
        {
            last = directory;
            int count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));
            directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(directory + 2 + (count * 12)));
        }

        int entries = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(last));
        for (var i = 0; i < entries; i++)
        {
            var entry = last + 2 + (i * 12);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(entry)) == 322)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry), 65000);
            }
        }
    }

    [Theory(Timeout = 60_000)]
    [InlineData(160, 256)]
    [InlineData(480, 512)]
    [InlineData(1280, 512)]
    public void ThumbnailPage_StrippedExtraPage_NeverChosen(int edge, long expectedWidth)
    {
        using var stream = new MemoryStream(PyramidWithStrippedPage());

        var page = TiffPyramid.Read(stream)!.ThumbnailPage(edge);

        page.Should().NotBeNull();
        page!.Tiled.Should().BeTrue();
        page.Width.Should().Be(expectedWidth);
    }

    [Fact(Timeout = 60_000)]
    public void ThumbnailPages_AfterTheBestOne_TheLargerTiledLevels()
    {
        using var stream = new MemoryStream(PyramidWithStrippedPage());

        TiffPyramid.Read(stream)!.ThumbnailPages(100).Select(p => p.Width).Should().Equal(128, 256, 512);
    }

    [Fact(Timeout = 60_000)]
    public void Render_LevelThatCannotBeDecoded_FallsBackToTheNextLargerLevel()
    {
        var bytes = PyramidWithStrippedPage();
        DamageTiles(bytes, pageIndex: 1);

        using var stream = new MemoryStream(bytes);
        var thumbnail = MagickWsiThumbnail.Render(stream, "image/tiff", 160, long.MaxValue);

        thumbnail.Should().NotBeNull("the 256 pixel level is broken, the 512 pixel one is used");
        using var image = new MagickImage(thumbnail!);
        image.Width.Should().Be(160);
    }
}
