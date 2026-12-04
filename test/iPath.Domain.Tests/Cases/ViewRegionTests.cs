using FluentAssertions;
using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

// VIEW1: the rules of the region (fractions of the image) and where a comment may carry one.
public sealed class ViewRegionTests
{
    private sealed record Carrier(ViewRegion? Region);

    private static readonly DateTimeOffset Now = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 30_000)]
    [InlineData(0.0, 0.0, 1.0, 1.0)]
    [InlineData(0.25, 0.5, 0.5, 0.5)]
    [InlineData(0.5, 0.5, 1e-5, 1e-5)]
    [InlineData(0.999999, 0.0, 1e-6, 1.0)]
    public void Create_InsideTheImage_Accepts(double x, double y, double width, double height) =>
        ViewRegion.Create(x, y, width, height).Value.Should().BeEquivalentTo(new { X = x, Y = y, Width = width, Height = height });

    [Theory(Timeout = 30_000)]
    [InlineData(double.NaN, 0.0, 0.5, 0.5)]
    [InlineData(0.0, double.PositiveInfinity, 0.5, 0.5)]
    [InlineData(-0.1, 0.0, 0.5, 0.5)]
    [InlineData(0.0, -1e-9, 0.5, 0.5)]
    [InlineData(1.0, 0.0, 0.5, 0.5)]
    [InlineData(0.0, 1.5, 0.5, 0.5)]
    [InlineData(0.0, 0.0, 0.0, 0.5)]
    [InlineData(0.0, 0.0, 0.5, 5e-7)]
    [InlineData(0.0, 0.0, 1.1, 0.5)]
    [InlineData(0.6, 0.0, 0.5, 0.5)]
    [InlineData(0.0, 0.6, 0.5, 0.5)]
    [InlineData(0.0, 0.0, 0.5, double.NegativeInfinity)]
    [InlineData(0.9999995, 0.0, 1e-6, 0.5)]
    [InlineData(0.0, 0.9999995, 0.5, 1e-6)]
    public void Create_OutOfRange_IsRefused(double x, double y, double width, double height) =>
        ViewRegion.Create(x, y, width, height).Error.Should().Be(CaseErrors.ViewRegionInvalid);

    [Fact(Timeout = 30_000)]
    public void ToString_NeverPrintsTheThumbnail()
    {
        var region = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, "c2VjcmV0LXBpY3R1cmU=").Value;
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.Zero, CommentType.Note, view: region, documentKind: CaseDocumentKind.Wsi).Value;

        region.ToString().Should().NotContain("c2VjcmV0").And.Contain("0.3").And.Contain("HasThumbnail = True");
        new Carrier(region).ToString().Should().NotContain("c2VjcmV0");
        comment.View!.ToString().Should().NotContain("c2VjcmV0");
    }

    [Fact(Timeout = 30_000)]
    public void Create_BeyondTheEdgeByTheSlackOnly_ClampsToTheImage()
    {
        var region = ViewRegion.Create(0.5, 0.25, 0.5 + 5e-7, 0.75 + 9e-7).Value;

        (region.X + region.Width, region.Y + region.Height).Should().Be((1.0, 1.0));
    }

    [Fact(Timeout = 30_000)]
    public void Create_MoreThanTheSlackBeyondTheEdge_IsRefused() =>
        ViewRegion.Create(0.5, 0.0, 0.5 + 2e-6, 0.5).Error.Should().Be(CaseErrors.ViewRegionInvalid);

    [Fact(Timeout = 30_000)]
    public void Post_OnAWsi_KeepsTheView()
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, "abcd").Value;

        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.Zero, CommentType.Note, view: view, documentKind: CaseDocumentKind.Wsi).Value;

        comment.View.Should().Be(view);
    }

    [Fact(Timeout = 30_000)]
    public void Post_WithoutADocument_NeedsOne()
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4).Value;

        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "Here", Now, TimeSpan.Zero, view: view).Error.Should().Be(CaseErrors.ViewRegionNeedsDocument);
    }

    [Theory(Timeout = 30_000)]
    [InlineData(CaseDocumentKind.Image)]
    [InlineData(CaseDocumentKind.Folder)]
    [InlineData(CaseDocumentKind.File)]
    [InlineData(CaseDocumentKind.ExternalSlide)]
    [InlineData(null)]
    public void Post_OnAnythingButAWsi_IsRefused(CaseDocumentKind? kind)
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4).Value;

        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.Zero, view: view, documentKind: kind).Error
            .Should().Be(CaseErrors.ViewRegionNotOnThisDocument);
    }

    [Fact(Timeout = 30_000)]
    public void Remove_ClearsTheView()
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, "abcd").Value;
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.Zero, view: view, documentKind: CaseDocumentKind.Wsi).Value;

        comment.Remove(CommentRemover.Author, Now).IsSuccess.Should().BeTrue();

        comment.View.Should().BeNull();
    }

    [Fact(Timeout = 30_000)]
    public void RemoveByImport_ClearsTheView()
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, "abcd").Value;
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.Zero, view: view, documentKind: CaseDocumentKind.Wsi).Value;

        comment.RemoveByImport(Now);

        comment.View.Should().BeNull();
    }

    [Fact(Timeout = 30_000)]
    public void Edit_LeavesTheView()
    {
        var view = ViewRegion.Create(0.1, 0.2, 0.3, 0.4, "abcd").Value;
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Here", Now, TimeSpan.FromMinutes(5), view: view, documentKind: CaseDocumentKind.Wsi).Value;

        comment.Edit("Changed", Now).IsSuccess.Should().BeTrue();

        comment.View.Should().Be(view);
    }
}
