using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// P1d (the maintainer's trial review): external slides, the legacy type, the per-case options, comments on documents and the
// last visits. Synthetic hosts and values only.
public abstract partial class LegacyGroupImportTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DotslideObjects_ExternalSlidesInPlaceBadAddressesSkipped()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var (image, slide, folder, folderSlide) = (Next(), Next(), Next(), Next());
        await _content.AddObjectAsync(image, "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct, sortNr: 1);
        await _content.AddObjectAsync(slide, "dotslide", 0, @case, owner, LegacyContent.SlideData("Slide one", "https://slides.example.org/viewer?id=1&z=2"), Ct, sortNr: 2);
        await _content.AddObjectAsync(folder, "folder", 0, @case, owner, LegacyContent.FolderData("Folder"), Ct, sortNr: 3);
        await _content.AddObjectAsync(folderSlide, "dotslide", 0, folder, owner, LegacyContent.SlideData(null, "http://wsi.example.com:8080/s/2"), Ct);
        foreach (var bad in new[] { "javascript:alert(1)", "www.example.org/slide", "ftp://example.org/s", "https://exa mple.org/s", "/viewer?id=3", "" })
        {
            await _content.AddObjectAsync(Next(), "dotslide", 0, @case, owner, LegacyContent.SlideData("Bad", bad), Ct, sortNr: 9);
        }

        var client = await DeveloperAdminAsync();
        var details = await ImportAsync(client, group);

        details.Counts.Should().Contain(new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Imported, null, 2))
            .And.Contain(new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Skipped, "UrlInvalid", 6))
            .And.Contain(new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 1));
        var view = await CaseViewAsync(client, @case);
        view.Documents.Select(d => d.Kind).Should().Equal(CaseDocumentKind.Image, CaseDocumentKind.ExternalSlide, CaseDocumentKind.Folder);
        view.Documents[1].Should().BeEquivalentTo(new
        {
            Title = "Slide one",
            Image = (CaseImageDto?)null,
            ExternalSlide = new ExternalSlideDto("https://slides.example.org/viewer?id=1&z=2", "slides.example.org"),
        });
        view.Documents[2].Children.Single().ExternalSlide.Should().Be(new ExternalSlideDto("http://wsi.example.com:8080/s/2", "wsi.example.com"));
        view.Documents[2].Children.Single().Title.Should().BeNull();
        view.Images.Should().ContainSingle();

        var second = await ImportAsync(client, group);
        second.Counts.Should().Contain(new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Unchanged, null, 2));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_DotslideDeletedInLegacy_RemovedOnTheNextRun()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var slide = LegacyMySql.NextId();
        await _content.AddObjectAsync(slide, "dotslide", 0, @case, owner, LegacyContent.SlideData("S", "https://slides.example.org/1"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _content.ExecuteAsync($"UPDATE objects SET status = 2 WHERE id = {slide}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == slide, Ct))).Should().BeFalse();
    }

    // Break check: mapping the legacy type to CaseType turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LegacyType_StoredAsLegacyTypeAndNeverWrittenToCaseType()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var typed = LegacyMySql.NextId();
        await _content.AddObjectAsync(typed, "case", group, null, owner, "<data><title>Typed</title><type>12-26</type><description></description></data>", Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        (await CaseAsync(typed)).Should().BeEquivalentTo(new { CaseType = (string?)null, LegacyType = "12-26" });

        // OW1: CaseType is iPath's own and a re-import never writes it, so the state P1c left behind (the type in CaseType) is not cleaned up
        // any more; the legacy type that is missing is written back.
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.LegacyId == typed);
                db.Entry(row).ComplexProperty(c => c.Content).Property(c => c.CaseType).CurrentValue = "12-26";
                db.Entry(row).ComplexProperty(c => c.Content).Property(c => c.LegacyType).CurrentValue = null;
                db.Entry(row).Property(c => c.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, null, 1));
        (await CaseAsync(typed)).Should().BeEquivalentTo(new { CaseType = "12-26", LegacyType = "12-26" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseOptions_HideCommentsAndAllowAddStored()
    {
        var (group, plain, owner) = await SmallGroupAsync();
        var blind = LegacyMySql.NextId();
        await _content.AddObjectAsync(
            blind, "case", group, null, owner,
            "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments><option_allowadd>1</option_allowadd></data>",
            Ct);

        await ImportAsync(await DeveloperAdminAsync(), group);

        (await CaseAsync(blind)).Should().BeEquivalentTo(new { CommentsHiddenUntilOwnComment = true, LegacyAllowAdd = true });
        (await CaseAsync(plain)).Should().BeEquivalentTo(new { CommentsHiddenUntilOwnComment = false, LegacyAllowAdd = false });
        // The group's blind opinions setting starts from its cases' flags: one of two is exactly half, so Optional (not Default).
        var imported = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == group, Ct));
        imported.BlindOpinions.Should().Be(BlindOpinionsMode.Optional);
    }

    // A group that never offers blind opinions has no case with them on: a legacy flag on re-import is not applied, only counted.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_NeverGroup_LegacyBlindFlagIsNotAppliedButCounted()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var blind = LegacyMySql.NextId();
        await _content.AddObjectAsync(blind, "case", group, null, owner, "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments></data>", Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _factory.SaveAsync(
            db =>
            {
                db.Groups.Single(g => g.LegacyId == group).SetBlindOpinions(BlindOpinionsMode.Never, _factory.Time.GetUtcNow());
                var row = db.Cases.Single(c => c.LegacyId == blind);
                db.Entry(row).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = false;
                db.Entry(row).Property(c => c.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
            },
            Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("BlindFlag", LegacyRowOutcome.Skipped, "GroupNeverOffersBlindOpinions", 1));
        (await CaseAsync(blind)).CommentsHiddenUntilOwnComment.Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == group, Ct))).BlindOpinions.Should().Be(BlindOpinionsMode.Never);
    }

    // Only a hand-set blind setting stops the import from recomputing it; a changed description does not.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_DescriptionEdited_BlindSettingIsStillRecomputed()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var first = LegacyMySql.NextId();
        await _content.AddObjectAsync(first, "case", group, null, owner, "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments></data>", Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        (await ModeOfAsync(group)).Should().Be(BlindOpinionsMode.Optional);
        await _factory.SaveAsync(db => db.Groups.Single(g => g.LegacyId == group).SetDescription("Edited here.", _factory.Time.GetUtcNow()), Ct);
        var second = LegacyMySql.NextId();
        await _content.AddObjectAsync(second, "case", group, null, owner, "<data><title>Blind too</title><description></description><option_hidecomments>1</option_hidecomments></data>", Ct);

        await ImportAsync(client, group);

        (await ModeOfAsync(group)).Should().Be(BlindOpinionsMode.Default);
        await _factory.SaveAsync(db => db.Groups.Single(g => g.LegacyId == group).SetBlindOpinions(BlindOpinionsMode.Optional, _factory.Time.GetUtcNow()), Ct);
        await ImportAsync(client, group);
        (await ModeOfAsync(group)).Should().Be(BlindOpinionsMode.Optional);
    }

    private Task<BlindOpinionsMode> ModeOfAsync(int legacyGroup) =>
        _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.LegacyId == legacyGroup).Select(g => g.BlindOpinions).SingleAsync(Ct));

    // A comment on an imported image keeps the image as its document; one on an object not imported (another class, an
    // unsupported image type) is on the case; one on the case has no document.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_AnnotationsOnChildObjects_DocumentKeptOrMovedToTheCase()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var (image, pdf, video, onCase, onImage, onPdf, onVideo) = (Next(), Next(), Next(), Next(), Next(), Next(), Next());
        await _content.AddObjectAsync(image, "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(pdf, "image", 0, @case, owner, LegacyContent.ImageData("r.pdf", "application/pdf"), Ct);
        await _content.AddObjectAsync(video, "video", 0, @case, owner, "<data><title>F</title></data>", Ct);
        await _content.AddAnnotationAsync(onCase, @case, owner, "On the case", Ct);
        await _content.AddAnnotationAsync(onImage, image, owner, "On the image", Ct);
        await _content.AddAnnotationAsync(onPdf, pdf, owner, "On the pdf", Ct);
        await _content.AddAnnotationAsync(onVideo, video, owner, "On the video", Ct);
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, group);

        var view = await CaseViewAsync(client, @case);
        var imageId = view.Images.Single().Id;
        view.Comments.Select(c => (c.Text, c.DocumentId)).Should().BeEquivalentTo(
        [
            ("On the case", (Guid?)null),
            ("On the image", imageId),
            ("On the pdf", null),
            ("On the video", null),
        ]);
        details.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 4))
            .And.Contain(new LegacyImportCount("CommentMovedToCase", LegacyRowOutcome.Updated, "DocumentNotImported", 1))
            .And.Contain(new LegacyImportCount("CommentMovedToCase", LegacyRowOutcome.Updated, LegacySkipReason.Class("video"), 1));
        var second = await ImportAsync(client, group);
        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Unchanged, null, 4));
    }

    // The maintainer's finding 5, and the visits of documents (fix round). Break check: letting an older date overwrite a newer one turns this red.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LastVisits_ImportedPerUserAndCaseNewerDateWins()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var visitor = LegacyAccounts.Row("visitor");
        var stranger = LegacyAccounts.Row("stranger");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, visitor);
        await _factory.ImportLegacyAsync(_content.ConnectionString, Ct);
        var deletedCase = LegacyMySql.NextId();
        await _content.AddObjectAsync(deletedCase, "case", group, null, owner, LegacyContent.CaseData("Deleted"), Ct, status: LegacyContentMapping.ObjectDeleted);
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct);
        await _content.SetLastVisitAsync(owner, @case, "2024-01-10 08:00:00", Ct);
        await _content.SetLastVisitAsync(visitor.Id, @case, "2024-07-01 12:00:00", Ct);
        await _content.SetLastVisitAsync(stranger.Id, @case, "2024-01-11 08:00:00", Ct);
        await _content.SetLastVisitAsync(owner, deletedCase, "2024-01-12 08:00:00", Ct);
        await _content.SetLastVisitAsync(owner, image, "2024-01-13 08:00:00", Ct);
        await _content.SetLastVisitAsync(stranger.Id, image, "2024-01-13 09:00:00", Ct);
        var pdf = LegacyMySql.NextId();
        await _content.AddObjectAsync(pdf, "image", 0, @case, owner, LegacyContent.ImageData("r.pdf", "application/pdf"), Ct);
        await _content.SetLastVisitAsync(owner, pdf, "2024-01-14 08:00:00", Ct);
        var client = await DeveloperAdminAsync();

        var first = await ImportAsync(client, group);

        first.Counts.Should().Contain(new LegacyImportCount("Visit", LegacyRowOutcome.Imported, null, 2))
            .And.Contain(new LegacyImportCount("Visit", LegacyRowOutcome.Skipped, "UserNotImported", 1))
            .And.Contain(new LegacyImportCount("DocumentVisit", LegacyRowOutcome.Imported, null, 1))
            .And.Contain(new LegacyImportCount("DocumentVisit", LegacyRowOutcome.Skipped, "UserNotImported", 1))
            .And.Contain(new LegacyImportCount("DocumentVisit", LegacyRowOutcome.Skipped, "DocumentNotImported", 1));
        var ownerId = await AccountOfAsync(owner);
        var visitorId = await AccountOfAsync(visitor.Id);
        (await VisitsAsync(@case)).Should().BeEquivalentTo(new Dictionary<Guid, DateTimeOffset>
        {
            [ownerId] = new(2024, 1, 10, 7, 0, 0, TimeSpan.Zero),
            [visitorId] = new(2024, 7, 1, 10, 0, 0, TimeSpan.Zero),
        });

        await _content.SetLastVisitAsync(owner, @case, "2024-02-01 08:00:00", Ct);
        await _content.SetLastVisitAsync(visitor.Id, @case, "2024-03-01 08:00:00", Ct);
        await _content.SetLastVisitAsync(owner, image, "2024-02-02 08:00:00", Ct);
        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Visit", LegacyRowOutcome.Updated, null, 1))
            .And.Contain(new LegacyImportCount("Visit", LegacyRowOutcome.Unchanged, null, 1));
        (await VisitsAsync(@case)).Should().BeEquivalentTo(new Dictionary<Guid, DateTimeOffset>
        {
            [ownerId] = new(2024, 2, 1, 7, 0, 0, TimeSpan.Zero),
            [visitorId] = new(2024, 7, 1, 10, 0, 0, TimeSpan.Zero),
        });
        second.Counts.Should().Contain(new LegacyImportCount("DocumentVisit", LegacyRowOutcome.Updated, null, 1));
        var imageId = await _factory.WithDbContextAsync(db => db.CaseDocuments.Where(d => d.LegacyId == image).Select(d => d.Id).SingleAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseDocumentVisits.Where(v => v.DocumentId == imageId).ToDictionaryAsync(v => v.UserId, v => v.LastVisitedOn, Ct)))
            .Should().BeEquivalentTo(new Dictionary<Guid, DateTimeOffset> { [ownerId] = new(2024, 2, 2, 7, 0, 0, TimeSpan.Zero) });
    }

    // C2: the stain is set by hand in iPath; the content re-import never writes or clears it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_StainSetOnAnImportedImage_Survives()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == image).EditStoredFile(null, null, "Ki-67"), Ct);
        await _content.AddObjectAsync(LegacyMySql.NextId(), "image", 0, @case, owner, LegacyContent.ImageData("s.jpg", "image/jpeg"), Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(c => c.Kind == "Image" && c.Outcome == LegacyRowOutcome.Imported);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().Where(d => d.LegacyId == image).Select(d => d.Stain).SingleAsync(Ct)))
            .Should().Be("Ki-67");
    }

    private async Task<CaseDto> CaseViewAsync(HttpClient client, int legacyCaseId) =>
        (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{(await CaseAsync(legacyCaseId)).Id}", JsonOptions, Ct))!;

    private Task<Guid> AccountOfAsync(int legacyUserId) =>
        _factory.WithDbContextAsync(db => db.UserLogins
            .Where(l => l.LoginProvider == iPath.Application.Accounts.LoginProviders.Legacy && l.ProviderKey == legacyUserId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Select(l => l.UserId)
            .SingleAsync(Ct));

    private async Task<Dictionary<Guid, DateTimeOffset>> VisitsAsync(int legacyCaseId)
    {
        var caseId = (await CaseAsync(legacyCaseId)).Id;
        return await _factory.WithDbContextAsync(db => db.CaseVisits.Where(v => v.CaseId == caseId).ToDictionaryAsync(v => v.UserId, v => v.LastVisitedOn, Ct));
    }
}
