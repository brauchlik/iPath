using System.Text.Json;
using SlideConverter.App;

namespace SlideConverter.Tests;

/// <summary>The cases of the independent review of CONV4: races in move and pause, the rules of CONV3 that no test covered, and the smaller things.</summary>
public class TargetsReviewTests
{
    private static string KeyOf(StubIPath stub) => TargetKeys.Of($"127.0.0.1:{stub.Port}", stub.CaseId);

    private static void Add(UploadFixture u, string path, string? key, UploadService? to = null) => u.Converter.AddFinished(path, convertedHere: true, targetKey: key);

    private static async Task Until(Func<bool> condition, string? what = null)
    {
        for (var i = 0; i < 800 && !condition(); i++)
        {
            await Task.Delay(25);
        }
        condition().Should().BeTrue(what);
    }

    /// <summary>Parks the worker at a named point (once) until the test lets it go, so a race window is not left to luck.</summary>
    private sealed class Gate(string point)
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public void Arm() => Interlocked.Exchange(ref _armed, 1);
        public Task Entered => _entered.Task;
        public void Release() => _release.TrySetResult();

        public async Task Hook(string name)
        {
            if (name == point && Interlocked.Exchange(ref _armed, 0) == 1)
            {
                _entered.TrySetResult();
                await _release.Task;
            }
        }
    }

    [Fact]
    public async Task A_pause_that_comes_while_the_worker_has_just_taken_the_file_stops_it()
    {
        var gate = new Gate("picked");
        using var u = new UploadFixture(testPause: gate.Hook);
        await u.Connect();
        var a = KeyOf(u.Stub);
        gate.Arm();
        var path = u.File("a.tif");
        Add(u, path, a);
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        u.Uploads.Pause(a);
        gate.Release();
        await u.Idle();

        u.Stub.Creates.Should().Be(0, "a paused case takes nothing, also not a file the worker had just picked");
        u.Uploads.Snapshot().Single().State.Should().Be(SendState.Stopped);
        u.Uploads.Resume(a);
        await u.Idle();
        u.ShouldBeDone();
    }

    [Fact]
    public async Task A_move_that_comes_while_a_resumed_upload_has_just_been_taken_never_sends_to_the_old_case()
    {
        var gate = new Gate("picked");
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40, testPause: gate.Hook);
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var path = u.File("big.tif", 20000);
        Add(u, path, a);
        await Until(() => u.Stub.ChunkPuts >= 2);
        u.Uploads.StopSending();
        await u.Idle();
        await Task.Delay(300);                                            // a piece that was on its way when it stopped has arrived by now
        var putsBefore = u.Stub.ChunkPuts;

        gate.Arm();
        u.Uploads.Retry(path);                                            // the worker takes it again, with its open record
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        u.Uploads.MoveItem(path, KeyOf(b), confirmed: true).Should().Be(MoveResult.Moved);
        gate.Release();
        await u.Idle();

        u.Stub.ChunkPuts.Should().Be(putsBefore, "nothing more went to the old case");
        u.Stub.Stored.Should().BeEmpty();
        b.Stored.Should().ContainSingle();
        await Until(() => u.Stub.Aborts == 1, "the old half upload was dropped");
    }

    [Fact]
    public async Task A_given_up_upload_that_was_also_moved_is_not_sent_and_a_move_back_wins()
    {
        var gate = new Gate("released");
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40, testPause: gate.Hook);
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        var bKey = KeyOf(b);

        // Moved to B, then "Cancel upload" before the worker has let go: it must not be sent to B.
        var first = u.File("first.tif", 20000);
        Add(u, first, a);
        await Until(() => u.Stub.ChunkPuts >= 2);
        gate.Arm();
        u.Uploads.MoveItem(first, bKey, confirmed: true).Should().Be(MoveResult.Moved);
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        u.Uploads.CancelUpload(first);
        gate.Release();
        await u.Idle();
        b.Stored.Should().BeEmpty("the person gave this one up");
        u.Uploads.Snapshot().Single(i => i.Path == first).State.Should().Be(SendState.Stopped);

        // Moved to B and straight back to A: the last choice wins and the file goes to A.
        var second = u.File("second.tif", 20000);
        Add(u, second, a);
        await Until(() => u.Stub.ChunkPuts >= 2 + 2);
        gate.Arm();
        u.Uploads.MoveItem(second, bKey, confirmed: true).Should().Be(MoveResult.Moved);
        await gate.Entered.WaitAsync(TimeSpan.FromSeconds(10));
        u.Uploads.MoveItem(second, a, confirmed: true).Should().Be(MoveResult.Moved);
        gate.Release();
        await u.Idle();
        u.Uploads.Snapshot().Single(i => i.Path == second).TargetKey.Should().Be(a);
        u.Stub.Stored.Should().ContainSingle().Which.Name.Should().Be("second.tif");
        b.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task A_Slide_Scan_that_is_moved_just_as_its_conversion_ends_goes_where_the_row_says()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var slide = u.F.Slide("one.svs");
        u.Converter.Add([slide], KeyOf(u.Stub));
        var id = u.Converter.Snapshot().Single().Id;
        u.Uploads.MoveSlide(id, KeyOf(b), confirmed: false).Should().Be(MoveResult.Moved, "not converted yet: only the row changes");
        u.Converter.ConvertAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
        await u.Idle();
        b.Stored.Should().ContainSingle();
        u.Stub.Stored.Should().BeEmpty();
        u.Converter.Snapshot().Single().TargetKey.Should().Be(KeyOf(b));
    }

    [Fact]
    public async Task A_moved_Slide_Scan_that_came_back_from_an_earlier_run_is_sent_to_the_new_case_and_not_called_changed()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40);
        using var b = new StubIPath();
        await u.Connect();
        var path = u.File("big.tif", 20000);
        Add(u, path, u.Uploads.ActiveKey);
        await Until(() => u.Stub.ChunkPuts >= 2);
        u.Uploads.StopSending();
        await u.Idle();
        u.Uploads.Dispose();
        u.Store.Text = null;                                              // no link of the old case this time: the person pastes another one

        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        (await restarted.UseLinkAsync(b.Link)).Ok.Should().BeTrue();
        restarted.Snapshot().Single().State.Should().Be(SendState.Stopped);
        restarted.MoveItem(path, KeyOf(b), confirmed: true).Should().Be(MoveResult.Moved);
        await u.Idle(restarted);

        var item = restarted.Snapshot().Single();
        item.State.Should().Be(SendState.Done, $"error={item.Error}");
        b.Stored.Should().ContainSingle();
        restarted.Dispose();
    }

    [Fact]
    public async Task Two_servers_with_the_same_case_id_are_two_cases_and_a_record_of_one_is_never_used_on_the_other()
    {
        using var u = new UploadFixture();
        using var other = new StubIPath(caseId: u.Stub.CaseId);
        var path = u.File("scan.tif", 9000);
        var info = new FileInfo(path);
        var foreignUpload = Guid.NewGuid();
        new UploadRecords(u.F.Paths.UploadsFile).Put(new UploadRecord
        {
            Path = path, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks, Sha256 = UploadFixture.Sha(path), Host = $"127.0.0.1:{u.Stub.Port}",
            CaseId = u.Stub.CaseId, UploadId = foreignUpload, ChunkSize = 2048, ChunkCount = 5, UploadExpiresOn = DateTimeOffset.UtcNow.AddHours(40),
        });
        u.Uploads.Dispose();
        var svc = u.NewService(u.Converter);
        (await svc.UseLinkAsync(other.Link)).Ok.Should().BeTrue();
        u.Converter.AddFinished(path, convertedHere: true, targetKey: svc.ActiveKey);
        await u.Idle(svc);

        other.Stored.Should().ContainSingle();
        other.Requests.Should().NotContain(r => r.Contains(foreignUpload.ToString("D"), StringComparison.Ordinal), "the upload id of the other server is never asked about here");
        svc.Dispose();
    }

    [Fact]
    public async Task Two_servers_with_the_same_case_id_each_get_their_own_Slide_Scans()
    {
        using var u = new UploadFixture();
        using var other = new StubIPath(caseId: u.Stub.CaseId);
        await u.Connect();
        await u.Uploads.UseLinkAsync(other.Link);
        u.Uploads.Targets().Should().HaveCount(2);
        Add(u, u.File("one.tif"), KeyOf(u.Stub));
        Add(u, u.File("two.tif"), KeyOf(other));
        await u.Idle();
        u.Stub.Stored.Should().ContainSingle().Which.Name.Should().Be("one.tif");
        other.Stored.Should().ContainSingle().Which.Name.Should().Be("two.tif");
    }

    [Fact]
    public async Task A_server_that_is_down_does_not_hold_back_the_other_case()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        await u.Connect();
        await u.Uploads.UseLinkAsync(b.Link);
        var a = KeyOf(u.Stub);
        u.Stub.Dispose();                                                 // the first server is gone
        var first = u.File("to-a.tif");
        Add(u, first, a);
        Add(u, u.File("to-b.tif"), KeyOf(b));

        await Until(() => b.Stored.Count == 1, "the other case was served while the first server is down");
        u.Uploads.Snapshot().Single(i => i.Path == first).State.Should().NotBe(SendState.Done);
        u.Uploads.CancelUpload(first);
    }

    [Fact]
    public async Task The_quota_counts_only_the_open_uploads_of_the_same_server()
    {
        using var u = new UploadFixture(s => s.BytesLeftToday = 20000);
        var path = u.File("scan.tif", 9000);
        var elsewhere = u.File("elsewhere.tif", 5000);
        new UploadRecords(u.F.Paths.UploadsFile).Put(new UploadRecord
        {
            Path = elsewhere, Size = 100_000, ModifiedTicks = 1, Sha256 = "x", Host = "other.example.org", CaseId = Guid.NewGuid(), UploadId = Guid.NewGuid(),
            ChunkSize = 2048, ChunkCount = 49, UploadExpiresOn = DateTimeOffset.UtcNow.AddHours(40),
        });
        u.Uploads.Dispose();
        var svc = u.NewService(u.Converter);
        await svc.UseLinkAsync(u.Stub.Link);
        u.Converter.AddFinished(path, convertedHere: true, targetKey: svc.ActiveKey);
        await u.Idle(svc);
        var item = svc.Snapshot().Single();
        item.State.Should().Be(SendState.Done, $"error={item.Error}: an open upload on another server is no part of this server's quota");
        svc.Dispose();
    }

    [Fact]
    public async Task A_given_up_Slide_Scan_is_not_brought_back_by_resume_or_a_new_link_and_a_paused_case_stays_paused()
    {
        using var u = new UploadFixture();
        await u.Connect();
        var a = KeyOf(u.Stub);
        u.Uploads.Pause(a);
        var path = u.File("a.tif");
        Add(u, path, a);
        u.Uploads.CancelUpload(path);

        await u.Connect();                                                // the same link again
        u.Uploads.Targets().Single().Paused.Should().BeTrue("pasting the link of a paused case does not resume it");
        u.Uploads.Resume(a);
        await u.Connect();
        await u.Idle();
        u.Uploads.Snapshot().Single().State.Should().Be(SendState.Stopped);
        u.Stub.Creates.Should().Be(0);
    }

    [Fact]
    public async Task The_same_case_with_a_new_ticket_replaces_the_ticket_and_the_new_one_is_used()
    {
        using var u = new UploadFixture();
        await u.Connect();
        var newTicket = "ipu_" + new string('B', 43);
        u.Stub.Rotate(newTicket);
        (await u.Uploads.UseLinkAsync($"http://127.0.0.1:{u.Stub.Port}/upload#{StubIPath.Ticket}")).Error.Should().Be(UploadError.LinkRefused, "the old ticket is dead now");
        (await u.Uploads.UseLinkAsync($"http://127.0.0.1:{u.Stub.Port}/upload#{newTicket}")).Ok.Should().BeTrue();
        u.Uploads.Targets().Should().ContainSingle();
        Add(u, u.File("a.tif"), u.Uploads.ActiveKey);
        await u.Idle();
        u.ShouldBeDone();
        u.Store.Text.Should().BeNull("nothing is open any more, so no link is kept");
    }

    [Fact]
    public async Task A_store_written_by_the_version_before_this_one_is_restored_end_to_end()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40);
        await u.Connect();
        var path = u.File("big.tif", 20000);
        Add(u, path, u.Uploads.ActiveKey);
        await Until(() => u.Stub.ChunkPuts >= 2);
        u.Uploads.StopSending();
        await u.Idle();
        u.Uploads.Dispose();
        u.Store.Text = u.Stub.Link;                                       // what CONV3 kept: the plain link, no list

        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await u.Idle(restarted);

        restarted.Snapshot().Single().State.Should().Be(SendState.Done);
        restarted.ActiveKey.Should().BeNull("the single link of the older version continues its upload but is not the active case");
        u.Stub.Creates.Should().Be(1);
        u.Stub.Stored.Should().ContainSingle();
        restarted.Dispose();
    }

    [Fact]
    public async Task After_Forget_the_restore_of_a_stored_link_does_not_make_that_case_active()
    {
        using var u = new UploadFixture();
        using var b = new StubIPath();
        var a = KeyOf(u.Stub);
        var path = u.File("a.tif", 9000);
        var info = new FileInfo(path);
        new UploadRecords(u.F.Paths.UploadsFile).Put(new UploadRecord
        {
            Path = path, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks, Sha256 = UploadFixture.Sha(path), Host = $"127.0.0.1:{u.Stub.Port}",
            CaseId = u.Stub.CaseId, UploadId = Guid.NewGuid(), ChunkSize = 2048, ChunkCount = 5, UploadExpiresOn = DateTimeOffset.UtcNow.AddHours(40),
        });
        u.Store.Text = StoredLinks.Serialize([new StoredLink(a, u.Stub.Link)], a);
        var gate = new TaskCompletionSource();
        var options = new UploadOptions
        {
            AllowLoopbackHttp = true,
            RetryDelay = _ => TimeSpan.FromMilliseconds(40),
            MinChunkBytes = 1,
            ClientFactory = link => link.Host.EndsWith($":{u.Stub.Port}", StringComparison.Ordinal)
                ? new IPathClient(link, "test", new GateHandler(gate.Task))
                : new IPathClient(link, "test"),
        };
        u.Uploads.Dispose();
        using var svc = new UploadService(u.Converter, u.F.Paths, u.Store, u.F.Log, options);
        var restore = svc.RestoreAsync((p, k) => u.Converter.AddFinished(p, targetKey: k));      // waits on the gate

        (await svc.UseLinkAsync(b.Link)).Ok.Should().BeTrue();
        svc.Forget(KeyOf(b));
        gate.SetResult();
        await restore.WaitAsync(TimeSpan.FromSeconds(20));

        svc.Targets().Should().ContainSingle().Which.Key.Should().Be(a, "the stored case (it has an open upload) is back in the list");
        svc.ActiveKey.Should().BeNull("after Forget no case is active, whatever the restore finishes later");
    }

    [Fact]
    public async Task Text_from_the_server_is_cut_and_stripped_of_direction_changing_characters_and_two_equal_titles_are_told_apart()
    {
        var evil = "Liver\u202E biopsy\u0007" + new string('x', 400);
        using var u = new UploadFixture(s => { s.SelfCaseTitle = evil; s.SelfGroupName = "Group\u2066 one"; s.SelfCaseRef = "1a2b3c4d"; });
        using var twin = new StubIPath { SelfCaseTitle = evil, SelfCaseRef = "9f8e7d6c" };
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        JsonElement State() => JsonDocument.Parse(bridge.BuildState()).RootElement.Clone();

        await u.Connect();
        var self = u.Uploads.Targets().Single().Self;
        self.CaseTitle!.Length.Should().Be(200);
        self.CaseTitle.Should().NotContain("\u202E").And.NotContain("\u0007");
        self.GroupName.Should().Be("Group one");

        await u.Uploads.UseLinkAsync(twin.Link);
        var titles = State().GetProperty("ipath").GetProperty("targets").EnumerateArray().Select(t => t.GetProperty("title").GetString()).ToList();
        titles.Distinct().Should().HaveCount(2, "the same title twice is told apart where the choice is made");
        titles.Should().OnlyContain(t => t!.EndsWith("#1a2b3c4d", StringComparison.Ordinal) || t.EndsWith("#9f8e7d6c", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_message_with_a_broken_id_is_ignored_and_a_row_that_is_being_sent_cannot_be_removed_or_cleared()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 60);
        var manifest = EngineManifest.Load(Path.Combine(AppContext.BaseDirectory, "engines.json"));
        var setup = new EngineSetupService(manifest, new EngineStore(u.F.Paths.Engines), u.F.Log);
        using var bridge = new HostBridge(u.Converter, u.Uploads, new LinkClipboard(new FakeClipboard(), allowLoopbackHttp: true), setup, manifest, new NoDialogs(), "0.0.0", dev: false, _ => { });
        await u.Connect();
        var path = u.File("big.tif", 20000);
        Add(u, path, u.Uploads.ActiveKey);
        await Until(() => u.Stub.ChunkPuts >= 1);

        var broken = () => bridge.OnMessage("""{"type":"remove","id":1.5}""");
        broken.Should().NotThrow();
        bridge.OnMessage("""{"type":"remove","id":1}""");
        bridge.OnMessage("""{"type":"clearFinished"}""");
        u.Converter.Snapshot().Should().ContainSingle("a row that is being sent stays");
        await u.Idle();
        u.ShouldBeDone();
        bridge.OnMessage("""{"type":"clearFinished"}""");
        u.Converter.Snapshot().Should().BeEmpty("once it is in iPath it is finished");
    }

    private sealed class NoDialogs : IDialogs
    {
        public IReadOnlyList<string> ChooseSlides(string? startFolder) => [];
        public string? ChooseFolder(string title, string? startFolder) => null;
        public string? ChoosePackage() => null;
    }

    /// <summary>Holds the first call back until the test says so (a slow network at the start).</summary>
    private sealed class GateHandler(Task gate) : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await gate.WaitAsync(cancellationToken);
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
