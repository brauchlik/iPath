using System.Text;

namespace SlideConverter.Tests;

/// <summary>CONV7: JPEG or WebP tiles, chosen by the person (Automatic: the same as a JPEG scanner file).</summary>
public class PictureFormatTests
{
    private static CheckResult Check(RawZip zip) => OutputCheck.Verify(new MemoryStream(zip.ToBytes()));

    private static RawZip JpegZip(Action<RawZip>? change = null)
    {
        var zip = RawZip.For(700, 500, 254, format: TileFormat.Jpeg);
        change?.Invoke(zip);
        return zip;
    }

    private static void ReplaceLastTile(RawZip z, byte[] data) => z.Items[^1] = z.Items[^1] with { Data = data };

    // ------------------------------------------------------------------ the choice

    [Theory]
    [InlineData(PictureFormat.Automatic, SourceKind.Jpeg, TileFormat.Jpeg)]
    [InlineData(PictureFormat.Automatic, SourceKind.Lossless, TileFormat.Webp)]
    [InlineData(PictureFormat.Automatic, SourceKind.Unknown, TileFormat.Webp)]
    [InlineData(PictureFormat.Jpeg, SourceKind.Jpeg, TileFormat.Jpeg)]
    [InlineData(PictureFormat.Jpeg, SourceKind.Lossless, TileFormat.Jpeg)]
    [InlineData(PictureFormat.Jpeg, SourceKind.Unknown, TileFormat.Jpeg)]
    [InlineData(PictureFormat.Webp, SourceKind.Jpeg, TileFormat.Webp)]
    [InlineData(PictureFormat.Webp, SourceKind.Lossless, TileFormat.Webp)]
    [InlineData(PictureFormat.Webp, SourceKind.Unknown, TileFormat.Webp)]
    public void Automatic_keeps_JPEG_for_a_JPEG_source_and_the_person_can_choose_either(PictureFormat choice, SourceKind kind, TileFormat expected) =>
        TileFormats.Resolve(choice, new SourceInfo(kind, kind == SourceKind.Jpeg ? 80 : null)).Should().Be(expected);

    [Theory]
    [InlineData(80, Quality.Same, 80)]
    [InlineData(80, Quality.Smaller, 70)]
    [InlineData(98, Quality.Same, 95)]      // never above 95
    [InlineData(55, Quality.Smaller, 50)]
    [InlineData(30, Quality.Smaller, 30)]   // a source below the floor stays at its own number
    public void JPEG_tiles_are_written_at_the_quality_of_a_JPEG_source_and_never_above_it(int sourceQuality, Quality choice, int expected) =>
        TileQuality.Choose(TileFormat.Jpeg, choice, new SourceInfo(SourceKind.Jpeg, sourceQuality, false)).Should().Be(expected);

    [Fact]
    public void JPEG_tiles_from_a_lossless_or_unknown_source_get_a_fixed_careful_quality_and_WebP_follows_the_old_rules()
    {
        TileQuality.Choose(TileFormat.Jpeg, Quality.Same, SourceInfo.Lossless).Should().Be(85);
        TileQuality.Choose(TileFormat.Jpeg, Quality.Smaller, SourceInfo.Lossless).Should().Be(75);
        TileQuality.Choose(TileFormat.Jpeg, Quality.Same, SourceInfo.Unknown).Should().Be(75);
        TileQuality.Choose(TileFormat.Jpeg, Quality.Smaller, SourceInfo.Unknown).Should().Be(70);
        TileQuality.Choose(TileFormat.Webp, Quality.Same, new SourceInfo(SourceKind.Jpeg, 80, false)).Should().Be(80);
    }

