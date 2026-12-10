using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using SlideConverter.App;
using SlideConverter.Dicom;
using SlideConverter.Testing;

namespace SlideConverter.Tests;

public class DicomTests
{
    private static string FixtureTiff => Path.Combine(AppContext.BaseDirectory, "Dicom", "pyramid-small.tif");

    private static DicomJob Job(string folder, string name = "Case 1") =>
        new(FixtureTiff, folder, "case1", name, 0.5, 0.5, 20, "0.8.1", new DateTimeOffset(2026, 12, 10, 12, 30, 0, TimeSpan.Zero));

    private static string TempFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dicomtest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private const string Spec = "behavior=ok mppx=0.5 mppy=0.5 power=20";

    /// <summary>The top-level elements of a DICOM file of this program (explicit VR little endian), and where the frames of the pixel data lie.</summary>
    private sealed class DicomFile
    {
        public Dictionary<uint, byte[]> Elements { get; } = [];
        public List<(int Start, int Length)> Frames { get; } = [];
        public byte[] OffsetTable { get; private set; } = [];
        public byte[] All { get; private set; } = [];

        public static DicomFile Read(string path)
        {
            var file = new DicomFile { All = File.ReadAllBytes(path) };
            var b = file.All;
            Encoding.ASCII.GetString(b, 128, 4).Should().Be("DICM");
            var at = 132;
            while (at < b.Length)
            {
                var tag = ((uint)BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at)) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 2));
                var vr = Encoding.ASCII.GetString(b, at + 4, 2);
                var longForm = vr is "OB" or "OV" or "OW" or "SQ" or "UN" or "UT";
                var length = longForm ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at + 8)) : BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 6));
                var head = longForm ? 12 : 8;
                if (tag == 0x7FE00010)
                {
                    length.Should().Be(0xFFFFFFFF);
                    at += head;
                    var first = true;
                    while (true)
                    {
                        var itemTag = ((uint)BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at)) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 2));
                        var itemLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at + 4));
                        if (itemTag == 0xFFFEE0DD)
                        {
                            at += 8;
                            break;
                        }
                        itemTag.Should().Be(0xFFFEE000u);
                        if (first)
                        {
                            file.OffsetTable = b.AsSpan(at + 8, itemLength).ToArray();
                            first = false;
                        }
                        else
                        {
                            file.Frames.Add((at, itemLength));
                        }
                        at += 8 + itemLength;
                    }
                    at.Should().Be(b.Length, "nothing follows the pixel data");
                    break;
                }
                file.Elements[tag] = b.AsSpan(at + head, (int)length).ToArray();
                at += head + (int)length;
            }
            return file;
        }

        public string Text(uint tag) => Encoding.UTF8.GetString(Elements[tag]).TrimEnd('\0', ' ');
        public int Us(uint tag) => BinaryPrimitives.ReadUInt16LittleEndian(Elements[tag]);
        public long Ul(uint tag) => BinaryPrimitives.ReadUInt32LittleEndian(Elements[tag]);
    }

    [Fact]
    public void Writes_one_file_for_each_zoom_level_of_the_picture()
    {
        var folder = TempFolder();
        try
        {
            var files = WholeSlideDicom.Write(Job(folder), null, CancellationToken.None);
            files.Select(Path.GetFileName).Should().Equal("case1-level00.dcm", "case1-level01.dcm", "case1-level02.dcm");
            var levels = files.Select(DicomFile.Read).ToList();
            levels.Select(l => (l.Ul(0x00480006), l.Ul(0x00480007))).Should().Equal((700L, 500L), (350L, 250L), (175L, 125L));
            levels.Select(l => l.Frames.Count).Should().Equal(6, 2, 1);
            levels.Select(l => l.Text(0x00280008)).Should().Equal("6", "2", "1");
            levels.Should().OnlyContain(l => l.Us(0x00280010) == 256 && l.Us(0x00280011) == 256 && l.Us(0x00280002) == 3 && l.Us(0x00280100) == 8);
            levels.Select(l => l.Text(0x00200013)).Should().Equal("1", "2", "3");
            levels.Select(l => l.Text(0x00080018)).Distinct().Should().HaveCount(3, "every file is its own instance");
            levels.Select(l => l.Text(0x0020000E)).Distinct().Should().HaveCount(1, "the levels are one series of one study");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_file_says_what_it_is_and_carries_no_patient_data()
    {
        var folder = TempFolder();
        try
        {
            var file = DicomFile.Read(WholeSlideDicom.Write(Job(folder, "Case 1"), null, CancellationToken.None)[0]);
            file.Text(0x00020002).Should().Be("1.2.840.10008.5.1.4.1.1.77.1.6");
            file.Text(0x00020010).Should().Be("1.2.840.10008.1.2.4.50");
            file.Text(0x00080016).Should().Be(file.Text(0x00020002));
            file.Text(0x00080060).Should().Be("SM");
            file.Text(0x00080008).Should().Be("DERIVED\\PRIMARY\\VOLUME\\NONE");
            foreach (var empty in new uint[] { 0x00100010, 0x00100020, 0x00100030, 0x00100040, 0x00080090, 0x00080050 })
            {
                file.Elements[empty].Should().BeEmpty($"tag {empty:X8} is a patient or study field");
            }
            file.Text(0x00400512).Should().Be("Case 1");
            file.Text(0x00480010).Should().Be("NO", "the slide label is not in the picture");
            file.Text(0x00280301).Should().Be("NO");
            file.Text(0x00080070).Should().Be("iPath");
            Encoding.ASCII.GetString(file.All).Should().NotContainEquivalentOf("label", "no label or overview picture is written");
            file.Text(0x00080005).Should().Be("ISO_IR 192");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Lower_levels_are_marked_resampled_and_have_the_bigger_pixel_size()
    {
        var folder = TempFolder();
        try
        {
            var levels = WholeSlideDicom.Write(Job(folder), null, CancellationToken.None).Select(DicomFile.Read).ToList();
            levels[1].Text(0x00080008).Should().Be("DERIVED\\PRIMARY\\VOLUME\\RESAMPLED");
            // The sequence is inside the shared functional groups: its numbers are found by their text.
            var spacing = levels.Select(l => Encoding.ASCII.GetString(l.Elements[0x52009229])).ToList();
            spacing[0].Should().Contain("0.0005\\0.0005");
            spacing[1].Should().Contain("0.001\\0.001");
            spacing[2].Should().Contain("0.002\\0.002");
            // 700 x 500 pixels of 0.5 micrometres: 0.35 x 0.25 millimetres, the same in every level.
            foreach (var level in levels)
            {
                BinaryPrimitives.ReadSingleLittleEndian(level.Elements[0x00480001]).Should().BeApproximately(0.35f, 1e-6f);
                BinaryPrimitives.ReadSingleLittleEndian(level.Elements[0x00480002]).Should().BeApproximately(0.25f, 1e-6f);
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Every_frame_is_a_whole_jpeg_picture_and_the_offset_table_points_at_the_frames()
    {
        var folder = TempFolder();
        try
        {
            foreach (var path in WholeSlideDicom.Write(Job(folder), null, CancellationToken.None))
            {
                var file = DicomFile.Read(path);
                file.OffsetTable.Length.Should().Be(file.Frames.Count * 4);
                var firstItem = file.Frames[0].Start;
                for (var i = 0; i < file.Frames.Count; i++)
                {
                    BinaryPrimitives.ReadUInt32LittleEndian(file.OffsetTable.AsSpan(i * 4)).Should().Be((uint)(file.Frames[i].Start - firstItem));
                    var (start, length) = file.Frames[i];
                    (length % 2).Should().Be(0);
                    var frame = file.All.AsSpan(start + 8, length);
                    frame[..2].SequenceEqual(new byte[] { 0xFF, 0xD8 }).Should().BeTrue("a JPEG picture starts with its marker");
                    var text = frame.ToArray();
                    HasMarker(text, 0xDB).Should().BeTrue("the quantisation tables are in each frame, not only in the TIFF");
                    HasMarker(text, 0xC4).Should().BeTrue("the Huffman tables as well");
                    HasMarker(text, 0xC0).Should().BeTrue("baseline JPEG");
                    (text[^1] == 0xD9 || (text[^1] == 0 && text[^2] == 0xD9)).Should().BeTrue("a JPEG picture ends with its marker (and at most one pad byte)");
                }
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static bool HasMarker(byte[] jpeg, byte marker)
    {
        for (var i = 2; i + 1 < jpeg.Length; i++)
        {
            if (jpeg[i] == 0xFF && jpeg[i + 1] == marker)
            {
                return true;
            }
            if (jpeg[i] == 0xFF && jpeg[i + 1] == 0xDA)
            {
                return false;   // the picture data starts: no table comes after it
            }
        }
        return false;
    }

    [Fact]
    public void A_level_with_more_than_four_gigabytes_gets_the_extended_offset_table()
    {
        var small = WholeSlideDicom.Layout([100, 100, 100]);
        small.Extended.Should().BeFalse();
        small.Offsets.Should().Equal(0, 108, 216);
        small.ItemsTotal.Should().Be(324);

        var frames = Enumerable.Repeat(1L << 30, 6).ToArray();
        var big = WholeSlideDicom.Layout(frames);
        big.Extended.Should().BeTrue("the offset of the last frame no longer fits 32 bits");
        big.Offsets[5].Should().Be(5 * ((1L << 30) + 8));

        WholeSlideDicom.Layout(Enumerable.Repeat(1L << 30, 4).ToArray()).Extended.Should().BeFalse("the last frame still starts below 4 GiB");
    }

    [Fact]
    public void The_extended_offset_table_is_written_with_an_empty_basic_table_and_the_frames_are_where_it_says()
    {
        var folder = TempFolder();
        try
        {
            var written = WholeSlideDicom.Write(Job(folder) with { ForceExtendedOffsetTable = true }, null, CancellationToken.None);
            var path = written[0];
            if (Environment.GetEnvironmentVariable("SLIDECONV_DICOM_KEEP") is { Length: > 0 } keep)
            {
                Directory.CreateDirectory(keep);
                foreach (var f in written)
                {
                    File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), true);
                }
            }
            var file = DicomFile.Read(path);
            file.OffsetTable.Should().BeEmpty("the basic table is empty when the extended one is used");
            var offsets = file.Elements[0x7FE00001];
            var lengths = file.Elements[0x7FE00002];
            offsets.Length.Should().Be(6 * 8);
            lengths.Length.Should().Be(6 * 8);
            var firstItem = file.Frames[0].Start;
            for (var i = 0; i < 6; i++)
            {
                BinaryPrimitives.ReadInt64LittleEndian(offsets.AsSpan(i * 8)).Should().Be(file.Frames[i].Start - firstItem);
                BinaryPrimitives.ReadInt64LittleEndian(lengths.AsSpan(i * 8)).Should().Be(file.Frames[i].Length);
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_cancelled_write_stops_and_leaves_only_what_the_caller_deletes()
    {
        var folder = TempFolder();
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var act = () => WholeSlideDicom.Write(Job(folder), null, cts.Token);
            act.Should().Throw<OperationCanceledException>();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(0.000456413, "0.000456413")]
    [InlineData(0.0005, "0.0005")]
    [InlineData(1.0, "1")]
    [InlineData(-1.0, "-1")]
    [InlineData(1.2345678901234567e-7, "0.00000012345678")]
    public void Decimal_text_fits_the_sixteen_characters_of_the_value_type(double value, string text)
    {
        var made = DicomElements.FormatDecimal(value);
        made.Length.Should().BeLessThanOrEqualTo(16);
        made.Should().Be(text);
    }

    [Fact]
    public void A_name_with_other_letters_and_odd_length_is_written_whole()
    {
        var folder = TempFolder();
        try
        {
            var file = DicomFile.Read(WholeSlideDicom.Write(Job(folder, "Schnitt Ä-1"), null, CancellationToken.None)[2]);
            file.Text(0x00400512).Should().Be("Schnitt Ä-1");
            (file.Elements[0x00400512].Length % 2).Should().Be(0);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_pixel_size_that_is_not_usable_writes_nothing()
    {
        var folder = TempFolder();
        try
        {
            var job = Job(folder) with { MicronsPerPixelX = 0 };
            var act = () => WholeSlideDicom.Write(job, null, CancellationToken.None);
            act.Should().Throw<InvalidDataException>();
            Directory.GetFiles(folder).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_picture_file_that_is_not_what_vips_writes_is_refused_without_a_crash()
    {
        var folder = TempFolder();
        try
        {
            var garbage = Path.Combine(folder, "garbage.tif");
            File.WriteAllBytes(garbage, "this is not a picture file, not even close"u8.ToArray());
            var act = () => TiffTiles.Read(garbage);
            act.Should().Throw<InvalidDataException>();

            var bigEndian = Path.Combine(folder, "be.tif");
            TestTiff.Write(bigEndian, TestTiff.Pyramid(1000, 800), bigEndian: true);
            ((Action)(() => TiffTiles.Read(bigEndian))).Should().Throw<InvalidDataException>();

            // The real file cut short: a tile that lies outside the file is found when it is read, not trusted.
            var bytes = File.ReadAllBytes(FixtureTiff);
            var cut = Path.Combine(folder, "cut.tif");
            File.WriteAllBytes(cut, bytes[..3000]);
            var levels = TiffTiles.Read(FixtureTiff);
            using var stream = new FileStream(cut, FileMode.Open, FileAccess.Read);
            var refused = 0;
            for (var i = 0; i < levels[0].Offsets.Length; i++)
            {
                try
                {
                    TiffTiles.ReadFrame(stream, levels[0], i);
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
            }
            refused.Should().BeGreaterThan(0, "the tiles that lie beyond the end of the file are refused");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_picture_file_has_complete_edge_tiles_which_the_deep_zoom_tiles_do_not()
    {
        var levels = TiffTiles.Read(FixtureTiff);
        levels.Should().HaveCount(3);
        levels[0].TilesAcross.Should().Be(3);
        levels[0].TilesDown.Should().Be(2);
        levels.Should().OnlyContain(l => l.TileWidth == 256 && l.TileHeight == 256 && l.Offsets.Length == l.TilesAcross * l.TilesDown);
    }

    [Fact]
    public void The_vips_command_writes_a_tiled_pyramid_of_level_zero_only_and_flattens_a_mirax()
    {
        var plain = ConversionPipeline.DicomTiffArguments("/in/slide.svs", "/job/pyramid.tif", 80, scannerFile: true, keepAlpha: false);
        plain[0].Should().Be("tiffsave");
        plain[1].Should().Be("/in/slide.svs[level=0,rgb]", "only the full-size picture: label and overview never come along");
        plain.Should().ContainInOrder("--compression", "jpeg");
        plain.Should().ContainInOrder("--Q", "80");
        plain.Should().ContainInOrder("--tile-width", "256", "--tile-height", "256");
        plain.Should().Contain(["--pyramid", "--bigtiff"]);
        plain.Should().ContainInOrder("--keep", "none");
        plain.Should().NotContain("--background");

        var mirax = ConversionPipeline.DicomTiffArguments("/in/slide.mrxs", "/job/pyramid.tif", 80, scannerFile: true, keepAlpha: true);
        mirax[1].Should().Be("/in/slide.mrxs[level=0]");
        mirax.Should().ContainInOrder("--background", "255");
    }

    [Fact]
    public async Task The_pipeline_makes_a_folder_of_dicom_files_and_leaves_no_partial_folder()
    {
        using var f = new Fixture();
        var output = Path.Combine(f.Slides, "slide-dicom");
        var result = await f.Pipeline().RunAsync(new ConversionRequest(f.Slide("slide.svs", Spec), output, Quality.Same, PictureFormat.Automatic, ResultKind.Dicom), Fixture.NoProgress, CancellationToken.None);

        result.Outcome.Should().Be(Outcome.Done);
        result.Pages.Should().Be(3);
        result.TileFormat.Should().Be(TileFormat.Jpeg);
        Directory.GetFiles(output, "*.dcm").Should().HaveCount(3);
        result.OutputBytes.Should().Be(Directory.GetFiles(output).Sum(p => new FileInfo(p).Length));
        Directory.GetFileSystemEntries(f.Slides).Select(Path.GetFileName).Should().BeEquivalentTo(["slide.svs", "slide-dicom"], "no partial folder and no .dzi.zip are left");
        var dataset = DicomFile.Read(Directory.GetFiles(output, "*level00.dcm").Single());
        dataset.Text(0x00400512).Should().Be("SLIDE", "no name was chosen on purpose: the neutral identifier is written, not the file name");

        var named = Path.Combine(f.Slides, "mine-dicom");
        var second = await f.Pipeline().RunAsync(new ConversionRequest(f.Slide("scanner-name.svs", Spec), named, Quality.Same, PictureFormat.Automatic, ResultKind.Dicom, "My own name"), Fixture.NoProgress, CancellationToken.None);
        second.Outcome.Should().Be(Outcome.Done);
        DicomFile.Read(Directory.GetFiles(named, "*level00.dcm").Single()).Text(0x00400512).Should().Be("My own name");
    }

    [Fact]
    public async Task A_scan_without_a_pixel_size_fails_at_once_and_a_vsi_too()
    {
        using var f = new Fixture();
        var plain = await f.Pipeline().RunAsync(new ConversionRequest(f.Slide("nosize.svs"), Path.Combine(f.Slides, "nosize-dicom"), Quality.Same, PictureFormat.Automatic, ResultKind.Dicom), Fixture.NoProgress, CancellationToken.None);
        plain.Outcome.Should().Be(Outcome.Failed);
        plain.Error.Should().Be(ErrorKind.NoPixelSize);

        var vsi = await f.Pipeline().RunAsync(new ConversionRequest(f.Slide("a.vsi", Spec), Path.Combine(f.Slides, "a-dicom"), Quality.Same, PictureFormat.Automatic, ResultKind.Dicom), Fixture.NoProgress, CancellationToken.None);
        vsi.Error.Should().Be(ErrorKind.NoPixelSize);

        Directory.GetFileSystemEntries(f.Slides).Select(Path.GetFileName).Should().BeEquivalentTo(["nosize.svs", "a.vsi", "_a_"]);
        PlainWords.For(ErrorKind.NoPixelSize).Title.Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_failed_dicom_conversion_leaves_nothing_behind()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(new ConversionRequest(f.Slide("bad.svs", "behavior=fail mppx=0.5 mppy=0.5"), Path.Combine(f.Slides, "bad-dicom"), Quality.Same, PictureFormat.Automatic, ResultKind.Dicom), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Failed);
        Directory.GetFileSystemEntries(f.Slides).Select(Path.GetFileName).Should().BeEquivalentTo(["bad.svs"]);
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty("the work folder is gone too");
    }

    [Fact]
    public async Task The_service_makes_a_dicom_row_with_no_case_while_the_setting_is_on()
    {
        using var f = new Fixture();
        var service = f.Service();
        var slide = f.Slide("one.svs", Spec);
        service.Add([slide], "host-a|case-1");
        service.Snapshot()[0].TargetKey.Should().Be("host-a|case-1");
        service.SetResult(ResultKind.Dicom);
        service.Add([f.Slide("two.svs", Spec)], "host-a|case-1");
        service.Snapshot()[1].TargetKey.Should().BeNull("a DICOM row has no case");

        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var items = service.Snapshot();
        items.Should().OnlyContain(i => i.Status == SlideStatus.Done && i.Result == ResultKind.Dicom);
        items.Should().OnlyContain(i => i.TargetKey == null, "the case that was set before the switch is let go");
        items.Select(i => Path.GetFileName(i.OutputPath)).Should().Equal("one-dicom", "two-dicom");
        Directory.Exists(items[0].OutputPath).Should().BeTrue();

        // A folder of the same name is never overwritten.
        Directory.CreateDirectory(Path.Combine(f.Slides, "three-dicom"));
        service.Add([f.Slide("three.svs", Spec)]);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        Path.GetFileName(service.Snapshot()[2].OutputPath).Should().Be("three (2)-dicom");
    }

    [Fact]
    public void The_choice_is_kept_between_runs_and_a_bad_value_goes_back_to_the_iPath_file()
    {
        using var f = new Fixture();
        var service = f.Service();
        service.Result.Should().Be(ResultKind.IPath, "the iPath file is the default");
        service.SetResult(ResultKind.Dicom);
        f.Service().Result.Should().Be(ResultKind.Dicom);

        service.SetResult((ResultKind)42);
        service.Result.Should().Be(ResultKind.Dicom, "an unknown value is ignored");
        File.WriteAllText(f.Paths.SettingsFile, """{"result": 42, "quality": 1}""");
        var loaded = Settings.Load(f.Paths.SettingsFile);
        loaded.Result.Should().Be(ResultKind.IPath);
        loaded.Quality.Should().Be(Quality.Smaller, "the rest of the file stays");
    }

    [Fact]
    public void The_page_can_switch_the_result_and_sees_it_and_a_wrong_word_changes_nothing()
    {
        using var u = new UploadFixture();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();

        State().GetProperty("result").GetString().Should().Be("ipath");
        bridge.OnMessage("""{"type":"setResult","result":"dicom"}""");
        State().GetProperty("result").GetString().Should().Be("dicom");
        bridge.OnMessage("""{"type":"setResult","result":"../../etc"}""");
        bridge.OnMessage("""{"type":"setResult","result":"42"}""");
        State().GetProperty("result").GetString().Should().Be("dicom");
        bridge.OnMessage("""{"type":"setResult","result":"IPATH"}""");
        State().GetProperty("result").GetString().Should().Be("ipath");
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    [Fact]
    public void A_folder_name_is_never_one_that_exists_and_the_ending_is_fixed()
    {
        var folder = TempFolder();
        try
        {
            NameRules.UniqueDicomFolder(folder, "s", _ => false).Should().Be(Path.Combine(folder, "s-dicom"));
            Directory.CreateDirectory(Path.Combine(folder, "s-dicom"));
            NameRules.UniqueDicomFolder(folder, "s", _ => false).Should().Be(Path.Combine(folder, "s (2)-dicom"));
            NameRules.UniqueDicomFolder(folder, "x", p => p.EndsWith("x-dicom", StringComparison.Ordinal)).Should().Be(Path.Combine(folder, "x (2)-dicom"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void An_early_stop_leftover_folder_is_deleted_at_the_next_start_but_no_other_folder_is()
    {
        var folder = TempFolder();
        try
        {
            var list = Path.Combine(folder, "partials.txt");
            var partial = Path.Combine(folder, "~slideconv-abcd1234.part.dicom");
            Directory.CreateDirectory(partial);
            File.WriteAllText(Path.Combine(partial, "x.dcm"), "x");
            var other = Path.Combine(folder, "my pictures");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "keep.txt"), "keep");
            File.WriteAllLines(list, [partial, other]);

            new PartialRegistry(list).DeleteLeftovers().Should().Be(1);
            Directory.Exists(partial).Should().BeFalse();
            File.Exists(Path.Combine(other, "keep.txt")).Should().BeTrue("a name in the list is not enough: only a folder made as a partial result is deleted");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_pixel_size_comes_back_out_of_slide_json_and_nothing_else_does()
    {
        var bytes = SlideJson.Render(0.456413, 0.455063, 20)!;
        SlideJson.TryRead(bytes, out var x, out var y, out var power).Should().BeTrue();
        (x, y, power).Should().Be((0.456413, 0.455063, 20.0));
        SlideJson.TryRead(SlideJson.Render(0.25, 0.25, null)!, out _, out _, out var none).Should().BeTrue();
        none.Should().BeNull();
        SlideJson.TryRead("""{"mppX":1,"mppY":2,"x":"y"}"""u8.ToArray(), out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    public void The_disk_estimate_for_dicom_is_by_the_pixels_and_capped_by_a_jpeg_source()
    {
        DiskEstimate.DicomBytes(46000, 32914, 177L << 20, SourceKind.Jpeg).Should().BeLessThan(DiskEstimate.DicomBytes(46000, 32914, 177L << 20, SourceKind.Lossless));
        DiskEstimate.DicomBytes(46000, 32914, 177L << 20, SourceKind.Jpeg).Should().BeGreaterThan(177L << 20, "a re-encoded picture can be a little bigger than its source");
        WholeSlideDicom.TileCount(46000, 32914).Should().Be(180L * 129L);
    }

    [Fact]
    public async Task The_name_of_the_scanner_file_is_written_only_when_the_person_changed_it()
    {
        using var f = new Fixture();
        var service = f.Service();
        service.SetResult(ResultKind.Dicom);
        service.Add([f.Slide("S23-12345 Muller.svs", Spec), f.Slide("keep.svs", Spec), f.Slide("typed.svs", Spec), f.Slide("neutral.svs", Spec)]);
        var items = service.Snapshot();
        service.SetName(items[2].Id, "my slide");
        service.UseNeutralName(items[3].Id);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);

        string Identifier(SlideItem i) => DicomFile.Read(Directory.GetFiles(service.Snapshot().Single(x => x.Id == i.Id).OutputPath!, "*level00.dcm").Single()).Text(0x00400512);
        Identifier(items[0]).Should().Be("SLIDE");
        Identifier(items[1]).Should().Be("SLIDE");
        Identifier(items[2]).Should().Be("my slide");
        Identifier(items[3]).Should().Be("slide-001");
        foreach (var item in items)
        {
            foreach (var file in Directory.GetFiles(service.Snapshot().Single(x => x.Id == item.Id).OutputPath!))
            {
                Encoding.UTF8.GetString(File.ReadAllBytes(file)).Should().NotContain("Muller").And.NotContain("S23-12345");
            }
        }
    }

    [Fact]
    public void Nothing_of_the_picture_file_but_the_tiles_gets_into_the_dicom_files()
    {
        // This picture file has a properties document in its description and a colour profile with its own description text.
        var leaky = Path.Combine(AppContext.BaseDirectory, "Dicom", "pyramid-leaky.tif");
        var bytes = File.ReadAllBytes(leaky);
        Encoding.ASCII.GetString(bytes).Should().Contain("<?xml", "the test file does carry a description");
        bytes.AsSpan().IndexOf("\0S\0E\0C\0R"u8.ToArray()).Should().BeGreaterThan(0, "and a colour profile of its own");

        var folder = TempFolder();
        try
        {
            foreach (var path in WholeSlideDicom.Write(Job(folder) with { TiffPath = leaky }, null, CancellationToken.None))
            {
                var all = File.ReadAllBytes(path);
                Encoding.ASCII.GetString(all).Should().NotContain("<?xml").And.NotContain("vips");
                all.AsSpan().IndexOf("\0S\0E\0C\0R"u8.ToArray()).Should().Be(-1, "the scanner's colour profile is never copied");
                var file = DicomFile.Read(path);
                file.Elements[0x52009229].Should().NotBeEmpty();
                file.All.AsSpan().IndexOf(WholeSlideDicom.SrgbProfile()).Should().BeGreaterThan(0, "the built-in profile is what is written");
                // The tiles hold no application or comment segment before the picture data (a place where text could hide).
                foreach (var (start, length) in file.Frames)
                {
                    var frame = file.All.AsSpan(start + 8, length);
                    var at = 2;
                    while (at + 4 <= frame.Length && frame[at] == 0xFF && frame[at + 1] != 0xDA)
                    {
                        frame[at + 1].Should().NotBeInRange((byte)0xE0, (byte)0xEF).And.NotBe((byte)0xFE);
                        at += 2 + (frame[at + 2] << 8 | frame[at + 3]);
                    }
                }
            }
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void A_hostile_picture_file_cannot_make_the_reader_wrap_around()
    {
        var levels = TiffTiles.Read(FixtureTiff);
        using var stream = new FileStream(FixtureTiff, FileMode.Open, FileAccess.Read);
        var level = levels[0];
        foreach (var offset in new[] { long.MaxValue - 10, long.MaxValue, stream.Length - 2, -5 })
        {
            var hostile = level with { Offsets = [offset], ByteCounts = [100] };
            var act = () => TiffTiles.ReadFrame(stream, hostile, 0);
            act.Should().Throw<InvalidDataException>($"offset {offset}");
        }
        var huge = level with { Offsets = [8], ByteCounts = [long.MaxValue] };
        ((Action)(() => TiffTiles.ReadFrame(stream, huge, 0))).Should().Throw<InvalidDataException>();
    }

    private static string KeyOf(StubIPath stub) => TargetKeys.Of($"127.0.0.1:{stub.Port}", stub.CaseId);

    [Fact]
    public async Task A_row_that_makes_dicom_files_takes_no_case_and_is_never_queued_for_upload()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);

        // Set before the switch: the case is let go when the conversion starts, and the row says so.
        u.Converter.Add([u.F.Slide("one.svs", Spec)], a);
        u.Converter.SetResult(ResultKind.Dicom);
        var id = u.Converter.Snapshot().Single().Id;
        u.Uploads.MoveSlide(id, KeyOf(b), confirmed: false).Should().Be(MoveResult.Refused, "a row that will make DICOM files takes no case");
        u.Converter.SetTarget(id, KeyOf(b));
        u.Converter.Snapshot().Single().TargetKey.Should().Be(a, "SetTarget changed nothing");
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
        await u.Idle();
        var done = u.Converter.Snapshot().Single();
        done.Status.Should().Be(SlideStatus.Done);
        done.TargetKey.Should().BeNull();
        done.CaseLetGo.Should().BeTrue();
        u.Uploads.Snapshot().Should().BeEmpty("nothing of it was queued");
        u.Stub.Stored.Should().BeEmpty();
        b.Stored.Should().BeEmpty();

        // A finished DICOM row cannot be given a case afterwards, by either way in.
        u.Uploads.MoveSlide(id, a, confirmed: true).Should().Be(MoveResult.Refused);
        u.Converter.SetTarget(id, a);
        u.Converter.Snapshot().Single().TargetKey.Should().BeNull();
        await u.Idle();
        u.Uploads.Snapshot().Should().BeEmpty();

        // The iPath file of the same slide still goes where it is sent.
        u.Converter.SetResult(ResultKind.IPath);
        u.Converter.Add([u.F.Slide("two.svs", Spec)], a);
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
        await u.Idle();
        u.Stub.Stored.Should().ContainSingle().Which.Name.Should().Be("two.dzi.zip");
    }

    [Fact]
    public void The_page_is_told_when_a_case_was_let_go_for_a_dicom_row()
    {
        using var u = new UploadFixture();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        u.Converter.SetResult(ResultKind.Dicom);
        u.Converter.Add([u.F.Slide("one.svs", Spec)], "host|case");
        u.Converter.Add([u.F.Slide("two.svs", Spec)]);
        var items = JsonDocument.Parse(bridge.BuildState()).RootElement.GetProperty("items");
        items[0].GetProperty("caseNote").GetString().Should().Contain("never sent");
        items[1].TryGetProperty("caseNote", out _).Should().BeFalse("a null value is left out of the state");
    }
}
