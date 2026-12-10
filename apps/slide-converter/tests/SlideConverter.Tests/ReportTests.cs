using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

/// <summary>CONVREPORT: the report a person may copy holds nothing that identifies a person, a slide, a server or a secret.</summary>
public class ReportTests
{
    private const string User = "mueller";

    // Lines as a hostile or careless log could hold them. None of this may reach the report.
    private static readonly string[] Poison =
    [
        "2026-12-09 12:00:01 info upload link accepted for https://demo.example.org/upload#ipu_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        "2026-12-09 12:00:02 info ticket ipu_BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB was refused",
        @"2026-12-09 12:00:03 error could not read C:\Us" + @"ers\mueller\Slides\Mueller_Hans_1950.ndpi",
        "2026-12-09 12:00:04 error could not read /srv/mueller/slides/H-2026.5105_2_A_4.svs",
        @"2026-12-09 12:00:05 info output \\fileserver\pathology\case 17\result.dzi.zip",
        "2026-12-09 12:00:06 info case 3f2a9c1e-77aa-4b21-9a55-0123456789ab opened",
        "2026-12-09 12:00:07 info sent to 198.51.100.40 and to pathology.hospital.ch",
        "2026-12-09 12:00:08 info contact hans.mueller@hospital.ch",
        "2026-12-09 12:00:09 info Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123456789",
        "2026-12-09 12:00:10 info patient Mueller Hans born 1950 was here",
        "2026-12-09 12:00:11 info the opaque value AbCdEfGhIjKlMnOpQrStUvWx12345678 appeared",
        "2026-12-09 12:00:12 info file H-2026.5105_2_A_4.ndpi converted",
        "2026-12-09 12:00:13 info password=hunter2",
        "2026-12-09 12:00:14 info upload problem code=ipu_CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC status=401",
        "2026-12-09 12:00:15 info upload started size=100 MB to 1 GB pieces=7 for Mueller",
        "not a log line at all, Mueller Hans",
    ];

    private static readonly string[] Fine =
    [
        "2026-12-09 12:00:20 info start version=0.6.0",
        "2026-12-09 12:00:21 info upload started size=100 MB to 1 GB pieces=7",
        "2026-12-09 12:00:22 info upload problem code=Http.413 status=413",
        "2026-12-09 12:00:23 info done format=NDPI tiles=JPEG levels=17 count=40800 quality=80 out=100 MB to 1 GB lowered=False bigger=False seconds=44",
        "2026-12-09 12:00:24 error failed kind=NotEnoughSpace format=MRXS size=1 to 4 GB",
        "2026-12-09 12:00:25 info upload link not accepted code=UploadLink.Refused status=401",
        "2026-12-09 12:00:26 info source kind=Jpeg jpegQuality=80 chromaReduced=False writing JPEG quality=80 tile=510",
        "2026-12-09 12:00:27 info engines installed",
    ];

    private static string[] Forbidden =>
    [
        "demo.example.org", "ipu_", "AAAAAAAA", "BBBBBBBB", "Mueller", "mueller", "Hans", @"C:\Users", "/srv/mueller/", "fileserver", "pathology", "3f2a9c1e",
        "198.51.100.40", "hospital.ch", "hunter2", "Bearer", "H-2026", ".ndpi", ".svs", "result.dzi", "AbCdEfGh", "CCCCCCCC", "not a log line",
    ];

    private static ReportInput Input(IReadOnlyList<string> log, IReadOnlyList<string>? detail = null, string? thisRow = "NDPI, 100 MB to 1 GB, status done, conversion problem None") => new(
        "0.6.0", "Microsoft Windows 10.0.26100 X64", ".NET 10.0", User,
        [new ReportPart("libvips with OpenSlide", "8.19.0", "installed"), new ReportPart("Bio-Formats (reads Olympus VSI)", "8.5.0", "not installed")],
        "the PC's own Java 21", "same", "automatic", false, 2, ["Slide Scans in the list: 1 (1 done)"], thisRow, detail ?? [], log);

    [Fact]
    public void Every_line_that_could_name_a_person_a_file_a_link_or_a_server_is_removed()
    {
        foreach (var line in Poison)
        {
            DiagnosticReport.ScrubLine(line, User).Should().Be(DiagnosticReport.LineRemoved, line);
        }
        foreach (var line in Fine)
        {
            DiagnosticReport.ScrubLine(line, User).Should().Be(line, "the plain lines of the log must stay readable");
        }
    }

