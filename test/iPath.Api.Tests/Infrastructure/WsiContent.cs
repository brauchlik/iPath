using System.IO.Compression;
using System.Text;
using ImageMagick;

namespace iPath.Api.Tests.Infrastructure;

// Synthetic slides made in the test, never downloaded: a pyramid TIFF with JPEG tiles (Magick.NET) and a .dzi.zip.
public static class WsiContent
{
    public const string DeepZoomNamespace = "http://schemas.microsoft.com/deepzoom/2008";

    // The tissue colour every slide below is made of; a thumbnail has to come out close to it.
    public static readonly (byte R, byte G, byte B) Tissue = (200, 100, 140);

    // The same colour as JPEG's Y, Cb and Cr samples (JFIF, BT.601): what a YCbCr-tagged JPEG tile holds.
    public static readonly (byte R, byte G, byte B) TissueAsYCbCr = (135, 131, 175);

    public static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    public static byte[] Html() => Text("<!doctype html><html><body><script>alert(document.cookie)</script></body></html>");

    public static byte[] Svg() => Text("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"><script>alert(2)</script></svg>");

    public static byte[] PlainZip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "readme.txt", Text("just a zip"), CompressionLevel.Optimal);
        }

        return stream.ToArray();
    }

    // WSI2b: the folder of an MRXS scan as one zip (Slidedat.ini and a .dat file); not a .dzi.zip.
    public static byte[] ScanDataZip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "scan/Slidedat.ini", Text("[GENERAL]\nSLIDE_ID=x"), CompressionLevel.Optimal);
            Add(zip, "scan/Data0000.dat", Text("data"), CompressionLevel.Optimal);
        }

        return stream.ToArray();
    }

    // A tiled, JPEG-compressed TIFF with three levels (512, 256 and 128 pixels wide). ycbcr: as Aperio writes them (checked
    // against real files): photometric 6 (YCbCr) with the Aperio description on the first page; the tile samples are the
    // YCbCr numbers of the tissue colour and the photometric tag of every page is set to 6, so a correct decoder gives the
    // tissue colour back. Otherwise photometric RGB with the tissue colour itself.
    public static byte[] PyramidTiff(bool ycbcr)
    {
        var (r, g, b) = ycbcr ? TissueAsYCbCr : Tissue;
        using var pages = new MagickImageCollection();
        foreach (var (width, height) in new[] { (512u, 384u), (256u, 192u), (128u, 96u) })
        {
            var page = new MagickImage(new MagickColor(r, g, b), width, height);
            page.Settings.Compression = CompressionMethod.JPEG;
            page.Quality = 95;
            page.Settings.SetDefine(MagickFormat.Tiff, "tile-geometry", "64x64");
            if (pages.Count == 0 && ycbcr)
            {
                page.Comment = "Aperio Image Library v11.2.1 512x384 [0,0 512x384] (64x64) JPEG/YCC Q=95|AppMag = 20|MPP = 0.4990";
            }

            pages.Add(page);
        }

        var bytes = pages.ToByteArray(MagickFormat.Tiff);
        if (ycbcr)
        {
            SetPhotometric(bytes, 6);
        }

        return bytes;
    }

    // Little-endian classic TIFF, as Magick.NET writes it: the photometric tag (262) of every page.
    private static void SetPhotometric(byte[] tiff, ushort value)
    {
        var directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(4));
        while (directory != 0)
        {
            int count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(directory));
            for (var i = 0; i < count; i++)
            {
                var entry = directory + 2 + (i * 12);
                if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(entry)) == 262)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(entry + 8), value);
                }
            }

            directory = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(directory + 2 + (count * 12)));
        }
    }

    // Two strip pages: a multi-page scan, not a pyramid.
    public static byte[] MultiPageTiff()
    {
        using var pages = new MagickImageCollection();
        for (var i = 0; i < 2; i++)
        {
            pages.Add(new MagickImage(new MagickColor(40, 80, 120), 200u, 100u));
        }

        return pages.ToByteArray(MagickFormat.Tiff);
    }

    public sealed record DziOptions(
        int Width = 600,
        int Height = 400,
        int TileSize = 254,
        int Overlap = 1,
        string Format = "jpeg",
        bool Descriptor = true,
        bool OmitOneTopTile = false,
        bool TileOutsideTheGrid = false,
        string? EvilEntry = null,
        string? DescriptorXml = null,
        string Name = "slide",
        int BombEntries = 0,
        bool CorruptTiles = false,
        bool HugeDeclaredTiles = false,
        int DescriptorPadding = 0,
        int ManyEntries = 0,
        bool DeflateTiles = false,
        byte[]? TileBytes = null,
        string? BesideTheLevels = null,
        string? RootFile = null,
        byte[]? RootFileBytes = null);

    // CONV10: the tiny slide.json (pixel size, synthetic numbers) a converter may put at the root of a .dzi.zip.
    public static readonly byte[] SlideJson = Text("{\"mppX\":0.25,\"mppY\":0.25,\"magnification\":40}");

    // A .dzi.zip as vips dzsave writes it: name.dzi and name_files/{level}/{column}_{row}.{format}, tiles stored.
    public static byte[] DziZip(DziOptions? options = null)
    {
        var o = options ?? new DziOptions();
        var top = (int)Math.Ceiling(Math.Log2(Math.Max(o.Width, o.Height)));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (o.Descriptor)
            {
                var xml = o.DescriptorXml
                    ?? $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><Image xmlns=\"{DeepZoomNamespace}\" Format=\"{o.Format}\" Overlap=\"{o.Overlap}\" TileSize=\"{o.TileSize}\"><Size Height=\"{o.Height}\" Width=\"{o.Width}\"/></Image>";
                xml += new string(' ', o.DescriptorPadding);
                Add(zip, $"{o.Name}.dzi", Text(xml), CompressionLevel.Optimal);
            }

            var tiles = new Dictionary<(int, int), byte[]>();
            for (var level = 0; level <= top; level++)
            {
                var levelWidth = ScaleDown(o.Width, top - level);
                var levelHeight = ScaleDown(o.Height, top - level);
                var columns = (levelWidth + o.TileSize - 1) / o.TileSize;
                var rows = (levelHeight + o.TileSize - 1) / o.TileSize;
                for (var column = 0; column < columns; column++)
                {
                    for (var row = 0; row < rows; row++)
                    {
                        if (o.OmitOneTopTile && level == top && column == 0 && row == 0)
                        {
                            continue;
                        }

                        var width = Math.Min(o.TileSize, levelWidth - (column * o.TileSize)) + (column > 0 ? o.Overlap : 0) + (column < columns - 1 ? o.Overlap : 0);
                        var height = Math.Min(o.TileSize, levelHeight - (row * o.TileSize)) + (row > 0 ? o.Overlap : 0) + (row < rows - 1 ? o.Overlap : 0);
                        if (o.CorruptTiles)
                        {
                            Add(zip, $"{o.Name}_files/{level}/{column}_{row}.jpeg", [1, 2, 3], CompressionLevel.NoCompression);
                            continue;
                        }

                        if (o.TileBytes is not null)
                        {
                            Add(zip, $"{o.Name}_files/{level}/{column}_{row}.{(o.Format == "jpeg" ? "jpeg" : o.Format)}", o.TileBytes, TileCompression(o));
                            continue;
                        }

                        if (!tiles.TryGetValue((width, height), out var bytes))
                        {
                            using var tile = new MagickImage(new MagickColor(Tissue.R, Tissue.G, Tissue.B), (uint)width, (uint)height);
                            bytes = tile.ToByteArray(o.Format == "webp" ? MagickFormat.WebP : MagickFormat.Jpeg);
                            tiles[(width, height)] = bytes;
                        }

                        var extension = o.Format == "jpeg" ? "jpeg" : o.Format;
                        if (o.HugeDeclaredTiles)
                        {
                            bytes = DeclareHuge(bytes);
                        }

                        Add(zip, $"{o.Name}_files/{level}/{column}_{row}.{extension}", bytes, TileCompression(o));
                    }
                }
            }

            if (o.TileOutsideTheGrid)
            {
                Add(zip, $"{o.Name}_files/{top}/99_99.jpeg", tiles.Values.First(), CompressionLevel.NoCompression);
            }

            if (o.BesideTheLevels is not null)
            {
                Add(zip, $"{o.Name}_files/{o.BesideTheLevels}", Text("<metadata/>"), CompressionLevel.Optimal);
            }

            if (o.RootFile is not null)
            {
                Add(zip, o.RootFile, o.RootFileBytes ?? Text("x"), CompressionLevel.Optimal);
            }

            if (o.EvilEntry is not null)
            {
                Add(zip, o.EvilEntry, Text("x"), CompressionLevel.NoCompression);
            }

            for (var i = 0; i < o.ManyEntries; i++)
            {
                zip.CreateEntry($"{o.Name}_files/0/{i}_0.jpeg", CompressionLevel.NoCompression);
            }

            for (var i = 0; i < o.BombEntries; i++)
            {
                Add(zip, $"bomb/{i}.bin", new byte[1024 * 1024], CompressionLevel.SmallestSize);
            }
        }

        return stream.ToArray();
    }

    // X9 (H1): a valid .dzi.zip that is far smaller than ApiFactory.MaxUploadBytes but unpacks to more than it (about 3 MiB):
    // tissue-coloured JPEG tiles padded with zeros after their end marker, deflated.
    public static byte[] DziZipBeyondTheUploadLimit(int paddingKiB = 192)
    {
        using var tile = new MagickImage(new MagickColor(Tissue.R, Tissue.G, Tissue.B), 256, 256);
        var padded = tile.ToByteArray(MagickFormat.Jpeg).Concat(new byte[paddingKiB * 1024]).ToArray();
        return DziZip(new DziOptions(TileBytes: padded, DeflateTiles: true));
    }

    private static CompressionLevel TileCompression(DziOptions o) => o.DeflateTiles ? CompressionLevel.SmallestSize : CompressionLevel.NoCompression;

    // The JPEG's frame header (FFC0) rewritten to say 30000 x 30000; the data behind it is not that big.
    private static byte[] DeclareHuge(byte[] jpeg)
    {
        var copy = (byte[])jpeg.Clone();
        for (var i = 0; i + 9 < copy.Length; i++)
        {
            if (copy[i] == 0xFF && copy[i + 1] is 0xC0 or 0xC2)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(i + 5), 30000);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(i + 7), 30000);
                return copy;
            }
        }

        throw new InvalidOperationException("No JPEG frame header.");
    }

    private static int ScaleDown(int size, int halvings) => Math.Max(1, (int)(((long)size + (1L << halvings) - 1) >> halvings));

    private static void Add(ZipArchive zip, string name, byte[] content, CompressionLevel level)
    {
        var entry = zip.CreateEntry(name, level);
        using var target = entry.Open();
        target.Write(content);
    }
}
