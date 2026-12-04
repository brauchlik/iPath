using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// IMG1: the check pass behind `check-legacy-images`, on a temporary folder of tiny synthetic files, on both providers.
public abstract class LegacyImageCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    private Task<LegacyShareScene> SceneAsync(bool shareConfigured = true) => LegacyShareScene.CreateAsync(Create, shareConfigured);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_FilesPresentAndAbsent_SetsOnShareWithProfileKeyAndSizeOrMissing()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        scene.Put(5, jpeg);
        scene.Put(1001, LegacyShareScene.Png());
        scene.Put(12345, jpeg);
        var (low, mid, high, absent, noFolder) = (
            await scene.AddPlaceholderAsync(5),
            await scene.AddPlaceholderAsync(1001),
            await scene.AddPlaceholderAsync(12345),
            await scene.AddPlaceholderAsync(1002),
            await scene.AddPlaceholderAsync(77001));
        var before = scene.Snapshot();

        var report = await scene.RunAsync();

        (report.Rows, report.OnShare, report.Missing, report.NeedsConversion).Should().Be((5, 3, 2, 0));
        var image = await scene.ImageAsync(high);
        (image.ImportStatus, image.StorageProfileId, image.BlobKey, image.Size).Should().Be((LegacyImageStatus.OnShare, LegacyShareScene.Profile, "12/12345", (long)jpeg.Length));
        (await scene.ImageAsync(low)).BlobKey.Should().Be("0/5");
        (await scene.ImageAsync(mid)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        (await scene.ImageAsync(absent)).ImportStatus.Should().Be(LegacyImageStatus.Missing);
        (await scene.ImageAsync(noFolder)).ImportStatus.Should().Be(LegacyImageStatus.Missing, "a folder that does not exist is a missing file, not an error");
        report.Totals.Should().Contain(new KeyValuePair<LegacyImageStatus, int>(LegacyImageStatus.OnShare, 3));
        scene.Snapshot().Should().Equal(before, "the share is only ever read");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_ShareLostDuringTheRun_StopsAndNoRowIsMarkedMissing()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        var (present, absent) = (await scene.AddPlaceholderAsync(1001), await scene.AddPlaceholderAsync(2001));

        var report = await scene.Check.RunAsync(
            new LegacyImageCheckRequest(Estimate: false, Sniff: false, Recheck: false, ByGroup: false),
            _ =>
            {
                if (Directory.Exists(scene.Share))
                {
                    Directory.Delete(scene.Share, recursive: true);
                }
            },
            Ct);

        (report.ShareLost, report.Stopped, report.Missing, report.OnShare).Should().Be((true, true, 0, 0));
        report.ToText().Should().Contain("could not be reached").And.NotContain(scene.Share);
        (await scene.ImageAsync(present)).ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
        (await scene.ImageAsync(absent)).ImportStatus.Should().Be(LegacyImageStatus.NotChecked, "a lost share is not a missing file: the next run checks the row");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_ImportLockLost_StopsAndMarksNothing()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        var id = await scene.AddPlaceholderAsync(1001);

        var report = await scene.Check.RunAsync(new LegacyImageCheckRequest(Estimate: false, Sniff: false, Recheck: false, ByGroup: false), _ => { }, Ct, new FakeLock { IsHeld = false });

        (report.LockLost, report.Stopped, report.Rows).Should().Be((true, true, 0));
        report.ToText().Should().Contain("import lock was lost");
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_RunAgain_OnlyRowsNotCheckedYetAreLookedAt_RecheckLooksAtAll()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        var (found, late) = (await scene.AddPlaceholderAsync(1001), await scene.AddPlaceholderAsync(1002));
        await scene.RunAsync();
        scene.Put(1002, LegacyShareScene.Jpeg());

        var second = await scene.RunAsync();
        var third = await scene.RunAsync(recheck: true);

        second.Rows.Should().Be(0, "resumable: checked rows are not looked at again");
        (await scene.ImageAsync(late)).ImportStatus.Should().NotBe(LegacyImageStatus.NotChecked);
        third.Rows.Should().Be(2);
        third.OnShare.Should().Be(2);
        (await scene.ImageAsync(late)).ImportStatus.Should().Be(LegacyImageStatus.OnShare, "--recheck found the file that arrived later");
        (await scene.ImageAsync(found)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_Sniff_CorrectsTheContentTypeAndFlagsFilesThatAreNotImages()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Png());
        scene.Put(1002, LegacyShareScene.Tiff());
        scene.Put(2001, LegacyShareScene.Garbage());
        var (png, tiff, garbage) = (
            await scene.AddPlaceholderAsync(1001, "image/jpeg"),
            await scene.AddPlaceholderAsync(1002, "image/jpeg"),
            await scene.AddPlaceholderAsync(2001, "image/jpeg"));

        var report = await scene.RunAsync(sniff: true);

        (report.OnShare, report.NeedsConversion, report.Corrected, report.Unrecognized).Should().Be((2, 1, 2, 1));
        (await scene.ImageAsync(png)).ContentType.Should().Be("image/png");
        (await scene.ImageAsync(tiff)).ContentType.Should().Be("image/tiff");
        var flagged = await scene.ImageAsync(garbage);
        flagged.ImportStatus.Should().Be(LegacyImageStatus.NeedsConversion);
        flagged.HasServableOriginal.Should().BeFalse("shown as the placeholder");
    }

    // FILES1: a File is matched by the same key; sniffing corrects only unambiguous signatures and never flags a File.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_FileRows_OnShareOrMissingNeverNeedsConversionAndCountedPerKind()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, "%PDF-1.4 synthetic"u8.ToArray());
        scene.Put(1002, LegacyShareScene.Garbage());
        scene.Put(1003, [0x50, 0x4B, 0x03, 0x04, 0x00, 0x01]);
        scene.Put(1004, LegacyShareScene.Png());
        scene.Put(1006, "BM looks like a text file"u8.ToArray());
        scene.Put(1007, [0x49, 0x49, 0x2A, 0x00, 0x20]);
        var (bmText, tiffText) = (await scene.AddFilePlaceholderAsync(1006, "text/plain"), await scene.AddFilePlaceholderAsync(1007, "text/plain"));
        var (pdf, text, zip, png, absent, image) = (
            await scene.AddFilePlaceholderAsync(1001, "text/plain"),
            await scene.AddFilePlaceholderAsync(1002, "text/html"),
            await scene.AddFilePlaceholderAsync(1003, "application/msword"),
            await scene.AddFilePlaceholderAsync(1004, "application/octet-stream"),
            await scene.AddFilePlaceholderAsync(1005, "text/plain"),
            await scene.AddPlaceholderAsync(2001));
        scene.Put(2001, LegacyShareScene.Jpeg());

        var report = await scene.RunAsync(sniff: true);

        (report.Rows, report.OnShare, report.Missing, report.NeedsConversion, report.Unrecognized).Should().Be((8, 7, 1, 0, 0));
        (await scene.ImageAsync(bmText)).ContentType.Should().Be("text/plain", "\"BM\" is no proof of a bitmap");
        (await scene.ImageAsync(tiffText)).ContentType.Should().Be("text/plain");
        (await scene.ImageAsync(pdf)).ContentType.Should().Be("application/pdf");
        (await scene.ImageAsync(text)).ContentType.Should().Be("text/html", "an unknown signature leaves the declared type");
        (await scene.ImageAsync(zip)).ContentType.Should().Be("application/msword", "a zip signature may be an Office file");
        (await scene.ImageAsync(png)).ContentType.Should().Be("image/png");
        var found = await scene.ImageAsync(text);
        (found.ImportStatus, found.StorageProfileId, found.BlobKey).Should().Be((LegacyImageStatus.OnShare, LegacyShareScene.Profile, "1/1002"));
        (await scene.ImageAsync(absent)).ImportStatus.Should().Be(LegacyImageStatus.Missing);
        report.Kinds[CaseDocumentKind.File].Should().Contain(new KeyValuePair<LegacyImageStatus, int>(LegacyImageStatus.OnShare, 6))
            .And.Contain(new KeyValuePair<LegacyImageStatus, int>(LegacyImageStatus.Missing, 1));
        report.Kinds[CaseDocumentKind.Image].Should().Contain(new KeyValuePair<LegacyImageStatus, int>(LegacyImageStatus.OnShare, 1));
        report.ToText().Should().Contain("File:").And.Contain("Image:");
        (await scene.ImageAsync(image)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_EmptyAndOddFiles_AreFlaggedNeverFatal()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, []);
        scene.Put(1002, LegacyShareScene.Jpeg());
        var folder = Path.Combine(scene.Share, "1");
        File.WriteAllBytes(Path.Combine(folder, "notanid.data"), LegacyShareScene.Jpeg());
        File.WriteAllBytes(Path.Combine(folder, "1003.txt"), LegacyShareScene.Jpeg());
        File.WriteAllBytes(Path.Combine(folder, "01004.data"), LegacyShareScene.Jpeg());
        Directory.CreateDirectory(Path.Combine(folder, "1005.data"));
        var ids = new[] { 1001, 1002, 1003, 1004, 1005 };
        var rows = new List<Guid>();
        foreach (var id in ids)
        {
            rows.Add(await scene.AddPlaceholderAsync(id));
        }

        var report = await scene.RunAsync();

        report.Empty.Should().Be(1);
        report.OnShare.Should().Be(1);
        report.Missing.Should().Be(4);
        (await scene.ImageAsync(rows[0])).ImportStatus.Should().Be(LegacyImageStatus.Missing, "an empty file is not an image");
        (await scene.ImageAsync(rows[1])).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        foreach (var odd in rows.Skip(2))
        {
            (await scene.ImageAsync(odd)).ImportStatus.Should().Be(LegacyImageStatus.Missing, "only an exact {id}.data file counts");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_Output_CarriesNoFileNamesFolderNamesOrPaths()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        scene.Put(2001, LegacyShareScene.Garbage());
        File.WriteAllBytes(Path.Combine(scene.Share, "1", "secret-name.data"), LegacyShareScene.Jpeg());
        await scene.AddPlaceholderAsync(1001);
        await scene.AddPlaceholderAsync(2001);
        await scene.AddPlaceholderAsync(3001);
        var progress = new List<string>();

        var report = await scene.RunAsync(sniff: true, byGroup: true, progress: progress);

        var output = string.Join('\n', progress.Append(report.ToText()));
        output.Should().NotContain(scene.Share).And.NotContain(Path.GetFileName(scene.Share));
        output.Should().NotContain(".data").And.NotContain("secret-name").And.NotContain("1001.").And.NotContain("placeholder.jpg");
        scene.Host.Logs.Events.Select(e => e.RenderMessage()).Should().NotContain(m => m.Contains(".data", StringComparison.Ordinal) || m.Contains(scene.Share, StringComparison.Ordinal));
    }

    // IMPORT-PRIVACY1: the names of the imported rows (community, group, case title, stored file names) stay out of the counts per group,
    // the progress lines, the report and every log line of the check.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_ByGroupOutput_CarriesNoCommunityGroupCaseOrStoredFileName()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        await scene.AddPlaceholderAsync(1001);
        await scene.AddPlaceholderAsync(2001);
        await scene.AddFilePlaceholderAsync(3001);
        var names = await scene.Host.WithDbContextAsync(async db =>
            (await db.Communities.Select(c => c.Name).ToListAsync(Ct))
            .Concat(await db.Groups.Select(g => g.Name).ToListAsync(Ct))
            .Concat(await db.Cases.Select(c => c.Title).ToListAsync(Ct))
            .Concat(await db.CaseImages.Select(i => i.OriginalFileName).ToListAsync(Ct))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToList());
        names.Should().Contain("placeholder.jpg").And.Contain("legacy.txt").And.HaveCountGreaterThan(4);
        var logsBefore = scene.Host.Logs.Events.Count;
        var progress = new List<string>();

        var report = await scene.RunAsync(sniff: true, byGroup: true, progress: progress);

        report.Groups.Should().NotBeEmpty("the per group counts were printed");
        var channels = progress.Append(report.ToText()).Concat(scene.Host.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText)).ToList();
        foreach (var name in names)
        {
            channels.Should().NotContain(c => c.Contains(name, StringComparison.OrdinalIgnoreCase), $"'{name}' is a name of an imported row");
        }
    }
}

public sealed class SqliteLegacyImageCheckTests : LegacyImageCheckTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}
