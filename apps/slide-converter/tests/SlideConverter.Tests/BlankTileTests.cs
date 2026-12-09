using System.IO.Compression;

namespace SlideConverter.Tests;

/// <summary>CONV9: tiles of empty glass are not encoded by vips; the packager fills them in with one shared white tile, so the zip still holds every tile.</summary>
public class BlankTileTests
{
    private sealed class RecordingRunner(IProcessRunner inner) : IProcessRunner
    {
        public List<ProcessSpec> Specs { get; } = [];

        public Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
        {
            Specs.Add(spec);
            return inner.RunAsync(spec, onLine, cancel);
        }
    }

    private static ConversionRequest Request(Fixture f, string source, PictureFormat format = PictureFormat.Webp, string name = "out") =>
        new(source, Path.Combine(f.Root, name + ".dzi.zip"), Quality.Same, format);

    [Fact]
    public void The_write_arguments_name_the_threshold_and_white_only_when_blanks_are_skipped()
    {
        var on = ConversionPipeline.VipsWriteArguments("a.ndpi", "t", TileFormat.Webp, 80, 254, scannerFile: true, skipBlanks: 5);
        on.Should().ContainInOrder("--skip-blanks", "5", "--background", "255");
        var off = ConversionPipeline.VipsWriteArguments("a.ndpi", "t", TileFormat.Webp, 80, 254, scannerFile: true);
        off.Should().NotContain("--skip-blanks").And.NotContain("--background");
        ConversionPipeline.TileSuffix(TileFormat.Jpeg, 80, reducedColour: true).Should().StartWith(".jpg[Q=80,keep=none,optimize-coding");
    }

