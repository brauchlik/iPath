namespace SlideConverter.Tests;

/// <summary>
/// A real conversion with real engines. Runs only when the developer says where they are (a public sample, no patient data):
///   SLIDECONV_IT_SAMPLE_SVS  path of a public .svs     SLIDECONV_VIPS, SLIDECONV_VIPSHEADER  the vips programs
///   SLIDECONV_JAVA, SLIDECONV_BFJAR  Java and bioformats_package.jar (for the VSI path)
///   SLIDECONV_IT_SAMPLE_NDPI, SLIDECONV_IT_SAMPLE_MRXS  paths of a public .ndpi and a public .mrxs (with its folder next to it)
/// Public samples only (for example the CC0 test slides of the OpenSlide project); never patient data.
/// </summary>
public class RealEngineTests
{
    [Fact]
    public async Task A_public_svs_becomes_a_dzi_zip_that_passes_the_check()
    {
        var sample = Environment.GetEnvironmentVariable("SLIDECONV_IT_SAMPLE_SVS");
        Assert.SkipUnless(sample is not null && File.Exists(sample) && Environment.GetEnvironmentVariable("SLIDECONV_VIPS") is not null,
            "No real engine configured (SLIDECONV_IT_SAMPLE_SVS, SLIDECONV_VIPS, SLIDECONV_VIPSHEADER).");
        using var f = new Fixture();
        var engines = EngineSet.Locate(
            new EngineManifest { Components = [] }, new EngineStore(f.Paths.Engines));
        var output = Path.Combine(f.Root, "real.dzi.zip");
        var result = await f.Pipeline(engines: engines, options: new PipelineOptions())
            .RunAsync(new ConversionRequest(sample!, output, Quality.Same), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        OutputCheck.Verify(output).Ok.Should().BeTrue();
        File.ReadAllBytes(output).AsSpan().IndexOf("Aperio"u8).Should().Be(-1, "no scanner text may be left in the file");
    }

    [Fact]
    public async Task The_vsi_path_runs_with_real_Bio_Formats_and_vips()
    {
        var sample = Environment.GetEnvironmentVariable("SLIDECONV_IT_SAMPLE_SVS");
        Assert.SkipUnless(sample is not null && File.Exists(sample)
            && Environment.GetEnvironmentVariable("SLIDECONV_VIPS") is not null
            && Environment.GetEnvironmentVariable("SLIDECONV_JAVA") is not null
            && Environment.GetEnvironmentVariable("SLIDECONV_BFJAR") is not null,
            "No real engines configured (see the class comment).");
        using var f = new Fixture();
        // A real VSI cannot be made up. Bio-Formats' cellSens reader also opens a TIFF-based file called .vsi next to a
        // folder with the matching name, which exercises the same command lines (series list, unpack, write, check).
        var source = Path.Combine(f.Slides, "sample.vsi");
        File.Copy(sample!, source);
        Directory.CreateDirectory(Path.Combine(f.Slides, "_sample_"));
        var engines = EngineSet.Locate(new EngineManifest { Components = [] }, new EngineStore(f.Paths.Engines));
        var output = Path.Combine(f.Root, "real-vsi.dzi.zip");
        var result = await f.Pipeline(engines: engines, options: new PipelineOptions())
            .RunAsync(new ConversionRequest(source, output, Quality.Same), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        OutputCheck.Verify(output).Ok.Should().BeTrue();
    }

    [Fact]
    public Task A_public_ndpi_becomes_a_dzi_zip_with_WebP_tiles_without_the_scanner_text() => RunOpenSlideSample("SLIDECONV_IT_SAMPLE_NDPI", PictureFormat.Webp);

    [Fact]
    public Task A_public_ndpi_becomes_a_dzi_zip_with_JPEG_tiles_without_the_scanner_text() => RunOpenSlideSample("SLIDECONV_IT_SAMPLE_NDPI", PictureFormat.Jpeg);

    [Fact]
    public Task A_public_mrxs_becomes_a_dzi_zip_with_WebP_tiles_without_the_scanner_text() => RunOpenSlideSample("SLIDECONV_IT_SAMPLE_MRXS", PictureFormat.Webp);

    [Fact]
    public Task A_public_mrxs_becomes_a_dzi_zip_with_JPEG_tiles_without_the_scanner_text() => RunOpenSlideSample("SLIDECONV_IT_SAMPLE_MRXS", PictureFormat.Jpeg);

    [Fact]
    public Task A_public_svs_becomes_dicom_files() => RunDicomSample("SLIDECONV_IT_SAMPLE_SVS");

    [Fact]
    public Task A_public_ndpi_becomes_dicom_files() => RunDicomSample("SLIDECONV_IT_SAMPLE_NDPI");

    [Fact]
    public Task A_public_mrxs_becomes_dicom_files() => RunDicomSample("SLIDECONV_IT_SAMPLE_MRXS");

    /// <summary>
    /// The DICOM result of a public sample: one file for each zoom level, the size of the biggest the size of the scanner picture, and none of the scanner's own texts in any file.
    /// With SLIDECONV_DICOM_KEEP the files are copied there, to be looked at with other programs.
    /// </summary>
    private static async Task RunDicomSample(string variable)
    {
        var sample = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(sample is not null && File.Exists(sample) && Environment.GetEnvironmentVariable("SLIDECONV_VIPS") is not null
            && Environment.GetEnvironmentVariable("SLIDECONV_VIPSHEADER") is not null,
            $"No real engine or sample configured ({variable}, SLIDECONV_VIPS, SLIDECONV_VIPSHEADER).");
        using var f = new Fixture();
        var engines = EngineSet.Locate(new EngineManifest { Components = [] }, new EngineStore(f.Paths.Engines));
        var output = Path.Combine(f.Root, "real-dicom");
        var result = await f.Pipeline(engines: engines, options: new PipelineOptions())
            .RunAsync(new ConversionRequest(sample!, output, Quality.Same, PictureFormat.Automatic, ResultKind.Dicom), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        var files = Directory.GetFiles(output, "*.dcm").Order().ToList();
        files.Should().HaveCount(result.Pages);
        files.Count.Should().BeGreaterThan(3);

        var header = new List<string>();
        (await new ProcessRunner().RunAsync(new ProcessSpec(engines.VipsHeader!, ["-f", "width", "-f", "height", sample!], f.Root, new Dictionary<string, string>(), TimeSpan.FromMinutes(2)), header.Add, CancellationToken.None)).Success.Should().BeTrue();
        var first = File.ReadAllBytes(files[0]);
        var text = System.Text.Encoding.Latin1.GetString(first, 0, 4096);
        text.Should().Contain("1.2.840.10008.5.1.4.1.1.77.1.6");
        // The size of the picture is in the file as the two numbers 0048,0006 and 0048,0007.
        var width = long.Parse(header[^2], System.Globalization.CultureInfo.InvariantCulture);
        var height = long.Parse(header[^1], System.Globalization.CultureInfo.InvariantCulture);
        ReadUl(first, 0x00480006).Should().Be(width);
        ReadUl(first, 0x00480007).Should().Be(height);
        foreach (var file in files)
        {
            // Only the head of a file can hold text (the pixel data is JPEG): none of the scanner's own words are in it.
            using var stream = File.OpenRead(file);
            var head = new byte[16384];
            var read = stream.Read(head, 0, head.Length);
            var headText = System.Text.Encoding.Latin1.GetString(head, 0, read);
            foreach (var word in new[] { "Aperio", "Hamamatsu", "NDP", "3DHISTECH", "MIRAX", "Mirax", "barcode", "Barcode", "label" })
            {
                headText.Should().NotContain(word);
            }
        }
        Console.WriteLine($"dicom {Path.GetExtension(sample!)}: {files.Count} files, {result.OutputBytes} bytes, jpeg quality {result.Quality}, {(int)result.Elapsed.TotalSeconds} s");
        if (Environment.GetEnvironmentVariable("SLIDECONV_DICOM_KEEP") is { Length: > 0 } keep)
        {
            var target = Path.Combine(keep, Path.GetFileNameWithoutExtension(sample!));
            Directory.CreateDirectory(target);
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }
        }
    }

    /// <summary>The value of an UL element of the first part of a DICOM file (the elements are in order, so a scan for the tag and its VR is enough here).</summary>
    private static long ReadUl(byte[] file, uint tag)
    {
        Span<byte> pattern = stackalloc byte[6];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pattern, (ushort)(tag >> 16));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(pattern[2..], (ushort)tag);
        pattern[4] = (byte)'U';
        pattern[5] = (byte)'L';
        var at = file.AsSpan(0, 65536).IndexOf(pattern);
        at.Should().BeGreaterThan(0);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 8));
    }

    /// <summary>
    /// Converts the sample in place, checks the result, and searches the output for the texts the input carries: OpenSlide's vendor
    /// properties, every readable word in the first megabyte of the main file (where a TIFF-like file keeps its tag texts) and, for a
    /// MIRAX file, every value of its Slidedat.ini (slide name, barcode, dates). None of them may be in the output.
    /// </summary>
    private static async Task RunOpenSlideSample(string variable, PictureFormat format)
    {
        var sample = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(sample is not null && File.Exists(sample) && Environment.GetEnvironmentVariable("SLIDECONV_VIPS") is not null
            && Environment.GetEnvironmentVariable("SLIDECONV_VIPSHEADER") is not null,
            $"No real engine or sample configured ({variable}, SLIDECONV_VIPS, SLIDECONV_VIPSHEADER).");
        using var f = new Fixture();
        var engines = EngineSet.Locate(new EngineManifest { Components = [] }, new EngineStore(f.Paths.Engines));
        var output = Path.Combine(f.Root, "real-openslide.dzi.zip");
        // SLIDECONV_IT_SKIPBLANKS=0 switches the skipping of blank tiles off (to measure the difference).
        var skip = int.TryParse(Environment.GetEnvironmentVariable("SLIDECONV_IT_SKIPBLANKS"), out var skipValue) ? skipValue : new PipelineOptions().SkipBlanks;
        var result = await f.Pipeline(engines: engines, options: new PipelineOptions { SkipBlanks = skip })
            .RunAsync(new ConversionRequest(sample!, output, Quality.Same, format), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        result.TileFormat.Should().Be(format == PictureFormat.Jpeg ? TileFormat.Jpeg : TileFormat.Webp);
        OutputCheck.Verify(output).Ok.Should().BeTrue();
        if (Path.GetExtension(sample!).Equals(".mrxs", StringComparison.OrdinalIgnoreCase))
        {
            // The empty area outside a MIRAX scan is WHITE (OpenSlide gives it transparent; it is flattened onto white): the first tile of the top level lies outside the tissue.
            var tileName = $"slide_files/{result.Pages - 1}/0_0.{TileFormats.Extension(result.TileFormat)}";
            var tilePath = Path.Combine(f.Root, "corner." + TileFormats.Extension(result.TileFormat));
            using (var zip = System.IO.Compression.ZipFile.OpenRead(output))
            {
                zip.GetEntry(tileName).Should().NotBeNull(tileName);
                using var entryStream = zip.GetEntry(tileName)!.Open();
                using var tileFile = File.Create(tilePath);
                entryStream.CopyTo(tileFile);
            }
            var average = new List<string>();
            (await new ProcessRunner().RunAsync(new ProcessSpec(Environment.GetEnvironmentVariable("SLIDECONV_VIPS")!, ["avg", tilePath], f.Root, new Dictionary<string, string>(), TimeSpan.FromMinutes(2)), average.Add, CancellationToken.None)).Success.Should().BeTrue();
            double.Parse(average[0], System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(254.0, "the area outside the scan is white, not black");
        }
        // The pixel size of the scanner file (CONV10): the public NDPI gives 0.456 and 0.455 micrometres per pixel at 20x; only these three numbers are in the file.
        using (var zip = System.IO.Compression.ZipFile.OpenRead(output))
        {
            var json = zip.GetEntry("slide.json");
            if (Path.GetExtension(sample!).Equals(".ndpi", StringComparison.OrdinalIgnoreCase))
            {
                json.Should().NotBeNull("the NDPI sample has a pixel size");
            }
            if (json is not null)
            {
                using var reader = new StreamReader(json.Open());
                var text = reader.ReadToEnd();
                SlideJson.IsValid(System.Text.Encoding.ASCII.GetBytes(text)).Should().BeTrue(text);
                Console.WriteLine("slide.json: " + text);
                if (Path.GetExtension(sample!).Equals(".ndpi", StringComparison.OrdinalIgnoreCase))
                {
                    text.Should().Be("""{"mppX":0.456413,"mppY":0.455063,"magnification":20}""");
                }
            }
        }
        var line = $"{Path.GetExtension(sample!)}: source {SourceInspector.TotalBytes(SlideFormats.FromPath(sample!), sample!)} bytes, result {result.OutputBytes} bytes, {TileFormats.Label(result.TileFormat)} quality {result.Quality}, lowered {result.Lowered}, bigger {result.BiggerThanSource}, {result.Elapsed.TotalSeconds:F0} s, levels {result.Pages}, skipblanks {skip}";
        line += ", " + (new AppLog(f.Paths.Logs).Tail(200).FirstOrDefault(l => l.Contains("blank tiles skipped=")) is { } skipped ? skipped[(skipped.IndexOf("info ", StringComparison.Ordinal) + 5)..] : "no blank tiles skipped");
        Console.WriteLine(line);
        if (Environment.GetEnvironmentVariable("SLIDECONV_IT_REPORT") is { Length: > 0 } reportPath)
        {
            File.AppendAllText(reportPath, line + "\n");
        }

        var properties = new List<string>();
        var read = await new ProcessRunner().RunAsync(new ProcessSpec(engines.VipsHeader!, ["-a", sample!], f.Root, new Dictionary<string, string>(), TimeSpan.FromMinutes(2)),
            properties.Add, CancellationToken.None);
        read.Success.Should().BeTrue();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in properties.Select(l => l.Split(": ", 2)).Where(p => p.Length == 2
                     && (p[0].StartsWith("openslide.", StringComparison.Ordinal) || p[0].StartsWith("hamamatsu.", StringComparison.Ordinal) || p[0].StartsWith("mirax.", StringComparison.Ordinal))
                     && !p[0].Contains(".level[", StringComparison.Ordinal) && !p[0].StartsWith("openslide.region", StringComparison.Ordinal)))
        {
            texts.Add(p[1].Trim());
        }
        using (var head = File.OpenRead(sample!))
        {
            var buffer = new byte[1 << 20];
            var n = head.Read(buffer, 0, buffer.Length);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         System.Text.Encoding.Latin1.GetString(buffer, 0, n), @"[A-Za-z0-9][A-Za-z0-9 .:_/()-]{7,}"))
            {
                texts.Add(m.Value.Trim());
            }
        }
        var ini = Path.Combine(Path.GetDirectoryName(sample!)!, Path.GetFileNameWithoutExtension(sample!), "Slidedat.ini");
        if (File.Exists(ini))
        {
            foreach (var value in File.ReadLines(ini).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).Select(p => p[1].Trim()))
            {
                texts.Add(value);
            }
        }
        texts.Add(Path.GetFileNameWithoutExtension(sample!));
        // A run of the alphabet is the standard JPEG Huffman table that every JPEG carries, not a text of the scanner.
        var searched = texts.Where(t => t.Length >= 6 && t.Any(char.IsLetter) && !long.TryParse(t, out _) && !t.Contains("STUVWXYZ", StringComparison.Ordinal)).ToList();
        searched.Should().NotBeEmpty("there must be something to look for");
        // The output of a big slide is over 2 GB: read it in blocks that overlap by the longest text.
        var needles = searched.Select(t => (Text: t, Bytes: System.Text.Encoding.UTF8.GetBytes(t))).ToList();
        var overlap = needles.Max(n => n.Bytes.Length);
        var found = new List<string>();
        using (var stream = File.OpenRead(output))
        {
            var block = new byte[(64 << 20) + overlap];
            var carry = 0;
            int read2;
            while ((read2 = stream.Read(block, carry, block.Length - carry)) > 0)
            {
                var span = block.AsSpan(0, carry + read2);
                foreach (var needle in needles)
                {
                    if (span.IndexOf(needle.Bytes) >= 0)
                    {
                        found.Add(needle.Text.Length + " characters");
                    }
                }
                carry = Math.Min(overlap, span.Length);
                span[^carry..].CopyTo(block);
            }
        }
        found.Should().BeEmpty("text of the input must not be in the output (searched " + searched.Count + " texts)");
        Console.WriteLine($"searched {searched.Count} texts of the input in the output of {Path.GetExtension(sample!)}: none found");
    }
}
