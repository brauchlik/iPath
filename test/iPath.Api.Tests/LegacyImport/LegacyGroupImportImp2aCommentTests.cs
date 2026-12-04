using iPath.Api.Tests.Infrastructure;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.LegacyImport;

// IMP2A: the legacy image's own comment becomes a case Comment on that image. Synthetic texts only.
public abstract partial class LegacyGroupImportTests
{
    private const string CommentSecret = "Geheimer-Bildkommentar-Meier";

    private sealed record ImageCommentScene(int Group, int Case, int Owner, int Sender, int Commented, int SameAsCaption, int Bare);

    private async Task<ImageCommentScene> ImageCommentSceneAsync(string? caseData = null)
    {
        var (group, @case, owner) = await SmallGroupAsync();
        if (caseData is not null)
        {
            await _content.SetObjectDataAsync(@case, caseData, Ct);
        }

        var sender = LegacyAccounts.Row("imgsender");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, sender);
        await _factory.ImportLegacyAsync(_content.ConnectionString, Ct);
        var scene = new ImageCommentScene(group, @case, owner, sender.Id, LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId());
        await AddImageAsync(scene.Commented, @case, sender.Id, 1, description: "A caption", comment: CommentSecret);
        await AddImageAsync(scene.SameAsCaption, @case, sender.Id, 2, description: "Same words\nin two lines", comment: "  Same words\r\nin two lines ");
        await AddImageAsync(scene.Bare, @case, sender.Id, 3, description: "Only a caption");
        return scene;
    }

    private Task<Comment> ImageCommentAsync(int imageLegacyId) =>
        _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == -imageLegacyId, Ct));

    private Task<Guid> AccountIdOfAsync(int legacyUserId) =>
        _factory.WithDbContextAsync(db => db.UserLogins
            .Where(l => l.LoginProvider == iPath.Application.Accounts.LoginProviders.Legacy && l.ProviderKey == legacyUserId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Select(l => l.UserId)
            .SingleAsync(Ct));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageComment_CaseCommentOnTheImageBySenderAndEnteredDate()
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, s.Group);

        var comment = await ImageCommentAsync(s.Commented);
        var document = await DocumentOfAsync(s.Commented);
        var local = new DateTime(2016, 5, 4, 14, 30, 0, DateTimeKind.Unspecified);
        var entered = new DateTimeOffset(local, TimeZoneInfo.FindSystemTimeZoneById(LegacyContentSettings.DefaultTimeZone).GetUtcOffset(local)).ToUniversalTime();
        (comment.Text, comment.DocumentId, comment.AuthorId, comment.PostedOn, comment.Type, comment.LegacyType, comment.LegacyStatus)
            .Should().Be((CommentSecret, (Guid?)document.Id, await AccountIdOfAsync(s.Sender), entered, CommentType.Comment, null, null));
        details.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Imported, null, 1));
        var view = await CaseViewAsync(client, s.Case);
        view.Comments.Single().DocumentId.Should().Be(document.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCommentEqualToTheCaption_SkippedAndNoCommentMade()
    {
        var s = await ImageCommentSceneAsync();

        var details = await ImportAsync(await DeveloperAdminAsync(), s.Group);

        details.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Skipped, "EqualsCaption", 1));
        (await _factory.WithDbContextAsync(db => db.Comments.AnyAsync(c => c.LegacyId == -s.SameAsCaption || c.LegacyId == -s.Bare, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageComment_SecondRunUnchanged()
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Where(c => c.Kind == "ImageComment" && c.Reason is null).Should().Equal(new LegacyImportCount("ImageComment", LegacyRowOutcome.Unchanged, null, 1));
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(c => c.LegacyId == -s.Commented, Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCommentEditedHere_LegacyTextWinsAndTheTypeStays()
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Comments.Single(c => c.LegacyId == -s.Commented).Edit("My own words", _factory.Time.GetUtcNow()), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        second.Log.Should().Contain(l => l.Text == $"ImageComment {s.Commented} overwritten: changed in iPath since the last import.");
        (await ImageCommentAsync(s.Commented)).Should().BeEquivalentTo(new { Text = CommentSecret, Type = CommentType.Comment });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCommentRemovedHere_RestoredOnTheNextRun()
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var imported = await ImageCommentAsync(s.Commented);
        (await client.DeleteAsync($"/api/cases/{imported.CaseId}/comments/{imported.Id}", Ct)).StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        (await ImageCommentAsync(s.Commented)).IsRemoved.Should().BeTrue();

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        (await ImageCommentAsync(s.Commented)).Should().BeEquivalentTo(new { IsRemoved = false, Text = CommentSecret });
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == -s.Commented, Ct))).Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("comment dropped", LegacyImportReasons.DeletedInLegacy)]
    [InlineData("image deleted", LegacyImportReasons.DeletedInLegacy)]
    [InlineData("image hidden", LegacyImportReasons.HiddenInLegacy)]
    [InlineData("caption now equal", "EqualsCaption")]
    public async Task Import_ImageCommentGoneInLegacy_TombstonedLikeAnAnnotation(string change, string reason)
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var sql = change switch
        {
            "image deleted" => $"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {s.Commented}",
            "image hidden" => $"UPDATE objects SET status = status | {LegacyContentMapping.ObjectHidden} WHERE id = {s.Commented}",
            _ => null,
        };
        if (sql is not null)
        {
            await _content.ExecuteAsync(sql, Ct);
        }
        else
        {
            await _content.SetObjectDataAsync(
                s.Commented,
                change == "comment dropped"
                    ? LegacyContent.ImageData($"{s.Commented}.jpg", "image/jpeg", "A caption")
                    : LegacyContent.ImageData($"{s.Commented}.jpg", "image/jpeg", CommentSecret, CommentSecret),
                Ct);
        }

        var second = await ImportAsync(client, s.Group);
        var third = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("ImageComment", LegacyRowOutcome.Updated, reason, 1));
        third.Counts.Should().NotContain(c => c.Kind == "ImageComment" && c.Outcome == LegacyRowOutcome.Updated);
        (await ImageCommentAsync(s.Commented)).Should().BeEquivalentTo(new { IsRemoved = true, Text = string.Empty, RemovedBy = CommentRemover.Import });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageCommentInABlindCase_HiddenUntilTheViewersOwnComment()
    {
        var s = await ImageCommentSceneAsync(
            "<data><title>Blind</title><description></description><option_hidecomments>1</option_hidecomments><option_allowadd>1</option_allowadd></data>");
        var client = await DeveloperAdminAsync();

        await ImportAsync(client, s.Group);

        var view = await CaseViewAsync(client, s.Case);
        view.Comments.Should().BeEmpty();
        view.HiddenOpinionCount.Should().Be(0);
        (await ImageCommentAsync(s.Commented)).DocumentId.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageComment_LogsAndReportCarryNoCommentText()
    {
        var s = await ImageCommentSceneAsync();
        var client = await DeveloperAdminAsync();
        var skip = _factory.Logs.Events.Count;
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var first = await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.Comments.Single(c => c.LegacyId == -s.Commented).Edit("My own words", _factory.Time.GetUtcNow()), Ct);
        var second = await ImportAsync(client, s.Group);

        foreach (var line in first.Log.Concat(second.Log))
        {
            line.Text.Should().NotContain(CommentSecret).And.NotContain("Same words").And.NotContain("My own words");
        }

        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            LogCapture.FullText(logEvent).Should().NotContain(CommentSecret).And.NotContain("Same words");
        }
    }
}
