using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// IMP2A after the Fable review: Wsi images, the blind rule, Cleared, doubled problems, line breaks, dates. Synthetic texts only.
public abstract partial class LegacyGroupImportTests
{
    private const string BlindCaseData =
        "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments><option_allowadd>1</option_allowadd></data>";

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageReclassifiedAsWsi_StaysUnchangedAndGetsItsCaptionAndMagnification()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await AddImageAsync(image, @case, owner, 1);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _factory.SaveAsync(db => db.CaseDocuments.Single(d => d.LegacyId == image).ReclassifyAsWsi(), Ct);

        var unchanged = await ImportAsync(client, group);
        await _content.SetObjectDataAsync(image, LegacyContent.ImageData($"{image}.jpg", "image/jpeg", "A caption", null, "40"), Ct);
        var filled = await ImportAsync(client, group);
        var third = await ImportAsync(client, group);

        unchanged.Counts.Where(c => c.Kind == "Image").Should().Equal(new LegacyImportCount("Image", LegacyRowOutcome.Unchanged, null, 1));
        filled.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, null, 1)).And.NotContain(c => c.Reason == "Invalid");
        third.Counts.Where(c => c.Kind == "Image").Should().Equal(new LegacyImportCount("Image", LegacyRowOutcome.Unchanged, null, 1));
        var document = await DocumentOfAsync(image);
        (document.Kind, document.Title, document.Magnification).Should().Be((CaseDocumentKind.Wsi, "A caption", "40"));
    }

    private async Task<(HttpClient Client, Guid AccountId, CaseDto View, Guid Document)> BlindViewerAsync(ImageCommentScene s, bool ownImageComment)
    {
        var (client, account) = await _factory.SignedInClientAsync("blindviewer", Ct, Roles.Developer, Roles.Admin);
        var view = await CaseViewAsync(client, s.Case);
        var document = (await DocumentOfAsync(s.Commented)).Id;
        if (ownImageComment)
        {
            var posted = _factory.Time.GetUtcNow().AddDays(-1);
            await _factory.SaveAsync(
                db => db.Comments.Add(Comment.Import(Guid.CreateVersion7(), view.Id, document, account.Id, "My own image comment", posted, null, null, -LegacyMySql.NextId(), posted, CommentType.Comment).Value),
                Ct);
            view = await CaseViewAsync(client, s.Case);
        }

        return (client, account.Id, view, document);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_BlindCaseViewerWithOnlyAnImageComment_DoesNotSeeTheHiddenOpinions()
    {
        var s = await ImageCommentSceneAsync(BlindCaseData);
        await _content.AddAnnotationAsync(LegacyMySql.NextId(), s.Case, s.Owner, "A hidden opinion", Ct);
        await ImportAsync(await DeveloperAdminAsync(), s.Group);

        var (_, _, view, _) = await BlindViewerAsync(s, ownImageComment: true);

        view.Comments.Should().ContainSingle().Which.Text.Should().Be("My own image comment");
        view.HiddenOpinionCount.Should().Be(1);
        view.CommentsHidden.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_BlindCaseWithOnlyImageComments_HiddenOpinionCountIgnoresThem()
    {
        var s = await ImageCommentSceneAsync(BlindCaseData);
        await ImportAsync(await DeveloperAdminAsync(), s.Group);

        var (_, _, view, _) = await BlindViewerAsync(s, ownImageComment: false);

        view.Comments.Should().BeEmpty();
        view.HiddenOpinionCount.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaptionDroppedButMagnificationStays_CountsCleared_FirstImportOfMagnificationOnlyDoesNot()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        var magOnly = LegacyMySql.NextId();
        await AddImageAsync(image, @case, owner, 1, description: "A caption", magnification: "40");
        await AddImageAsync(magOnly, @case, owner, 2, magnification: "20");
        var client = await DeveloperAdminAsync();

        var first = await ImportAsync(client, group);
        await _content.SetObjectDataAsync(image, LegacyContent.ImageData($"{image}.jpg", "image/jpeg", null, null, "40"), Ct);
        var second = await ImportAsync(client, group);

        first.Counts.Should().NotContain(c => c.Kind == "Caption" && c.Reason == "Cleared");
        second.Counts.Should().Contain(new LegacyImportCount("Caption", LegacyRowOutcome.Updated, "Cleared", 1));
        (await DocumentOfAsync(image)).Title.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageWithBrokenXml_PayloadProblemCountedOncePerImage()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(
            image, "image", 0, @case, owner, "<filename>b.jpg</filename><mimetype>image/jpeg</mimetype><comment>A comment</comment><oops>", Ct);
        var tooLong = LegacyMySql.NextId();
        await AddImageAsync(tooLong, @case, owner, 2, comment: new string('c', Comment.TextMaxLength + 3));

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Problem", LegacyRowOutcome.Skipped, "data:NotXml", 1))
            .And.Contain(new LegacyImportCount("Problem", LegacyRowOutcome.Skipped, "comment:Truncated", 1));
        (await ImageCommentAsync(image)).Text.Should().Be("A comment");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaptionWithAnyKindOfLineBreak_GoesToTheDescriptionAndEqualsTheCommentWithAnother()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var breaks = new[] { (char)0x85, (char)0x2028, (char)0x2029 };
        var ids = new List<int>();
        var order = 1;
        foreach (var lineBreak in breaks)
        {
            var id = LegacyMySql.NextId();
            ids.Add(id);
            await AddImageAsync(id, @case, owner, order++, description: $"first{lineBreak}second", comment: "first\nsecond");
        }

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        foreach (var id in ids)
        {
            var document = await DocumentOfAsync(id);
            (document.Title, document.Description).Should().Be((null, "first\nsecond"));
        }

        details.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Skipped, "EqualsCaption", breaks.Length));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCommentOfAnImageWithoutEnteredDate_DeltaRunWritesNothing()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await AddImageAsync(image, @case, owner, 1, comment: "A comment");
        await _content.ExecuteAsync($"UPDATE objects SET entered = NULL WHERE id = {image}", Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var posted = (await ImageCommentAsync(image)).PostedOn;
        _factory.Time.Advance(TimeSpan.FromMinutes(5));

        var second = await ImportAsync(client, group);

        second.Counts.Where(c => c.Kind == "ImageComment").Should().Equal(new LegacyImportCount("ImageComment", LegacyRowOutcome.Unchanged, null, 1));
        (await ImageCommentAsync(image)).PostedOn.Should().Be(posted);
    }
}
