using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

public class HostBridgeTests
{
    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides() => [];
        public string? ChooseFolder(string title) => null;
        public string? ChoosePackage() => null;
    }

    private static HostBridge Bridge(UploadFixture u, FakeClipboard board, out Func<JsonElement> state)
    {
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(board, allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        state = () => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();
        return bridge;
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(25);
        }
        condition().Should().BeTrue();
    }

    [Fact]
    public void About_opens_only_the_fixed_repository_and_licence_file_whatever_the_page_sends()
    {
        using var u = new UploadFixture();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        var links = new List<string>();
        var files = new List<string>();
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { }, links.Add, files.Add);

        bridge.OnMessage("""{"type":"openSourceCode","url":"https://example.org/evil","link":"https://example.org/evil"}""");
        bridge.OnMessage("""{"type":"openLicences","path":"/etc/passwd","file":"/etc/passwd","url":"https://example.org/evil"}""");

        links.Should().Equal("https://github.com/brauchlik/iPath");
        files.Should().AllBeEquivalentTo(HostBridge.LicenceListPath, "the file is the one next to the program; there may be none in a test run");
        JsonDocument.Parse(bridge.BuildState()).RootElement.GetProperty("about").GetProperty("sourceCode").GetString().Should().Be(HostBridge.SourceCodeUrl);
    }

    [Fact]
    public async Task The_clipboard_is_offered_never_used_silently_and_cleared_after_use()
    {
        using var u = new UploadFixture();
        var board = new FakeClipboard { Text = "not a link" };
        using var bridge = Bridge(u, board, out var state);

        bridge.OnMessage("""{"type":"windowFocus"}""");
        state().GetProperty("ipath").GetProperty("offer").GetBoolean().Should().BeFalse();

        board.Text = u.Stub.Link;
        bridge.OnMessage("""{"type":"windowFocus"}""");
        state().GetProperty("ipath").GetProperty("offer").GetBoolean().Should().BeTrue();
        state().GetProperty("ipath").GetProperty("targets").GetArrayLength().Should().Be(0, "offered, not used");

        bridge.OnMessage("""{"type":"clipboardNo"}""");
        bridge.OnMessage("""{"type":"windowFocus"}""");
        state().GetProperty("ipath").GetProperty("offer").GetBoolean().Should().BeFalse();

        bridge.OnMessage("""{"type":"pasteClipboard"}""");
        await Until(() => state().GetProperty("ipath").GetProperty("targets").GetArrayLength() == 1);
        var box = state().GetProperty("ipath").GetProperty("targets")[0];
        box.GetProperty("title").GetString().Should().Be("case of 12 Nov 2026", "an older server sends no title and no reference");
        box.GetProperty("owner").GetString().Should().Be("Dr. A. Example");
        box.GetProperty("active").GetBoolean().Should().BeTrue();
        board.Clears.Should().Be(1);
        board.Text.Should().BeNull();
    }

    [Fact]
    public async Task A_text_that_is_no_link_is_neither_taken_nor_kept_and_the_state_never_holds_the_ticket()
    {
        using var u = new UploadFixture();
        var board = new FakeClipboard { Text = "Mueller, Hans, born 1950" };
        using var bridge = Bridge(u, board, out var state);

        bridge.OnMessage("""{"type":"pasteClipboard"}""");
        var problem = state().GetProperty("ipath").GetProperty("problem");
        problem.GetProperty("title").GetString().Should().Be("The clipboard does not hold an iPath upload link.");
        board.Clears.Should().Be(0);
        u.Stub.Requests.Should().BeEmpty();

        bridge.OnMessage(JsonSerializer.Serialize(new { type = "linkCheck", link = u.Stub.Link }));
        await Until(() => state().GetProperty("ipath").GetProperty("targets").GetArrayLength() == 1);
        u.Send(u.File("a.tif"));
        await u.Idle();
        var json = state().ToString();
        json.Should().NotContain(StubIPath.Ticket).And.NotContain("Mueller");
        state().GetProperty("items")[0].GetProperty("send").GetProperty("state").GetString().Should().Be("done");
    }
}

public class HostBridgeStartTests
{
    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides() => [];
        public string? ChooseFolder(string title) => null;
        public string? ChoosePackage() => null;
    }

    [Fact]
    public async Task Nothing_is_sent_to_the_window_before_the_page_says_ready()
    {
        using var u = new UploadFixture();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        var sent = 0;
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => Interlocked.Increment(ref sent));

        // The program starts things in the background at once (the restore of open uploads announces a change): the window must not hear of it yet.
        var restore = u.Uploads.RestoreAsync((p, k) => u.Converter.AddFinished(p, targetKey: k));
        u.Converter.Add([u.F.Slide("a.svs")]);
        await restore;
        await Task.Delay(400);
        Volatile.Read(ref sent).Should().Be(0, "the window's message loop may not be running yet");

        bridge.OnMessage("""{"type":"ready"}""");
        Volatile.Read(ref sent).Should().BeGreaterThan(0);
        var after = Volatile.Read(ref sent);
        u.Converter.Add([u.F.Slide("b.svs")]);
        for (var i = 0; i < 60 && Volatile.Read(ref sent) == after; i++)
        {
            await Task.Delay(25);
        }
        Volatile.Read(ref sent).Should().BeGreaterThan(after, "after ready every change reaches the window");
    }
}
