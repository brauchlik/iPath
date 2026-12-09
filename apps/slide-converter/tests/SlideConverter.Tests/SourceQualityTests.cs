using System.IO.Compression;

namespace SlideConverter.Tests;

/// <summary>CONV6: the source is inspected, the result never gets more quality than the source had, and never ends bigger than the scanner file.</summary>
public class SourceQualityTests
{
    // The standard luminance table (zigzag order) that libjpeg scales with the quality number.
    private static readonly int[] Standard =
    [
        16, 11, 12, 14, 12, 10, 16, 14, 13, 14, 18, 17, 16, 19, 24, 40, 26, 24, 22, 22, 24, 49, 35, 37, 29, 40, 58, 51, 61, 60, 57, 51,
        56, 55, 64, 72, 92, 78, 64, 68, 87, 69, 55, 56, 80, 109, 81, 87, 95, 98, 103, 104, 103, 62, 77, 113, 121, 112, 100, 120, 92, 101, 103, 99,
    ];

    internal static byte[] Table(int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - (quality * 2);
        var table = Standard.Select(v => (byte)Math.Clamp((v * scale + 50) / 100, 1, 255)).ToArray();
        return [0xFF, 0xDB, 0x00, 0x43, 0x00, .. table];
    }

    /// <summary>A JPEG header: SOI, the luminance table, SOF0 with the given sampling of the first component, SOS.</summary>
    internal static byte[] Jpeg(int quality, int lumaH, int lumaV, bool withTable = true)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        if (withTable)
        {
            bytes.AddRange(Table(quality));
        }
        bytes.AddRange([0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0x00, 0x01, 0x00, 0x03,
            0x01, (byte)((lumaH << 4) | lumaV), 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
        bytes.AddRange([0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00, 1, 2, 3]);
        return [.. bytes];
    }

    /// <summary>A small classic TIFF: one directory with compression, one strip (or tile) offset and optionally JPEGTables.</summary>
    internal static byte[] Tiff(int compression, byte[] pictureData, byte[]? tables = null, bool tiled = false)
    {
        var entries = new List<(ushort Tag, ushort Type, uint Count, uint Value)>();
        // Layout: header (8), entries, data. Offsets are fixed after the entries are counted.
        var count = 3 + (tables is null ? 0 : 1);
        var entriesSize = 2 + count * 12 + 4;
        var dataAt = (uint)(8 + entriesSize);
        var tablesAt = dataAt + (uint)pictureData.Length;
        entries.Add((259, 3, 1, (uint)compression));
        entries.Add(((ushort)(tiled ? 324 : 273), 4, 1, dataAt));
        entries.Add((256, 4, 1, 256));
        if (tables is not null)
        {
            entries.Add((347, 7, (uint)tables.Length, tablesAt));
        }
        entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)'I');
        w.Write((byte)'I');
        w.Write((ushort)42);
        w.Write((uint)8);
        w.Write((ushort)entries.Count);
        foreach (var (tag, type, n, value) in entries)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(n);
            w.Write(value);
        }
        w.Write((uint)0);
        w.Write(pictureData);
        if (tables is not null)
        {
            w.Write(tables);
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(75)]
    [InlineData(80)]
    [InlineData(90)]
    public void The_quality_is_estimated_from_the_quantisation_table_and_the_colour_sampling_is_read(int quality)
    {
        var probe = new JpegProbe();
        probe.Feed(Jpeg(quality, 2, 2));
        var result = probe.Result();
        result.Kind.Should().Be(SourceKind.Jpeg);
        result.JpegQuality.Should().BeInRange(quality - 1, quality + 1);
        result.ChromaReduced.Should().BeTrue();
        var full = new JpegProbe();
        full.Feed(Jpeg(quality, 1, 1));
        full.Result().ChromaReduced.Should().BeFalse();
    }

    [Fact]
    public void An_NDPI_like_file_carries_its_tables_in_the_picture_and_an_SVS_like_file_in_JPEGTables()
    {
        using var f = new Fixture();
        var ndpi = Path.Combine(f.Slides, "a.ndpi");
        File.WriteAllBytes(ndpi, Tiff(7, Jpeg(80, 1, 1)));
        SourceInspector.Inspect(SlideFormat.Ndpi, ndpi).Should().Match<SourceInfo>(i => i.Kind == SourceKind.Jpeg && i.JpegQuality >= 79 && i.JpegQuality <= 81 && i.ChromaReduced == false);

        // Aperio: the tables are in the JPEGTables tag (a stream with DQT only), the tile starts with SOF.
        var svs = Path.Combine(f.Slides, "b.svs");
        byte[] tables = [0xFF, 0xD8, .. Table(60), 0xFF, 0xD9];
        File.WriteAllBytes(svs, Tiff(7, Jpeg(0, 2, 2, withTable: false), tables, tiled: true));
        SourceInspector.Inspect(SlideFormat.Svs, svs).Should().Match<SourceInfo>(i => i.Kind == SourceKind.Jpeg && i.JpegQuality >= 59 && i.JpegQuality <= 61 && i.ChromaReduced == true);
    }

    [Fact]
    public void A_source_that_is_not_JPEG_or_not_readable_is_unknown_and_never_throws()
    {
        using var f = new Fixture();
        var j2k = Path.Combine(f.Slides, "c.svs");
        File.WriteAllBytes(j2k, Tiff(33005, [1, 2, 3, 4]));
        SourceInspector.Inspect(SlideFormat.Svs, j2k).Kind.Should().Be(SourceKind.Unknown);
        var text = Path.Combine(f.Slides, "d.ndpi");
        File.WriteAllText(text, "behavior=ok\n");
        SourceInspector.Inspect(SlideFormat.Ndpi, text).Kind.Should().Be(SourceKind.Unknown);
        SourceInspector.Inspect(SlideFormat.Ndpi, Path.Combine(f.Slides, "missing.ndpi")).Kind.Should().Be(SourceKind.Unknown);
        var truncated = Path.Combine(f.Slides, "e.ndpi");
        File.WriteAllBytes(truncated, Tiff(7, Jpeg(80, 1, 1))[..30]);
        SourceInspector.Inspect(SlideFormat.Ndpi, truncated).Kind.Should().Be(SourceKind.Unknown);
        SourceInspector.Inspect(SlideFormat.Vsi, text).Kind.Should().Be(SourceKind.Lossless);
    }

    [Fact]
    public void A_mirax_file_is_read_from_the_first_JPEG_piece_in_its_data_folder_and_its_total_size_counts_the_folder()
    {
        using var f = new Fixture();
        var mrxs = f.Slide("m.mrxs");
        var folder = Path.Combine(f.Slides, "m");
        // A small data file with a label picture of its own quality comes first by name; the slide's tiles are in the big one.
        File.WriteAllBytes(Path.Combine(folder, "Data0002.dat"), [.. new byte[100], .. Jpeg(90, 1, 1)]);
        File.WriteAllBytes(Path.Combine(folder, "Data0004.dat"), [.. new byte[500], .. Jpeg(70, 2, 1), .. new byte[5000]]);
        var info = SourceInspector.Inspect(SlideFormat.Mrxs, mrxs);
        info.Kind.Should().Be(SourceKind.Jpeg);
        info.JpegQuality.Should().BeInRange(69, 71);
        SourceInspector.TotalBytes(SlideFormat.Mrxs, mrxs).Should().Be(new FileInfo(mrxs).Length + new FileInfo(Path.Combine(folder, "Data0002.dat")).Length + new FileInfo(Path.Combine(folder, "Data0004.dat")).Length);
    }

    [Theory]
    [InlineData(80, Quality.Same, 80)]
    [InlineData(80, Quality.Smaller, 70)]
    [InlineData(97, Quality.Same, 90)]        // never above what the pathologists accepted with the old tool
    [InlineData(97, Quality.Smaller, 80)]
    [InlineData(30, Quality.Same, 30)]       // a source below the floor is not written above its own quality
    [InlineData(30, Quality.Smaller, 30)]
    [InlineData(55, Quality.Smaller, 50)]
    public void The_WebP_quality_follows_the_source_and_never_goes_above_it(int sourceQuality, Quality choice, int expected) =>
        WebpQuality.Choose(choice, new SourceInfo(SourceKind.Jpeg, sourceQuality, false)).Should().Be(expected);

    [Fact]
    public void A_lossless_source_gets_the_accepted_setting_and_an_unknown_one_a_conservative_middle_value()
    {
        WebpQuality.Choose(Quality.Same, SourceInfo.Lossless).Should().Be(90);
        WebpQuality.Choose(Quality.Smaller, SourceInfo.Lossless).Should().Be(80);
        // Never "the highest, to be safe": when the quality of the source cannot be read, the rule "never more detail than the source" gets the careful side.
        WebpQuality.Choose(Quality.Same, SourceInfo.Unknown).Should().Be(75);
        WebpQuality.Choose(Quality.Smaller, SourceInfo.Unknown).Should().Be(70);
    }

    [Fact]
    public void A_quantisation_table_with_a_zero_is_no_table_and_reads_as_unknown_not_as_the_best_quality()
    {
        var probe = new JpegProbe();
        probe.Feed([0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x43, 0x00, .. new byte[64], 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x01, 0x00, 0x01, 0x00, 0x03, 0x01, 0x11, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01]);
        probe.Result().Kind.Should().Be(SourceKind.Unknown);
    }

    [Fact]
    public void The_disk_estimate_follows_the_pixels_when_the_file_size_says_nothing_about_the_result()
    {
        var jpeg = DiskEstimate.OutputBytes(40000, 30000, 1 << 20, SourceKind.Jpeg);
        DiskEstimate.OutputBytes(40000, 30000, 1 << 20, SourceKind.Unknown).Should().BeGreaterThan(jpeg);
        DiskEstimate.OutputBytes(40000, 30000, 1 << 20, SourceKind.Lossless).Should().BeGreaterThan(jpeg);
    }

    private static string BigSource(Fixture f, string name, string spec, long size)
    {
        var path = Path.Combine(f.Slides, name);
        File.WriteAllText(path, spec + "\n");
        using (var stream = new FileStream(path, FileMode.Append))
        {
            stream.Write(new byte[size - new FileInfo(path).Length]);
        }
        return path;
    }

    private static ConversionRequest Request(Fixture f, string source, Quality quality) => new(source, Path.Combine(f.Root, "out", "r.dzi.zip"), quality);

    [Fact]
    public async Task A_result_that_would_be_bigger_than_the_scanner_file_is_written_again_at_a_lower_quality_and_says_so()
    {
        using var f = new Fixture();
        var tiles = DziTiling.TileCount(700, 500, 254);
        // Every fake tile is quality * 1000 bytes; the fake source is "unknown", so the first try is 75: bigger than the source; the next, 65, is not.
        var size = tiles * (20 + 70_000);
        var source = BigSource(f, "a.svs", "behavior=ok qunit=1000", size);
        var result = await f.Pipeline().RunAsync(Request(f, source, Quality.Same), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        result.Lowered.Should().BeTrue();
        result.Quality.Should().Be(65);
        result.BiggerThanSource.Should().BeFalse();
        result.SourceQualityUnknown.Should().BeTrue();
        OutputCheck.Verify(Request(f, "", Quality.Same).OutputPath).Ok.Should().BeTrue();
        (await f.Pipeline().RunAsync(Request(f, source, Quality.Same) with { OutputPath = Path.Combine(f.Root, "out", "r2.dzi.zip") }, Fixture.NoProgress, CancellationToken.None)).Quality.Should().Be(65);
    }

    [Fact]
    public async Task A_result_that_is_bigger_at_every_quality_is_kept_and_said_so_plainly()
    {
        using var f = new Fixture();
        var source = BigSource(f, "b.svs", "behavior=ok qunit=2000", 1_100_000);
        var result = await f.Pipeline().RunAsync(Request(f, source, Quality.Same), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done);
        result.BiggerThanSource.Should().BeTrue();
        result.Quality.Should().BeLessThan(75);
        ConverterService.QualityNote(result).Should().Contain("still bigger").And.Contain("lowered twice");
    }

    [Fact]
    public async Task A_small_result_is_not_touched_and_the_zip_never_holds_the_properties_file_or_any_source_text()
    {
        using var f = new Fixture();
        var request = Request(f, f.Slide("c.svs"), Quality.Smaller);
        var result = await f.Pipeline().RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        result.Lowered.Should().BeFalse();
        result.Quality.Should().Be(70, "an unknown source gets the conservative 70 for Smaller, never the highest");
        ConverterService.QualityNote(result).Should().Contain("could not be read");
        using var zip = ZipFile.OpenRead(request.OutputPath);
        zip.Entries.Select(e => e.FullName).Should().OnlyContain(n => n == "slide.dzi" || n.StartsWith("slide_files/", StringComparison.Ordinal) && n.EndsWith(".webp", StringComparison.Ordinal));
        var all = File.ReadAllBytes(request.OutputPath);
        all.AsSpan().IndexOf("SECRET"u8).Should().Be(-1);
        all.AsSpan().IndexOf("c.svs"u8).Should().Be(-1, "the name of the scanner file is not in the output either");
        Directory.GetFiles(f.Paths.Work, "*", SearchOption.AllDirectories).Should().BeEmpty("the tile folder is deleted");
    }
}

