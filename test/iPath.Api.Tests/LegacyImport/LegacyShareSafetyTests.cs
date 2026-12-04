using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.LegacyImport;

// IMG1 item 6: no delete or overwrite path ever reaches the read-only share. One test per path, on both providers.
public abstract class LegacyShareSafetyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    private Task<LegacyShareScene> SceneAsync() => LegacyShareScene.CreateAsync(Create);

    private static async Task<Guid> OnShareAsync(LegacyShareScene scene, int legacyId, byte[]? content = null)
    {
        scene.Put(legacyId, content ?? LegacyShareScene.Jpeg());
        var id = await scene.AddPlaceholderAsync(legacyId);
        await scene.RunAsync();
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        return id;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteCase_WithOnShareImages_RemovesTheRecordsOnlyAndTheShareIsUntouched()
    {
        await using var scene = await SceneAsync();
        await OnShareAsync(scene, 1001);
        await OnShareAsync(scene, 1002, LegacyShareScene.Png());
        var before = scene.Snapshot();

        await scene.Host.WithDbContextAsync(async db =>
        {
            db.Cases.Remove(await db.Cases.SingleAsync(c => c.Id == scene.CaseId, Ct));
            return await db.SaveChangesAsync(Ct);
        });

        (await scene.Host.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == scene.CaseId, Ct))).Should().Be(0);
        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImageFileCleanup_ImageOnTheReadOnlyProfile_NeverDeletesEvenWithAHash()
    {
        await using var scene = await SceneAsync();
        scene.Put(7, LegacyShareScene.Jpeg());
        var before = scene.Snapshot();
        var blobs = scene.Host.Services.GetRequiredService<IBlobStorage>();
        var guarded = CaseImage.Create(Guid.NewGuid(), scene.CaseId, "a.jpg", "image/jpeg", 4, LegacyShareScene.Profile, "0/7", new string('a', 64)).Value;
        var cleanup = scene.Host.Services.GetRequiredService<ImageFileCleanup>();

        await cleanup.DeleteAsync([guarded], Ct);

        scene.Snapshot().Should().Equal(before);
        blobs.IsReadOnly(LegacyShareScene.Profile).Should().BeTrue();
    }

    // FILES1: a File row is on the same read-only profile and under the same guards as an image.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteCase_WithOnShareFiles_RemovesTheRecordsOnlyAndTheShareIsUntouched()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, "synthetic"u8.ToArray());
        scene.Put(1002, "%PDF-1.4 synthetic"u8.ToArray());
        var files = new[] { await scene.AddFilePlaceholderAsync(1001), await scene.AddFilePlaceholderAsync(1002, "application/pdf") };
        await scene.RunAsync();
        foreach (var id in files)
        {
            (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        }

        var before = scene.Snapshot();

        await scene.Host.WithDbContextAsync(async db =>
        {
            db.Cases.Remove(await db.Cases.SingleAsync(c => c.Id == scene.CaseId, Ct));
            return await db.SaveChangesAsync(Ct);
        });

        (await scene.Host.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == scene.CaseId, Ct))).Should().Be(0);
        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImageFileCleanup_FileOnTheReadOnlyProfile_NeverDeletesEvenWithAHash()
    {
        await using var scene = await SceneAsync();
        scene.Put(7, "synthetic"u8.ToArray());
        var before = scene.Snapshot();
        var guarded = CaseImage.CreateFile(Guid.NewGuid(), scene.CaseId, "a.pdf", "application/pdf", 4, LegacyShareScene.Profile, "0/7", new string('a', 64)).Value;
        var cleanup = scene.Host.Services.GetRequiredService<ImageFileCleanup>();

        await cleanup.DeleteAsync([guarded], Ct);

        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reclassifier_ZipFileOnTheReadOnlyProfile_IsNeitherExaminedNorChanged()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, [0x50, 0x4B, 0x03, 0x04, 0x00, 0x01]);
        var id = await scene.AddFilePlaceholderAsync(1001, "application/zip");
        await scene.RunAsync();
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        var before = scene.Snapshot();

        await using var scope = scene.Host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<FileReclassifier>().RunAsync(apply: true, "tester", Ct);

        (result.Examined, result.Slides, result.Changed).Should().Be((0, 0, 0));
        (await scene.Host.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().Where(d => d.Id == id).Select(d => d.Kind).SingleAsync(Ct))).Should().Be(CaseDocumentKind.File);
        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_FileWithAPathLikeOriginalName_KeyStaysTheNumericLegacyId()
    {
        await using var scene = await SceneAsync();
        scene.Put(12345, "synthetic"u8.ToArray());
        var xml = "<data><origname>../../secret/x.pdf</origname></data>";
        var problems = new List<iPath.Infrastructure.LegacyImport.LegacyProblem>();
        var mapped = iPath.Infrastructure.LegacyImport.LegacyContentMapping.FileOf(
            12345, iPath.Infrastructure.LegacyImport.LegacyContentMapping.Fields(12345, new iPath.Infrastructure.LegacyImport.LegacyText(xml, xml, null), problems), problems);
        var id = await scene.AddFilePlaceholderAsync(12345, mapped.ContentType);

        await scene.RunAsync();

        mapped.OriginalFileName.Should().Be("x.pdf");
        var file = await scene.ImageAsync(id);
        (file.StorageProfileId, file.BlobKey).Should().Be((LegacyShareScene.Profile, "12/12345"));
    }
}

public sealed class SqliteLegacyShareSafetyTests : LegacyShareSafetyTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}
