using System.Security.Cryptography;
using System.Text.Json;

namespace SlideConverter.Tests;

public sealed class MemoryLinkStore : ILinkStore
{
    public string? Text { get; set; }
    public string Kind => "memory";
    public string? Load() => Text;
    public void Save(string link) => Text = link;
    public void Delete() => Text = null;
}

public sealed class FakeClipboard : IClipboard
{
    public string? Text { get; set; }
    public int Clears { get; private set; }
    public string? ReadText() => Text;
    public void Clear()
    {
        Text = null;
        Clears++;
    }
}

/// <summary>What the "network" does wrong, decided by a test: a chunk that never arrives, an answer that is lost.</summary>
public sealed class FlakyPlan
{
    public int FailChunkPutNumber;
    public bool LoseCompleteAnswerOnce;
    internal int Puts;
}

/// <summary>Plays a bad connection: throws what HttpClient throws when the connection breaks (the stub itself cannot cut a connection reliably).</summary>
public sealed class FlakyHandler(FlakyPlan plan) : DelegatingHandler(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Put && path.Contains("/chunks/", StringComparison.Ordinal) && Interlocked.Increment(ref plan.Puts) == plan.FailChunkPutNumber)
        {
            throw new HttpRequestException("the connection was lost");
        }
        var response = await base.SendAsync(request, cancellationToken);
        if (request.Method == HttpMethod.Post && path.EndsWith("/complete", StringComparison.Ordinal) && plan.LoseCompleteAnswerOnce)
        {
            plan.LoseCompleteAnswerOnce = false;
            response.Dispose();
            throw new HttpRequestException("the answer was lost");
        }
        return response;
    }
}

/// <summary>A stub iPath, a converter list and an upload service wired together, with short waits.</summary>
public sealed class UploadFixture : IDisposable
{
    public UploadFixture(Action<StubIPath>? configure = null, MemoryLinkStore? store = null, Action<FlakyPlan>? flaky = null, bool production = false, long minChunkBytes = 1, Func<string, Task>? testPause = null)
    {
        Production = production;
        TestPause = testPause;
        MinChunkBytes = minChunkBytes;
        flaky?.Invoke(Plan);
        F = new Fixture();
        Stub = new StubIPath();
        configure?.Invoke(Stub);
        Store = store ?? new MemoryLinkStore();
        Converter = F.Service();
        Uploads = NewService(Converter);
    }

    public FlakyPlan Plan { get; } = new();
    public bool Production { get; }
    public long MinChunkBytes { get; }
    public Func<string, Task>? TestPause { get; }
    public Fixture F { get; }
    public StubIPath Stub { get; }
    public MemoryLinkStore Store { get; }
    public ConverterService Converter { get; }
    public UploadService Uploads { get; private set; }
    public string Folder => F.Root;

    public UploadService NewService(ConverterService converter) => new(converter, F.Paths, Store, F.Log, new UploadOptions
    {
        AllowLoopbackHttp = true,
        RetryDelay = _ => TimeSpan.FromMilliseconds(40),
        BusyPoll = TimeSpan.FromMilliseconds(20),
        MinChunkBytes = MinChunkBytes,
        TestPause = TestPause,
        ClientFactory = Production ? null : link => new IPathClient(link, "test", new FlakyHandler(Plan)),
    });

    public string File(string name, int bytes = 7000)
    {
        var path = Path.Combine(F.Slides, name);
        var data = new byte[bytes];
        new Random(bytes).NextBytes(data);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    public static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(System.IO.File.ReadAllBytes(path)));

    public async Task<LinkCheck> Connect() => await Uploads.UseLinkAsync(Stub.Link);

    /// <summary>The state of the only upload, with what went wrong in the message of a failed check.</summary>
    public void ShouldBeDone()
    {
        var item = Uploads.Snapshot().Single();
        item.State.Should().Be(SendState.Done, $"error={item.Error} detail={item.Detail}");
    }

    public void Send(string path)
    {
        Converter.AddFinished(path, convertedHere: true, targetKey: Uploads.ActiveKey);
        Uploads.SendNow();
    }