/// <summary>The arguments the pipeline gives vips per format, the limits, and the smaller things the independent review of CONV6 found.</summary>
public class PipelineReviewTests
{
    private sealed class Recorder(IProcessRunner inner) : IProcessRunner
    {
        public List<ProcessSpec> Specs { get; } = [];

        public Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
        {
            Specs.Add(spec);
            return inner.RunAsync(spec, onLine, cancel);
        }
    }

    private static ConversionRequest Request(Fixture f, string source) => new(source, Path.Combine(f.Root, "out", "r.dzi.zip"), Quality.Same);

    [Theory]
    [InlineData("a.svs", true)]
    [InlineData("a.ndpi", true)]
    [InlineData("a.mrxs", true)]
    [InlineData("a.vsi", false)]
    public async Task OpenSlide_options_are_given_to_scanner_files_only_and_never_to_the_TIFF_that_Bio_Formats_makes(string name, bool scanner)
    {
        using var f = new Fixture();
        var recorder = new Recorder(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var result = await pipeline.RunAsync(Request(f, f.Slide(name)), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        var dz = recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments;
        if (scanner)
        {
            // A MIRAX keeps its alpha channel (flattened onto white by dzsave); SVS and NDPI have none and are opened as RGB.
            dz[1].Should().EndWith(name + (name.EndsWith(".mrxs", StringComparison.Ordinal) ? "[level=0]" : "[level=0,rgb]"));
        }
        else
        {
            dz[1].Should().EndWith("intermediate.ome.tif").And.NotContain("[", "vips' TIFF loader has no 'level' option and fails on it");
        }
    }

    [Fact]
    public void The_arguments_name_the_tile_format_the_quality_the_overlap_and_no_metadata()
    {
        var args = ConversionPipeline.VipsWriteArguments("in.svs", "out/slide", TileFormat.Webp, 72, 510, scannerFile: true);
        args.Should().ContainInOrder("--tile-size", "510", "--overlap", "1", "--suffix", ".webp[Q=72,keep=none]", "--keep", "none");
    }

    [Fact]
    public async Task A_slide_that_iPath_cannot_take_is_refused_before_any_work_with_a_plain_message()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("huge.svs", "width=2000000 height=10")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.SlideTooLarge);
        PlainWords.For(ErrorKind.SlideTooLarge).Title.Should().Contain("too big");
    }

