using SlideConverter.Testing;

namespace SlideConverter.Tests;

/// <summary>
/// The upload against a real iPath (built from main, on its own port, with a throw-away database). Runs only when the
/// developer gives a link: SLIDECONV_IT_LINK = an upload link of a draft case on that server (plain http on the own
/// computer is accepted in a Debug build). The file is synthetic: the header of a pyramid TIFF plus random bytes, no patient data.
/// SLIDECONV_IT_RESULT (optional) = a file the result (id and hash) is written to. The second test needs a second link (SLIDECONV_IT_LINK2) of another draft case and
/// SLIDECONV_IT_RESULT2 (optional) = a file the three results are written to.
/// </summary>
public class RealIPathTests
{
    [Fact]
    public async Task A_file_is_sent_in_pieces_continues_after_a_break_and_a_restart_and_is_checked()
    {
        var link = Environment.GetEnvironmentVariable("SLIDECONV_IT_LINK");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(link), "No iPath link given (SLIDECONV_IT_LINK).");
        using var f = new Fixture();
        var path = Path.Combine(f.Slides, "synthetic test scan.tif");
        TestTiff.Write(path, TestTiff.Pyramid(4096, 3072));
        var padding = new byte[3_600_000];
        new Random(7).NextBytes(padding);
        await using (var append = new FileStream(path, FileMode.Append))
        {
            await append.WriteAsync(padding);
        }
        var sha = UploadFixture.Sha(path);
        var store = new FileLinkStore(f.Paths.LinkFile);

        // First run: the connection breaks at the third piece and the program is closed while it waits to try again.
        var plan = new FlakyPlan { FailChunkPutNumber = 3 };
        var converter = f.Service();
        var first = new UploadService(converter, f.Paths, store, f.Log, new UploadOptions
        {
            AllowLoopbackHttp = true,
            RetryDelay = _ => TimeSpan.FromMinutes(5),
            ClientFactory = l => new IPathClient(l, "test", new FlakyHandler(plan)),
        });
        (await first.UseLinkAsync(link)).Ok.Should().BeTrue();
        converter.AddFinished(path, convertedHere: true, targetKey: first.ActiveKey);
        first.SendNow();
        for (var i = 0; i < 400 && first.Snapshot().SingleOrDefault()?.State != SendState.Interrupted; i++)
        {
            await Task.Delay(50);
        }
        first.Snapshot().Single().State.Should().Be(SendState.Interrupted);
        first.Snapshot().Single().Piece.Should().Be(2);
        store.Load().Should().NotBeNull("an upload is open, so the link is kept");
        first.Dispose();

        // Second run: a new program start. The link is read back, the open upload asks iPath what it has and sends the rest.
        var converter2 = f.Service();
        using var second = new UploadService(converter2, f.Paths, store, f.Log, new UploadOptions { AllowLoopbackHttp = true });
        await second.RestoreAsync((p, k) => converter2.AddFinished(p, targetKey: k));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await second.WaitIdleAsync(timeout.Token);