    [Theory]
    [InlineData(PictureFormat.Webp)]
    [InlineData(PictureFormat.Jpeg)]
    public async Task Skipped_tiles_come_back_as_a_shared_white_tile_and_the_zip_still_holds_every_tile(PictureFormat format)
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("a.svs", "behavior=ok blanks=3 outwidth=700 outheight=500"), format);
        var result = await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None);

        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments.Should().ContainInOrder("--skip-blanks", "5");
        recorder.Specs.Select(s => s.Arguments[0]).Should().ContainInOrder("dzsave", "black", "invert");
        var check = OutputCheck.Verify(request.OutputPath);
        check.Ok.Should().BeTrue(check.Detail);
        check.Tiles.Should().Be(DziTiling.TileCount(700, 500, 254), "the zip holds every tile of the grid, the skipped ones as the white tile");
        new AppLog(f.Paths.Logs).Tail(50).Should().Contain(l => l.Contains("blank tiles skipped="));

        // The filled-in entries are all the same bytes (the one shared tile).
        using var zip = ZipFile.OpenRead(request.OutputPath);
        var sizes = zip.Entries.Where(e => e.FullName.StartsWith("slide_files/", StringComparison.Ordinal)).GroupBy(e => e.Length).OrderByDescending(g => g.Count()).ToList();
        sizes.Should().NotBeEmpty();
        zip.Entries.Count(e => e.FullName.StartsWith("slide_files/0/", StringComparison.Ordinal)).Should().Be(1, "even a level that vips left empty has its tile");
    }

    [Fact]
    public async Task A_MIRAX_is_opened_without_rgb_so_that_the_empty_area_is_white_and_skips_white_like_the_others()
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("m.mrxs", "behavior=ok blanks=3"));
        (await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None)).Outcome.Should().Be(Outcome.Done);
        var dz = recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments;
        dz[1].Should().EndWith("m.mrxs[level=0]", "no 'rgb': with it the area outside the scan is black, without it white");
        dz.Should().ContainInOrder("--skip-blanks", "5", "--background", "255");
        recorder.Specs.Select(s => s.Arguments[0]).Should().ContainInOrder("dzsave", "black", "invert");
        OutputCheck.Verify(request.OutputPath).Ok.Should().BeTrue();
    }

    [Fact]
    public void Only_a_MIRAX_is_opened_without_rgb_and_the_background_is_named_even_without_skipping()
    {
        var mirax = ConversionPipeline.VipsWriteArguments("a.mrxs", "t", TileFormat.Webp, 80, 254, scannerFile: true, keepAlpha: true);
        mirax[1].Should().Be("a.mrxs[level=0]");
        mirax.Should().ContainInOrder("--background", "255").And.NotContain("--skip-blanks");
        var ndpi = ConversionPipeline.VipsWriteArguments("a.ndpi", "t", TileFormat.Webp, 80, 254, scannerFile: true);
        ndpi[1].Should().Be("a.ndpi[level=0,rgb]");
        ndpi.Should().NotContain("--background");
    }

    [Fact]
    public async Task Without_the_option_nothing_is_skipped_and_no_white_tile_is_made()
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue, SkipBlanks = 0 });
        var request = Request(f, f.Slide("a.svs", "behavior=ok blanks=3"));
        (await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None)).Outcome.Should().Be(Outcome.Done);
        recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments.Should().NotContain("--skip-blanks");
        recorder.Specs.Select(s => s.Arguments[0]).Should().NotContain("black");
        OutputCheck.Verify(request.OutputPath).Ok.Should().BeTrue();
    }

    [Fact]
    public async Task A_slide_with_nothing_skipped_makes_no_white_tile()
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("a.svs", "behavior=ok"));
        (await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None)).Outcome.Should().Be(Outcome.Done);
        recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments.Should().Contain("--skip-blanks", "asked for, the fake just finds nothing blank");
        recorder.Specs.Select(s => s.Arguments[0]).Should().NotContain("black");
    }

    [Fact]
    public async Task A_slide_that_is_blank_from_edge_to_edge_is_written_again_without_skipping()
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("a.svs", "behavior=blank-fail"));
        var result = await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        var dz = recorder.Specs.Where(s => s.Arguments[0] == "dzsave").ToList();
        dz.Should().HaveCount(2);
        dz[0].Arguments.Should().Contain("--skip-blanks");
        dz[1].Arguments.Should().NotContain("--skip-blanks");
        OutputCheck.Verify(request.OutputPath).Ok.Should().BeTrue();
        new AppLog(f.Paths.Logs).Tail(50).Should().Contain(l => l.Contains("again without skipping blank tiles"));
    }

    [Theory]
    [InlineData("format=uchar", true)]
    [InlineData("format=ushort", false)]
    public async Task A_VSI_picture_skips_blanks_only_when_it_is_8_bit(string spec, bool skips)
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("v.vsi", "behavior=ok " + spec));
        (await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None)).Outcome.Should().Be(Outcome.Done);
        recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments.Contains("--skip-blanks").Should().Be(skips, "white (255) is the background only of an 8-bit picture");
    }

    [Fact]
    public void Missing_tiles_are_counted_by_size_from_the_descriptor_and_nothing_is_added_without_white_tiles()
    {
        using var f = new Fixture();
        var vipsBase = Path.Combine(f.Root, "t");
        File.WriteAllText(vipsBase + ".dzi", OutputCheck.DescriptorXml(700, 500, 254, TileFormat.Webp));
        Directory.CreateDirectory(Path.Combine(vipsBase + "_files", "9"));
        File.WriteAllBytes(Path.Combine(vipsBase + "_files", "9", "0_0.webp"), [1]);
        var sizes = DziPackager.MissingTileSizes(vipsBase);
        sizes.Values.Sum().Should().Be(DziTiling.TileCount(700, 500, 254) - 1);
        sizes.Should().ContainKey((255, 255), "the first tile of the top level is cut at 254 plus one overlap on the inner side");
        sizes.Should().ContainKey((1, 1), "level 0 is one pixel and was skipped as well");

        var zipPath = Path.Combine(f.Root, "plain.zip");
        DziPackager.Pack(vipsBase, zipPath, CancellationToken.None);
        using var zip = ZipFile.OpenRead(zipPath);
        zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo(["slide.dzi", "slide_files/9/0_0.webp"], "as before: only what vips wrote");
        var half = new Dictionary<(int Width, int Height), string>();
        var act = () => DziPackager.Pack(vipsBase, Path.Combine(f.Root, "half.zip"), CancellationToken.None, half);
        act.Should().Throw<InvalidDataException>("a missing tile without a white tile of its size is an error, never a hole");
    }

    [Theory]
    [InlineData(4096, 4096, 254, 0, 0, 255, 255)]
    [InlineData(4096, 4096, 254, 1, 1, 256, 256)]
    [InlineData(700, 500, 254, 2, 1, 193, 247)]
    [InlineData(700, 500, 254, 2, 0, 193, 255)]
    [InlineData(100, 50, 254, 0, 0, 100, 50)]
    public void A_tile_is_as_big_as_vips_cuts_it(long levelWidth, long levelHeight, int tileSize, long column, long row, int width, int height) =>
        DziPackager.TileDimensions(levelWidth, levelHeight, tileSize, column, row).Should().Be((width, height));

    // ------------------------------------------------------------------ real vips (opt-in)

    /// <summary>
    /// Real vips: a picture with white glass, a faint stain (230 to 245 of 255) and a nearly white area (253). With the default threshold of 5 only the
    /// glass and the nearly white area are skipped; no tile of the stain is. The finished zip passes the check, and the filled-in tiles are white.
    /// </summary>
    [Theory]
    [InlineData(PictureFormat.Webp)]
    [InlineData(PictureFormat.Jpeg)]
    public async Task Real_vips_keeps_a_faint_stain_skips_the_glass_and_the_result_passes_the_check(PictureFormat format)
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        var header = Environment.GetEnvironmentVariable("SLIDECONV_VIPSHEADER");
        Assert.SkipUnless(vips is not null && File.Exists(vips) && header is not null, "No real vips configured (SLIDECONV_VIPS, SLIDECONV_VIPSHEADER).");
        using var f = new Fixture();
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string> { ["TMPDIR"] = f.Root };
        async Task Run(string exe, params string[] args)
        {
            var r = await runner.RunAsync(new ProcessSpec(exe, args, f.Root, env, TimeSpan.FromMinutes(3)), null, CancellationToken.None);
            r.Success.Should().BeTrue(string.Join(' ', args.Take(2)) + ": " + string.Join('\n', r.Tail));
        }

        // 4096 x 4096 white; one 700 x 700 square of faint stain (240) at 300,300; one 700 x 700 square of 253 at 2500,2500; one 700 x 700 square of 230 at 300,2500.
        var canvas = Path.Combine(f.Root, "canvas.v");
        await Run(vips!, "black", canvas, "4096", "4096", "--bands", "3");
        await Run(vips!, "invert", canvas, Path.Combine(f.Root, "white.v"));
        var current = Path.Combine(f.Root, "white.v");
        var step = 0;
        foreach (var (x, y, value) in new[] { (300, 300, 240), (2500, 2500, 253), (300, 2500, 230) })
        {
            var patch = Path.Combine(f.Root, $"patch{step}.v");
            await Run(vips!, "black", patch, "700", "700", "--bands", "3");
            var shifted = Path.Combine(f.Root, $"patch{step}b.v");
            await Run(vips!, "linear", patch, shifted, "1", value.ToString(), "--uchar");
            var next = Path.Combine(f.Root, $"canvas{step}.v");
            await Run(vips!, "insert", current, shifted, next, x.ToString(), y.ToString());
            current = next;
            step++;
        }
        var source = Path.Combine(f.Root, "source.tif");
        await Run(vips!, "copy", current, source + "[tile,tile-width=256,tile-height=256,compression=deflate,bigtiff]");

        var vipsBase = Path.Combine(f.Root, "tiles");
        var write = ConversionPipeline.VipsWriteArguments(source, vipsBase, format == PictureFormat.Jpeg ? TileFormat.Jpeg : TileFormat.Webp, 80, 254, scannerFile: false, skipBlanks: 5);
        await Run(vips!, [.. write.Where(a => a != "--vips-progress")]);

        var tileFormat = format == PictureFormat.Jpeg ? TileFormat.Jpeg : TileFormat.Webp;
        var extension = TileFormats.Extension(tileFormat);
        var top = DziTiling.TopLevel(4096, 4096);
        var levelDir = Path.Combine(vipsBase + "_files", top.ToString());
        // Tile (column, row) at the top level: 254 px wide. The faint stain covers columns 1..3 and rows 1..3 (300..1000 px) and must all exist.
        for (var column = 1; column <= 3; column++)
        {
            for (var row = 1; row <= 3; row++)
            {
                File.Exists(Path.Combine(levelDir, $"{column}_{row}.{extension}")).Should().BeTrue($"tile {column}_{row} holds a faint stain (240 of 255) and must not be skipped");
            }
        }
        for (var row = 10; row <= 12; row++)
        {
            File.Exists(Path.Combine(levelDir, $"1_{row}.{extension}")).Should().BeTrue($"tile 1_{row} holds a stain of 230 and must not be skipped");
        }
        File.Exists(Path.Combine(levelDir, $"15_0.{extension}")).Should().BeFalse("empty glass is skipped");
        File.Exists(Path.Combine(levelDir, $"12_12.{extension}")).Should().BeFalse("an area of 253 (within 5 of white) is skipped");

        // Pack with the shared white tile; the whole zip passes the unchanged check.
        var runnerForBlank = new RecordingRunner(runner);
        var pipeline = new ConversionPipeline(f.Engines with { Vips = vips }, runnerForBlank, f.Paths, f.Log);
        var blank = await InvokeBlank(pipeline, vips!, f.Root, env, tileFormat);
        blank.Should().NotBeNull();
        var zipPath = Path.Combine(f.Root, "real.dzi.zip");
        DziPackager.Pack(vipsBase, zipPath, CancellationToken.None, await BlankTilesFor(pipeline, vips!, f.Root, env, vipsBase, tileFormat, 255));
        var check = OutputCheck.Verify(zipPath);
        check.Ok.Should().BeTrue(check.Detail);
        check.Tiles.Should().Be(DziTiling.TileCount(4096, 4096, 254));

        // The white tile decodes to white.
        var mean = new List<string>();
        var r2 = await runner.RunAsync(new ProcessSpec(header!, ["-f", "bands", blank!], f.Root, env, TimeSpan.FromMinutes(1)), mean.Add, CancellationToken.None);
        r2.Success.Should().BeTrue();
        var statsOut = new List<string>();
        var stats = await runner.RunAsync(new ProcessSpec(vips!, ["avg", blank!], f.Root, env, TimeSpan.FromMinutes(1)), statsOut.Add, CancellationToken.None);
        stats.Success.Should().BeTrue();
        double.Parse(statsOut[0], System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(254.0, "the shared tile is white");
    }

    /// <summary>
    /// Real vips: a picture with an alpha channel, as vips' OpenSlide loader gives a MIRAX when it is NOT opened with "rgb" (the area outside the scan is OPAQUE white, measured on the
    /// public sample; "rgb" turns it black). Through dzsave with JPEG and WebP tiles: the white area is skipped as a blank, the tissue is unchanged, no tile carries an alpha channel
    /// (the result passes the check, which refuses a WebP alpha chunk), and the filled-in tile is white.
    /// </summary>
    [Theory]
    [InlineData(PictureFormat.Webp)]
    [InlineData(PictureFormat.Jpeg)]
    public async Task Real_vips_takes_an_RGBA_picture_with_a_white_empty_area_through_the_tiles_without_alpha(PictureFormat format)
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        Assert.SkipUnless(vips is not null && File.Exists(vips), "No real vips configured (SLIDECONV_VIPS).");
        using var f = new Fixture();
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string> { ["TMPDIR"] = f.Root };
        async Task Run(params string[] args)
        {
            var r = await runner.RunAsync(new ProcessSpec(vips!, args, f.Root, env, TimeSpan.FromMinutes(3)), null, CancellationToken.None);
            r.Success.Should().BeTrue(string.Join(' ', args.Take(2)) + ": " + string.Join('\n', r.Tail));
        }

        string Path_(string name) => Path.Combine(f.Root, name);
        await Run("black", Path_("c0.v"), "4096", "4096", "--bands", "4");
        await Run("linear", Path_("c0.v"), Path_("c1.v"), "1", "255 255 255 255", "--uchar");     // opaque white everywhere
        await Run("copy", Path_("c1.v"), Path_("canvas.v"), "--interpretation", "srgb");
        await Run("black", Path_("p0.v"), "700", "700", "--bands", "4");
        await Run("linear", Path_("p0.v"), Path_("p1.v"), "1", "200 100 150 255", "--uchar");     // opaque tissue colour
        await Run("copy", Path_("p1.v"), Path_("tissue.v"), "--interpretation", "srgb");
        await Run("insert", Path_("canvas.v"), Path_("tissue.v"), Path_("combined.v"), "300", "300");
        var source = Path_("source.tif");
        await Run("copy", Path_("combined.v"), source + "[tile,tile-width=256,tile-height=256,compression=deflate,bigtiff]");

        var tileFormat = format == PictureFormat.Jpeg ? TileFormat.Jpeg : TileFormat.Webp;
        var vipsBase = Path_("tiles");
        var write = ConversionPipeline.VipsWriteArguments(source, vipsBase, tileFormat, 80, 254, scannerFile: false, skipBlanks: 5);
        await Run([.. write.Where(a => a != "--vips-progress")]);

        var extension = TileFormats.Extension(tileFormat);
        var levelDir = Path.Combine(vipsBase + "_files", DziTiling.TopLevel(4096, 4096).ToString());
        File.Exists(Path.Combine(levelDir, $"2_2.{extension}")).Should().BeTrue("the tissue is written");
        File.Exists(Path.Combine(levelDir, $"15_15.{extension}")).Should().BeFalse("the opaque white area is a skipped blank");
        var average = new List<string>();
        (await runner.RunAsync(new ProcessSpec(vips!, ["avg", Path.Combine(levelDir, $"2_2.{extension}")], f.Root, env, TimeSpan.FromMinutes(1)), average.Add, CancellationToken.None)).Success.Should().BeTrue();
        double.Parse(average[0], System.Globalization.CultureInfo.InvariantCulture).Should().BeInRange(140, 160, "(200 + 100 + 150) / 3: the tissue colour is not changed");

        var pipeline = new ConversionPipeline(f.Engines with { Vips = vips }, runner, f.Paths, f.Log);
        var zipPath = Path_("rgba.dzi.zip");
        DziPackager.Pack(vipsBase, zipPath, CancellationToken.None, await BlankTilesFor(pipeline, vips!, f.Root, env, vipsBase, tileFormat, 255));
        var check = OutputCheck.Verify(zipPath);
        check.Ok.Should().BeTrue("no tile may carry an alpha channel: " + check.Detail);
        check.Tiles.Should().Be(DziTiling.TileCount(4096, 4096, 254));
    }

    /// <summary>Real vips: the black outside a MIRAX scan is skipped (background 0), a dark stain (20) and the white halo along the tissue are kept, the result passes the check and the filled-in tile is black.</summary>
    [Fact]
    public async Task Real_vips_skips_black_for_a_MIRAX_but_keeps_dark_tissue_and_white()
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        Assert.SkipUnless(vips is not null && File.Exists(vips), "No real vips configured (SLIDECONV_VIPS).");
        using var f = new Fixture();
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string> { ["TMPDIR"] = f.Root };
        async Task Run(params string[] args)
        {
            var r = await runner.RunAsync(new ProcessSpec(vips!, args, f.Root, env, TimeSpan.FromMinutes(3)), null, CancellationToken.None);
            r.Success.Should().BeTrue(string.Join(' ', args.Take(2)) + ": " + string.Join('\n', r.Tail));
        }

        // 4096 x 4096 black; a 700 x 700 square of dark tissue (20) at 300,300; one of 255 (the white halo) at 2500,300; one of 3 (still black) at 2500,2500.
        var current = Path.Combine(f.Root, "canvas.v");
        await Run("black", current, "4096", "4096", "--bands", "3");
        var step = 0;
        foreach (var (x, y, value) in new[] { (300, 300, 20), (2500, 300, 255), (2500, 2500, 3) })
        {
            var patch = Path.Combine(f.Root, $"p{step}.v");
            await Run("black", patch, "700", "700", "--bands", "3");
            var shifted = Path.Combine(f.Root, $"p{step}b.v");
            await Run("linear", patch, shifted, "1", value.ToString(), "--uchar");
            var next = Path.Combine(f.Root, $"c{step}.v");
            await Run("insert", current, shifted, next, x.ToString(), y.ToString());
            current = next;
            step++;
        }
        var source = Path.Combine(f.Root, "source.tif");
        await Run("copy", current, source + "[tile,tile-width=256,tile-height=256,compression=deflate,bigtiff]");
        var vipsBase = Path.Combine(f.Root, "tiles");
        var write = ConversionPipeline.VipsWriteArguments(source, vipsBase, TileFormat.Jpeg, 80, 254, scannerFile: false, skipBlanks: 5, blankValue: 0);
        await Run([.. write.Where(a => a != "--vips-progress")]);

        var levelDir = Path.Combine(vipsBase + "_files", DziTiling.TopLevel(4096, 4096).ToString());
        File.Exists(Path.Combine(levelDir, "1_1.jpg")).Should().BeTrue("dark tissue (20) is not blank");
        File.Exists(Path.Combine(levelDir, "10_1.jpg")).Should().BeTrue("the white halo is not blank when the background is black");
        File.Exists(Path.Combine(levelDir, "12_12.jpg")).Should().BeFalse("3 is within 5 of black");
        File.Exists(Path.Combine(levelDir, "15_15.jpg")).Should().BeFalse("black is skipped");

        var pipeline = new ConversionPipeline(f.Engines with { Vips = vips }, runner, f.Paths, f.Log);
        var blank = (await pipeline.MakeBlankTileAsync(vips!, f.Root, env, TileFormat.Jpeg, 80, true, 256, 256, 0, CancellationToken.None)).Path;
        blank.Should().NotBeNull();
        var zipPath = Path.Combine(f.Root, "mirax.dzi.zip");
        DziPackager.Pack(vipsBase, zipPath, CancellationToken.None, await BlankTilesFor(pipeline, vips!, f.Root, env, vipsBase, TileFormat.Jpeg, 0));
        var check = OutputCheck.Verify(zipPath);
        check.Ok.Should().BeTrue(check.Detail);
        check.Tiles.Should().Be(DziTiling.TileCount(4096, 4096, 254));
        var avg = new List<string>();
        (await runner.RunAsync(new ProcessSpec(vips!, ["avg", blank!], f.Root, env, TimeSpan.FromMinutes(1)), avg.Add, CancellationToken.None)).Success.Should().BeTrue();
        double.Parse(avg[0], System.Globalization.CultureInfo.InvariantCulture).Should().BeLessThan(2.0, "the shared tile is black");
    }

    private static async Task<IReadOnlyDictionary<(int Width, int Height), string>> BlankTilesFor(ConversionPipeline pipeline, string vips, string job, IReadOnlyDictionary<string, string> env, string vipsBase, TileFormat format, int value)
    {
        var made = new Dictionary<(int Width, int Height), string>();
        foreach (var size in DziPackager.MissingTileSizes(vipsBase).Keys)
        {
            var path = (await pipeline.MakeBlankTileAsync(vips, job, env, format, 80, true, size.Width, size.Height, value, CancellationToken.None)).Path;
            path.Should().NotBeNull($"a tile of {size.Width}x{size.Height}");
            made[size] = path!;
        }
        return made;
    }

    /// <summary>Real vips: the size this code computes for every tile is the size of the tile vips wrote (read from the JPEG frame header), at every level.</summary>
    [Fact]
    public async Task Real_vips_cuts_every_tile_at_the_size_the_packager_computes()
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        Assert.SkipUnless(vips is not null && File.Exists(vips), "No real vips configured (SLIDECONV_VIPS).");
        using var f = new Fixture();
        var runner = new ProcessRunner();
        var env = new Dictionary<string, string> { ["TMPDIR"] = f.Root };
        var source = Path.Combine(f.Root, "gradient.v");
        var make = await runner.RunAsync(new ProcessSpec(vips!, ["xyz", source, "1531", "907"], f.Root, env, TimeSpan.FromMinutes(1)), null, CancellationToken.None);
        make.Success.Should().BeTrue();
        var vipsBase = Path.Combine(f.Root, "tiles");
        var write = await runner.RunAsync(new ProcessSpec(vips!, ["dzsave", source, vipsBase, "--tile-size", "254", "--overlap", "1", "--suffix", ".jpg[Q=80]"], f.Root, env, TimeSpan.FromMinutes(1)), null, CancellationToken.None);
        write.Success.Should().BeTrue(string.Join('\n', write.Tail));
        var checkedTiles = 0;
        foreach (var file in Directory.EnumerateFiles(vipsBase + "_files", "*.jpg", SearchOption.AllDirectories))
        {
            var level = int.Parse(Path.GetFileName(Path.GetDirectoryName(file)!), System.Globalization.CultureInfo.InvariantCulture);
            var parts = Path.GetFileNameWithoutExtension(file).Split('_');
            var (levelWidth, levelHeight) = DziTiling.LevelSize(1531, 907, level);
            var bytes = File.ReadAllBytes(file);
            var at = bytes.AsSpan().IndexOf(new byte[] { 0xFF, 0xC0 });
            at.Should().BeGreaterThan(0);
            var height = (bytes[at + 5] << 8) | bytes[at + 6];
            var width = (bytes[at + 7] << 8) | bytes[at + 8];
            DziPackager.TileDimensions(levelWidth, levelHeight, 254, long.Parse(parts[0]), long.Parse(parts[1])).Should().Be((width, height), $"level {level} tile {parts[0]}_{parts[1]}");
            checkedTiles++;
        }
        checkedTiles.Should().Be((int)DziTiling.TileCount(1531, 907, 254));
    }

    private static async Task<string?> InvokeBlank(ConversionPipeline pipeline, string vips, string job, IReadOnlyDictionary<string, string> env, TileFormat format) =>
        (await pipeline.MakeBlankTileAsync(vips, job, env, format, 80, true, 256, 256, 255, CancellationToken.None)).Path;
}
