using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// OW1, the old system wins for imported content on a re-import: what is edited here is written over, what is removed here
// comes back, what is removed in the old iPath goes here too. Rows without a legacy id, the iPath-owned fields and the file
// location of an image stay.
public abstract partial class LegacyGroupImportTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseEditedHere_LegacyWinsWhileCaseTypeAndBodySiteStay()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.LegacyId == s.Case);
                row.Edit("My own title", null, "Biopsy", null, _factory.Time.GetUtcNow());
                row.SetBodySite("C44.6", _factory.Time.GetUtcNow());
            },
            Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        (await CaseAsync(s.Case)).Should().BeEquivalentTo(new { s.Title, CaseType = "Biopsy", BodySiteCode = "C44.6" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseRemovedHere_IsRestoredNotCountedAsChangedHere()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == s.Case).Remove("Removed in iPath", _factory.Time.GetUtcNow()), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        second.Counts.Should().NotContain(c => c.Kind == "Case" && c.Reason == LegacyImportReasons.ChangedHere);
        second.Log.Should().Contain(l => l.Text == $"Case {s.Case} restored: removed in iPath, still in the old iPath.");
        (await CaseAsync(s.Case)).Should().BeEquivalentTo(new { State = CaseState.Published, RemovalReason = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseOwnerAndBlindFlagChangedHere_LegacyWins()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var legacyOwner = (await CaseAsync(s.Case)).OwnerId;
        var moderator = (await _factory.FindByLegacyIdAsync(s.Moderator, Ct))!.Id;
        await _factory.WithDbContextAsync(async db => await db.Cases.Where(c => c.LegacyId == s.Case)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.OwnerId, moderator).SetProperty(c => c.CommentsHiddenUntilOwnComment, true), Ct));

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, null, 1));
        (await CaseAsync(s.Case)).Should().BeEquivalentTo(new { OwnerId = legacyOwner, CommentsHiddenUntilOwnComment = false });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentEditedHere_LegacyTextWinsAndTheTypeStays()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var type = (await CommentAsync(s.Comment)).Type;
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.LegacyId == s.Comment).Edit("My own words", _factory.Time.GetUtcNow()), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        (await CommentAsync(s.Comment)).Should().BeEquivalentTo(new { Text = s.CommentText, Type = type });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentTombstonedByAnEarlierImportAndUndeletedInLegacy_IsUpdatedNotRestored()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {s.Comment}", Ct);
        await ImportAsync(client, s.Group);
        (await CommentAsync(s.Comment)).IsRemoved.Should().BeTrue();
        await _content.ExecuteAsync($"UPDATE annotation SET status = 0 WHERE id = {s.Comment}", Ct);

        var third = await ImportAsync(client, s.Group);

        third.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, null, 1));
        third.Counts.Should().NotContain(c => c.Outcome == LegacyRowOutcome.Restored);
        (await CommentAsync(s.Comment)).Should().BeEquivalentTo(new { IsRemoved = false, Text = s.CommentText });
    }

    // Deleted in legacy, or its object hidden there: removed here too, edited here or not.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_CommentEditedHereAndGoneInLegacy_TombstonedAnyway(bool hiddenObject)
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var (comment, reason) = hiddenObject ? (s.ImageComment, LegacyImportReasons.HiddenInLegacy) : (s.Comment, LegacyImportReasons.DeletedInLegacy);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.LegacyId == comment).Edit("My own words", _factory.Time.GetUtcNow()), Ct);
        await _content.ExecuteAsync(
            hiddenObject
                ? $"UPDATE objects SET status = status | {LegacyContentMapping.ObjectHidden} WHERE id = {s.RootImage}"
                : $"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {comment}",
            Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, reason, 1));
        (await CommentAsync(comment)).Should().BeEquivalentTo(new { IsRemoved = true, Text = string.Empty });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_SlideRemovedHere_IsMadeAgainUnderItsLegacyId()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var slide = LegacyMySql.NextId();
        await _content.AddObjectAsync(slide, "dotslide", 0, @case, owner, LegacyContent.SlideData("S", "https://slides.example.org/1"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _factory.SaveAsync(db => db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == slide)), Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.LegacyId == slide && d.Kind == CaseDocumentKind.ExternalSlide, Ct))).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Document && r.LegacyId == slide, Ct))).Should().BeFalse();
    }

    // A removal made here after the restore is recorded again: the removal row was deleted, so the unique index is free.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentRemovedHereTwice_TheSecondRemovalIsRecordedToo()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var imported = await CommentAsync(s.Comment);
        (await client.DeleteAsync($"/api/cases/{imported.CaseId}/comments/{imported.Id}", Ct)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        await ImportAsync(client, s.Group);

        (await client.DeleteAsync($"/api/cases/{imported.CaseId}/comments/{imported.Id}", Ct)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);

        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == s.Comment, Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageReorderedHere_LegacySortOrderWins()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var legacyOrder = (await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.LegacyId == s.RootImage, Ct))).SortOrder;
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == s.RootImage).Reorder(legacyOrder + 7), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, null, 1));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.LegacyId == s.RootImage, Ct))).SortOrder.Should().Be(legacyOrder);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_NativeCommentAndFolderInAnImportedCase_AreNeverTouched()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var imported = await CaseAsync(s.Case);
        var now = _factory.Time.GetUtcNow();
        var native = Comment.Post(Guid.CreateVersion7(now), imported.Id, null, imported.OwnerId, "Native opinion", now, TimeSpan.FromHours(1)).Value;
        await _factory.SaveAsync(db => db.Comments.Add(native), Ct);
        var folder = await _factory.AddFolderAsync(imported.Id, 9, "Native folder", Ct);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Befund', 'Revidiert') WHERE id = {s.Case}", Ct);
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {s.Folder}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, null, 1));
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == native.Id, Ct)))
            .Should().BeEquivalentTo(new { Text = "Native opinion", IsRemoved = false, LegacyId = (int?)null });
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.Id == folder.Id, Ct)))
            .Should().BeEquivalentTo(new { Title = "Native folder", SortOrder = 9, LegacyId = (int?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageOnTheShare_KeepsItsFileLocationWhenLegacyReordersIt()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var before = await ImageOfAsync(s.SubfolderImage);
        before.ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
        await _factory.SaveAsync(
            db =>
            {
                db.CaseImages.Single(i => i.Id == before.Id).PlaceOnShare(s.SubfolderImage, 1234, LegacyShareScene.Profile);
                db.CaseDocuments.Single(d => d.Id == before.Id).Reorder(9);
            },
            Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, null, 1));
        var after = await ImageOfAsync(s.SubfolderImage);
        (after.ImportStatus, after.StorageProfileId, after.BlobKey, after.Size).Should().Be((LegacyImageStatus.OnShare, LegacyShareScene.Profile, LegacyImageKeys.KeyOf(s.SubfolderImage), 1234L));
    }

    // After the old system won, a run on unchanged data writes nothing: no row is touched and nothing is counted but Unchanged.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RunAfterOldWon_OnUnchangedDataWritesZeroRows()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                db.Cases.Single(c => c.LegacyId == s.Case).Edit("My own title", null, null, null, _factory.Time.GetUtcNow());
                db.Comments.Single(c => c.LegacyId == s.Comment).Edit("My own words", _factory.Time.GetUtcNow());
                db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == s.FolderImage));
            },
            Ct);
        await ImportAsync(client, s.Group);
        var before = await StampsAsync(s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var third = await ImportAsync(client, s.Group);

        (await StampsAsync(s.Group)).Should().BeEquivalentTo(before);
        third.Counts.Where(c => c.Kind is "Case" or "Folder" or "ExternalSlide" or "Image" or "File" or "Comment")
            .Should().OnlyContain(c => c.Outcome == LegacyRowOutcome.Unchanged || c.Outcome == LegacyRowOutcome.Skipped);
    }

    // The per-id lines name ids only: not the title, text or name of what was overwritten or restored.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ChangedHereAndRestoredLines_NameIdsOnly()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var secretTitle = $"Mein geheimer Titel {Guid.NewGuid():N}";
        var secretText = $"Meine geheime Antwort {Guid.NewGuid():N}";
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(
            db =>
            {
                db.Cases.Single(c => c.LegacyId == s.Case).Edit(secretTitle, null, null, null, _factory.Time.GetUtcNow());
                db.Comments.Single(c => c.LegacyId == s.Comment).Edit(secretText, _factory.Time.GetUtcNow());
                db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == s.FolderImage));
            },
            Ct);
        var skip = _factory.Logs.Events.Count;

        var second = await ImportAsync(client, s.Group);

        var lines = second.Log.Select(l => l.Text).ToList();
        lines.Should().Contain($"Case {s.Case} overwritten: changed in iPath since the last import.")
            .And.Contain($"Comment {s.Comment} overwritten: changed in iPath since the last import.")
            .And.Contain($"Image {s.FolderImage} restored: removed in iPath, still in the old iPath.");
        var secrets = new[] { secretTitle, secretText, s.Title, s.CommentText, s.FolderTitle };
        foreach (var line in lines)
        {
            secrets.Should().NotContain(secret => line.Contains(secret, StringComparison.Ordinal), line);
        }

        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            var text = LogCapture.FullText(logEvent);
            secrets.Should().NotContain(secret => text.Contains(secret, StringComparison.Ordinal), text);
        }
    }

    // F1: the legacy flag wins, but never by unhiding the blind opinions of comments made here.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_BlindFlagSetHereOnACaseWithNativeComments_StaysOn()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var imported = await CaseAsync(s.Case);
        var now = _factory.Time.GetUtcNow();
        var native = Comment.Post(Guid.CreateVersion7(now), imported.Id, null, imported.OwnerId, "Native hidden opinion", now, TimeSpan.FromHours(1)).Value;
        await _factory.SaveAsync(db => db.Comments.Add(native), Ct);
        await _factory.WithDbContextAsync(async db => await db.Cases.Where(c => c.LegacyId == s.Case)
            .ExecuteUpdateAsync(u => u.SetProperty(c => c.CommentsHiddenUntilOwnComment, true), Ct));

        await ImportAsync(client, s.Group);

        (await CaseAsync(s.Case)).CommentsHiddenUntilOwnComment.Should().BeTrue();
    }

    // F2: every restore leaves one audit entry (kind and ids only), also for a removal made by a manager.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RestoredCaseAndComment_EachWriteOneImportRestoreAuditEntry()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var comment = await CommentAsync(s.Comment);
        await _factory.SaveAsync(
            db =>
            {
                db.Cases.Single(c => c.LegacyId == s.Case).Remove("Removed in iPath", _factory.Time.GetUtcNow());
                db.Comments.Single(c => c.LegacyId == s.Comment).Remove(CommentRemover.Manager, _factory.Time.GetUtcNow());
            },
            Ct);

        await ImportAsync(client, s.Group);

        var caseKey = comment.CaseId.ToString();
        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.Action == "ImportRestore" && e.ObjectId == caseKey).ToListAsync(Ct));
        entries.Should().HaveCount(2).And.OnlyContain(e => e.ObjectType == "Case" && e.ObjectId == comment.CaseId.ToString());
        entries.Select(e => e.Payload).Should().Contain(p => p.Contains("\"Kind\":\"Case\"")).And.Contain(p => p.Contains("\"Kind\":\"Comment\""));
        entries.Should().NotContain(e => e.Payload.Contains(s.Title) || e.Payload.Contains(s.CommentText));
    }

    // F3: the lines of restored rows are all kept, ids only, past the cap of 100 per reason.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_MoreThanAHundredRestoredComments_AllLinesKept()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var ids = Enumerable.Range(0, 105).Select(_ => LegacyMySql.NextId()).ToList();
        foreach (var id in ids)
        {
            await _content.AddAnnotationAsync(id, @case, owner, $"Comment {id}", Ct);
        }

        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _factory.SaveAsync(db => db.Comments.RemoveRange(db.Comments.Where(c => c.LegacyId != null && ids.Contains(c.LegacyId.Value)).ToList()), Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 105));
        second.Log.Count(l => l.Text.StartsWith("Comment ", StringComparison.Ordinal) && l.Text.Contains(" restored:", StringComparison.Ordinal)).Should().Be(105);
    }

    private Task<Comment> CommentAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == legacyId, Ct));

    // Only the rows of the one imported group: the host is shared, and an earlier test's failed job waits for the fake clock to pass its retry
    // delay, so it imports its own group while a later test advances the clock (FLAKE1).
    private async Task<string> StampsAsync(int legacyGroup) =>
        await _factory.WithDbContextAsync(async db =>
        {
            var group = await db.Groups.AsNoTracking().Where(g => g.LegacyId == legacyGroup).Select(g => g.Id).SingleAsync(Ct);
            var cases = await db.Cases.AsNoTracking().Where(c => c.GroupId == group).Select(c => new { c.Id, c.ModifiedOn, c.ImportedOn }).ToListAsync(Ct);
            var documents = await db.CaseDocuments.AsNoTracking().Where(d => db.Cases.Any(c => c.Id == d.CaseId && c.GroupId == group)).Select(d => new { d.Id, d.ModifiedOn }).ToListAsync(Ct);
            var comments = await db.Comments.AsNoTracking().Where(c => db.Cases.Any(k => k.Id == c.CaseId && k.GroupId == group)).Select(c => new { c.Id, c.ModifiedOn, c.ImportedOn }).ToListAsync(Ct);
            return string.Join(
                '|',
                cases.OrderBy(c => c.Id).Select(c => $"{c.Id}/{c.ModifiedOn:O}/{c.ImportedOn:O}")
                    .Concat(documents.OrderBy(d => d.Id).Select(d => $"{d.Id}/{d.ModifiedOn:O}"))
                    .Concat(comments.OrderBy(c => c.Id).Select(c => $"{c.Id}/{c.ModifiedOn:O}/{c.ImportedOn:O}")));
        });
}