    [Fact]
    public void The_report_has_the_facts_and_none_of_the_poison()
    {
        var detail = new[] { "Http.413 (413)", @"opened C:\Us" + @"ers\mueller\x.ndpi", "https://demo.example.org/upload#ipu_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "openslide: cannot read Mueller_Hans.ndpi" };
        var report = DiagnosticReport.Build(Input([.. Poison, .. Fine], detail), new DateTimeOffset(2026, 12, 9, 12, 30, 0, TimeSpan.Zero));

        report.Should().Contain("Version: 0.6.0").And.Contain("Windows 10.0.26100").And.Contain("libvips with OpenSlide 8.19.0: installed")
            .And.Contain("Bio-Formats (reads Olympus VSI) 8.5.0: not installed").And.Contain("Java used: the PC's own Java 21")
            .And.Contain("quality same; picture format automatic; output next to the original").And.Contain("Cases connected: 2")
            .And.Contain("This Slide Scan: NDPI").And.Contain("Http.413 (413)").And.Contain("upload problem code=Http.413 status=413")
            .And.Contain(DiagnosticReport.PartsFolder).And.Contain("upload started size=100 MB to 1 GB pieces=7");
        foreach (var word in Forbidden)
        {
            report.Should().NotContain(word);
        }
    }

    [Fact]
    public void The_name_of_the_person_makes_a_line_go_but_a_short_name_is_left_alone()
    {
        const string line = "2026-12-09 12:00:00 info engines installed";
        DiagnosticReport.ScrubLine(line, "engines").Should().Be(DiagnosticReport.LineRemoved, "the name of the person must not appear, whatever the line says");
        DiagnosticReport.ScrubLine(line, "ab").Should().Be(line);
        DiagnosticReport.ScrubLine("", User).Should().Be("");
    }

    [Fact]
    public void Only_a_code_and_a_status_pass_as_detail()
    {
        DiagnosticReport.ScrubDetail("Http.413 (413)", User).Should().Be("Http.413 (413)");
        DiagnosticReport.ScrubDetail("UploadLink.Refused (401)", User).Should().Be("UploadLink.Refused (401)");
        DiagnosticReport.ScrubDetail("openslide: cannot read Mueller_Hans.ndpi", User).Should().Be(DiagnosticReport.LineRemoved);
        DiagnosticReport.ScrubDetail("ipu_BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB (401)", User).Should().Be(DiagnosticReport.LineRemoved);
    }

    [Fact]
    public void A_413_is_told_in_plain_words()
    {
        var problem = UploadWords.Classify(new IPathException("Http.413", 413, false));
        problem.Kind.Should().Be(UploadError.OverServerLimit);
        problem.Title.Should().Contain("refused a piece of the file");
        problem.Action.Should().Contain("administrator").And.Contain("pieces");
        problem.Transient.Should().BeFalse();
        UploadWords.Classify(new IPathException("Http.500", 500, false)).Kind.Should().Be(UploadError.Unreachable);
    }

    [Fact]
    public void The_log_tail_gives_the_last_lines_of_the_newest_files()
    {
        using var f = new Fixture();
        var log = new AppLog(f.Paths.Logs);
        for (var i = 0; i < 10; i++)
        {
            log.Info($"line {i}");
        }
        var tail = log.Tail(4);
        tail.Should().HaveCount(4);
        tail[^1].Should().EndWith("line 9");
        tail[0].Should().EndWith("line 6");
        new AppLog(Path.Combine(f.Root, "no-such-folder")).Tail(5).Should().BeEmpty();
    }

    [Fact]
    public async Task The_real_log_lines_of_a_conversion_and_an_upload_all_pass_the_allow_list()
    {
        // If a log message of the program is changed, this test says so: the report would drop that line (safe, but useless).
        using var u = new UploadFixture();
        u.Converter.Add([u.F.Slide("a.svs", "behavior=ok blanks=3"), u.F.Slide("c.svs", "behavior=blank-fail")]);
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
        (await u.Uploads.UseLinkAsync(u.Stub.Link)).Ok.Should().BeTrue();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.Converter.Add([u.F.Slide("bad.svs", "behavior=fail")]);
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);

        var lines = new AppLog(u.F.Paths.Logs).Tail(200);
        lines.Should().Contain(l => l.Contains("upload started")).And.Contain(l => l.Contains(" done format=")).And.Contain(l => l.Contains("failed kind="))
            .And.Contain(l => l.Contains("blank tiles skipped=")).And.Contain(l => l.Contains("again without skipping blank tiles"));
        foreach (var line in lines)
        {
            DiagnosticReport.ScrubLine(line, "nobody-here").Should().Be(line.Trim(), "a log line of the program itself must be allowed: " + line);
        }
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    [Fact]
    public async Task The_host_builds_the_report_from_its_own_data_and_the_page_can_only_name_a_row()
    {
        using var u = new UploadFixture();
        var slide = u.F.Slide("Mueller_Hans_1950.svs", "behavior=fail");
        u.Converter.Add([slide]);
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
        var rowId = u.Converter.Snapshot().Single().Id;
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "9.9.9", dev: false, _ => { },
            logTail: () => [.. Poison, .. Fine]);
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();

        State().TryGetProperty("report", out _).Should().BeFalse("nothing is built until the person asks");

        // The page sends a number; any text or path it adds is ignored.
        bridge.OnMessage(JsonSerializer.Serialize(new { type = "report", id = rowId, text = "FROM-THE-PAGE", path = slide, link = u.Stub.Link }));
        var report = State().GetProperty("report");
        var text = report.GetProperty("text").GetString()!;
        report.GetProperty("seq").GetInt32().Should().Be(1);
        text.Should().Contain("Version: 9.9.9").And.Contain("This Slide Scan: SVS").And.Contain("conversion problem").And.Contain("upload problem code=Http.413 status=413");
        text.Should().NotContain("FROM-THE-PAGE").And.NotContain(slide).And.NotContain("Mueller_Hans").And.NotContain(StubIPath.Ticket).And.NotContain(u.Stub.Link);
        foreach (var word in Forbidden)
        {
            text.Should().NotContain(word);
        }

        bridge.OnMessage("""{"type":"reportClose"}""");
        State().TryGetProperty("report", out _).Should().BeFalse();
        bridge.OnMessage("""{"type":"report"}""");
        State().GetProperty("report").GetProperty("text").GetString().Should().NotContain("This Slide Scan:", "a report without a row has no row part");
    }
}
