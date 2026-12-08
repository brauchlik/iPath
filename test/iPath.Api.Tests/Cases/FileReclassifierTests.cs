using System.Security.Cryptography;
using ImageMagick;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Cases;

// F1 fix round: `admin reclassify-files` on rows written before the classifier existed (synthetic rows: a pyramid TIFF stored as
// an Image, a .dzi.zip stored as a File). The service behind the command, on both providers.
public abstract class FileReclassifierTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DryRun_CountsAndChangesNothing()
    {
        var rows = await SeedAsync();

        var result = await RunAsync(apply: false);

        result.Slides.Should().BeGreaterThanOrEqualTo(2);
        result.Changed.Should().Be(0);
        (await KindAsync(rows.Pyramid)).Should().Be(CaseDocumentKind.Image);
        (await KindAsync(rows.Dzi)).Should().Be(CaseDocumentKind.File);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_SlidesBecomeWsiOthersStayAndCachedThumbnailsGo()
    {
        var rows = await SeedAsync();
        var thumbnailRoot = _factory.Services.GetRequiredService<FileSettings>().ThumbnailRoot;
        Directory.CreateDirectory(thumbnailRoot);
        var cached = rows.All.Select(id => Path.Combine(thumbnailRoot, $"{id:N}-160.jpg")).ToList();
        cached.ForEach(path => File.WriteAllBytes(path, [1]));

        var result = await RunAsync(apply: true);

        result.Changed.Should().BeGreaterThanOrEqualTo(2);
        (await KindAsync(rows.Pyramid)).Should().Be(CaseDocumentKind.Wsi);
        (await KindAsync(rows.Dzi)).Should().Be(CaseDocumentKind.Wsi);
        (await KindAsync(rows.MultiPage)).Should().Be(CaseDocumentKind.Image, "a multi-page scan is not a pyramid");
        (await KindAsync(rows.Png)).Should().Be(CaseDocumentKind.Image);
        (await KindAsync(rows.PlainZip)).Should().Be(CaseDocumentKind.File);
        File.Exists(Path.Combine(thumbnailRoot, $"{rows.Pyramid:N}-160.jpg")).Should().BeFalse();
        File.Exists(Path.Combine(thumbnailRoot, $"{rows.Dzi:N}-160.jpg")).Should().BeFalse();
        File.Exists(Path.Combine(thumbnailRoot, $"{rows.Png:N}-160.jpg")).Should().BeTrue("an unchanged document keeps its cache");
    }

    // CONV10: reclassifying a stored .dzi.zip changes the row, never the stored zip: slide.json stays inside it, byte for byte.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_DziZipWithSlideJson_BecomesWsiAndTheBlobIsUntouched()
    {
        var rows = await SeedAsync();
        var zip = DziZip(new DziOptions(RootFile: "slide.json", RootFileBytes: SlideJson));
        var id = await AddRowAsync(rows.CaseId, CaseDocumentKind.File, "converted.dzi.zip", "application/zip", zip);

        await RunAsync(apply: true);

        (await KindAsync(id)).Should().Be(CaseDocumentKind.Wsi);
        var stored = await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == id, Ct));
        await using var content = await _factory.Services.GetRequiredService<IBlobStorage>().OpenReadAsync(stored.StorageProfileId, stored.BlobKey, Ct);
        using var copy = new MemoryStream();
        await content!.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(zip);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_IsAuditedViaTheCliWithoutFileNames()
    {
        var rows = await SeedAsync();

        await RunAsync(apply: true, @operator: "ops-admin");

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.Action == "DocumentReclassified" && e.Payload.Contains(rows.Pyramid.ToString()))
            .ToListAsync(Ct));
        var entry = entries.Should().ContainSingle().Subject;
        entry.Payload.Should().Contain("\"Via\":\"CLI\"").And.Contain("ops-admin").And.Contain("\"From\":\"Image\"").And.Contain("\"To\":\"Wsi\"");
        entry.Payload.Should().NotContain("legacy-slide", "file names never reach the audit");
    }

    // WSI1: the legacy import stores no Wsi, so a community whose documents become Wsi here is switched on for Slide Scan upload, but only where the setting was never set. One audit entry per community
    // (via the CLI, with the operator); the version moves; a second run changes nothing. An explicit off (set by an admin) is never touched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_SwitchesOnTheCommunityOfAReclassifiedDocument_OnlyWhereTheSettingWasNeverSet_OncePerCommunity()
    {
        var fresh = await SeedAsync(settingAbsent: true);
        var explicitOff = await SeedAsync();
        var freshBefore = await _factory.FindCommunityAsync(fresh.CommunityId, Ct);
        var offBefore = await _factory.FindCommunityAsync(explicitOff.CommunityId, Ct);
        freshBefore.SlideScanUpload.Should().BeFalse("an absent property reads as off");

        var first = await RunAsync(apply: true, @operator: "ops-admin");

        first.SwitchedOn.Should().BeGreaterThanOrEqualTo(1);
        var freshAfter = await _factory.FindCommunityAsync(fresh.CommunityId, Ct);
        freshAfter.SlideScanUpload.Should().BeTrue();
        freshAfter.Version.Should().Be(freshBefore.Version + 1, "the settings version moves like any settings save");
        var offAfter = await _factory.FindCommunityAsync(explicitOff.CommunityId, Ct);
        offAfter.SlideScanUpload.Should().BeFalse("an explicit off is never switched on");
        offAfter.Version.Should().Be(offBefore.Version);
        var entries = await CommunityEntriesAsync(fresh.CommunityId);
        entries.Should().ContainSingle("two slides in the community, one audit entry").Which.Payload.Should().Contain("\"Via\":\"CLI\"").And.Contain("ops-admin");
        (await CommunityEntriesAsync(explicitOff.CommunityId)).Should().BeEmpty();

        var second = await RunAsync(apply: true, @operator: "ops-admin");

        second.Should().BeEquivalentTo(new { Slides = 0, Changed = 0, SwitchedOn = 0 });
        (await _factory.FindCommunityAsync(fresh.CommunityId, Ct)).Version.Should().Be(freshAfter.Version);
        (await CommunityEntriesAsync(fresh.CommunityId)).Should().HaveCount(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DryRun_SwitchesNothingOn()
    {
        var fresh = await SeedAsync(settingAbsent: true);

        var result = await RunAsync(apply: false);

        result.SwitchedOn.Should().Be(0);
        (await _factory.FindCommunityAsync(fresh.CommunityId, Ct)).SlideScanUpload.Should().BeFalse();
    }

    private Task<List<iPath.Domain.Audit.AuditLogEntry>> CommunityEntriesAsync(Guid communityId) =>
        _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "SlideScanSwitchedOn" && e.ObjectId == communityId.ToString()).ToListAsync(Ct));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_Twice_SecondRunChangesNothing()
    {
        await SeedAsync();
        await RunAsync(apply: true);

        var second = await RunAsync(apply: true);

        second.Changed.Should().Be(0);
        second.Slides.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Apply_RowWhoseFileIsMissing_IsLeftAlone()
    {
        var rows = await SeedAsync();
        var storage = _factory.Services.GetRequiredService<IBlobStorage>();
        var broken = await AddRowAsync(rows.CaseId, CaseDocumentKind.File, "gone.zip", "application/zip", PlainZip(), writeBlob: false);

        var act = () => RunAsync(apply: true);

        await act.Should().NotThrowAsync();
        (await KindAsync(broken)).Should().Be(CaseDocumentKind.File);
        _ = storage;
    }

    private record Rows(Guid CommunityId, Guid CaseId, Guid Pyramid, Guid Dzi, Guid MultiPage, Guid Png, Guid PlainZip)
    {
        public IEnumerable<Guid> All => [Pyramid, Dzi, MultiPage, Png, PlainZip];
    }

    private async Task<Rows> SeedAsync(bool settingAbsent = false)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Reclassify");
        if (settingAbsent)
        {
            await _factory.RemoveSlideScanPropertyAsync(community.Id, Ct);
        }

        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (_, owner) = await _factory.SignedInClientAsync($"reclass{Guid.NewGuid():N}"[..20], Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct);
        return new Rows(
            community.Id,
            @case.Id,
            await AddRowAsync(@case.Id, CaseDocumentKind.Image, "legacy-slide.svs", "image/tiff", PyramidTiff(ycbcr: true)),
            await AddRowAsync(@case.Id, CaseDocumentKind.File, "legacy-slide.dzi.zip", "application/zip", DziZip()),
            await AddRowAsync(@case.Id, CaseDocumentKind.Image, "scan.tif", "image/tiff", MultiPageTiff()),
            await AddRowAsync(@case.Id, CaseDocumentKind.Image, "photo.png", "image/png", TestContent.ImageBytes(MagickFormat.Png, 16, 16)),
            await AddRowAsync(@case.Id, CaseDocumentKind.File, "plain.zip", "application/zip", PlainZip()));
    }

    private async Task<Guid> AddRowAsync(Guid caseId, CaseDocumentKind kind, string name, string contentType, byte[] bytes, bool writeBlob = true)
    {
        var document = CaseDocument.StoredFile(kind, Guid.CreateVersion7(), caseId, null, 0, null).Value;
        var key = CaseImage.BlobKeyFor(caseId, document.Id);
        var storage = _factory.Services.GetRequiredService<IBlobStorage>();
        if (writeBlob)
        {
            await storage.WriteAsync(key, new MemoryStream(bytes), Ct);
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var file = kind == CaseDocumentKind.Image
            ? CaseImage.Create(document.Id, caseId, name, contentType, bytes.Length, storage.DefaultProfileId, key, hash).Value
            : CaseImage.CreateFile(document.Id, caseId, name, contentType, bytes.Length, storage.DefaultProfileId, key, hash).Value;
        await _factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(file);
            },
            Ct);
        return document.Id;
    }

    private Task<CaseDocumentKind> KindAsync(Guid id) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().Where(d => d.Id == id).Select(d => d.Kind).SingleAsync(Ct));

    private async Task<ReclassifyResult> RunAsync(bool apply, string @operator = "tester")
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<FileReclassifier>().RunAsync(apply, @operator, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteFileReclassifierTests(SqliteApiFactory factory) : FileReclassifierTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresFileReclassifierTests(PostgresApiFactory factory) : FileReclassifierTests(factory), IClassFixture<PostgresApiFactory>;
