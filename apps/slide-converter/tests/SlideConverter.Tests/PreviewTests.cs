using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

public class PreviewTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

    /// <summary>A stand-in for vips: answers the header question and makes the two files the way the real commands do.</summary>
    private class FakeVips(string associated = "label, macro, thumbnail", bool failLoad = false, int smallBytes = 4, string side = "1191", bool timeOut = false) : IProcessRunner
    {
        public List<string> Commands { get; } = [];
        public List<string> JobFolders { get; } = [];

        /// <summary>Called first for every command: a test can hold the command back until it is cancelled.</summary>
        protected virtual Task<RunResult?> BeforeAsync(ProcessSpec spec, CancellationToken cancel) => Task.FromResult<RunResult?>(null);

        public async Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
        {
            lock (Commands)
            {
                Commands.Add(spec.Arguments[0] == "-f" ? "-f " + spec.Arguments[1] : spec.Arguments[0]);
                if (spec.WorkingDirectory is { } job && !JobFolders.Contains(job))
                {
                    JobFolders.Add(job);
                }
            }
            if (await BeforeAsync(spec, cancel).ConfigureAwait(false) is { } early)
            {
                return early;
            }
            switch (spec.Arguments[0])
            {
                case "-f":
                    onLine?.Invoke(spec.Arguments[1] == "slide-associated-images" ? associated : side);
                    break;
                case "openslideload":
                    if (timeOut)
                    {
                        return new RunResult(-1, false, true, []);
                    }
                    if (failLoad)
                    {
                        return new RunResult(1, false, false, []);
                    }
                    File.WriteAllBytes(spec.Arguments[2], [1, 2, 3]);
                    break;
                case "thumbnail":
                    File.WriteAllBytes(spec.Arguments[2][..spec.Arguments[2].IndexOf('[')], [.. Jpeg, .. new byte[Math.Max(0, smallBytes - Jpeg.Length)]]);
                    break;
            }
            return new RunResult(0, false, false, []);
        }
    }

    /// <summary>Holds the first command of every kind named until it is cancelled (a vips process that takes long).</summary>
    private sealed class SlowVips(string holdOn = "-f slide-associated-images") : FakeVips
    {
        public int Started;
        protected override async Task<RunResult?> BeforeAsync(ProcessSpec spec, CancellationToken cancel)
        {
            var name = spec.Arguments[0] == "-f" ? "-f " + spec.Arguments[1] : spec.Arguments[0];
            if (name != holdOn)
            {
                return null;
            }
            Interlocked.Increment(ref Started);
            try
            {
                await Task.Delay(Timeout.Infinite, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            return new RunResult(-1, true, false, []);
        }
    }

    private static MacroThumbnails Make(Fixture f, IProcessRunner runner) => new(() => new EngineSet("vips", "vipsheader", null, null), runner, f.Paths, f.Log);

    [Fact]
    public async Task A_slide_with_a_macro_gives_a_small_data_picture_and_leaves_nothing_on_disk()
    {
        using var f = new Fixture();
        var vips = new FakeVips();
        var url = await Make(f, vips).MakeAsync(f.Slide("a.ndpi"));

        url.Should().Be("data:image/jpeg;base64," + Convert.ToBase64String(Jpeg));
        vips.Commands.Should().Equal("-f slide-associated-images", "-f width", "-f height", "openslideload", "thumbnail");
        Directory.Exists(vips.JobFolders.Single()).Should().BeFalse("the work folder with the macro picture is deleted at once");
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
        foreach (var logFile in Directory.GetFiles(f.Paths.Logs))
        {
            File.ReadAllText(logFile).Should().NotContain("macro", "nothing about the picture is logged");
        }
    }

    [Fact]
    public async Task No_macro_a_vsi_a_bracket_a_failure_or_a_big_answer_give_no_preview_and_never_throw()
    {
        using var f = new Fixture();
        (await Make(f, new FakeVips(associated: "label, thumbnail")).MakeAsync(f.Slide("a.svs"))).Should().BeNull();
        var vips = new FakeVips();
        (await Make(f, vips).MakeAsync(f.Slide("b.vsi"))).Should().BeNull();
        (await Make(f, vips).MakeAsync(f.Slide("c[1].svs"))).Should().BeNull();
        vips.Commands.Should().BeEmpty("a VSI and a name with brackets are not even asked");
        (await Make(f, new FakeVips(failLoad: true)).MakeAsync(f.Slide("d.svs"))).Should().BeNull();
        var timedOut = new FakeVips(timeOut: true);
        (await Make(f, timedOut).MakeAsync(f.Slide("t.svs"))).Should().BeNull("a vips that takes too long gives no picture");
        Directory.Exists(timedOut.JobFolders.Single()).Should().BeFalse();
        (await Make(f, new FakeVips(smallBytes: 50_000)).MakeAsync(f.Slide("e.svs"))).Should().BeNull("a picture above 40 KB is not taken");
        (await Make(f, new FakeVips()).MakeAsync(Path.Combine(f.Slides, "missing.svs"))).Should().BeNull();
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    [Theory]
    [InlineData("60000")]
    [InlineData("8001")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    public async Task A_macro_that_is_too_big_or_has_no_size_is_never_decoded(string side)
    {
        using var f = new Fixture();
        var vips = new FakeVips(side: side);
        (await Make(f, vips).MakeAsync(f.Slide("a.ndpi"))).Should().BeNull();
        vips.Commands.Should().NotContain("openslideload", "only the header was read");
        (await Make(f, new FakeVips(side: "8000")).MakeAsync(f.Slide("b.ndpi"))).Should().NotBeNull("8000 a side is the limit that is still taken");
    }

    [Fact]
    public async Task A_path_that_is_not_absolute_is_refused()
    {
        using var f = new Fixture();
        var vips = new FakeVips();
        (await Make(f, vips).MakeAsync("a.ndpi")).Should().BeNull();
        vips.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancelling_ends_the_work_and_deletes_the_work_folder()
    {
        using var f = new Fixture();
        var vips = new SlowVips(holdOn: "openslideload");
        using var cts = new CancellationTokenSource();
        var task = Make(f, vips).MakeAsync(f.Slide("a.ndpi"), cts.Token);
        for (var i = 0; i < 100 && vips.Started == 0; i++) { await Task.Delay(20); }
        cts.Cancel();
        (await task).Should().BeNull();
        vips.Commands.Should().NotContain("thumbnail");
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    [Fact]
    public async Task Switching_off_while_pictures_are_queued_stops_the_work_and_switching_on_again_queues_each_row_once()
    {
        using var f = new Fixture();
        var vips = new SlowVips();           // the first header question hangs until it is cancelled
        var service = new ConverterService(f.Pipeline(), f.Paths, f.Log, Make(f, vips));
        service.Add([f.Slide("a.ndpi"), f.Slide("b.ndpi"), f.Slide("c.ndpi")]);
        service.SetShowPreview(true);
        for (var i = 0; i < 100 && vips.Started == 0; i++) { await Task.Delay(20); }
        vips.Started.Should().Be(1);

        service.SetShowPreview(false);       // cancels the running command and the rest of the queue
        await Task.Delay(300);
        int Headers() { lock (vips.Commands) { return vips.Commands.Count(c => c == "-f slide-associated-images"); } }
        Headers().Should().Be(1, "no further vips command after the setting went off");
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
        service.Snapshot().Should().OnlyContain(i => i.Thumbnail == null);

        var calm = new FakeVips();           // a new service for the second half: a vips that answers at once
        var again = new ConverterService(f.Pipeline(), f.Paths, f.Log, Make(f, calm));
        again.Add([f.Slide("d.ndpi"), f.Slide("e.ndpi")]);
        again.SetShowPreview(true);
        again.SetShowPreview(false);
        again.SetShowPreview(true);
        for (var i = 0; i < 200 && again.Snapshot().Any(s => s.Thumbnail is null); i++) { await Task.Delay(25); }
        await Task.Delay(200);
        lock (calm.Commands) { calm.Commands.Count(c => c == "openslideload").Should().BeLessThanOrEqualTo(4, "no row is queued twice at the same time"); }
        again.Snapshot().Should().OnlyContain(i => i.Thumbnail != null);
    }

    [Fact]
    public async Task Removing_a_row_while_its_picture_is_made_cancels_that_work()
    {
        using var f = new Fixture();
        var vips = new SlowVips(holdOn: "openslideload");
        var service = new ConverterService(f.Pipeline(), f.Paths, f.Log, Make(f, vips));
        service.Add([f.Slide("a.ndpi")]);
        service.SetShowPreview(true);
        for (var i = 0; i < 100 && vips.Started == 0; i++) { await Task.Delay(20); }
        vips.Started.Should().Be(1);

        service.Remove(service.Snapshot().Single().Id);
        for (var i = 0; i < 100 && Directory.GetDirectories(f.Paths.Work).Length > 0; i++) { await Task.Delay(20); }
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty("the work folder went with the cancelled work");
        lock (vips.Commands) { vips.Commands.Should().NotContain("thumbnail"); }
    }

    [Fact]
    public async Task Real_vips_reads_the_macro_size_and_makes_the_picture_when_an_NDPI_or_SVS_is_given()
    {
        var vips = Environment.GetEnvironmentVariable("SLIDECONV_VIPS");
        var header = Environment.GetEnvironmentVariable("SLIDECONV_VIPSHEADER");
        var sample = Environment.GetEnvironmentVariable("SLIDECONV_MACRO_SAMPLE");
        Assert.SkipUnless(vips is not null && header is not null && sample is not null && File.Exists(sample), "No real vips and sample configured (SLIDECONV_VIPS, SLIDECONV_VIPSHEADER, SLIDECONV_MACRO_SAMPLE).");
        using var f = new Fixture();
        var thumbs = new MacroThumbnails(() => new EngineSet(vips, header, null, null), new ProcessRunner(), f.Paths, f.Log);
        var url = await thumbs.MakeAsync(sample!);
        url.Should().StartWith("data:image/jpeg;base64,");
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    [Fact]
    public async Task The_preview_is_off_by_default_is_made_when_switched_on_and_dropped_when_switched_off()
    {
        using var f = new Fixture();
        var vips = new FakeVips();
        var service = new ConverterService(f.Pipeline(), f.Paths, f.Log, Make(f, vips));
        service.ShowPreview.Should().BeFalse("off by default");

        service.Add([f.Slide("a.ndpi"), f.Slide("b.svs")]);
        await Task.Delay(150);
        vips.Commands.Should().BeEmpty("nothing is read for a preview while the setting is off");
        service.Snapshot().Should().OnlyContain(i => i.Thumbnail == null);

        service.SetShowPreview(true);
        for (var i = 0; i < 100 && service.Snapshot().Any(s => s.Thumbnail is null); i++) { await Task.Delay(25); }
        service.Snapshot().Should().OnlyContain(i => i.Thumbnail != null);
        Settings.Load(f.Paths.SettingsFile).ShowPreview.Should().BeTrue("kept between runs");

        service.Add([f.Slide("c.svs")]);      // a row added while it is on gets one too
        for (var i = 0; i < 100 && service.Snapshot().Any(s => s.Thumbnail is null); i++) { await Task.Delay(25); }
        service.Snapshot().Should().HaveCount(3).And.OnlyContain(i => i.Thumbnail != null);

        service.SetShowPreview(false);
        service.Snapshot().Should().OnlyContain(i => i.Thumbnail == null, "dropped from memory at once");
    }

    [Fact]
    public async Task The_page_gets_the_preview_only_while_the_setting_is_on()
    {
        using var u = new UploadFixture();
        var vips = new FakeVips();
        var service = new ConverterService(u.F.Pipeline(), u.F.Paths, u.F.Log, Make(u.F, vips));
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(service, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        JsonElement Row() => JsonDocument.Parse(bridge.BuildState()).RootElement.GetProperty("items").EnumerateArray().Single().Clone();
        bool HasThumb() => Row().TryGetProperty("thumb", out var t) && t.ValueKind == JsonValueKind.String;

        service.Add([u.F.Slide("a.ndpi")]);
        bridge.OnMessage("""{"type":"setShowPreview","on":true}""");
        for (var i = 0; i < 100 && !HasThumb(); i++) { await Task.Delay(25); }
        HasThumb().Should().BeTrue();
        JsonDocument.Parse(bridge.BuildState()).RootElement.GetProperty("showPreview").GetBoolean().Should().BeTrue();

        bridge.OnMessage("""{"type":"setShowPreview","on":false}""");
        HasThumb().Should().BeFalse();
    }
}
