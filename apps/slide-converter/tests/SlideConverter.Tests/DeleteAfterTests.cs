using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

public class DeleteAfterTests
{
    private static IReadOnlyList<string> Log(UploadFixture u) => new AppLog(u.F.Paths.Logs).Tail(200);

    [Fact]
    public async Task By_default_the_converted_file_stays_after_the_upload()
    {
        using var u = new UploadFixture();
        await u.Connect();
        var path = u.File("a.tif");
        u.Send(path);
        await u.Idle();

        u.ShouldBeDone();
        File.Exists(path).Should().BeTrue();
        u.Uploads.Snapshot().Single().LocalDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task With_the_setting_on_the_file_is_deleted_once_iPath_has_it_and_the_report_keeps_the_log_line()
    {
        using var u = new UploadFixture();
        u.Converter.SetDeleteAfterUpload(true);
        await u.Connect();
        var path = u.File("a.tif");
        u.Send(path);
        await u.Idle();

        u.ShouldBeDone();
        File.Exists(path).Should().BeFalse();
        u.Uploads.Snapshot().Single().LocalDeleted.Should().BeTrue();
        u.Stub.Stored.Should().ContainSingle();
        var line = Log(u).Single(l => l.Contains("local file deleted"));
        DiagnosticReport.ScrubLine(line, "someone").Should().Be(line, "the sentence is on the allow-list of the report");
        Log(u).Should().NotContain(l => l.Contains(Path.GetFileName(path)), "no file name in the log");
    }

    [Theory]
    [InlineData("sha")]
    [InlineData("kind")]
    public async Task A_file_iPath_stored_differently_is_never_deleted(string what)
    {
        using var u = new UploadFixture(s =>
        {
            if (what == "sha")
            {
                s.StoredShaOverride = new string('0', 64);
            }
            else
            {
                s.StoredKind = "File";
            }
        });
        u.Converter.SetDeleteAfterUpload(true);
        await u.Connect();
        var path = u.File("a.tif");
        u.Send(path);
        await u.Idle();

        u.Uploads.Snapshot().Single().Error.Should().Be(UploadError.StoredDifferent);
        File.Exists(path).Should().BeTrue("the person must be able to look at it");
    }

    [Fact]
    public async Task A_file_that_did_not_reach_iPath_stays()
    {
        using var u = new UploadFixture(s => s.FailCompleteWith = (413, "Upload.QuotaExceeded"));
        u.Converter.SetDeleteAfterUpload(true);
        await u.Connect();
        var path = u.File("a.tif");
        u.Send(path);
        await u.Idle();

        File.Exists(path).Should().BeTrue();
        u.Uploads.Snapshot().Single().LocalDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task The_page_state_says_the_file_is_deleted_and_the_setting_comes_from_the_page()
    {
        using var u = new UploadFixture();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();

        State().GetProperty("deleteAfterUpload").GetBoolean().Should().BeFalse();
        bridge.OnMessage("""{"type":"setDeleteAfterUpload","on":true}""");
        State().GetProperty("deleteAfterUpload").GetBoolean().Should().BeTrue();
        new Settings().DeleteAfterUpload.Should().BeFalse("off by default");
        Settings.Load(u.F.Paths.SettingsFile).DeleteAfterUpload.Should().BeTrue("kept between runs");

        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        var item = State().GetProperty("items").EnumerateArray().Single();
        item.GetProperty("send").GetProperty("localDeleted").GetBoolean().Should().BeTrue();
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    private sealed class RecordingDialogs(string[] files, string? folder) : IDialogs
    {
        public List<string?> Starts { get; } = [];
        public IReadOnlyList<string> ChooseSlides(string? startFolder) { Starts.Add(startFolder); return files; }
        public string? ChooseFolder(string title, string? startFolder) { Starts.Add(startFolder); return folder; }
        public string? ChoosePackage() => null;
    }

    private static HostBridge Bridge(UploadFixture u, IDialogs dialogs)
    {
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        return new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, dialogs, "0.0.0", dev: false, _ => { });
    }

    [Fact]
    public void The_folder_of_the_last_choice_is_remembered_and_offered_again_also_after_a_restart()
    {
        using var u = new UploadFixture();
        var first = u.F.Slide("a.svs");
        var folder = Path.GetDirectoryName(first)!;
        var dialogs = new RecordingDialogs([first], folder);
        using var bridge = Bridge(u, dialogs);

        u.Converter.LastSourceFolder.Should().BeNull();
        bridge.OnMessage("""{"type":"chooseFiles"}""");
        bridge.OnMessage("""{"type":"chooseFiles"}""");
        dialogs.Starts.Should().Equal(null, folder);
        Settings.Load(u.F.Paths.SettingsFile).LastSourceFolder.Should().Be(folder);

        bridge.OnMessage("""{"type":"chooseFolder"}""");
        dialogs.Starts.Last().Should().Be(folder);
    }

    [Fact]
    public void A_folder_choice_is_remembered_and_a_cancelled_dialog_or_a_missing_folder_changes_nothing()
    {
        using var u = new UploadFixture();
        var keep = Path.GetDirectoryName(u.F.Slide("a.svs"))!;
        u.Converter.SetLastSourceFolder(keep);

        u.Converter.SetLastSourceFolder(Path.Combine(keep, "does-not-exist"));
        u.Converter.SetLastSourceFolder(null);
        u.Converter.LastSourceFolder.Should().Be(keep);

        var cancelled = new RecordingDialogs([], null);
        using var bridge = Bridge(u, cancelled);
        bridge.OnMessage("""{"type":"chooseFiles"}""");
        bridge.OnMessage("""{"type":"chooseFolder"}""");
        u.Converter.LastSourceFolder.Should().Be(keep);
        cancelled.Starts.Should().Equal(keep, keep);
    }
}