    public async Task Idle(UploadService? service = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await (service ?? Uploads).WaitIdleAsync(timeout.Token);
    }

    public void Dispose()
    {
        Uploads.Dispose();
        Stub.Dispose();
        F.Dispose();
    }
}

public class UploadLinkParserTests
{
    private const string Ticket = StubIPath.Ticket;

    [Theory]
    [InlineData($"https://ipath.example.org/upload#{Ticket}", true)]
    [InlineData($"  https://ipath.example.org:8443/upload#{Ticket}\r\n", true)]
    [InlineData($"https://ipath.example.org/upload/#{Ticket}", true)]
    [InlineData($"http://ipath.example.org/upload#{Ticket}", false)]          // not https
    [InlineData($"http://127.0.0.1:5000/upload#{Ticket}", false)]             // plain http only when the caller allows it
    [InlineData("https://ipath.example.org/upload#ipt_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)]
    [InlineData("https://ipath.example.org/upload", false)]
    [InlineData($"https://ipath.example.org/other#{Ticket}", false)]
    [InlineData($"https://user:pw@ipath.example.org/upload#{Ticket}", false)]
    [InlineData($"https://ipath.example.org/upload?x=1#{Ticket}", false)]
    [InlineData($"https://ipath.example.org/up load#{Ticket}", false)]
    [InlineData("please paste https://ipath.example.org/upload#ipu_x", false)]
    [InlineData("", false)]
    public void Only_a_real_upload_link_is_accepted(string text, bool ok)
    {
        UploadLinkParser.Parse(text).Should().Match<UploadLink?>(l => (l != null) == ok);
    }

    [Fact]
    public void Loopback_http_needs_the_flag_and_a_very_long_text_is_no_link()
    {
        UploadLinkParser.Parse($"http://127.0.0.1:5000/upload#{Ticket}", allowLoopbackHttp: true).Should().NotBeNull();
        UploadLinkParser.Parse($"http://ipath.example.org/upload#{Ticket}", allowLoopbackHttp: true).Should().BeNull();
        UploadLinkParser.Parse(new string('a', 5000)).Should().BeNull();
    }

    [Fact]
    public void The_ticket_never_appears_when_the_link_is_printed()
    {
        var link = UploadLinkParser.Parse($"https://ipath.example.org/upload#{Ticket}")!;
        link.ToString().Should().NotContain(Ticket);
        link.BaseAddress.ToString().Should().Be("https://ipath.example.org/");
    }
}

public class LinkStoreTests
{
    [Fact]
    public void The_file_store_keeps_the_link_owner_only_and_deletes_it()
    {
        using var f = new Fixture();
        var store = new FileLinkStore(f.Paths.LinkFile);
        store.Load().Should().BeNull();
        store.Save("https://ipath.example.org/upload#abc");
        store.Load().Should().Be("https://ipath.example.org/upload#abc");
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(f.Paths.LinkFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        store.Delete();
        store.Load().Should().BeNull();
    }
}

public class ClipboardRuleTests
{
    [Fact]
    public void Only_a_link_is_taken_never_offered_again_after_No_and_cleared_after_use()
    {
        var board = new FakeClipboard { Text = "some patient text" };
        var rules = new LinkClipboard(board, allowLoopbackHttp: true);
        rules.HasOffer(linkInUse: false).Should().BeFalse();
        rules.Take().Should().BeNull();
        board.Clears.Should().Be(0);

        board.Text = $"\n http://127.0.0.1:1/upload#{StubIPath.Ticket}  \n";
        rules.HasOffer(linkInUse: true).Should().BeFalse("a link in use is not replaced behind the user's back");
        rules.HasOffer(linkInUse: false).Should().BeTrue();
        rules.Decline();
        rules.HasOffer(linkInUse: false).Should().BeFalse();
        rules.Take().Should().NotBeNull("the button still reads it when pressed");

        var link = rules.Take()!;
        board.Text = "something else was copied meanwhile";
        rules.ClearIfSame(link);
        board.Clears.Should().Be(0);
        board.Text = link.Text;
        rules.ClearIfSame(link);
        board.Clears.Should().Be(1);
    }
}

public class UploadTests
{
    [Fact]
    public async Task A_file_goes_in_pieces_is_checked_and_the_link_is_dropped_when_nothing_is_open()
    {
        using var u = new UploadFixture();
        (await u.Connect()).Ok.Should().BeTrue();
        u.Uploads.Info().Self!.CaseId.Should().Be(u.Stub.CaseId);
        u.Uploads.Info().Limits!.ChunkBytes.Should().Be(2048);
        var path = u.File("scan one.tif");

        u.Send(path);
        await u.Idle();

        var item = u.Uploads.Snapshot().Single();
        item.State.Should().Be(SendState.Done);
        item.FileId.Should().NotBeNull();
        u.Stub.Stored.Single().Name.Should().Be("scan one.tif");
        u.Stub.PutsPerIndex.Keys.Should().Equal(0, 1, 2, 3);      // 7000 bytes in pieces of 2048: a short last piece
        u.Store.Text.Should().BeNull("a link nothing needs is not kept, the active case included");
    }

    [Fact]
    public async Task The_ticket_is_only_in_the_header_and_nowhere_on_disk_or_in_the_log()
    {
        using var u = new UploadFixture();
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();

        u.Stub.Requests.Should().NotBeEmpty().And.OnlyContain(r => !r.Contains(StubIPath.Ticket) && !r.Contains("ipu_"));
        var files = Directory.EnumerateFiles(u.F.Paths.Root, "*", SearchOption.AllDirectories).Where(p => !p.EndsWith(".tif", StringComparison.Ordinal)).ToList();
        string.Join('\n', files.Select(File.ReadAllText)).Should().NotContain(StubIPath.Ticket);
        // The server's name is in the open uploads (a record belongs to one server) but never in a log.
        string.Join('\n', files.Where(p => p.Contains("logs", StringComparison.Ordinal)).Select(File.ReadAllText)).Should().NotContain("127.0.0.1");
    }

    [Fact]
    public async Task A_lost_connection_is_retried_and_only_missing_pieces_are_sent()
    {
        using var u = new UploadFixture(flaky: p => p.FailChunkPutNumber = 3);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();

        u.ShouldBeDone();
        u.Stub.Creates.Should().Be(1);
        u.Stub.PutsPerIndex.Values.Should().OnlyContain(n => n == 1);     // nothing sent twice, the third piece was lost and sent again after
    }

    [Fact]
    public async Task After_a_restart_the_open_upload_continues_with_the_stored_link()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 40);
        await u.Connect();
        var path = u.File("big.tif", 20000);
        u.Send(path);
        for (var i = 0; i < 400 && u.Stub.ChunkPuts < 2; i++)
        {
            await Task.Delay(10);
        }
        u.Uploads.StopSending();
        await u.Idle();
        var before = u.Stub.ChunkPuts;
        before.Should().BeInRange(2, 9);
        u.Store.Text.Should().NotBeNull("an upload is open, so the link is kept");

        // The program is closed and started again.
        u.Uploads.Dispose();
        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await u.Idle(restarted);

        restarted.Snapshot().Single().State.Should().Be(SendState.Done);
        u.Stub.Creates.Should().Be(1);
        u.Stub.PutsPerIndex.Values.Count(n => n == 2).Should().BeLessThanOrEqualTo(1, "only the piece that was in flight when the program stopped can go twice");
        u.Stub.PutsPerIndex.Keys.Count.Should().Be(10);
        converter.Snapshot().Should().ContainSingle(i => i.OutputPath == path);
        converter.Snapshot().Single().TargetKey.Should().Be(TargetKeys.Of($"127.0.0.1:{u.Stub.Port}", u.Stub.CaseId), "the restored file comes back for its own case");
        restarted.ActiveKey.Should().BeNull("after a start no remote case is active: the person chooses again");
        restarted.Dispose();
    }

    [Fact]
    public async Task A_link_that_ends_stops_everything_keeps_the_records_and_a_new_link_continues()
    {
        using var u = new UploadFixture(s => s.RevokeAfterChunkPuts = 2);
        await u.Connect();
        u.Send(u.File("a.tif"));
        u.Converter.AddFinished(u.File("b.tif", 3000), convertedHere: true, targetKey: u.Uploads.ActiveKey);
        u.Uploads.SendNow();
        await u.Idle();

        var items = u.Uploads.Snapshot();
        items.Should().OnlyContain(i => i.State == SendState.Stopped);
        items.Select(i => i.Error).Should().Contain(UploadError.LinkRefused);
        u.Uploads.Info().State.Should().Be(LinkState.Ended);
        u.Store.Text.Should().BeNull("an ended link is of no use and is removed");
        u.Stub.Stored.Should().BeEmpty();

        u.Stub.RevokeAfterChunkPuts = 0;      // the person made a new link for the same case
        (await u.Connect()).Ok.Should().BeTrue();
        await u.Idle();
        u.Uploads.Snapshot().Should().OnlyContain(i => i.State == SendState.Done);
        u.Stub.Creates.Should().Be(2);
        u.Stub.ChunkPuts.Should().Be(4 + 2, "4 pieces of the first file and 2 of the second, none sent twice");
    }

    [Fact]
    public async Task A_piece_that_arrives_different_is_sent_again()
    {
        using var u = new UploadFixture(s => s.ChunkMismatches = 1);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.ShouldBeDone();
        u.Stub.Creates.Should().Be(1);
    }

    [Fact]
    public async Task A_whole_file_that_does_not_match_is_sent_once_more_then_it_fails()
    {
        using var u = new UploadFixture(s => s.AlwaysHashMismatch = true);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        item.State.Should().Be(SendState.NotSent);
        item.Error.Should().Be(UploadError.ArrivedDifferent);
        u.Stub.Creates.Should().Be(2, "one new upload from the start, then it gives up");
    }

    [Fact]
    public async Task When_complete_loses_its_answer_the_file_is_not_sent_again_and_the_id_is_kept()
    {
        using var u = new UploadFixture(flaky: p => p.LoseCompleteAnswerOnce = true);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.ShouldBeDone();
        var item = u.Uploads.Snapshot().Single();
        item.FileId.Should().Be(u.Stub.Stored.Single().Id);
        u.Stub.Creates.Should().Be(1);
        u.Stub.PutsPerIndex.Values.Should().OnlyContain(n => n == 1);
    }

    [Fact]
    public async Task A_busy_answer_is_waited_out()
    {
        using var u = new UploadFixture(s => s.BusyAnswers = 2);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.ShouldBeDone();
        u.Stub.Creates.Should().Be(1);
    }

    [Fact]
    public async Task A_file_over_the_limit_makes_no_upload_at_all()
    {
        using var u = new UploadFixture(s => s.MaxFileBytes = 1000);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.OverFileLimit));
        u.Stub.Creates.Should().Be(0);
        u.Stub.ChunkPuts.Should().Be(0);
    }

    [Fact]
    public async Task A_refusal_that_keeps_the_session_keeps_the_record_and_the_link()
    {
        using var u = new UploadFixture(s => s.FailCompleteWith = (413, "Upload.QuotaExceeded"));
        await u.Connect();
        var path = u.File("a.tif");
        u.Send(path);
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.OverQuota));
        u.Store.Text.Should().NotBeNull("the case stays active; its refused file is not retried by itself, the user decides");
        u.Stub.PutsPerIndex.Count.Should().Be(4);

        u.Stub.FailCompleteWith = null;
        u.Uploads.Retry(path);
        await u.Idle();
        u.ShouldBeDone();
        u.Stub.Creates.Should().Be(1);
        u.Stub.PutsPerIndex.Values.Should().OnlyContain(n => n == 1);
    }

    [Fact]
    public async Task A_community_without_slide_upload_stops_sending_with_its_own_message()
    {
        using var u = new UploadFixture(s => s.FailCreateWith = "Slides.NotEnabled");
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.Stopped, UploadError.SlideUploadOff));
        UploadWords.For(UploadError.SlideUploadOff).Title.Should().Be("Slide upload is not switched on for this community or group.");
        u.Stub.ChunkPuts.Should().Be(0);
    }

    [Fact]
    public async Task A_file_that_changed_since_it_was_converted_is_never_sent()
    {
        using var u = new UploadFixture(s => s.RevokeAfterChunkPuts = 2);
        await u.Connect();
        var path = u.File("a.tif", 9000);
        u.Send(path);
        await u.Idle();                                         // stopped by the revoked link, the record stays
        u.Stub.Creates.Should().Be(1);

        File.WriteAllBytes(path, new byte[5000]);               // whatever is at that path now (maybe the original with its label picture)
        u.Stub.RevokeAfterChunkPuts = 0;
        await u.Connect();
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.FileChanged));
        u.Stub.Creates.Should().Be(1);
        u.Stub.ChunkPuts.Should().Be(2, "nothing more was sent");
        new UploadRecords(u.F.Paths.UploadsFile).All().Should().BeEmpty();
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        using var other = new StubIPath();
        using var u = new UploadFixture(s => s.RedirectSelfTo = $"http://127.0.0.1:{other.Port}/api/upload-link/self", production: true);
        var result = await u.Connect();
        result.Ok.Should().BeFalse();
        other.Requests.Should().BeEmpty("the ticket must not travel to another address");
        u.Uploads.Info().State.Should().Be(LinkState.None);
    }

    [Fact]
    public async Task A_link_that_is_not_a_link_is_refused_before_any_call()
    {
        using var u = new UploadFixture();
        var result = await u.Uploads.UseLinkAsync("https://ipath.example.org/cases/1");
        result.Ok.Should().BeFalse();
        result.Title.Should().Be("This is not an iPath upload link.");
        u.Stub.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Sending_overlaps_with_the_next_conversion()
    {
        using var u = new UploadFixture();
        await u.Connect();
        var first = u.F.Slide("first.svs");
        var second = u.F.Slide("second.svs", "behavior=slow");
        u.Converter.Add([first, second], u.Uploads.ActiveKey);
        u.Converter.ConvertAll();

        for (var i = 0; i < 600 && u.Stub.Stored.Count == 0; i++)
        {
            await Task.Delay(25);
        }
        u.Stub.Stored.Should().ContainSingle();
        u.Converter.Snapshot()[1].Status.Should().Be(SlideStatus.Converting, "the first Slide Scan was sent while the second still converts");
        u.Converter.CancelAll();
        await u.Converter.WaitIdleAsync(CancellationToken.None);
    }
}

