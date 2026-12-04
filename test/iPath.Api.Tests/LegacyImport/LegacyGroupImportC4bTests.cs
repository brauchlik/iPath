using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// C4b, the import owner's facts: the content re-import writes, moves, reorders and removes only rows it created (LegacyId set);
// folders and files made in iPath (LegacyId null) in the same case stay exactly as they are, and a tie of SortOrder
// between a legacy row and an iPath append is normal.
public abstract partial class LegacyGroupImportTests
{
    private sealed record TreeRow(Guid Id, Guid? ParentId, int SortOrder, CaseDocumentKind Kind, string? Title, int? LegacyId);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_CaseWithFoldersMadeInIPathAndImportedFolders_LeavesTheIPathOnesAlone()
    {
        var (group, legacyCase, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var (folder, rootImage, folderImage, laterImage) = (Next(), Next(), Next(), Next());
        await _content.AddObjectAsync(rootImage, "image", group, legacyCase, owner, LegacyContent.ImageData("r.png", "image/png"), Ct, sortNr: 0);
        await _content.AddObjectAsync(folder, "folder", group, legacyCase, owner, LegacyContent.FolderData("Legacy folder"), Ct, sortNr: 2);
        await _content.AddObjectAsync(folderImage, "image", group, folder, owner, LegacyContent.ImageData("f.png", "image/png"), Ct, sortNr: 0);
        foreach (var id in new[] { rootImage, folderImage, laterImage })
        {
            _fixture.Images.Add(id, RootImageBytes);
        }

        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var caseId = (await CaseAsync(legacyCase)).Id;
        var made = (await (await client.PostAsJsonAsync($"/api/cases/{caseId}/folders", new { title = "Made in iPath" }, Ct)).Content.ReadFromJsonAsync<CaseFolderDto>(JsonOptions, Ct))!;
        var first = await UploadIntoAsync(client, caseId, made.Id, "one.png");
        var second = await UploadIntoAsync(client, caseId, made.Id, "two.png");
        (await client.PutAsJsonAsync($"/api/cases/{caseId}/folders/{made.Id}/order", new { imageIds = new[] { second, first } }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var before = await TreeAsync(caseId);
        var madeRow = before.Single(r => r.Id == made.Id);
        madeRow.Should().BeEquivalentTo(new { ParentId = (Guid?)null, SortOrder = 2, LegacyId = (int?)null });

        // The old iPath moves on: the folder is renamed and moved behind a new image, so the import ranks it 2, the number the iPath folder has.
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Legacy folder', 'Renamed folder'), sort_nr = 5 WHERE id = {folder}", Ct);
        await _content.ExecuteAsync($"UPDATE objects SET status = {LegacyContentMapping.ObjectDeleted} WHERE id = {folderImage}", Ct);
        await _content.AddObjectAsync(laterImage, "image", group, legacyCase, owner, LegacyContent.ImageData("later.png", "image/png"), Ct, sortNr: 3);
        var second2 = await ImportAsync(client, group);

        var after = await TreeAsync(caseId);
        after.Where(r => r.LegacyId is null).Should().BeEquivalentTo(before.Where(r => r.LegacyId is null), "nothing made in iPath is removed, moved, renamed or reordered");
        after.Should().NotContain(r => r.LegacyId == folderImage, "an imported image gone in the old iPath is removed, and nothing else");
        after.Single(r => r.LegacyId == folder).Should().BeEquivalentTo(new { Title = "Renamed folder", SortOrder = 2, ParentId = (Guid?)null });
        after.Single(r => r.LegacyId == laterImage).Should().BeEquivalentTo(new { SortOrder = 1, ParentId = (Guid?)null });
        after.Where(r => r.ParentId == made.Id).OrderBy(r => r.SortOrder).Select(r => r.Id).Should().Equal(second, first);
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(r => r.Kind == LegacyRemovalKind.Document && new[] { folder, rootImage, folderImage, laterImage }.Contains(r.LegacyId), Ct))).Should().Be(0);
        second2.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 1));