    [Fact]
    public async Task Running_out_of_space_before_packing_stops_with_the_plain_message_and_leaves_nothing_behind()
    {
        using var f = new Fixture();
        var calls = 0;
        var pipeline = f.Pipeline(new PipelineOptions { FreeSpace = _ => Interlocked.Increment(ref calls) == 1 ? long.MaxValue : 10 });
        var request = Request(f, f.Slide("s.svs"));
        var result = await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.NotEnoughSpace);
        Directory.GetFiles(Path.GetDirectoryName(request.OutputPath)!).Should().BeEmpty();
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    [Fact]
    public void The_notes_on_the_quality_say_what_happened_in_plain_words()
    {
        ConverterService.QualityNote(new ConversionResult(Outcome.Done, ErrorKind.None, "", 1, 1, TimeSpan.Zero, 70)).Should().BeNull();
        ConverterService.QualityNote(new ConversionResult(Outcome.Done, ErrorKind.None, "", 1, 1, TimeSpan.Zero, 60, Lowered: true)).Should().Contain("lowered to 60");
        ConverterService.QualityNote(new ConversionResult(Outcome.Done, ErrorKind.None, "", 1, 1, TimeSpan.Zero, 60, Lowered: true, OverUploadLimit: true)).Should().Contain("4 GB");
    }