/// <summary>The cases the independent review of CONV3 found (S1 to S7 and the nits worth a test).</summary>
public class UploadReviewFixTests
{
    [Fact]
    public async Task Open_uploads_of_one_server_are_never_sent_to_another_server_with_the_same_case_id()
    {
        using var u = new UploadFixture(s => s.RevokeAfterChunkPuts = 2);
        await u.Connect();
        u.Send(u.File("a.tif", 9000));
        await u.Idle();                                         // stopped, the record names the first server
        using var other = new StubIPath(caseId: u.Stub.CaseId);
        (await u.Uploads.UseLinkAsync(other.Link)).Ok.Should().BeTrue();
        await u.Idle();

        other.Requests.Where(r => r.StartsWith("PUT", StringComparison.Ordinal) || r.StartsWith("POST /api/cases", StringComparison.Ordinal)).Should().BeEmpty();
        u.Uploads.Targets().Should().HaveCount(2, "the case of the first server stays as an ended box that waits for its own link");
        u.Uploads.Targets().Single(t => t.State == LinkState.Ended).Host.Should().Be($"127.0.0.1:{u.Stub.Port}");
        u.Uploads.Snapshot().Single().State.Should().Be(SendState.Stopped);
        u.Uploads.Forget(u.Uploads.Targets().Single(t => t.State == LinkState.Ended).Key);
        u.Uploads.ForeignOpen.Should().Be(1, "without a box the open upload is only a record");

        u.Uploads.ForgetForeignOpenUploads();
        u.Uploads.Snapshot().Should().BeEmpty();
        new UploadRecords(u.F.Paths.UploadsFile).All().Should().BeEmpty();
    }

