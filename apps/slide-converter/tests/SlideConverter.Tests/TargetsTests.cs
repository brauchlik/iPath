using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

/// <summary>CONV4: several cases ("targets") at once. Each stub is its own server (own port), so two stubs are two cases on two hosts.</summary>
public class TargetsTests
{
    private const string Title = "Liver biopsy, right lobe";
    private const string Group = "Liver pathology";

    private static string KeyOf(StubIPath stub) => TargetKeys.Of($"127.0.0.1:{stub.Port}", stub.CaseId);

    private static void Add(UploadFixture u, string path, string? key) => u.Converter.AddFinished(path, convertedHere: true, targetKey: key);

    private static async Task Until(Func<bool> condition, string? what = null)
    {
        for (var i = 0; i < 800 && !condition(); i++)
        {
            await Task.Delay(25);
        }
        condition().Should().BeTrue(what);
    }

    [Fact]
    public async Task A_Slide_Scan_goes_to_the_case_that_was_active_when_it_was_added_and_a_new_link_does_not_retarget_it()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        await u.Connect();
        var a = KeyOf(u.Stub);
        u.Uploads.Pause(a);                                   // the first Slide Scan waits while the second link is pasted
        var first = u.File("first.tif");
        Add(u, first, u.Uploads.ActiveKey);

        (await u.Uploads.UseLinkAsync(b.Link)).Ok.Should().BeTrue();
        u.Uploads.ActiveKey.Should().Be(KeyOf(b), "a new link is the case for new Slide Scans");
        var second = u.File("second.tif");
        Add(u, second, u.Uploads.ActiveKey);
        await Until(() => b.Stored.Count == 1, "the second Slide Scan went to the second case");
        u.Uploads.Snapshot().Single(i => i.Path == first).TargetKey.Should().Be(a, "the first one is still bound to the first case");
        u.Stub.Stored.Should().BeEmpty();

