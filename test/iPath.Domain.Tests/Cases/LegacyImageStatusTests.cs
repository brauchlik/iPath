using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

public sealed class LegacyImageStatusTests
{
    private const string Share = "legacy-images";

    private static CaseImage Placeholder() =>
        CaseImage.CreateWithoutOriginal(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", "image/jpeg", "local", "cases/aa/bb").Value;

    private static CaseImage Stored() =>
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", "image/jpeg", 10, "local", "cases/aa/cc", new string('a', 64)).Value;

    [Fact(Timeout = 60_000)]
    public void CreateWithoutOriginal_Placeholder_StartsNotCheckedAndShowsNoOriginal()
    {
        var image = Placeholder();

        image.ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
        image.HasServableOriginal.Should().BeFalse();
    }

    [Fact(Timeout = 60_000)]
    public void Create_ImageThatNeverCameFromTheImport_HasNoStatusAndIsServable()
    {
        var image = Stored();

        image.ImportStatus.Should().BeNull();
        image.HasServableOriginal.Should().BeTrue();
    }

    [Fact(Timeout = 60_000)]
    public void PlaceOnShare_Placeholder_KeyComesFromTheLegacyIdOnly()
    {
        var image = Placeholder();

        image.PlaceOnShare(12345, 987, Share).IsSuccess.Should().BeTrue();

        (image.ImportStatus, image.StorageProfileId, image.BlobKey, image.Size).Should().Be((LegacyImageStatus.OnShare, Share, "12/12345", 987L));
        image.HasOriginal.Should().BeFalse("the share has no hash; the file is read, never owned");
        image.HasServableOriginal.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(0, 1, Share)]
    [InlineData(-4, 1, Share)]
    [InlineData(5, -1, Share)]
    [InlineData(5, 1, "Not A Profile")]
    public void PlaceOnShare_InvalidInput_Refused(int legacyId, long size, string profile)
    {
        var image = Placeholder();

        image.PlaceOnShare(legacyId, size, profile).IsFailure.Should().BeTrue();
        image.ImportStatus.Should().Be(LegacyImageStatus.NotChecked);
    }

    [Fact(Timeout = 60_000)]
    public void PlaceOnShare_ImageWithAnOriginalOrNoImportStatus_Refused()
    {
        Stored().PlaceOnShare(5, 1, Share).IsFailure.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(LegacyImageStatus.Missing)]
    [InlineData(LegacyImageStatus.NeedsConversion)]
    [InlineData(LegacyImageStatus.NotChecked)]
    public void MarkImportStatus_PlaceholderStates_AreNeverServed(LegacyImageStatus status)
    {
        var image = Placeholder();

        image.MarkImportStatus(status).IsSuccess.Should().BeTrue();

        image.HasServableOriginal.Should().BeFalse();
        image.StorageProfileId.Should().Be("local", "nothing is read from the share");
    }

    [Theory(Timeout = 60_000)]
    [InlineData(LegacyImageStatus.OnShare)]
    [InlineData(LegacyImageStatus.Moved)]
    public void MarkImportStatus_StatesThatNeedMoreThanAStatus_Refused(LegacyImageStatus status)
    {
        Placeholder().MarkImportStatus(status).IsFailure.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(LegacyImageStatus.NotChecked, true)]
    [InlineData(LegacyImageStatus.Missing, true)]
    public void AttachOriginal_PlaceholderStillWaiting_Accepted(LegacyImageStatus status, bool accepted)
    {
        var image = Placeholder();
        image.MarkImportStatus(status);

        image.AttachOriginal(10, "local", new string('b', 64)).IsSuccess.Should().Be(accepted);
    }

    [Fact(Timeout = 60_000)]
    public void MarkImportStatus_RowThatWasOnShare_GetsItsNormalStoreKeyBackSoAnAttachedOriginalIsFound()
    {
        var image = Placeholder();
        image.PlaceOnShare(12345, 10, Share);

        image.MarkImportStatus(LegacyImageStatus.Missing).IsSuccess.Should().BeTrue();
        image.AttachOriginal(20, "local", new string('b', 64)).IsSuccess.Should().BeTrue();

        (image.BlobKey, image.StorageProfileId, image.Size).Should().Be((CaseImage.BlobKeyFor(image.CaseId, image.Id), "local", 20L));
    }

    [Fact(Timeout = 60_000)]
    public void AttachOriginal_ImageServedFromTheShare_Refused()
    {
        var image = Placeholder();
        image.PlaceOnShare(5, 10, Share);

        image.AttachOriginal(10, "local", new string('b', 64)).IsFailure.Should().BeTrue();
        image.StorageProfileId.Should().Be(Share);
    }

    [Fact(Timeout = 60_000)]
    public void MarkMoved_OnShareRow_OwnsTheOriginalUnderTheNormalKey()
    {
        var image = Placeholder();
        image.PlaceOnShare(12345, 10, Share);

        image.MarkMoved(10, "local", new string('c', 64)).IsSuccess.Should().BeTrue();

        (image.ImportStatus, image.StorageProfileId, image.BlobKey, image.Size, image.ContentHash)
            .Should().Be((LegacyImageStatus.Moved, "local", CaseImage.BlobKeyFor(image.CaseId, image.Id), 10L, new string('c', 64)));
        image.HasOriginal.Should().BeTrue();
        image.HasServableOriginal.Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData(LegacyImageStatus.NotChecked)]
    [InlineData(LegacyImageStatus.Missing)]
    [InlineData(LegacyImageStatus.NeedsConversion)]
    public void MarkMoved_AnythingButOnShare_Refused(LegacyImageStatus status)
    {
        var image = Placeholder();
        image.MarkImportStatus(status);

        image.MarkMoved(10, "local", new string('c', 64)).IsFailure.Should().BeTrue();
        image.ImportStatus.Should().Be(status);
    }

    [Fact(Timeout = 60_000)]
    public void MarkMoved_AlreadyMovedOrNeverImported_Refused()
    {
        var moved = Placeholder();
        moved.PlaceOnShare(5, 10, Share);
        moved.MarkMoved(10, "local", new string('c', 64));

        moved.MarkMoved(10, "local", new string('d', 64)).IsFailure.Should().BeTrue();
        Stored().MarkMoved(10, "local", new string('d', 64)).IsFailure.Should().BeTrue();
        moved.ContentHash.Should().Be(new string('c', 64));
    }

    [Theory(Timeout = 60_000)]
    [InlineData(-1, "local", "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc")]
    [InlineData(10, "Not A Profile", "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc")]
    [InlineData(10, "local", "short")]
    public void MarkMoved_InvalidInput_RefusedAndTheRowStaysOnShare(long size, string profile, string hash)
    {
        var image = Placeholder();
        image.PlaceOnShare(5, 10, Share);

        image.MarkMoved(size, profile, hash).IsFailure.Should().BeTrue();

        (image.ImportStatus, image.StorageProfileId, image.BlobKey).Should().Be((LegacyImageStatus.OnShare, Share, "0/5"));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("image/tiff", true)]
    [InlineData("image/png", true)]
    [InlineData("application/pdf", false)]
    [InlineData("text/html", false)]
    public void CorrectContentType_OnlyAllowedImageTypes(string type, bool accepted)
    {
        var image = Placeholder();

        image.CorrectContentType(type).IsSuccess.Should().Be(accepted);
        image.ContentType.Should().Be(accepted ? type : "image/jpeg");
    }
}