    [Fact]
    public void An_old_settings_file_keeps_the_output_folder_when_only_the_quality_number_is_from_an_older_version()
    {
        using var f = new Fixture();
        File.WriteAllText(f.Paths.SettingsFile, "{\"quality\":90,\"outputFolder\":\"/some/folder\",\"sendAsConverted\":true}");
        var settings = Settings.Load(f.Paths.SettingsFile);
        settings.OutputFolder.Should().Be("/some/folder");
        settings.Quality.Should().Be(Quality.Same);
        settings.PictureFormat.Should().Be(PictureFormat.Automatic);
    }

    [Fact]
    public void A_finished_Slide_Scan_that_comes_back_from_an_earlier_run_is_labelled_DZI_not_TIFF()
    {
        using var f = new Fixture();
        var service = f.Service();
        var path = Path.Combine(f.Slides, "back.dzi.zip");
        File.WriteAllText(path, "x");
        service.AddFinished(path);
        SlideFormats.Label(service.Snapshot().Single().Format).Should().Be("DZI");
    }

    /// <summary>
    /// Real vips (opt-in: SLIDECONV_VIPS): a tiled BigTIFF like the one Bio-Formats makes for a .vsi goes through the same arguments and passes the check.
    /// Before the fix every VSI conversion failed here, because "[level=0]" was given to vips' TIFF loader.
    /// </summary>
    [Fact]
    public async Task A_tiled_TIFF_goes_through_dzsave_with_real_vips_and_passes_the_check()
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        Assert.SkipUnless(vips is not null && File.Exists(vips), "No real vips configured (SLIDECONV_VIPS).");
        using var f = new Fixture();
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string> { ["TMPDIR"] = f.Root };
        var tiff = Path.Combine(f.Root, "intermediate.ome.tif");
        var made = await runner.RunAsync(new ProcessSpec(vips!, ["black", Path.Combine(f.Root, "g.v"), "1500", "1100", "--bands", "3"], f.Root, env, TimeSpan.FromMinutes(2)), null, CancellationToken.None);
        made.Success.Should().BeTrue(string.Join('\n', made.Tail));
        var saved = await runner.RunAsync(new ProcessSpec(vips!, ["tiffsave", Path.Combine(f.Root, "g.v"), tiff, "--tile", "--tile-width", "256", "--tile-height", "256", "--bigtiff", "--compression", "deflate"], f.Root, env, TimeSpan.FromMinutes(2)), null, CancellationToken.None);
        saved.Success.Should().BeTrue(string.Join('\n', saved.Tail));

        var target = Path.Combine(f.Root, "slide");
        var args = ConversionPipeline.VipsWriteArguments(tiff, target, TileFormat.Webp, 75, 254, scannerFile: false);
        var write = await runner.RunAsync(new ProcessSpec(vips!, args, f.Root, env, TimeSpan.FromMinutes(5)), null, CancellationToken.None);
        write.Success.Should().BeTrue(string.Join('\n', write.Tail));
        var zip = Path.Combine(f.Root, "o.dzi.zip");
        DziPackager.Pack(target, zip, CancellationToken.None);
        var result = OutputCheck.Verify(zip);
        result.Ok.Should().BeTrue(result.Detail);
        (result.Width, result.Height).Should().Be((1500, 1100));
    }
}
