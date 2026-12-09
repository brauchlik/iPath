namespace SlideConverter.Tests;

public class PipelineTests
{
    private static ConversionRequest Request(Fixture f, string source, string name = "out") =>
        new(source, Path.Combine(f.Root, "out", name + ".dzi.zip"), Quality.Same);

    [Fact]
    public async Task Svs_is_converted_and_the_result_passes_the_check()
    {
        using var f = new Fixture();
        var steps = new List<StepInfo>();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("a.svs")), new Progress<StepInfo>(steps.Add), CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        File.Exists(Request(f, "").OutputPath).Should().BeTrue();
        OutputCheck.Verify(Request(f, "").OutputPath).Ok.Should().BeTrue();
        for (var i = 0; i < 100 && !(steps.Any(s => s.Percent >= 0.5) && steps.Any(s => s.Step == 4)); i++)
        {
            await Task.Delay(30);                       // Progress<T> delivers on another thread
        }
        steps.Select(s => s.Step).Distinct().Should().Equal(1, 2, 3, 4);
        steps.Where(s => s.Percent is not null).Max(s => s.Percent).Should().BeGreaterThan(0.5, "the progress of the engine reaches the window (the very last line may still be on its way)");
    }

    [Fact]
    public async Task Vsi_goes_through_unpacking_and_writing()
    {
        using var f = new Fixture();
        var steps = new List<StepInfo>();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("b.vsi")), new Progress<StepInfo>(steps.Add), CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        await Task.Delay(50);
        steps.Select(s => s.Step).Distinct().Should().Equal(1, 2, 3, 4, 5);
        steps.Single(s => s.Step == 2).Percent.Should().BeNull("Bio-Formats reports no percentage, so none is shown");
    }

    [Fact]
    public async Task A_vsi_without_its_folder_says_so()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("c.vsi", companion: false)), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.CompanionFolderMissing);
    }

    [Theory]
    [InlineData("n.ndpi")]
    [InlineData("m.mrxs")]
    public async Task Ndpi_and_Mrxs_take_the_same_four_steps_as_Svs(string name)
    {
        using var f = new Fixture();
        var steps = new List<StepInfo>();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide(name)), new Progress<StepInfo>(steps.Add), CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done, result.Detail);
        OutputCheck.Verify(Request(f, "").OutputPath).Ok.Should().BeTrue();
        await Task.Delay(50);
        steps.Select(s => s.Step).Distinct().Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task A_mrxs_without_its_folder_says_so_and_a_vsi_folder_does_not_count()
    {
        using var f = new Fixture();
        var source = f.Slide("m.mrxs", companion: false);
        Directory.CreateDirectory(Path.Combine(f.Slides, "_m_"));
        var result = await f.Pipeline().RunAsync(Request(f, source), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.MrxsFolderMissing);
        PlainWords.For(ErrorKind.MrxsFolderMissing).Title.Should().Contain(".mrxs");
    }

    [Fact]
    public async Task A_vsi_with_no_series_is_unsupported()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("d.vsi", "behavior=no-series")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.Unsupported);
    }

    [Theory]
    [InlineData("behavior=exif-tile")]
    [InlineData("behavior=missing-tile")]
    public async Task A_result_that_fails_the_check_is_thrown_away(string spec)
    {
        using var f = new Fixture();
        var request = Request(f, f.Slide("e.svs", spec));
        // A tile that is missing is only a defect when empty tiles are not being skipped: with skipping on, a tile vips did not write is by definition an empty one
        // and is filled in (BlankTileTests). The check itself still refuses a zip with a hole (OutputCheckTests).
        var options = spec.Contains("missing-tile", StringComparison.Ordinal) ? new PipelineOptions { FreeSpace = _ => long.MaxValue, SkipBlanks = 0 } : null;
        var result = await f.Pipeline(options).RunAsync(request, Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.CheckFailed);
        File.Exists(request.OutputPath).Should().BeFalse();
        Directory.GetFiles(Path.GetDirectoryName(request.OutputPath)!).Should().BeEmpty("the partial file is removed");
    }

    [Fact]
    public async Task Engine_output_in_the_details_carries_no_file_or_folder_names()
    {
        using var f = new Fixture();
        var source = f.Slide("patient-slide.svs", "behavior=fail");
        var result = await f.Pipeline().RunAsync(Request(f, source), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Failed);
        result.Detail.Should().Contain("<input>").And.NotContain("patient-slide").And.NotContain(f.Slides);
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty("the job folder is deleted after a failure");
    }

    [Fact]
    public async Task Out_of_memory_is_recognised()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("m.vsi", "behavior=memory")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.OutOfMemory);
    }

    [Fact]
    public async Task Not_enough_space_stops_before_any_work()
    {
        using var f = new Fixture();
        var result = await f.Pipeline(new PipelineOptions { FreeSpace = _ => 1000 })
            .RunAsync(Request(f, f.Slide("big.svs", "width=80000 height=60000")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.NotEnoughSpace);
        Directory.Exists(Path.Combine(f.Root, "out")).Should().BeTrue();
        Directory.GetFiles(Path.Combine(f.Root, "out")).Should().BeEmpty();
    }

    [Fact]
    public async Task Cancel_stops_the_engine_and_leaves_nothing_behind()
    {
        using var f = new Fixture();
        using var cts = new CancellationTokenSource();
        var request = Request(f, f.Slide("slow.svs", "behavior=slow"));
        var run = f.Pipeline().RunAsync(request, Fixture.NoProgress, cts.Token);
        await Task.Delay(1500);
        await cts.CancelAsync();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(20));
        result.Outcome.Should().Be(Outcome.Cancelled);
        Directory.GetDirectories(f.Paths.Work).Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_engine_part_is_named()
    {
        using var f = new Fixture();
        var result = await f.Pipeline(engines: new EngineSet(null, null, null, null))
            .RunAsync(Request(f, f.Slide("x.svs")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.EngineMissing);
    }

    [Fact]
    public async Task Brackets_in_a_name_are_refused_because_vips_reads_them_as_options()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("a[1].svs")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.NameHasBrackets);
    }

    [Fact]
    public async Task The_runner_splits_carriage_return_progress_and_times_out()
    {
        using var f = new Fixture();
        var lines = new List<string>();
        var ok = await new ProcessRunner().RunAsync(
            new ProcessSpec(f.Engines.Vips!, ["dzsave", f.Slide("p.svs"), Path.Combine(f.Root, "p")]), lines.Add, CancellationToken.None);
        ok.Success.Should().BeTrue();
        lines.Count(l => l.Contains("% complete")).Should().Be(10);

        var slow = await new ProcessRunner().RunAsync(
            new ProcessSpec(f.Engines.Vips!, ["-f", "width", f.Slide("q.svs", "behavior=slow")], Timeout: TimeSpan.FromMilliseconds(800)), null, CancellationToken.None);
        slow.TimedOut.Should().BeTrue();
    }
}

