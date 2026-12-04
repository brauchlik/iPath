using System.Security.Cryptography;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// PLAY1: the review playbook a content run writes. Synthetic texts only, each marked so a leak shows.
public abstract class LegacyReviewPlaybookTests : IDisposable
{
    private readonly ApiFactory _factory;
    private readonly LegacyContent _content;
    private readonly List<string> _folders = [];

    protected LegacyReviewPlaybookTests(LegacyContentImportFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        _factory = fixture.Factory;
        _content = fixture.Content;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var folder in _folders.Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_FeaturesPresent_WritesOutsideTheRepoAndTheFilesRootWithIdsAndLinksOnly()
    {
        var s = await FeatureSceneAsync();
        var folder = NewFolder();

        var report = await RunAsync(s.Group, folder, examples: 2);

        report.ExitCode.Should().Be(0);
        report.PlaybookWriteFailed.Should().Be(0);
        report.PlaybookFile.Should().Be(LegacyReviewPlaybook.FileNameOf(report.RunId));
        var path = Path.Combine(folder, report.PlaybookFile!);
        File.Exists(path).Should().BeTrue();
        WorkingTree.Contains(path).Should().BeFalse();
        path.Should().NotStartWith(_factory.FilesRoot);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes.Take(3).Should().NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, "UTF-8 without a BOM");
        var text = await File.ReadAllTextAsync(path, Ct);

        text.Should().NotContain(s.Marker, "no title, caption, comment text, name or file name is written");
        text.Should().Contain($"{ApiFactory.PublicBaseUrl}cases/");
        Examples(text, "Short caption as title").Should().HaveCount(2, "at most N examples").And.OnlyContain(l => l.Contains("(Image)", StringComparison.Ordinal));
        Examples(text, "Short caption as title").Select(LegacyIdOf).Should().Equal(s.ShortCaptions.Order().Take(2), "the first by legacy id");
        LegacyIdsOf(text, "Long caption as description").Should().Equal(s.LongCaption);
        LegacyIdsOf(text, "Image comment").Should().Equal(s.ImageComment);
        LegacyIdsOf(text, "Magnification").Should().Equal(s.Magnified);
        LegacyIdsOf(text, "File document").Should().Equal(s.File);
        LegacyIdsOf(text, "Folder").Should().Contain(s.Folder).And.HaveCount(2, "the scene's own root folder is the other");
        LegacyIdsOf(text, "Nested folder").Should().Equal(s.NestedFolder);
        LegacyIdsOf(text, "External slide").Should().Contain(s.Slide).And.HaveCount(2, "the scene's own slide is the other");
        text.Should().Contain("## Skipped items (counts only, no examples)").And.Contain("## Big and small case");
        var (big, small) = (Examples(text, "Big and small case")[0], Examples(text, "Big and small case")[1]);
        LegacyIdOf(big).Should().Be(s.BigCase);
        big.Should().Contain("big");
        small.Should().Contain("small");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NothingOfAFeature_ListsItAsNoExamples()
    {
        var s = await FeatureSceneAsync();

        var report = await RunAsync(s.Group, NewFolder(), examples: 3);

        var text = await File.ReadAllTextAsync(Path.Combine(_folders[^1], report.PlaybookFile!), Ct);
        Examples(text, "Image on the share").Should().BeEmpty();
        text.Should().Contain("## Image on the share\n\nNo examples in this run.".ReplaceLineEndings());
        text.Should().Contain("image(s) written in this run are not checked");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_OverwrittenAndRestoredRows_AreListedWithTheirIds()
    {
        var s = await FeatureSceneAsync();
        await RunAsync(s.Group, NewFolder(), examples: 3);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == s.BigCase).Edit("My own title", null, "Biopsy", null, _factory.Time.GetUtcNow()), Ct);
        await _factory.SaveAsync(db => db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == s.Slide)), Ct);
        await _factory.WithDbContextAsync(async db => await db.CaseImages.ExecuteUpdateAsync(u => u.SetProperty(i => i.ImportStatus, LegacyImageStatus.OnShare), Ct));
        await _content.ExecuteAsync($"UPDATE objects SET sort_nr = sort_nr + 100 WHERE id = {s.ShortCaptions[0]}", Ct);

        var report = await RunAsync(s.Group, NewFolder(), examples: 10);

        var text = await File.ReadAllTextAsync(Path.Combine(_folders[^1], report.PlaybookFile!), Ct);
        LegacyIdsOf(text, "Overwritten (ChangedHere)").Should().Equal(s.BigCase);
        LegacyIdsOf(text, "Restored").Should().Equal(s.Slide);
        LegacyIdsOf(text, "Image on the share").Should().Contain(s.ShortCaptions[0]);
        text.Should().NotContain("not checked against the legacy image share");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Estimate_WritesNoPlaybook()
    {
        var s = await FeatureSceneAsync();
        var folder = NewFolder();

        var report = await RunAsync(s.Group, folder, examples: 3, estimate: true);

        report.PlaybookFile.Should().BeNull();
        report.PlaybookWriteFailed.Should().Be(0);
        Directory.GetFiles(folder).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_WithoutPlaybookRequest_WritesNone()
    {
        var s = await FeatureSceneAsync();
        var folder = NewFolder();

        var report = await RunAsync(s.Group, folder, examples: null);

        report.PlaybookFile.Should().BeNull();
        Directory.GetFiles(folder).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SecondRun_WritesASecondFileAndLeavesTheFirstAlone()
    {
        var s = await FeatureSceneAsync();
        var folder = NewFolder();
        var first = await RunAsync(s.Group, folder, examples: 3);
        var firstPath = Path.Combine(folder, first.PlaybookFile!);
        var firstHash = SHA256.HashData(await File.ReadAllBytesAsync(firstPath, Ct));

        var second = await RunAsync(s.Group, folder, examples: 3);

        second.PlaybookFile.Should().NotBe(first.PlaybookFile);
        Directory.GetFiles(folder).Should().HaveCount(2);
        SHA256.HashData(await File.ReadAllBytesAsync(firstPath, Ct)).Should().Equal(firstHash);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CancelledAfterTheFirstBatch_ReturnsWithThePlaybookCountedAsFailed()
    {
        var s = await FeatureSceneAsync();
        var folder = NewFolder();
        using (var scope = _factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", [s.Group]), Ct)).Complete.Should().BeTrue();
        }

        using var cancel = new CancellationTokenSource();
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        hooks.AfterBatch = (_, _) =>
        {
            cancel.Cancel();
            return Task.CompletedTask;
        };
        LegacyContentReport report;
        try
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            report = await scope.ServiceProvider.GetRequiredService<LegacyContentImport>()
                .RunAsync(new LegacyContentRequest("test-operator", [s.Group], PlaybookExamples: 3, PlaybookFolder: folder), null, cancel.Token);
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        report.Cancelled.Should().BeTrue();
        report.PlaybookFile.Should().BeNull();
        report.PlaybookWriteFailed.Should().Be(1);
        Directory.GetFiles(folder).Should().BeEmpty("no half-written file is left");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Recorder_MoreRowsThanTheLimit_KeepsTheLowestIdsPerBucketAndNothingElse()
    {
        var rows = new LegacyRunRows { Limit = LegacyRunRows.LimitFor(1) };
        var ids = Enumerable.Range(1, 5_000).OrderBy(_ => Guid.NewGuid()).ToList();

        foreach (var id in ids)
        {
            rows.Note("Image", id, iPath.Domain.LegacyImport.LegacyRowOutcome.Imported);
            rows.Note("Image", id, iPath.Domain.LegacyImport.LegacyRowOutcome.Updated, "ChangedHere");
        }

        rows.Rows.Should().HaveCount(2 * LegacyRunRows.MinimumLimit);
        rows.Rows.Where(r => r.Reason is null).Select(r => r.LegacyId).Order().Should().Equal(Enumerable.Range(1, LegacyRunRows.MinimumLimit));
        new LegacyRunRows().Rows.Should().BeEmpty();
        var unlimited = new LegacyRunRows();
        unlimited.Note("Case", 1, iPath.Domain.LegacyImport.LegacyRowOutcome.Imported);
        unlimited.Rows.Should().BeEmpty("a limit of 0 records nothing");
        LegacyRunRows.LimitFor(10).Should().Be(200);
        LegacyRunRows.LimitFor(10).Should().BeLessThanOrEqualTo(LegacyRunRows.LimitFor(1_000));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NoFolderGiven_WritesNextToTheFilesRoot()
    {
        var s = await FeatureSceneAsync();

        var report = await RunAsync(s.Group, folder: null, examples: 3);

        var path = Path.Combine(Path.GetDirectoryName(_factory.FilesRoot)!, report.PlaybookFile!);
        try
        {
            File.Exists(path).Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_UnwritableFolder_ImportStillSucceedsIsCountedAndNamesNoFolder()
    {
        var s = await FeatureSceneAsync();
        var blocker = Path.Combine(NewFolder(), $"blocker-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(blocker, "a file, not a folder", Ct);
        var folder = Path.Combine(blocker, "below");

        var report = await RunAsync(s.Group, folder, examples: 3);

        report.ExitCode.Should().Be(0);
        report.PlaybookFile.Should().BeNull();
        report.PlaybookWriteFailed.Should().Be(1);
        report.ToText().Should().Contain("PlaybookWriteFailed: 1");
        NoFolderIn(report, blocker);
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.LegacyId == s.BigCase, Ct))).Should().Be(1);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("filesroot")]
    [InlineData("repo")]
    public async Task Run_FolderInsideTheFilesRootOrARepo_IsRefusedAndWritesNothing(string where)
    {
        var s = await FeatureSceneAsync();
        string folder;
        if (where == "filesroot")
        {
            folder = Path.Combine(_factory.FilesRoot, "playbooks");
        }
        else
        {
            var repo = NewFolder();
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            folder = Path.Combine(repo, "docs");
        }

        var report = await RunAsync(s.Group, folder, examples: 3);

        report.ExitCode.Should().Be(0);
        report.PlaybookWriteFailed.Should().Be(1);
        report.PlaybookFile.Should().BeNull();
        Directory.Exists(folder).Should().BeFalse();
        NoFolderIn(report, folder);
    }

    private void NoFolderIn(LegacyContentReport report, string folder)
    {
        report.ToText().Should().NotContain(folder);
        var logs = _factory.Logs.Events
            .Where(e => e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("iPath.", StringComparison.Ordinal))
            .Select(LogCapture.FullText);
        logs.Should().NotContain(l => l.Contains(folder, StringComparison.OrdinalIgnoreCase) || l.Contains(Path.GetDirectoryName(folder)!, StringComparison.OrdinalIgnoreCase));
    }

    private string NewFolder()
    {
        var folder = Directory.CreateTempSubdirectory("ipath-playbook-").FullName;
        _folders.Add(folder);
        return folder;
    }

    private async Task<LegacyContentReport> RunAsync(int group, string? folder, int? examples, bool estimate = false)
    {
        if (!estimate)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var structure = await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", [group]), Ct);
            structure.Complete.Should().BeTrue();
        }

        return await LegacyContentImportTests.RunContentAsync(_factory, new LegacyContentRequest("test-operator", [group], Estimate: estimate, PlaybookExamples: examples, PlaybookFolder: folder));
    }

    private static List<string> Examples(string text, string title)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var start = Array.IndexOf(lines, $"## {title}");
        start.Should().BeGreaterThanOrEqualTo(0, $"the section '{title}' exists");
        return lines.Skip(start + 1).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal)).Where(l => l.StartsWith("- ", StringComparison.Ordinal)).ToList();
    }

    private static List<int> LegacyIdsOf(string text, string title) => Examples(text, title).Select(LegacyIdOf).ToList();

    private static int LegacyIdOf(string line)
    {
        var rest = line[(line.IndexOf("legacy id ", StringComparison.Ordinal) + "legacy id ".Length)..];
        return int.Parse(rest[..rest.IndexOf(' ', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed record FeatureScene(int Group, string Marker, int BigCase, int[] ShortCaptions, int LongCaption, int ImageComment, int Magnified, int File, int Folder, int NestedFolder, int Slide);

    // Case 0 of the scene gets every feature, so it is the big one; the other two cases have one image and one comment each.
    private async Task<FeatureScene> FeatureSceneAsync()
    {
        var markers = new List<string>();
        var scene = await LegacyContentImportTests.SceneAsync(_content, cases: 3, markers: markers, imageTexts: false);
        var tag = markers.Single();
        var @case = scene.Cases[0];
        int Next() => LegacyMySql.NextId();
        var (folder, nested, file, longCaption, withComment, magnified, slide) = (Next(), Next(), Next(), Next(), Next(), Next(), Next());
        var shorts = new[] { Next(), Next(), Next() };
        await _content.AddObjectAsync(folder, "folder", scene.Group, @case, scene.OwnerId, LegacyContent.FolderData($"Folder {tag}"), Ct, sortNr: 10);
        await _content.AddObjectAsync(nested, "folder", scene.Group, folder, scene.OwnerId, LegacyContent.FolderData($"Nested {tag}"), Ct, sortNr: 11);
        await _content.AddObjectAsync(slide, "dotslide", 0, @case, scene.OwnerId, LegacyContent.SlideData($"Slide {tag}", "https://slides.example.org/viewer?id=2"), Ct, sortNr: 12);
        await _content.AddObjectAsync(file, "file", 0, @case, scene.OwnerId, LegacyContent.FileData($"{tag}.dat", $"orig{tag}.pdf", "application/pdf", $"Filedesc {tag}"), Ct, sortNr: 13);
        var sort = 20;
        foreach (var id in shorts)
        {
            await AddImageAsync(id, @case, scene.OwnerId, sort++, LegacyContent.ImageData($"{tag}-{id}.jpg", "image/jpeg", $"Short {tag}"));
        }

        await AddImageAsync(longCaption, @case, scene.OwnerId, sort++, LegacyContent.ImageData($"{tag}-l.jpg", "image/jpeg", new string('x', 210) + tag));
        await AddImageAsync(withComment, @case, scene.OwnerId, sort++, LegacyContent.ImageData($"{tag}-c.jpg", "image/jpeg", comment: $"Imgcomment {tag}"));
        await AddImageAsync(magnified, @case, scene.OwnerId, sort, LegacyContent.ImageData($"{tag}-m.jpg", "image/jpeg", magnification: "40"));
        return new FeatureScene(scene.Group, tag, @case, shorts, longCaption, withComment, magnified, file, folder, nested, slide);
    }

    private Task AddImageAsync(int id, int @case, int owner, int sortNr, string data) =>
        _content.AddObjectAsync(id, "image", null, @case, owner, data, Ct, sortNr: sortNr, topParent: @case);

    // The same inputs in any order give the same examples: the first N by legacy id.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Pick_ShuffledCandidates_GiveTheSameFirstNByLegacyId()
    {
        var candidates = Enumerable.Range(1, 12).Select(i => new PlaybookExample(100 - i * 3, Guid.NewGuid(), "Image")).ToList();
        var shuffled = candidates.OrderBy(_ => Guid.NewGuid()).ToList();

        var first = LegacyReviewPlaybook.Pick(candidates, 3);
        var second = LegacyReviewPlaybook.Pick(shuffled, 3);

        first.Should().Equal(second);
        first.Select(e => e.LegacyId).Should().Equal(64, 67, 70);
    }
}

public sealed class SqliteLegacyReviewPlaybookTests(SqliteLegacyContentImportFixture fixture)
    : LegacyReviewPlaybookTests(fixture), IClassFixture<SqliteLegacyContentImportFixture>;

public sealed class PostgresLegacyReviewPlaybookTests(PostgresLegacyContentImportFixture fixture)
    : LegacyReviewPlaybookTests(fixture), IClassFixture<PostgresLegacyContentImportFixture>;
