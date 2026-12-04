using FluentAssertions;
using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Tests.Cases;

// K1b: the code and the optional text of a comment, and the import's hands off the code, on their own.
public sealed class CommentCodingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    private static Comment Coded(string? code = "8140/3") =>
        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Text", Now, TimeSpan.FromMinutes(15), CommentType.Comment, code).Value;

    [Theory(Timeout = 30_000)]
    [InlineData("8140/3", "8140/3")]
    [InlineData(" 8070/6 ", "8070/6")]
    [InlineData("8140/4", null)]
    [InlineData("99013/3", "99013/3")]
    [InlineData("9901A/3", "9901A/3")]
    [InlineData("990-990", null)]
    [InlineData("990/3", null)]
    [InlineData("8140", null)]
    [InlineData("M8140/3", null)]
    [InlineData("8140/33", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Parse_TheCodePattern(string? input, string? expected) => Morphology.Parse(input).Should().Be(expected);

    [Theory(Timeout = 30_000)]
    [InlineData("C77", "C77")]
    [InlineData(" c77.3 ", "C77.3")]
    [InlineData("C92.1.100", "C92.1.100")]
    [InlineData("C92.1.10", null)]
    [InlineData("C91-C93", null)]
    [InlineData("C7", null)]
    public void TopographyParse_TheCodePattern(string input, string? expected) => Topography.Parse(input).Should().Be(expected);

    [Fact(Timeout = 30_000)]
    public void TopographyLevels_WalkUpTheShapeOfTheCode()
    {
        Topography.Levels("C92.1.100").Should().Equal("C92.1.100", "C92.1", "C92");
        Topography.Levels("C77.3").Should().Equal("C77.3", "C77");
        Topography.Levels("C77").Should().Equal("C77");
    }

    // K1c: group's own toggle, else the community's, else off; a Note never has the field.
    [Theory(Timeout = 30_000)]
    [InlineData(null, null, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, null, true)]
    public void MorphologyOn_GroupWinsThenCommunityThenOff(bool? group, bool? community, bool expected) =>
        CommentTypeSettings.MorphologyOn(CommentType.Comment, group, community).Should().Be(expected);

    [Fact(Timeout = 30_000)]
    public void MorphologyOn_ANoteNeverHasTheField() => CommentTypeSettings.MorphologyOn(CommentType.Note, true, true).Should().BeFalse();

    [Fact(Timeout = 30_000)]
    public void ParseMorphologyField_WholeRequestOrNothing()
    {
        var ok = CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["comment"] = "on", ["FollowUp"] = "inherit", ["FinalAssessment"] = "off" });
        ok.Value.Should().BeEquivalentTo(new[] { (CommentType.Comment, (bool?)true), (CommentType.FollowUp, null), (CommentType.FinalAssessment, (bool?)false) });
        CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["Note"] = "on" }).IsFailure.Should().BeTrue();
        CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["Comment"] = "maybe" }).IsFailure.Should().BeTrue();
        CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["Comment"] = null }).IsFailure.Should().BeTrue();
        CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["Comment"] = "on", ["comment"] = "off" }).IsFailure.Should().BeTrue();
        CommentTypeSettings.ParseMorphologyField(new Dictionary<string, string?> { ["Bogus"] = "on" }).IsFailure.Should().BeTrue();
    }

    [Fact(Timeout = 30_000)]
    public void Reimport_NeverWritesOrResetsTheCode()
    {
        var comment = Comment.Import(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Legacy", Now, null, null, 1, Now).Value;
        comment.MorphologyCode.Should().BeNull();
        comment.Edit("Legacy", Now, "8140/3").IsSuccess.Should().BeTrue();

        var changed = comment.Reimport(comment.CaseId, null, comment.AuthorId, "Legacy, changed", Now.AddDays(1), null, 1, Now.AddDays(1));

        (changed.Value, comment.Text, comment.MorphologyCode).Should().Be((ReimportChange.Updated, "Legacy, changed", "8140/3"));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(null, "8140/3")]
    [InlineData("", null)]
    [InlineData("8070/3", "8070/3")]
    public void Edit_CodeNullKeepsEmptyClearsElseSets(string? requested, string? expected)
    {
        var comment = Coded();

        comment.Edit("New text", Now, requested).IsSuccess.Should().BeTrue();

        comment.MorphologyCode.Should().Be(expected);
    }

    [Fact(Timeout = 30_000)]
    public void Edit_RaisesTheChangedFieldsOnly_NothingChangedRaisesNothing()
    {
        var comment = Coded();
        comment.ClearDomainEvents();

        comment.Edit("Text", Now).IsSuccess.Should().BeTrue();
        var none = comment.DomainEvents.Count;
        comment.Edit("Text", Now, "8070/3").IsSuccess.Should().BeTrue();
        comment.Edit("Text", Now, answersChanged: true).IsSuccess.Should().BeTrue();

        none.Should().Be(0);
        comment.DomainEvents.OfType<CommentEdited>().Select(e => (e.TextChanged, e.MorphologyChanged, e.AnswersChanged))
            .Should().Equal((false, true, false), (false, false, true));
    }

    [Fact(Timeout = 30_000)]
    public void Text_RequiredUnlessTheCommentCarriesAForm()
    {
        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "  ", Now, TimeSpan.Zero).Error.Should().Be(CaseErrors.CommentRequired);
        var withForm = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), null, Now, TimeSpan.Zero, hasForm: true).Value;
        withForm.Text.Should().BeEmpty();
        withForm.Edit(" ", Now, hasForm: false).Error.Should().Be(CaseErrors.CommentRequired);
        withForm.Edit(" ", Now, hasForm: true).IsSuccess.Should().BeTrue();
    }

    [Fact(Timeout = 30_000)]
    public void Remove_DropsTheCode()
    {
        var comment = Coded();

        comment.Remove(CommentRemover.Manager, Now).IsSuccess.Should().BeTrue();

        comment.MorphologyCode.Should().BeNull();
    }
}