    [Fact]
    public void The_colour_of_JPEG_tiles_is_always_reduced_to_half_resolution_whatever_the_source_had()
    {
        TileQuality.ReducedColour(new SourceInfo(SourceKind.Jpeg, 80, false)).Should().BeTrue("a source with full colour gets reduced colour too: smaller files, accepted by the maintainer");
        TileQuality.ReducedColour(new SourceInfo(SourceKind.Jpeg, 80, true)).Should().BeTrue();
        TileQuality.ReducedColour(new SourceInfo(SourceKind.Jpeg, 80, null)).Should().BeTrue();
        TileQuality.ReducedColour(SourceInfo.Lossless).Should().BeTrue();
        TileQuality.ReducedColour(SourceInfo.Unknown).Should().BeTrue();
    }

    [Fact]
    public void The_arguments_name_the_JPEG_options_and_the_sampling_and_WebP_stays_as_it_was()
    {
        ConversionPipeline.VipsWriteArguments("in.ndpi", "out/slide", TileFormat.Jpeg, 80, 254, scannerFile: true, reducedColour: false)
            .Should().ContainInOrder("--suffix", ".jpg[Q=80,keep=none,optimize-coding,interlace=false,subsample-mode=off]", "--keep", "none");   // the argument can still ask for full colour; the converter never does
        ConversionPipeline.VipsWriteArguments("in.ndpi", "out/slide", TileFormat.Jpeg, 80, 254, scannerFile: true, reducedColour: true)
            .Should().Contain(".jpg[Q=80,keep=none,optimize-coding,interlace=false,subsample-mode=on]");
        ConversionPipeline.VipsWriteArguments("in.ndpi", "out/slide", TileFormat.Webp, 80, 254, scannerFile: true).Should().Contain(".webp[Q=80,keep=none]");
    }

    [Fact]
    public void The_preference_is_kept_between_runs_and_an_old_file_or_a_wrong_value_means_Automatic()
    {
        using var f = new Fixture();
        var first = f.Service();
        first.PictureFormat.Should().Be(PictureFormat.Automatic);
        first.SetPictureFormat(PictureFormat.Webp);
        f.Service().PictureFormat.Should().Be(PictureFormat.Webp);
        File.WriteAllText(f.Paths.SettingsFile, "{\"quality\":0,\"outputFolder\":\"/x\"}");
        var old = Settings.Load(f.Paths.SettingsFile);
        (old.PictureFormat, old.OutputFolder).Should().Be((PictureFormat.Automatic, "/x"));
        File.WriteAllText(f.Paths.SettingsFile, "{\"quality\":0,\"pictureFormat\":42,\"outputFolder\":\"/x\"}");
        Settings.Load(f.Paths.SettingsFile).PictureFormat.Should().Be(PictureFormat.Automatic);
    }

    // ------------------------------------------------------------------ the check, JPEG tiles

    [Theory]
    [InlineData(700, 500, 254)]
    [InlineData(3000, 2000, 510)]
    public void A_complete_pyramid_of_plain_baseline_JPEG_tiles_passes(long w, long h, int tile)
    {
        var result = Check(RawZip.For(w, h, tile, format: TileFormat.Jpeg));
        result.Ok.Should().BeTrue(result.Detail);
    }

    [Fact]
    public void JPEG_tiles_with_full_colour_are_refused_the_converter_always_writes_reduced_colour()
    {
        var full = JpegZip(z => { for (var i = 1; i < z.Items.Count; i++) { z.Items[i] = z.Items[i] with { Data = RawZip.Jpeg(256, reduced: false) }; } });
        Check(full).Problem.Should().Be(CheckProblem.TileBad);
    }