        u.Uploads.Resume(a);
        await u.Idle();
        u.Stub.Stored.Should().ContainSingle().Which.Name.Should().Be("first.tif");
        b.Stored.Should().ContainSingle().Which.Name.Should().Be("second.tif");
    }

    [Fact]
    public async Task The_same_case_again_replaces_the_ticket_of_its_box()
    {
        using var u = new UploadFixture();
        await u.Connect();
        (await u.Connect()).Ok.Should().BeTrue();
        u.Uploads.Targets().Should().ContainSingle();
    }

    [Fact]
    public async Task One_upload_at_a_time_across_cases_in_the_order_the_files_were_added()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 25);
        using var b = new StubIPath { ChunkDelayMs = 25 };
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var files = new[] { ("a1.tif", a), ("b1.tif", KeyOf(b)), ("a2.tif", a) };
        foreach (var (name, key) in files)
        {
            Add(u, u.File(name, 7000), key);
        }
        var order = new List<string>();
        var running = 0;
        for (var i = 0; i < 800 && order.Count < 3; i++)
        {
            var snapshot = u.Uploads.Snapshot();
            running = Math.Max(running, snapshot.Count(x => x.State is SendState.Preparing or SendState.Sending or SendState.Finishing));
            foreach (var x in snapshot.Where(x => x.State == SendState.Done && !order.Contains(x.FileName)))
            {
                order.Add(x.FileName);
            }
            await Task.Delay(5);
        }
        order.Should().Equal("a1.tif", "b1.tif", "a2.tif");
        running.Should().BeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task A_case_that_refuses_its_link_stops_alone_and_a_paused_case_does_not_hold_the_other_back()
    {
        using var u = new UploadFixture(s => s.RevokeAfterChunkPuts = 2);
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var fromA = u.File("from-a.tif", 9000);
        Add(u, fromA, a);
        Add(u, u.File("from-b.tif"), KeyOf(b));
        await u.Idle();

        u.Uploads.Targets().Single(t => t.Key == a).State.Should().Be(LinkState.Ended);
        u.Uploads.Targets().Single(t => t.Key == KeyOf(b)).State.Should().Be(LinkState.Ready);
        b.Stored.Should().ContainSingle("the other case went on");
        u.Uploads.Snapshot().Single(i => i.Path == fromA).Error.Should().Be(UploadError.LinkRefused);

        // Pause: only the sending of that case stops.
        var bKey = KeyOf(b);
        u.Uploads.Pause(bKey);
        Add(u, u.File("later-b.tif"), bKey);
        await Task.Delay(150);
        b.Stored.Should().ContainSingle("a paused case takes nothing new");
        u.Uploads.Resume(bKey);
        await Until(() => b.Stored.Count == 2);
    }

    [Fact]
    public async Task A_Slide_Scan_can_be_moved_before_it_is_sent_while_it_is_sending_after_a_yes_and_never_when_it_is_stored()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 60);
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var bKey = KeyOf(b);

        // Before sending: the case is paused, the Slide Scan waits there and is moved.
        u.Uploads.Pause(a);
        var waiting = u.File("waiting.tif", 3000);
        Add(u, waiting, a);
        u.Uploads.MoveItem(waiting, bKey, confirmed: false).Should().Be(MoveResult.Moved, "nothing is open for it");
        await Until(() => b.Stored.Count == 1);
        u.Stub.Creates.Should().Be(0);
        u.Uploads.Resume(a);

        // While sending: iPath holds a half upload for the old case; the person has to agree.
        var big = u.File("big.tif", 20000);
        Add(u, big, a);
        await Until(() => u.Stub.ChunkPuts >= 2);
        u.Uploads.MoveItem(big, bKey, confirmed: false).Should().Be(MoveResult.NeedsConfirm);
        u.Stub.Aborts.Should().Be(0, "nothing is dropped without a yes");
        u.Uploads.MoveItem(big, bKey, confirmed: true).Should().Be(MoveResult.Moved);
        await Until(() => b.Stored.Count == 2);
        await Until(() => u.Stub.Aborts == 1, "the old session was dropped");
        u.Stub.Stored.Should().BeEmpty();
        new UploadRecords(u.F.Paths.UploadsFile).All().Should().OnlyContain(r => r.Host == $"127.0.0.1:{b.Port}", "no record of the old case survives");

        // Stored: never moved.
        u.Uploads.MoveItem(big, a, confirmed: true).Should().Be(MoveResult.Refused);
        u.Uploads.Snapshot().Single(i => i.Path == big).TargetKey.Should().Be(bKey);
    }

    [Fact]
    public async Task The_title_and_the_group_are_shown_but_never_reach_a_log_a_record_the_settings_or_the_store()
    {
        using var u = new UploadFixture(s => { s.SelfCaseTitle = Title; s.SelfGroupName = Group; s.SelfCaseRef = "1a2b3c4d"; });
        await u.Connect();
        Add(u, u.File("a.tif"), u.Uploads.ActiveKey);
        await u.Idle();
        u.ShouldBeDone();
        u.Converter.SetQuality(Quality.Smaller);

        u.Uploads.Targets().Single().Self.CaseTitle.Should().Be(Title);
        foreach (var file in Directory.EnumerateFiles(u.F.Root, "*", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}slides{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            File.ReadAllText(file).Should().NotContain(Title).And.NotContain(Group, $"in {Path.GetFileName(file)}");
        }
        u.Store.Text.Should().NotContain(Title).And.NotContain(Group);
        u.Uploads.Targets().Single().Self.ToString().Should().NotContain(Title);
    }

    [Fact]
    public async Task The_window_shows_the_title_the_group_and_the_server_once_and_an_older_server_gets_a_date_label()
    {
        using var u = new UploadFixture(s => { s.SelfCaseTitle = Title; s.SelfGroupName = Group; s.SelfCaseRef = "1a2b3c4d"; });
        using var older = new StubIPath();
        using var noTitle = new StubIPath { SelfCaseRef = "7f3e90aa" };
        var board = new FakeClipboard();
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(board, allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();

        await u.Connect();
        await u.Uploads.UseLinkAsync(older.Link);
        await u.Uploads.UseLinkAsync(noTitle.Link);
        var ip = State().GetProperty("ipath");
        var boxes = ip.GetProperty("targets").EnumerateArray().ToList();
        boxes.Select(t => t.GetProperty("title").GetString()).Should().Equal(Title, "case of 12 Nov 2026", "case of 12 Nov 2026 #7f3e90aa");
        boxes[0].GetProperty("group").GetString().Should().Be(Group);
        boxes[0].GetProperty("caseLine").GetString().Should().Be("case of 12 Nov 2026 #1a2b3c4d");
        ip.GetProperty("server").GetString().Should().Be($"127.0.0.1:{u.Stub.Port}");
        boxes[0].TryGetProperty("host", out _).Should().BeFalse("the first server is named once, in the card");
        boxes[1].GetProperty("host").GetString().Should().Be($"127.0.0.1:{older.Port}", "a case on another server names it");
        boxes[2].GetProperty("active").GetBoolean().Should().BeTrue();

        // A row says where it goes; a Slide Scan that is not converted yet can be pointed at another case.
        var slide = u.F.Slide("one.svs");
        u.Converter.Add([slide], u.Uploads.ActiveKey);
        State().GetProperty("items")[0].GetProperty("target").GetProperty("title").GetString().Should().Be("case of 12 Nov 2026 #7f3e90aa");
        bridge.OnMessage(JsonSerializer.Serialize(new { type = "moveSlide", id = 1, target = KeyOf(u.Stub) }));
        State().GetProperty("items")[0].GetProperty("target").GetProperty("title").GetString().Should().Be(Title);
        bridge.OnMessage(JsonSerializer.Serialize(new { type = "moveSlide", id = 1, target = "nowhere/00000000-0000-0000-0000-000000000000" }));
        State().GetProperty("items")[0].GetProperty("target").GetProperty("title").GetString().Should().Be(Title, "an unknown case changes nothing");
        State().ToString().Should().NotContain(StubIPath.Ticket);
    }

    [Fact]
    public async Task Only_cases_with_something_open_keep_their_link_and_an_older_single_link_is_still_read()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        u.Uploads.ActiveKey.Should().Be(KeyOf(b));
        u.Store.Text.Should().BeNull("nothing is open: no link is kept, not even the active case's");

        u.Uploads.UseForNew(KeyOf(u.Stub));
        u.Uploads.ActiveKey.Should().Be(KeyOf(u.Stub));

        u.Uploads.Forget(KeyOf(u.Stub));
        u.Uploads.Targets().Should().ContainSingle();
        u.Uploads.ActiveKey.Should().BeNull("after forgetting the active case no case is picked behind the person's back");
        u.Store.Text.Should().BeNull();

        var (legacy, legacyActive) = StoredLinks.Parse(u.Stub.Link);
        legacy.Should().ContainSingle().Which.Link.Should().Be(u.Stub.Link);
        legacyActive.Should().BeNull();
    }

    [Fact]
    public async Task After_a_restart_each_case_comes_back_with_its_link_and_its_open_upload()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40);
        using var b = new StubIPath { ChunkDelayMs = 40 };
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var path = u.File("big.tif", 20000);
        Add(u, path, a);
        await Until(() => u.Stub.ChunkPuts >= 2);
        u.Uploads.StopSending();
        await u.Idle();
        u.Uploads.Dispose();

        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await u.Idle(restarted);
        restarted.Targets().Should().ContainSingle().Which.Key.Should().Be(a, "only the case with an open upload comes back");
        restarted.ActiveKey.Should().BeNull("after a start no remote case is active, not even the one that was active before");
        converter.Snapshot().Single().TargetKey.Should().Be(a);
        u.Stub.Stored.Should().ContainSingle();
        b.Stored.Should().BeEmpty();
        restarted.Dispose();
    }

    [Fact]
    public async Task After_a_restart_without_open_uploads_no_case_is_active_and_its_link_is_dropped()
    {
        using var u = new UploadFixture();
        await u.Connect();
        var a = KeyOf(u.Stub);
        u.Uploads.ActiveKey.Should().Be(a);
        u.Uploads.Dispose();
        u.Store.Text = StoredLinks.Serialize([new StoredLink(a, u.Stub.Link)], a);        // what the version before kept: the active case

        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await u.Idle(restarted);

        restarted.ActiveKey.Should().BeNull("the person always chooses the remote case again; until then it is the local folder");
        restarted.Targets().Should().BeEmpty();
        u.Store.Text.Should().BeNull("a link without an open upload is not kept");
        converter.Add([u.F.Slide("a.svs")], restarted.ActiveKey);
        converter.Snapshot().Should().OnlyContain(i => i.TargetKey == null);
        restarted.Dispose();
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }
}
