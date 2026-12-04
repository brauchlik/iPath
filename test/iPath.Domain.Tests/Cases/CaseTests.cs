using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

public sealed class CaseTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static CaseValues Values() => new("A title", "KH-1", "Text", DescriptionFormat.Plain, "Histology", "C77.0");

    private static Case NewCase() => Case.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Values(), Now.AddDays(-3), null, Now).Value;

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData(" ")]
    public void Create_TitleMissing_ReturnsTitleRequired(string? title)
    {
        var result = Case.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Values() with { Title = title }, Now, null, Now);

        result.Error.Should().Be(CaseErrors.TitleRequired);
    }

    [Fact(Timeout = 60_000)]
    public void Create_TitleTooLong_ReturnsTitleLength()
    {
        var result = Case.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Values() with { Title = new string('a', 201) }, Now, null, Now);

        result.Error.Should().Be(CaseErrors.TitleLength);
    }

    [Fact(Timeout = 60_000)]
    public void Create_Valid_IsDraftWithTheGivenEntryDate()
    {
        var created = NewCase();

        created.Should().BeEquivalentTo(new
        {
            Title = "A title",
            AccessionNo = "KH-1",
            State = CaseState.Draft,
            EnteredOn = Now.AddDays(-3),
            PublishedOn = (DateTimeOffset?)null,
        });
    }

    [Fact(Timeout = 60_000)]
    public void Publish_Draft_PublishedWithDate()
    {
        var created = NewCase();

        created.Publish(Now).IsSuccess.Should().BeTrue();

        created.State.Should().Be(CaseState.Published);
        created.PublishedOn.Should().Be(Now);
    }

    [Fact(Timeout = 60_000)]
    public void Publish_Unpublished_KeepsTheFirstPublicationDate()
    {
        var created = NewCase();
        created.Publish(Now);
        created.Unpublish(Now.AddHours(1));

        created.Publish(Now.AddHours(2));

        created.State.Should().Be(CaseState.Published);
        created.PublishedOn.Should().Be(Now);
    }

    [Fact(Timeout = 60_000)]
    public void Unpublish_Draft_ReturnsInvalidTransition()
    {
        NewCase().Unpublish(Now).Error.Should().Be(CaseErrors.InvalidTransition);
    }

    [Fact(Timeout = 60_000)]
    public void Remove_WithReason_RemovedAndEventCarriesTheReason()
    {
        var created = NewCase();
        created.ClearDomainEvents();

        created.Remove(" offensive ", Now);

        created.State.Should().Be(CaseState.Removed);
        created.RemovalReason.Should().Be("offensive");
        created.DomainEvents.Should().ContainSingle().Which.Should().Be(
            new CaseStateChanged(created.Id, CaseState.Draft, CaseState.Removed, "offensive", Now));
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    public void Remove_WithoutReason_ReturnsReasonRequired(string? reason)
    {
        NewCase().Remove(reason, Now).Error.Should().Be(CaseErrors.RemovalReasonRequired);
    }

    [Fact(Timeout = 60_000)]
    public void Publish_Removed_ReturnsInvalidTransition()
    {
        var created = NewCase();
        created.Remove("wrong group", Now);

        created.Publish(Now).Error.Should().Be(CaseErrors.InvalidTransition);
    }
}

public sealed class CaseImageTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    [Theory(Timeout = 60_000)]
    [InlineData("image/jpeg")]
    [InlineData("IMAGE/PNG")]
    [InlineData("image/bmp")]
    [InlineData("image/tiff")]
    public void Create_AllowedType_StoresTheTypeLowerCase(string contentType)
    {
        var image = CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", contentType, 10, "local", "cases/a/b", Hash).Value;

        image.ContentType.Should().Be(contentType.ToLowerInvariant());
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/octet-stream")]
    public void Create_TypeNotAllowed_ReturnsUnsupportedType(string? contentType)
    {
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", contentType, 10, "local", "cases/a/b", Hash).Error
            .Should().Be(CaseErrors.UnsupportedImageType);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("../etc/passwd")]
    [InlineData("cases/../x")]
    [InlineData("/cases/a")]
    [InlineData("cases//a")]
    [InlineData("C:/x")]
    [InlineData("cases\\a")]
    [InlineData("Cases/A")]
    [InlineData("")]
    [InlineData("cases/a\n")]
    public void IsValidBlobKey_NotOurShape_False(string key)
    {
        CaseImage.IsValidBlobKey(key).Should().BeFalse();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a088")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0g")]
    [InlineData("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a0\n")]
    public void Create_ContentHashNotSha256Hex_ReturnsContentHashInvalid(string? hash)
    {
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", "image/jpeg", 10, "local", "cases/a/b", hash).Error
            .Should().Be(CaseErrors.ContentHashInvalid);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Local")]
    [InlineData("-local")]
    [InlineData("local/x")]
    [InlineData("local\n")]
    [InlineData("a23456789012345678901234567890123456789012345678901")]
    public void Create_StorageProfileIdNotOurShape_ReturnsImageInvalid(string? profileId)
    {
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", "image/jpeg", 10, profileId, "cases/a/b", Hash).Error
            .Should().Be(CaseErrors.ImageInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Create_ContentHash_IsStored()
    {
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", "image/jpeg", 10, "local", "cases/a/b", Hash).Value.ContentHash.Should().Be(Hash);
    }

    [Fact(Timeout = 60_000)]
    public void BlobKeyFor_Ids_IsAValidKey()
    {
        CaseImage.IsValidBlobKey(CaseImage.BlobKeyFor(Guid.NewGuid(), Guid.NewGuid())).Should().BeTrue();
    }
}

public sealed class CommentTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("   ")]
    public void Post_TextMissing_ReturnsTextRequired(string? text)
    {
        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), text, Now, TimeSpan.Zero).Error.Should().Be(CaseErrors.CommentRequired);
    }

    [Fact(Timeout = 60_000)]
    public void Post_TextTooLong_ReturnsTextLength()
    {
        Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), new string('x', 10_001), Now, TimeSpan.Zero).Error.Should().Be(CaseErrors.CommentLength);
    }

    [Fact(Timeout = 60_000)]
    public void Post_Valid_TrimmedWithoutLegacyFields()
    {
        var comment = Comment.Post(Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), "  looks benign ", Now, TimeSpan.Zero).Value;

        comment.Should().BeEquivalentTo(new { Text = "looks benign", PostedOn = Now, LegacyType = (string?)null, LegacyStatus = (int?)null });
    }
}
