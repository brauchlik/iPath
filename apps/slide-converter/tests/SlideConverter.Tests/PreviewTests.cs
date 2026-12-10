using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

public class PreviewTests
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

    /// <summary>A stand-in for vips: answers the header question and makes the two files the way the real commands do.</summary>
    private sealed class FakeVips(string associated = "label, macro, thumbnail", bool failLoad = false, int smallBytes = 4) : IProcessRunner
    {
        public List<string> Commands { get; } = [];
        public List<string> JobFolders { get; } = [];

        public Task<RunResult> RunAsync(ProcessSpec spec, Action<string>? onLine, CancellationToken cancel)
        {
            Commands.Add(string.Join(' ', spec.Arguments.Take(1)));
            if (spec.WorkingDirectory is { } job && !JobFolders.Contains(job))
            {
                JobFolders.Add(job);
            }
            switch (spec.Arguments[0])
            {
                case "-f":
                    onLine?.Invoke(associated);
                    break;
                case "openslideload":
                    if (failLoad)
                    {
                        return Task.FromResult(new RunResult(1, false, false, []));
                    }
                    File.WriteAllBytes(spec.Arguments[2], [1, 2, 3]);
                    break;
                case "thumbnail":
                    File.WriteAllBytes(spec.Arguments[2][..spec.Arguments[2].IndexOf('[')], [.. Jpeg, .. new byte[Math.Max(0, smallBytes - Jpeg.Length)]]);
                    break;
            }
            return Task.FromResult(new RunResult(0, false, false, []));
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
        vips.Commands.Should().Equal("-f", "openslideload", "thumbnail");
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
        (await Make(f, new FakeVips(smallBytes: 50_000)).MakeAsync(f.Slide("e.svs"))).Should().BeNull("a picture above 40 KB is not taken");
        (await Make(f, new FakeVips()).MakeAsync(Path.Combine(f.Slides, "missing.svs"))).Should().BeNull();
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
