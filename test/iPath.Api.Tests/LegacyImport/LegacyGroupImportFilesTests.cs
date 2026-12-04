using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// FILES1: the legacy class `file` becomes a File document with a NotChecked row; the check pass finds the bytes later.
// Synthetic names and descriptions only.
public abstract partial class LegacyGroupImportTests
{
    private const string SecretName = "Geheimer-Befund-Mueller.pdf";
    private const string SecretDescription = "Beschreibung mit Patientenbezug";

    private sealed record FileScene(int Group, int Case, int Owner, int Both, int StoredOnly, int NoType, int Html, int Deleted, int Comment);

    private async Task<FileScene> FileSceneAsync()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var scene = new FileScene(group, @case, owner, Next(), Next(), Next(), Next(), Next(), Next());
        await _content.AddObjectAsync(scene.Both, "file", 0, @case, owner, LegacyContent.FileData("9001.dat", SecretName, "application/pdf", SecretDescription), Ct, sortNr: 1);
        await _content.AddObjectAsync(scene.StoredOnly, "file", 0, @case, owner, LegacyContent.FileData("9002.doc", null, "application/msword"), Ct, sortNr: 2);
        await _content.AddObjectAsync(scene.NoType, "file", 0, @case, owner, LegacyContent.FileData("9003.x", "report.pdf", string.Empty), Ct, sortNr: 3);
        await _content.AddObjectAsync(scene.Html, "file", 0, @case, owner, LegacyContent.FileData("9004.htm", "page.html", "text/html"), Ct, sortNr: 4);
        await _content.AddObjectAsync(scene.Deleted, "file", 0, @case, owner, LegacyContent.FileData("9005.pdf", "gone.pdf", "application/pdf"), Ct, status: LegacyContentMapping.ObjectDeleted);
        await _content.AddAnnotationAsync(scene.Comment, scene.Both, owner, "On the file", Ct);
        return scene;
    }

    private Task<List<(CaseDocument Document, CaseImage File)>> FileRowsAsync(int legacyCase) =>
        _factory.WithDbContextAsync(async db =>
        {
            var caseId = await db.Cases.Where(c => c.LegacyId == legacyCase).Select(c => c.Id).SingleAsync(Ct);
            var documents = await db.CaseDocuments.AsNoTracking().Where(d => d.CaseId == caseId && d.Kind == CaseDocumentKind.File).OrderBy(d => d.SortOrder).ToListAsync(Ct);
            var ids = documents.Select(d => d.Id).ToList();
            var files = await db.CaseImages.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, Ct);
            return documents.Select(d => (d, files[d.Id])).ToList();
        });

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileObjects_FileDocumentsWithNotCheckedRows()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, s.Group);

        details.Counts.Should().Contain(new LegacyImportCount("File", LegacyRowOutcome.Imported, null, 4))
            .And.NotContain(c => c.Reason == LegacySkipReason.Class("file"));
        var rows = await FileRowsAsync(s.Case);
        rows.Select(r => (r.File.OriginalFileName, r.File.ContentType, r.Document.Description, r.File.ImportStatus, r.File.HasOriginal, r.Document.Stain, r.Document.Magnification))
            .Should().Equal(
                (SecretName, "application/pdf", SecretDescription, LegacyImageStatus.NotChecked, false, null, null),
                ("9002.doc", "application/msword", null, LegacyImageStatus.NotChecked, false, null, null),
                ("report.pdf", "application/pdf", null, LegacyImageStatus.NotChecked, false, null, null),
                ("page.html", "text/html", null, LegacyImageStatus.NotChecked, false, null, null));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == s.Deleted, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileObjects_DocumentTreeShowsKindFileUnavailableUntilChecked()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var view = await CaseViewAsync(client, s.Case);

        view.Documents.Select(d => d.Kind).Should().OnlyContain(k => k == CaseDocumentKind.File).And.HaveCount(4);
        view.Documents[0].Should().Match<iPath.Application.Cases.CaseDocumentDto>(d =>
            d.Description == SecretDescription && d.File!.OriginalFileName == SecretName && !d.File.Available && d.File.Thumbnails == null);
        view.Images.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileObjects_SecondRunChangesNothing()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Where(c => c.Kind == "File").Should().Equal(new LegacyImportCount("File", LegacyRowOutcome.Unchanged, null, 4));
        (await FileRowsAsync(s.Case)).Should().HaveCount(4);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileDescriptionAndTitleEditedInIPath_LegacyWinsOnTheNextRun()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var legacy = (await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.LegacyId == s.Both, Ct))).Description;
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == s.Both).EditStoredFile("Mein Titel", "Hier geändert.", "H&E"), Ct);
        var location = await ImageOfAsync(s.Both);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("File", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1))
            .And.Contain(new LegacyImportCount("File", LegacyRowOutcome.Unchanged, null, 3));
        second.Log.Should().Contain(l => l.Text == $"File {s.Both} overwritten: differs from the old iPath.");
        var document = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.LegacyId == s.Both, Ct));
        (document.Title, document.Description, document.Stain).Should().Be((null, legacy, "H&E"));
        var after = await ImageOfAsync(s.Both);
        (after.ImportStatus, after.StorageProfileId, after.BlobKey, after.Size).Should().Be((location.ImportStatus, location.StorageProfileId, location.BlobKey, location.Size));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileRemovedInIPath_ComesBackAsNotChecked()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == s.Html)), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("File", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1))
            .And.Contain(new LegacyImportCount("File", LegacyRowOutcome.Unchanged, null, 3));
        (await ImageOfAsync(s.Html)).ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Document && r.LegacyId == s.Html, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileDeletedInLegacyLater_RemovedWithItsCommentTombstoned()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {s.Both}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(
        [
            new LegacyImportCount("File", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1),
            new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1),
        ]);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == s.Both, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentOnAFile_AttachedToTheFileDocument()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();

        await ImportAsync(client, s.Group);

        var view = await CaseViewAsync(client, s.Case);
        view.Comments.Single().DocumentId.Should().Be(view.Documents[0].Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileObjects_LogsAndReportCarryNoNamesOrDescriptions()
    {
        var s = await FileSceneAsync();
        var client = await DeveloperAdminAsync();
        var skip = _factory.Logs.Events.Count;

        var details = await ImportAsync(client, s.Group);

        var secrets = new[] { SecretName, SecretDescription, "report.pdf", "page.html", "9002.doc" };
        details.Log.Should().NotBeEmpty();
        foreach (var line in details.Log)
        {
            secrets.Should().NotContain(secret => line.Text.Contains(secret, StringComparison.Ordinal), line.Text);
        }

        details.Counts.Should().OnlyContain(c => c.Reason == null || secrets.All(secret => !c.Reason.Contains(secret, StringComparison.Ordinal)));
        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            var text = LogCapture.FullText(logEvent);
            secrets.Should().NotContain(secret => text.Contains(secret, StringComparison.Ordinal), text);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FileInHiddenFolderOrNestedClass_NotImportedAsFile()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var folder = LegacyMySql.NextId();
        var hiddenFile = LegacyMySql.NextId();
        var inFolder = LegacyMySql.NextId();
        await _content.AddObjectAsync(folder, "folder", 0, @case, owner, LegacyContent.FolderData("F"), Ct);
        await _content.AddObjectAsync(inFolder, "file", 0, folder, owner, LegacyContent.FileData("1.pdf", "a.pdf", "application/pdf"), Ct);
        await _content.AddObjectAsync(hiddenFile, "file", 0, @case, owner, LegacyContent.FileData("2.pdf", "b.pdf", "application/pdf"), Ct, status: LegacyContentMapping.ObjectHidden);
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, group);

        details.Counts.Should().Contain(new LegacyImportCount("File", LegacyRowOutcome.Imported, null, 1));
        var view = await CaseViewAsync(client, @case);
        view.Documents.Single().Children.Single().Kind.Should().Be(CaseDocumentKind.File);
    }
}
