using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// IMP2A: the legacy image's caption (description), comment and magnification. Synthetic texts only.
public abstract partial class LegacyGroupImportTests
{
    private const string CaptionSecret = "Geheime-Bildunterschrift-Mueller";

    private sealed record CaptionScene(int Group, int Case, int Owner, int Short, int Exact200, int Over201, int MultiLine, int Empty, int Padded);

    private async Task<CaptionScene> CaptionSceneAsync()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var scene = new CaptionScene(group, @case, owner, Next(), Next(), Next(), Next(), Next(), Next());
        await AddImageAsync(scene.Short, @case, owner, 1, description: CaptionSecret);
        await AddImageAsync(scene.Exact200, @case, owner, 2, description: new string('a', 200));
        await AddImageAsync(scene.Over201, @case, owner, 3, description: new string('b', 201));
        await AddImageAsync(scene.MultiLine, @case, owner, 4, description: "first line\nsecond line");
        await AddImageAsync(scene.Empty, @case, owner, 5, description: "   ");
        await AddImageAsync(scene.Padded, @case, owner, 6, description: "  padded  ");
        return scene;
    }

    private Task AddImageAsync(int id, int parent, int owner, int sortNr, string? description = null, string? comment = null, string? magnification = null, int status = 0) =>
        _content.AddObjectAsync(id, "image", 0, parent, owner, LegacyContent.ImageData($"{id}.jpg", "image/jpeg", description, comment, magnification), Ct, status: status, sortNr: sortNr);

    private Task<CaseDocument> DocumentOfAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.LegacyId == legacyId, Ct));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaption_ShortLineIsTitleLongOrMultiLineIsDescription()
    {
        var s = await CaptionSceneAsync();
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, s.Group);

        var rows = new List<(string? Title, string? Description)>();
        foreach (var id in new[] { s.Short, s.Exact200, s.Over201, s.MultiLine, s.Empty, s.Padded })
        {
            var document = await DocumentOfAsync(id);
            rows.Add((document.Title, document.Description));
            document.Stain.Should().BeNull();
        }

        rows.Should().Equal(
            (CaptionSecret, null),
            (new string('a', 200), null),
            (null, new string('b', 201)),
            (null, "first line\nsecond line"),
            (null, null),
            ("padded", null));
        details.Counts.Should().Contain(
        [
            new LegacyImportCount("Caption", LegacyRowOutcome.Imported, "Title", 3),
            new LegacyImportCount("Caption", LegacyRowOutcome.Imported, "Description", 2),
        ]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaptionOverTheDescriptionLimit_CutAndCountedTruncated()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await AddImageAsync(image, @case, owner, 1, description: new string('c', CaseDocument.DescriptionMaxLength + 5));
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, group);

        (await DocumentOfAsync(image)).Description.Should().HaveLength(CaseDocument.DescriptionMaxLength);
        details.Counts.Should().Contain(new LegacyImportCount("Problem", LegacyRowOutcome.Skipped, "description:Truncated", 1));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaption_SecondRunUnchanged()
    {
        var s = await CaptionSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Where(c => c.Kind == "Image").Should().Equal(new LegacyImportCount("Image", LegacyRowOutcome.Unchanged, null, 6));
        second.Counts.Where(c => c.Kind == "Caption").Should().BeEquivalentTo(
        [
            new LegacyImportCount("Caption", LegacyRowOutcome.Unchanged, "Title", 3),
            new LegacyImportCount("Caption", LegacyRowOutcome.Unchanged, "Description", 2),
        ]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaptionEditedInIPath_LegacyWinsAndStainStays()
    {
        var s = await CaptionSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == s.Short).EditStoredFile("Mein Titel", "Meine Beschreibung", "H&E"), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1))
            .And.Contain(new LegacyImportCount("Image", LegacyRowOutcome.Unchanged, null, 5));
        second.Log.Should().Contain(l => l.Text == $"Image {s.Short} overwritten: differs from the old iPath.");
        var document = await DocumentOfAsync(s.Short);
        (document.Title, document.Description, document.Stain).Should().Be((CaptionSecret, null, "H&E"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaptionAddedAndDroppedInLegacy_FilledThenCleared()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await AddImageAsync(image, @case, owner, 1);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _content.SetObjectDataAsync(image, LegacyContent.ImageData($"{image}.jpg", "image/jpeg", "now with a caption"), Ct);

        var filled = await ImportAsync(client, group);

        filled.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, null, 1))
            .And.Contain(new LegacyImportCount("Caption", LegacyRowOutcome.Updated, "Title", 1));
        (await DocumentOfAsync(image)).Title.Should().Be("now with a caption");
        await _content.SetObjectDataAsync(image, LegacyContent.ImageData($"{image}.jpg", "image/jpeg"), Ct);

        var cleared = await ImportAsync(client, group);

        cleared.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1))
            .And.Contain(new LegacyImportCount("Caption", LegacyRowOutcome.Updated, "Cleared", 1));
        (await DocumentOfAsync(image)).Title.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCaption_LogsAndReportCarryNoCaptionText()
    {
        var s = await CaptionSceneAsync();
        var client = await DeveloperAdminAsync();
        var skip = _factory.Logs.Events.Count;

        var details = await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == s.Short).EditStoredFile("Mein Titel", null), Ct);
        var second = await ImportAsync(client, s.Group);

        foreach (var line in details.Log.Concat(second.Log))
        {
            line.Text.Should().NotContain(CaptionSecret).And.NotContain("first line").And.NotContain("padded");
        }

        foreach (var count in details.Counts.Concat(second.Counts))
        {
            (count.Reason ?? string.Empty).Should().NotContain(CaptionSecret).And.NotContain("first line");
        }

        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            var text = LogCapture.FullText(logEvent);
            text.Should().NotContain(CaptionSecret).And.NotContain("first line");
        }
    }
}