    [Fact]
    public async Task The_restore_of_a_stored_link_never_replaces_a_link_pasted_since()
    {
        using var u = new UploadFixture();
        var path = u.File("a.tif", 9000);
        var info = new FileInfo(path);
        new UploadRecords(u.F.Paths.UploadsFile).Put(new UploadRecord
        {
            Path = path, Size = info.Length, ModifiedTicks = info.LastWriteTimeUtc.Ticks, Sha256 = UploadFixture.Sha(path), Host = $"127.0.0.1:{u.Stub.Port}",
            CaseId = u.Stub.CaseId, UploadId = Guid.NewGuid(), ChunkSize = 2048, ChunkCount = 5, UploadExpiresOn = DateTimeOffset.UtcNow.AddHours(40),
        });
        var dead = $"http://127.0.0.1:1/upload#{StubIPath.Ticket}";      // nothing listens there: the restore keeps trying
        var key = TargetKeys.Of($"127.0.0.1:{u.Stub.Port}", u.Stub.CaseId);
        u.Store.Text = StoredLinks.Serialize([new StoredLink(key, dead)], key);
        var converter = u.F.Service();
        var restarted = u.NewService(converter);
        var restore = restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await Task.Delay(150);

        (await restarted.UseLinkAsync(u.Stub.Link)).Ok.Should().BeTrue();
        await restore.WaitAsync(TimeSpan.FromSeconds(20));
        restarted.Info().Host.Should().Be($"127.0.0.1:{u.Stub.Port}");
        restarted.Info().State.Should().Be(LinkState.Ready);
        restarted.Dispose();
    }