        var details = await client.GetAsync($"/api/cases/{caseId}", Ct);
        details.StatusCode.Should().Be(HttpStatusCode.OK, "equal SortOrders list without anything throwing");
        var ids = (await details.Content.ReadFromJsonAsync<CaseDto>(JsonOptions, Ct))!.Documents.Select(d => d.Id).ToList();
        var tied = after.Where(r => r.ParentId is null && r.SortOrder == 2).Select(r => r.Id).Order().ToList();
        tied.Should().HaveCount(2);
        ids.Where(tied.Contains).Should().Equal(tied, "a tie lists in id order");
    }

    // OW1: an imported folder that was deleted in iPath is made again under its legacy id (the LegacyRemoval that the delete wrote is read
    // and deleted by the import).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_ImportedFolderDeletedInIPath_ComesBackUnderItsLegacyId()
    {
        var (group, legacyCase, owner) = await SmallGroupAsync();
        var folder = LegacyMySql.NextId();
        await _content.AddObjectAsync(folder, "folder", group, legacyCase, owner, LegacyContent.FolderData("Legacy folder"), Ct, sortNr: 1);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var caseId = (await CaseAsync(legacyCase)).Id;
        var imported = (await TreeAsync(caseId)).Single(r => r.LegacyId == folder);
        (await client.DeleteAsync($"/api/cases/{caseId}/folders/{imported.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Folder", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        (await TreeAsync(caseId)).Should().ContainSingle(r => r.LegacyId == folder);
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Document && r.LegacyId == folder, Ct))).Should().BeFalse();
    }

    // The one re-import path that C4b opens: an iPath upload inside an imported folder, and then the old iPath deletes that folder.
    // Deliberate: the folder stays (it holds a document from elsewhere), the imported files in it go, the upload is untouched,
    // and the run says so (Skipped, HoldsOtherDocuments). It does not fail the batch.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_FolderDeletedInLegacyThatHoldsAnIPathUpload_FolderAndUploadStayTheImportedFileGoes()
    {
        var (group, legacyCase, owner) = await SmallGroupAsync();
        var (folder, inside) = (LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddObjectAsync(folder, "folder", group, legacyCase, owner, LegacyContent.FolderData("Legacy folder"), Ct, sortNr: 1);
        await _content.AddObjectAsync(inside, "image", group, folder, owner, LegacyContent.ImageData("f.png", "image/png"), Ct);
        _fixture.Images.Add(inside, RootImageBytes);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var caseId = (await CaseAsync(legacyCase)).Id;
        var imported = (await TreeAsync(caseId)).Single(r => r.LegacyId == folder);
        var upload = await UploadIntoAsync(client, caseId, imported.Id, "mine.png");
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {folder}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Folder", LegacyRowOutcome.Skipped, LegacyImportReasons.HoldsOtherDocuments, 1));
        var after = await TreeAsync(caseId);
        after.Should().Contain(r => r.Id == imported.Id && r.LegacyId == folder);
        after.Should().Contain(r => r.Id == upload && r.ParentId == imported.Id && r.LegacyId == null);
        after.Should().NotContain(r => r.LegacyId == inside, "the imported file of a folder deleted in the old iPath goes");
    }

    private Task<List<TreeRow>> TreeAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking()
            .Where(d => d.CaseId == caseId)
            .OrderBy(d => d.Id)
            .Select(d => new TreeRow(d.Id, d.ParentId, d.SortOrder, d.Kind, d.Title, d.LegacyId))
            .ToListAsync(Ct));

    private static async Task<Guid> UploadIntoAsync(HttpClient client, Guid caseId, Guid folderId, string fileName)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        var response = await client.PostAsync($"/api/cases/{caseId}/images?parentId={folderId}", form, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!.Id;
    }
}