public class PipelineReviewFixTests
{
    private static ConversionRequest Request(Fixture f, string source) => new(source, Path.Combine(f.Root, "out", "r.dzi.zip"), Quality.Same);

    [Fact]
    public void The_Bio_Formats_info_call_asks_for_no_format_specific_metadata() =>
        ConversionPipeline.BioFormatsInfoArguments(1024, "x.jar", "in.vsi").Should().Contain("-nometa");

    [Fact]
    public async Task Scanner_metadata_printed_by_Bio_Formats_never_reaches_the_details()
    {
        using var f = new Fixture();
        var result = await f.Pipeline().RunAsync(Request(f, f.Slide("meta.vsi", "behavior=meta-fail")), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Failed);
        result.Detail.Should().Contain("RuntimeException").And.NotContain("4711").And.NotContain("X-99-1234");
    }

    [Fact]
    public void Redact_replaces_a_one_or_two_character_file_name_as_a_whole_word_only()
    {
        var request = new ConversionRequest("/data/A1.svs", "/out/x.dzi.zip", Quality.Same);
        var text = ConversionPipeline.Redact(["cannot read A1.svs", "tile A10 of 20 and A1", "ok"], request, "/work/job");
        text.Should().Contain("cannot read <input>").And.Contain("A10").And.NotContain("A1.svs");
    }