    [Theory]
    [InlineData("sha")]
    [InlineData("kind")]
    public async Task A_stored_answer_that_differs_is_not_sent_again_and_says_so(string what)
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
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();

        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.StoredDifferent));
        item.FileId.Should().NotBeNull("the file is in iPath, the id is kept");
        u.Stub.Creates.Should().Be(1, "no second copy");
        u.Stub.Stored.Should().ContainSingle();
        UploadWords.For(UploadError.StoredDifferent).Action.Should().Contain("delete");
        u.Uploads.Retry(item.Path);
        await u.Idle();
        u.Stub.Creates.Should().Be(1);
    }

    [Fact]
    public async Task A_failed_upload_is_dropped_or_kept_as_the_server_does_and_never_resent_by_a_restart()
    {
        // Not a slide: the server removed it, so the record goes.
        using (var u = new UploadFixture(s => s.FailCompleteWith = (422, "UploadLink.SlidesOnly")))
        {
            await u.Connect();
            u.Send(u.File("a.tif"));
            await u.Idle();
            u.Uploads.Snapshot().Single().Error.Should().Be(UploadError.NotASlide);
            new UploadRecords(u.F.Paths.UploadsFile).All().Should().BeEmpty();
        }

        // Quota: the session stays, but a restart shows it as "not sent" with its reason and does not send it by itself.
        using var q = new UploadFixture(s => s.FailCompleteWith = (413, "Upload.QuotaExceeded"));
        await q.Connect();
        q.Send(q.File("b.tif"));
        await q.Idle();
        q.Uploads.Dispose();
        var converter = q.F.Service();
        var restarted = q.NewService(converter);
        await restarted.RestoreAsync((p, k) => converter.AddFinished(p, targetKey: k));
        await q.Idle(restarted);
        var item = restarted.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.OverQuota));
        q.Stub.Creates.Should().Be(1);
        restarted.Dispose();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(2147483647L)]
    [InlineData(2048L)]            // below the server's smallest piece (1 MiB)
    public async Task A_chunk_size_outside_the_limits_is_refused_before_anything_is_sent(long answered)
    {
        using var u = new UploadFixture(s => s.ChunkSizeAnswer = answered, minChunkBytes: 1L << 20);
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        var item = u.Uploads.Snapshot().Single();
        (item.State, item.Error).Should().Be((SendState.NotSent, UploadError.Unexpected));
        u.Stub.ChunkPuts.Should().Be(0);
    }

    [Fact]
    public void A_look_alike_address_is_refused_and_the_host_is_shown_in_plain_ascii()
    {
        var cyrillicI = "ipath.example.org".Replace('i', 'і');           // a Cyrillic letter that looks like the Latin i
        UploadLinkParser.TryParse($"https://{cyrillicI}/upload#{StubIPath.Ticket}", false, out _).Should().Be(LinkParse.UnusualCharacters);
        UploadLinkParser.TryParse($"https://IPath.Example.org:8443/upload#{StubIPath.Ticket}", false, out var link).Should().Be(LinkParse.Ok);
        link!.Host.Should().Be("ipath.example.org:8443");
    }

    [Fact]
    public async Task A_server_code_with_a_line_break_cannot_forge_a_log_line_and_a_long_Retry_After_is_clamped()
    {
        using var u = new UploadFixture(s => s.FailCreateWith = "Evil\\nINFO fake line");
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.Uploads.Snapshot().Single().Detail.Should().Be("Http.413 (413)");

        using var v = new UploadFixture(s => s.TooManyAtOnceRetryAfter = "86400");
        await v.Connect();
        v.Send(v.File("b.tif"));
        for (var i = 0; i < 200 && v.Uploads.Snapshot().SingleOrDefault()?.State != SendState.Interrupted; i++)
        {
            await Task.Delay(25);
        }
        var waiting = v.Uploads.Snapshot().Single();
        waiting.State.Should().Be(SendState.Interrupted);
        (waiting.RetryAt!.Value - DateTimeOffset.UtcNow).Should().BeGreaterThan(TimeSpan.FromMinutes(30)).And.BeLessThan(TimeSpan.FromMinutes(61));
        v.Uploads.Retry(waiting.Path);                                         // "Try now"
        await v.Idle();
        v.ShouldBeDone();
    }

    [Fact]
    public async Task When_slide_upload_is_off_new_files_are_held_until_the_user_tries_again()
    {
        using var u = new UploadFixture(s => s.FailCreateWith = "Slides.NotEnabled");
        await u.Connect();
        u.Send(u.File("a.tif"));
        await u.Idle();
        u.Converter.AddFinished(u.File("b.tif", 3000), convertedHere: true, targetKey: u.Uploads.ActiveKey);    // converted later: not hashed, not sent
        await u.Idle();
        var items = u.Uploads.Snapshot();
        items.Should().OnlyContain(i => i.State == SendState.Stopped && i.Error == UploadError.SlideUploadOff);
        u.Stub.Requests.Count(r => r.StartsWith("POST /api/cases", StringComparison.Ordinal)).Should().Be(1, "only the first attempt; the file converted later was neither hashed nor sent");

        u.Stub.FailCreateWith = null;
        u.Uploads.SendNow();
        await u.Idle();
        u.Uploads.Snapshot().Should().OnlyContain(i => i.State == SendState.Done);
    }

    [Fact]
    public async Task Cancel_removes_the_record_and_tells_iPath_to_drop_the_half_upload()
    {
        using var u = new UploadFixture(s => s.ChunkDelayMs = 60);
        await u.Connect();
        var path = u.File("big.tif", 20000);
        u.Send(path);
        for (var i = 0; i < 200 && u.Stub.ChunkPuts < 2; i++)
        {
            await Task.Delay(10);
        }
        u.Uploads.CancelUpload(path);
        await u.Idle();
        for (var i = 0; i < 100 && !u.Stub.Requests.Any(r => r.StartsWith("DELETE", StringComparison.Ordinal)); i++)
        {
            await Task.Delay(20);
        }
        u.Stub.Requests.Should().Contain(r => r.StartsWith("DELETE /api/uploads/", StringComparison.Ordinal));
        new UploadRecords(u.F.Paths.UploadsFile).All().Should().BeEmpty();
        u.Uploads.Snapshot().Single().State.Should().Be(SendState.Stopped);
    }

    [Fact]
    public void The_data_folder_and_the_open_uploads_are_owner_only_on_Linux()
    {
        using var f = new Fixture();
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        File.GetUnixFileMode(f.Paths.Root).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        new UploadRecords(f.Paths.UploadsFile).Put(new UploadRecord { Path = "/x/a.tif" });
        File.GetUnixFileMode(f.Paths.UploadsFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