        var item = second.Snapshot().Single();
        item.State.Should().Be(SendState.Done, $"error={item.Error} detail={item.Detail}");
        item.FileId.Should().NotBeNull();
        StoredLinks.Parse(store.Load()).Links.Should().BeEmpty("nothing is open any more, and the active case is never kept");
        second.ActiveKey.Should().BeNull("after a start no remote case is active");
        if (Environment.GetEnvironmentVariable("SLIDECONV_IT_RESULT") is { Length: > 0 } result)
        {
            File.WriteAllText(result, $"{item.FileId} {sha} pieces={item.Pieces}\n");
        }
    }

    [Fact]
    public async Task Two_cases_three_Slide_Scans_in_an_interleaved_order_one_moved_and_a_broken_connection()
    {
        var link1 = Environment.GetEnvironmentVariable("SLIDECONV_IT_LINK");
        var link2 = Environment.GetEnvironmentVariable("SLIDECONV_IT_LINK2");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(link1) && !string.IsNullOrWhiteSpace(link2), "No two iPath links given (SLIDECONV_IT_LINK and SLIDECONV_IT_LINK2).");
        using var f = new Fixture();
        var plan = new FlakyPlan { FailChunkPutNumber = 3 };
        var converter = f.Service();
        using var uploads = new UploadService(converter, f.Paths, new FileLinkStore(f.Paths.LinkFile), f.Log, new UploadOptions
        {
            AllowLoopbackHttp = true,
            RetryDelay = _ => TimeSpan.FromMilliseconds(200),
            ClientFactory = l => new IPathClient(l, "test", new FlakyHandler(plan)),
        });
        (await uploads.UseLinkAsync(link1)).Ok.Should().BeTrue();
        var caseA = uploads.ActiveKey!;
        (await uploads.UseLinkAsync(link2)).Ok.Should().BeTrue();
        var caseB = uploads.ActiveKey!;
        caseB.Should().NotBe(caseA);
        uploads.Targets().Select(t => t.Self.CaseTitle).Should().OnlyContain(t => !string.IsNullOrEmpty(t), "this iPath sends the title");

        string Make(string name, int seed)
        {
            var path = Path.Combine(f.Slides, name);
            TestTiff.Write(path, TestTiff.Pyramid(4096, 3072));
            var padding = new byte[2_600_000 + (seed * 100_000)];
            new Random(seed).NextBytes(padding);
            using var append = new FileStream(path, FileMode.Append);
            append.Write(padding);
            return path;
        }
        var one = Make("scan one.tif", 1);
        var two = Make("scan two.tif", 2);
        var three = Make("scan three.tif", 3);
        // Interleaved: case A, case B, case A; the third is then moved to case B while the first is still sending.
        converter.AddFinished(one, convertedHere: true, targetKey: caseA);
        converter.AddFinished(two, convertedHere: true, targetKey: caseB);
        converter.AddFinished(three, convertedHere: true, targetKey: caseA);
        uploads.MoveItem(three, caseB, confirmed: false).Should().Be(MoveResult.Moved);
        converter.SetTarget(converter.Snapshot().Single(i => i.OutputPath == three).Id, caseB);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await uploads.WaitIdleAsync(timeout.Token);
        var items = uploads.Snapshot();
        items.Should().OnlyContain(i => i.State == SendState.Done, string.Join(", ", items.Select(i => $"{i.State}/{i.Error}/{i.Detail}")));
        plan.Puts.Should().BeGreaterThan(8, "the broken piece was sent again");
        if (Environment.GetEnvironmentVariable("SLIDECONV_IT_RESULT2") is { Length: > 0 } result)
        {
            File.WriteAllLines(result, items.Select(i => $"{(i.TargetKey == caseA ? "A" : "B")} {i.FileName} {i.FileId} {UploadFixture.Sha(i.Path)}"));
        }
    }

    /// <summary>
    /// A real conversion (real vips, a public sample: SLIDECONV_IT_SAMPLE_NDPI and the engine variables of RealEngineTests) sent to a real iPath
    /// through SLIDECONV_IT_LINK. The upload service accepts the file as "done" only when iPath says it stored a slide (kind Wsi): a plain zip would stop it.
    /// SLIDECONV_IT_RESULT3 (optional) = a file the id, the sizes and the times are written to.
    /// </summary>
    [Fact]
    public async Task A_real_conversion_is_sent_to_iPath_which_takes_it_as_a_slide()
    {
        var link = Environment.GetEnvironmentVariable("SLIDECONV_IT_LINK");
        var sample = Environment.GetEnvironmentVariable("SLIDECONV_IT_SAMPLE_NDPI");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(link) && sample is not null && File.Exists(sample) && Environment.GetEnvironmentVariable("SLIDECONV_VIPS") is not null,
            "No iPath link or real engine given (SLIDECONV_IT_LINK, SLIDECONV_IT_SAMPLE_NDPI, SLIDECONV_VIPS).");
        using var f = new Fixture();
        var engines = EngineSet.Locate(new EngineManifest { Components = [] }, new EngineStore(f.Paths.Engines));
        var converter = f.Service();
        var output = Path.Combine(f.Root, "sample.dzi.zip");
        var made = await f.Pipeline(engines: engines, options: new PipelineOptions())
            .RunAsync(new ConversionRequest(sample!, output, Quality.Smaller), Fixture.NoProgress, CancellationToken.None);
        made.Outcome.Should().Be(Outcome.Done, made.Detail);
        var sha = UploadFixture.Sha(output);

        using var uploads = new UploadService(converter, f.Paths, new FileLinkStore(f.Paths.LinkFile), f.Log, new UploadOptions { AllowLoopbackHttp = true });
        (await uploads.UseLinkAsync(link)).Ok.Should().BeTrue();
        var started = DateTime.UtcNow;
        converter.AddFinished(output, convertedHere: true, targetKey: uploads.ActiveKey);
        uploads.SendNow();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        await uploads.WaitIdleAsync(timeout.Token);
        var item = uploads.Snapshot().Single();
        item.State.Should().Be(SendState.Done, $"error={item.Error} detail={item.Detail}");
        if (Environment.GetEnvironmentVariable("SLIDECONV_IT_RESULT3") is { Length: > 0 } result)
        {
            File.WriteAllText(result, $"{item.FileId} {sha} bytes={made.OutputBytes} quality={made.Quality} convert_s={made.Elapsed.TotalSeconds:F0} upload_s={(DateTime.UtcNow - started).TotalSeconds:F0}\n");
        }
    }
}