    [Fact]
    public void Redact_also_hides_the_name_Java_was_given()
    {
        var request = new ConversionRequest("/data/Mueller.vsi", "/out/x.dzi.zip", Quality.Same);
        ConversionPipeline.Redact(["reading /short/MUELLE~1.VSI now"], request, "/work/job", ["/short/MUELLE~1.VSI"])
            .Should().NotContain("MUELLE").And.NotContain("/short");
    }

    [Fact]
    public async Task A_name_that_Java_cannot_be_given_says_so()
    {
        using var f = new Fixture();
        var picky = new JavaPaths(p => !p.Contains('ü'), _ => null);
        var result = await f.Pipeline(javaPaths: picky).RunAsync(Request(f, f.Slide("Müller.vsi")), Fixture.NoProgress, CancellationToken.None);
        result.Error.Should().Be(ErrorKind.NameNeedsSimpleCharacters);
        (await f.Pipeline(javaPaths: picky).RunAsync(Request(f, f.Slide("plain.vsi")), Fixture.NoProgress, CancellationToken.None)).Outcome.Should().Be(Outcome.Done);
    }

    [Fact]
    public void Java_paths_use_the_short_folder_but_never_a_short_file_name()
    {
        var paths = new JavaPaths(p => !p.Contains('Ж'), folder => folder.Replace("Ж", "SHORT"));
        paths.For("/data/Ж/a.vsi").Should().Be("/data/SHORT/a.vsi");
        paths.For("/data/x/Ж.vsi").Should().BeNull("the companion folder is found by the file's own name");
        paths.For("/data/x/a.vsi").Should().Be("/data/x/a.vsi");
        new JavaPaths(p => !p.Contains('Ж'), _ => null).For("/data/Ж/a.vsi").Should().BeNull();
    }

    [Fact]
    public async Task The_partial_file_is_listed_while_it_is_written_and_unlisted_afterwards()
    {
        using var f = new Fixture();
        var registry = new PartialRegistry(f.Paths.PartialsFile);
        var result = await f.Pipeline(partials: registry).RunAsync(Request(f, f.Slide("p.svs")), Fixture.NoProgress, CancellationToken.None);
        result.Outcome.Should().Be(Outcome.Done);
        File.Exists(f.Paths.PartialsFile).Should().BeFalse("nothing is being written any more");
    }

    [Fact]
    public void A_partial_file_left_by_a_killed_run_is_deleted_at_the_next_start()
    {
        using var f = new Fixture();
        var left = Path.Combine(f.Slides, "~slideconv-abcd1234.part.dzi.zip");
        File.WriteAllText(left, "patient pixels");
        var kept = Path.Combine(f.Slides, "keep.dzi.zip");
        File.WriteAllText(kept, "not on the list");
        new PartialRegistry(f.Paths.PartialsFile).Add(left);
        new PartialRegistry(f.Paths.PartialsFile).DeleteLeftovers().Should().Be(1);
        File.Exists(left).Should().BeFalse();
        File.Exists(kept).Should().BeTrue();
        File.Exists(f.Paths.PartialsFile).Should().BeFalse();
    }

    [Fact]
    public async Task Java_options_from_the_environment_are_removed_for_the_engine()
    {
        using var f = new Fixture();
        var lines = new List<string>();
        var spec = new ProcessSpec(f.Engines.Vips!, ["--print-env", "JAVA_TOOL_OPTIONS"],
            Environment: new Dictionary<string, string> { ["JAVA_TOOL_OPTIONS"] = "-javaagent:evil.jar" },
            RemoveEnvironment: ["JAVA_TOOL_OPTIONS"]);
        await new ProcessRunner().RunAsync(spec, lines.Add, CancellationToken.None);
        lines.Should().Equal("<unset>");
        lines.Clear();
        await new ProcessRunner().RunAsync(spec with { RemoveEnvironment = null }, lines.Add, CancellationToken.None);
        lines.Should().Equal("-javaagent:evil.jar");
    }
}