    [Fact]
    public void Every_kind_of_extra_segment_or_appended_byte_in_a_JPEG_tile_is_refused()
    {
        var secret = Encoding.ASCII.GetBytes("Barcode 4711-SECRET");
        byte[] Segment(byte marker, byte[] body) => [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)((body.Length + 2) & 0xFF), .. body];
        var attacks = new Dictionary<string, byte[]>
        {
            ["EXIF (APP1)"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xE1, [.. "Exif\0\0"u8.ToArray(), .. secret])),
            ["XMP (APP1)"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8.ToArray(), .. secret])),
            ["colour profile (APP2)"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xE2, [.. "ICC_PROFILE\0"u8.ToArray(), .. secret])),
            ["Adobe (APP14)"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xEE, [.. "Adobe"u8.ToArray(), .. secret])),
            ["comment"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xFE, secret)),
            ["JFIF with a thumbnail"] = RawZip.Jpeg(thumbnailJfif: Segment(0xE0, [.. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 2, 2, 1, 2, 3, 4, 5, 6])),
            ["JFIF with text"] = RawZip.Jpeg(thumbnailJfif: Segment(0xE0, [.. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 0, 0, .. secret])),
            ["JFIF with other version, units or density"] = RawZip.Jpeg(thumbnailJfif: Segment(0xE0, [.. "JFIF\0"u8.ToArray(), 2, 0, 1, 0x41, 0x42, 0x43, 0x44, 0, 0])),
            ["restart interval"] = RawZip.Jpeg(segmentAfterSoi: Segment(0xDD, [0, 4])),
            ["progressive frame"] = RawZip.Jpeg(progressive: true),
            ["bytes after the end"] = RawZip.Jpeg(afterEoi: secret),
            ["second picture"] = RawZip.Jpeg(secondScan: true),
            ["a marker in the data"] = RawZip.Jpeg(markerInData: [0xFF, 0xFE, 0x00, 0x04, 0x41, 0x42]),
            ["too big for a tile"] = RawZip.Jpeg(side: 900),
            ["restart mark without a restart interval"] = RawZip.Jpeg(entropy: [0x12, 0xFF, 0xD0, 0x34]),
            ["picture data longer than the picture can be"] = RawZip.Jpeg(entropy: new byte[260_000]),
            ["a tile that is not a JPEG"] = Encoding.ASCII.GetBytes("not a jpeg at all but long enough to look like a tile, with Barcode 4711-SECRET inside it, more than a hundred bytes"),
        };
        foreach (var (name, data) in attacks)
        {
            Check(JpegZip(z => ReplaceLastTile(z, data))).Problem.Should().Be(CheckProblem.TileBad, name);
        }
    }

    [Fact]
    public void A_JFIF_header_with_the_encoders_default_values_passes_and_all_four_Huffman_tables_in_one_segment_pass_too()
    {
        byte[] jfif = [0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8.ToArray(), 1, 1, 0, 0, 1, 0, 1, 0, 0];
        Check(JpegZip(z => ReplaceLastTile(z, RawZip.Jpeg(thumbnailJfif: jfif)))).Ok.Should().BeTrue();
        var merged = RawZip.Jpeg(edit: segments =>
        {
            segments.RemoveAll(x => x[1] == 0xC4);
            segments.Add(RawZip.Seg(0xC4, [.. RawZip.DhtBody(0, 0), .. RawZip.DhtBody(1, 0), .. RawZip.DhtBody(0, 1), .. RawZip.DhtBody(1, 1)]));
        });
        Check(JpegZip(z => ReplaceLastTile(z, merged))).Ok.Should().BeTrue();
    }

    [Fact]
    public void Quantisation_tables_that_carry_more_than_a_table_are_refused()
    {
        var text = Encoding.ASCII.GetBytes("Barcode 4711-SECRET");
        var attacks = new Dictionary<string, byte[]>
        {
            ["a thousand table definitions in three segments"] = RawZip.Jpeg(edit: s => { for (var n = 0; n < 3; n++) { s.Insert(0, RawZip.Seg(0xDB, [.. Enumerable.Range(0, 1000).SelectMany(_ => (byte[])[3, .. Enumerable.Repeat((byte)7, 64)])])); } }),
            ["an unused table (id 3)"] = RawZip.Jpeg(edit: s => s.Insert(0, RawZip.Dqt(3))),
            ["the same id twice"] = RawZip.Jpeg(edit: s => s.Insert(0, RawZip.Dqt(0))),
            ["a 16-bit table in a baseline frame"] = RawZip.Jpeg(edit: s => s.Insert(0, RawZip.Seg(0xDB, [0x12, .. Enumerable.Repeat((byte)5, 128)]))),
            ["text after the table values"] = RawZip.Jpeg(edit: s => s[0] = RawZip.Seg(0xDB, [0, .. Enumerable.Repeat((byte)8, 64), .. text])),
            ["a zero in a table"] = RawZip.Jpeg(edit: s => s[0] = RawZip.Seg(0xDB, [0, 0, .. Enumerable.Repeat((byte)8, 63)])),
            ["a table the frame does not use"] = RawZip.Jpeg(components: 1, edit: s => s.Insert(0, RawZip.Dqt(1))),
        };
        foreach (var (name, data) in attacks)
        {
            Check(JpegZip(z => ReplaceLastTile(z, data))).Problem.Should().Be(CheckProblem.TileBad, name);
        }
    }

    [Fact]
    public void Huffman_tables_that_are_not_exactly_the_tables_the_scan_uses_are_refused()
    {
        var text = Encoding.ASCII.GetBytes("Barcode 4711-SECRET Barcode 4711-SECRET Barcode 4711-SECRET");
        var attacks = new Dictionary<string, byte[]>
        {
            ["raw text in a Huffman segment"] = RawZip.Jpeg(edit: s => s.Add(RawZip.Seg(0xC4, text))),
            ["the four tables plus segments of text"] = RawZip.Jpeg(edit: s => { for (var n = 0; n < 3; n++) { s.Add(RawZip.Seg(0xC4, [.. text, .. text, .. text])); } }),
            ["a table defined twice (a valid redefinition)"] = RawZip.Jpeg(edit: s => s.Add(RawZip.Dht(1, 1))),
            ["a class above 1"] = RawZip.Jpeg(edit: s => s.Add(RawZip.Dht(2, 0))),
            ["an id above 1"] = RawZip.Jpeg(edit: s => s.Add(RawZip.Dht(0, 2))),
            ["a table missing"] = RawZip.Jpeg(edit: s => s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x11)),
            ["more codes than a prefix code can have"] = RawZip.Jpeg(edit: s => { s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x10); s.Add(RawZip.Dht(1, 0, [3], [0, 1, 2])); }),
            ["a repeated symbol"] = RawZip.Jpeg(edit: s => { s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x10); s.Add(RawZip.Dht(1, 0, [0, 3], [1, 1, 2])); }),
            ["a DC symbol above 11"] = RawZip.Jpeg(edit: s => { s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x00); s.Add(RawZip.Dht(0, 0, [0, 2], [0, 65])); }),
            ["an AC symbol with a size above 10"] = RawZip.Jpeg(edit: s => { s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x10); s.Add(RawZip.Dht(1, 0, [0, 3], [0, 1, 0x2B])); }),
            ["a segment longer than its tables"] = RawZip.Jpeg(edit: s => { s.RemoveAll(x => x[1] == 0xC4 && x[4] == 0x10); s.Add(RawZip.Seg(0xC4, [.. RawZip.DhtBody(1, 0), 1, 2, 3, 4])); }),
        };
        foreach (var (name, data) in attacks)
        {
            Check(JpegZip(z => ReplaceLastTile(z, data))).Problem.Should().Be(CheckProblem.TileBad, name);
        }
    }

    [Fact]
    public void A_frame_or_scan_header_that_is_not_the_one_the_encoder_writes_is_refused()
    {
        byte[] Frame(Action<byte[]> change)
        {
            var body = new byte[] { 0x08, 0x01, 0x00, 0x01, 0x00, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01 };
            change(body);
            return RawZip.Seg(0xC0, body);
        }
        var attacks = new Dictionary<string, byte[]>
        {
            ["a component id that hides a byte"] = RawZip.Jpeg(edit: s => s[s.FindIndex(x => x[1] == 0xC0)] = Frame(b => b[6] = 0x41)),
            ["another quantisation table number (15)"] = RawZip.Jpeg(edit: s => s[s.FindIndex(x => x[1] == 0xC0)] = Frame(b => b[14] = 0x0F)),
            ["luma sampling 2x1"] = RawZip.Jpeg(edit: s => s[s.FindIndex(x => x[1] == 0xC0)] = Frame(b => b[7] = 0x21)),
            ["12-bit precision"] = RawZip.Jpeg(edit: s => s[s.FindIndex(x => x[1] == 0xC0)] = Frame(b => b[0] = 12)),
            ["a scan with other selectors"] = RawZip.Jpeg(edit: s => s.Add(RawZip.Seg(0xDA, 0x03, 0x01, 0x55, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00))),
        };
        foreach (var (name, data) in attacks)
        {
            Check(JpegZip(z => ReplaceLastTile(z, data))).Problem.Should().Be(CheckProblem.TileBad, name);
        }
    }

    [Fact]
    public void A_WebP_tile_with_more_picture_data_than_the_picture_can_hold_or_a_wrong_size_is_refused()
    {
        var big = RawZip.Webp(payload: 260_000);
        big[26] = 0x00; big[27] = 0x01; big[28] = 0x00; big[29] = 0x01;      // 256 x 256
        Check(RawZip.For(700, 500, 254)).Ok.Should().BeTrue();
        var zip = RawZip.For(700, 500, 254);
        zip.Items[^1] = zip.Items[^1] with { Data = big };
        Check(zip).Problem.Should().Be(CheckProblem.TileBad, "260 KB of data for a 256 x 256 picture");
        var wrongSize = RawZip.Webp();
        wrongSize[26] = 0xFF; wrongSize[27] = 0x3F;                            // a width of 16383
        var zip2 = RawZip.For(700, 500, 254);
        zip2.Items[^1] = zip2.Items[^1] with { Data = wrongSize };
        Check(zip2).Problem.Should().Be(CheckProblem.TileBad);
    }

    [Fact]
    public void A_zip_that_mixes_formats_or_whose_tiles_disagree_with_the_descriptor_is_refused()
    {
        Check(JpegZip(z => z.Items[^1] = z.Items[^1] with { Name = "slide_files/10/0_0.webp", Data = RawZip.Webp() })).Ok.Should().BeFalse();
        var webp = RawZip.For(700, 500, 254);
        webp.Items[^1] = webp.Items[^1] with { Name = webp.Items[^1].Name.Replace(".webp", ".jpg"), Data = RawZip.Jpeg() };
        Check(webp).Problem.Should().Be(CheckProblem.TileBad);
        // The descriptor says jpg: only its own text, byte for byte (a webp descriptor over jpg tiles is refused).
        Check(RawZip.For(700, 500, 254, OutputCheck.DescriptorXml(700, 500, 254, TileFormat.Webp), TileFormat.Jpeg)).Problem.Should().Be(CheckProblem.TileBad);
    }

    // ------------------------------------------------------------------ the pipeline with the fake engine

    private static ConversionRequest Request(Fixture f, string source, PictureFormat format) => new(source, Path.Combine(f.Root, "out", "r.dzi.zip"), Quality.Same, format);

    [Fact]
    public async Task A_JPEG_scanner_file_gets_JPEG_tiles_at_its_own_quality_with_reduced_colour_and_the_zip_passes_the_check()
    {
        using var f = new Fixture();
        foreach (var (name, reduced) in new[] { ("a.ndpi", false), ("b.svs", true) })
        {
            var source = Path.Combine(f.Slides, name);
            File.WriteAllBytes(source, SourceQualityTests.Tiff(7, SourceQualityTests.Jpeg(80, reduced ? 2 : 1, reduced ? 2 : 1)));
            var request = Request(f, source, PictureFormat.Automatic) with { OutputPath = Path.Combine(f.Root, "out", name + ".dzi.zip") };
            var result = await f.Pipeline().RunAsync(request, Fixture.NoProgress, CancellationToken.None);
            result.Outcome.Should().Be(Outcome.Done, result.Detail);
            result.TileFormat.Should().Be(TileFormat.Jpeg);
            result.Quality.Should().Be(80);
            var check = OutputCheck.Verify(request.OutputPath);   // reduced colour for a source with full colour as well
            check.Ok.Should().BeTrue(check.Detail);
            using var zip = System.IO.Compression.ZipFile.OpenRead(request.OutputPath);
            zip.Entries.Count(e => e.FullName.EndsWith(".jpg", StringComparison.Ordinal)).Should().BeGreaterThan(3);
            zip.Entries.Should().NotContain(e => e.FullName.EndsWith(".webp", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(PictureFormat.Automatic, "webp")]   // the fake source is "unknown": not JPEG, so WebP
    [InlineData(PictureFormat.Webp, "webp")]
    [InlineData(PictureFormat.Jpeg, "jpg")]
    public async Task The_person_can_choose_and_a_file_that_is_not_JPEG_gets_WebP_unless_JPEG_is_chosen(PictureFormat choice, string extension)
    {
        using var f = new Fixture();
        var request = Request(f, f.Slide("c.svs"), choice);
        var result = await f.Pipeline().RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        using var zip = System.IO.Compression.ZipFile.OpenRead(request.OutputPath);
        zip.Entries.Where(e => e.FullName != "slide.dzi").Should().OnlyContain(e => e.FullName.EndsWith("." + extension, StringComparison.Ordinal));
        OutputCheck.Verify(request.OutputPath).Ok.Should().BeTrue();
        var bytes = File.ReadAllBytes(request.OutputPath);
        bytes.AsSpan().IndexOf("SECRET"u8).Should().Be(-1);
    }

    [Fact]
    public async Task JPEG_tiles_with_a_metadata_segment_fail_the_check_in_the_pipeline_too()
    {
        using var f = new Fixture();
        var request = Request(f, f.Slide("d.svs", "behavior=exif-tile"), PictureFormat.Jpeg);
        var result = await f.Pipeline().RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.CheckFailed);
        File.Exists(request.OutputPath).Should().BeFalse();
    }

    [Fact]
    public async Task The_never_bigger_guard_works_for_JPEG_tiles_too()
    {
        using var f = new Fixture();
        var tiles = DziTiling.TileCount(700, 500, 254);
        // Fake JPEG tiles are 129 + quality * 1000 bytes; the fake source is unknown, so the first try is 75: bigger than the source, 65 is not.
        var size = tiles * (129 + 70_000);
        var source = Path.Combine(f.Slides, "g.svs");
        File.WriteAllText(source, "behavior=ok qunit=1000\n");
        using (var stream = new FileStream(source, FileMode.Append))
        {
            stream.Write(new byte[size - new FileInfo(source).Length]);
        }
        var result = await f.Pipeline().RunAsync(Request(f, source, PictureFormat.Jpeg), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        (result.Lowered, result.Quality, result.TileFormat).Should().Be((true, 65, TileFormat.Jpeg));
    }

    // ------------------------------------------------------------------ the alpha channel of a VSI intermediate

    [Theory]
    [InlineData("bands=4", true)]
    [InlineData("bands=2", true)]
    [InlineData("bands=3", false)]
    public async Task A_VSI_picture_with_an_alpha_channel_is_flattened_before_the_tiles_and_one_without_is_left_alone(string spec, bool flattened)
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var request = Request(f, f.Slide("v.vsi", "behavior=ok " + spec), PictureFormat.Webp);
        var result = await pipeline.RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        recorder.Specs.Any(s => s.Arguments[0] == "flatten").Should().Be(flattened);
        var dz = recorder.Specs.Single(s => s.Arguments[0] == "dzsave").Arguments;
        dz[1].Should().EndWith(flattened ? "flat.tif" : "intermediate.ome.tif");
        ConversionPipeline.FlattenArguments("a.tif", "b.tif", 256).Should().Contain("--background");
    }

    [Fact]
    public async Task A_16_bit_picture_is_flattened_onto_the_white_of_its_depth_and_the_room_for_the_copy_is_checked_first()
    {
        using var f = new Fixture();
        var recorder = new RecordingRunner(new ProcessRunner());
        var pipeline = new ConversionPipeline(f.Engines, recorder, f.Paths, f.Log, new PipelineOptions { FreeSpace = _ => long.MaxValue });
        var result = await pipeline.RunAsync(Request(f, f.Slide("w.vsi", "behavior=ok bands=4 format=ushort"), PictureFormat.Webp), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        recorder.Specs.Single(s => s.Arguments[0] == "flatten").Arguments.Should().ContainInOrder("--background", "65535");
        ConversionPipeline.FlattenArguments("a.tif", "b.tif", 256).Should().ContainInOrder("--background", "255");

        var calls = 0;
        var tight = f.Pipeline(new PipelineOptions { FreeSpace = _ => Interlocked.Increment(ref calls) == 1 ? long.MaxValue : 5 });
        var request = Request(f, f.Slide("x.vsi", "behavior=ok bands=4"), PictureFormat.Webp) with { OutputPath = Path.Combine(f.Root, "out", "x.dzi.zip") };
        (await tight.RunAsync(request, Fixture.NoProgress, CancellationToken.None)).Error.Should().Be(ErrorKind.NotEnoughSpace);
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    private sealed class RecordingRunner(IProcessRunner inner) : IProcessRunner
    {
        public List<ProcessSpec> Specs { get; } = [];

        public Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
        {
            Specs.Add(spec);
            return inner.RunAsync(spec, onLine, cancel);
        }
    }

    /// <summary>Real vips (opt-in): a tiled picture WITH an alpha channel, like a Bio-Formats intermediate could be, is flattened and then passes; without that step WebP tiles carry an alpha chunk and fail the check.</summary>
    [Fact]
    public async Task A_picture_with_an_alpha_channel_passes_only_after_it_is_flattened_with_real_vips()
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
        var rgba = Path.Combine(f.Root, "rgba.tif");
        await Run("black", Path.Combine(f.Root, "b.v"), "1500", "1100", "--bands", "4");
        await Run("tiffsave", Path.Combine(f.Root, "b.v"), rgba, "--tile", "--tile-width", "256", "--tile-height", "256", "--bigtiff", "--compression", "deflate");

        // Without flattening: WebP tiles with an alpha chunk.
        var raw = Path.Combine(f.Root, "raw");
        await Run([.. ConversionPipeline.VipsWriteArguments(rgba, raw, TileFormat.Webp, 75, 254, scannerFile: false)]);
        var rawZip = Path.Combine(f.Root, "raw.dzi.zip");
        DziPackager.Pack(raw, rawZip, CancellationToken.None);
        OutputCheck.Verify(rawZip).Ok.Should().BeFalse("an alpha chunk is not a plain lossy WebP");

        // With the flatten step of the pipeline: passes, for both tile formats.
        var flat = Path.Combine(f.Root, "flat.tif");
        await Run([.. ConversionPipeline.FlattenArguments(rgba, flat, 256)]);
        foreach (var format in new[] { TileFormat.Webp, TileFormat.Jpeg })
        {
            var target = Path.Combine(f.Root, "ok-" + format);
            await Run([.. ConversionPipeline.VipsWriteArguments(flat, target, format, 75, 254, scannerFile: false)]);
            var zip = Path.Combine(f.Root, $"ok-{format}.dzi.zip");
            DziPackager.Pack(target, zip, CancellationToken.None);
            var result = OutputCheck.Verify(zip);
            result.Ok.Should().BeTrue($"{format}: {result.Detail}");
        }
    }
}
