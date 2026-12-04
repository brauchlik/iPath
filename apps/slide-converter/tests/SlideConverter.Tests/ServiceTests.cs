namespace SlideConverter.Tests;

public class ServiceTests
{
    [Fact]
    public async Task Names_are_the_users_choice_and_nothing_is_overwritten()
    {
        using var f = new Fixture();
        var service = f.Service();
        var a = f.Slide("CASE-42.svs");
        var b = f.Slide("other.svs");
        service.Add([a, b, Path.Combine(f.Slides, "notes.txt")]).Rejected.Should().HaveCount(1);

        service.Snapshot().Select(i => i.OutputName).Should().Equal("CASE-42", "other");
        service.UseNeutralName(service.Snapshot()[1].Id);
        service.Snapshot()[1].OutputName.Should().Be("slide-001");
        service.UseOriginalName(service.Snapshot()[0].Id);
        service.SetName(service.Snapshot()[1].Id, "my name.tif");
        File.WriteAllText(Path.Combine(f.Slides, "CASE-42.dzi.zip"), "already here");

        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var items = service.Snapshot();
        items.Should().OnlyContain(i => i.Status == SlideStatus.Done);
        Path.GetFileName(items[0].OutputPath).Should().Be("CASE-42 (2).dzi.zip");
        Path.GetFileName(items[1].OutputPath).Should().Be("my name.dzi.zip");
        File.ReadAllText(Path.Combine(f.Slides, "CASE-42.dzi.zip")).Should().Be("already here");
    }

    [Fact]
    public async Task A_failed_slide_does_not_stop_the_batch_and_can_be_tried_again()
    {
        using var f = new Fixture();
        var service = f.Service();
        var bad = f.Slide("bad.svs", "behavior=fail");
        service.Add([bad, f.Slide("good.svs")]);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var items = service.Snapshot();
        items[0].Status.Should().Be(SlideStatus.Failed);
        items[1].Status.Should().Be(SlideStatus.Done);

        File.WriteAllText(bad, "behavior=ok\n");
        service.Retry(items[0].Id);
        await service.WaitIdleAsync(CancellationToken.None);
        service.Snapshot()[0].Status.Should().Be(SlideStatus.Done);
    }

    [Fact]
    public async Task Cancel_of_the_running_slide_then_the_next_one_runs()
    {
        using var f = new Fixture();
        var service = f.Service();
        service.Add([f.Slide("slow.svs", "behavior=slow"), f.Slide("next.svs")]);
        service.ConvertAll();
        for (var i = 0; i < 100 && service.Snapshot()[0].Status != SlideStatus.Converting; i++)
        {
            await Task.Delay(50);
        }
        await Task.Delay(1000);
        service.Cancel(service.Snapshot()[0].Id);
        await service.WaitIdleAsync(CancellationToken.None);
        service.Snapshot().Select(i => i.Status).Should().Equal(SlideStatus.Cancelled, SlideStatus.Done);
    }

    [Fact]
    public async Task An_empty_name_is_not_converted_and_says_why()
    {
        using var f = new Fixture();
        var service = f.Service();
        service.Add([f.Slide("a.svs")]);
        service.SetName(service.Snapshot()[0].Id, "???");
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var item = service.Snapshot()[0];
        item.Status.Should().Be(SlideStatus.Failed);
        item.Note.Should().Contain("file name");
    }

    [Fact]
    public void Quality_and_output_folder_are_remembered()
    {
        using var f = new Fixture();
        var first = f.Service();
        first.SetQuality(Quality.Smaller);
        first.SetOutputFolder(Path.Combine(f.Root, "elsewhere"));
        var second = f.Service();
        second.Quality.Should().Be(Quality.Smaller);
        second.OutputFolder.Should().EndWith("elsewhere");
    }

    [Fact]
    public async Task The_log_holds_no_file_names()
    {
        using var f = new Fixture();
        var service = f.Service();
        service.Add([f.Slide("Mueller-Hans-1957.svs", "behavior=fail")]);
        service.ConvertAll();
        await service.WaitIdleAsync(CancellationToken.None);
        var text = string.Concat(Directory.GetFiles(f.Paths.Logs).Select(File.ReadAllText));
        text.Should().Contain("failed kind=").And.NotContain("Mueller").And.NotContain(f.Root);
    }
}
