using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

// F1: the types a File or Wsi may carry, the sniffers, and the kinds a stored node may have.
public sealed class StoredFileTests
{
    private const string Hash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    [Theory(Timeout = 60_000)]
    [InlineData("application/octet-stream")]
    [InlineData("application/zip")]
    [InlineData("application/gzip")]
    [InlineData("application/pdf")]
    [InlineData("image/tiff")]
    public void CreateFile_KnownType_Stored(string contentType)
    {
        CaseImage.CreateFile(Guid.NewGuid(), Guid.NewGuid(), "a.bin", contentType, 10, "local", "cases/a/b", Hash).IsSuccess
            .Should().BeTrue();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("text/html")]
    [InlineData("image/svg+xml")]
    [InlineData("application/javascript")]
    [InlineData("text/xml")]
    [InlineData(null)]
    public void CreateFile_TypeThatCouldRender_Refused(string? contentType)
    {
        CaseImage.CreateFile(Guid.NewGuid(), Guid.NewGuid(), "a.html", contentType, 10, "local", "cases/a/b", Hash).Error
            .Should().Be(CaseErrors.UnsupportedImageType);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("application/octet-stream")]
    [InlineData("application/zip")]
    public void Create_ImageFactory_RefusesTheFileTypes(string contentType)
    {
        CaseImage.Create(Guid.NewGuid(), Guid.NewGuid(), "a.jpg", contentType, 10, "local", "cases/a/b", Hash).Error
            .Should().Be(CaseErrors.UnsupportedImageType);
    }

    [Fact(Timeout = 60_000)]
    public void DownloadContentTypes_NeverHoldAPageType()
    {
        CaseImage.DownloadContentTypes.Should().BeSubsetOf(CaseImage.FileContentTypes);
        CaseImage.DownloadContentTypes.Should().NotContain(["text/html", "image/svg+xml", "application/pdf", "text/xml"]);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x00 }, "application/zip")]
    [InlineData(new byte[] { 0x50, 0x4B, 0x05, 0x06, 0x00 }, "application/zip")]
    [InlineData(new byte[] { 0x1F, 0x8B, 0x08 }, "application/gzip")]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, "application/pdf")]
    [InlineData(new byte[] { 0x3C, 0x68, 0x74, 0x6D, 0x6C, 0x3E }, "application/octet-stream")]
    [InlineData(new byte[] { }, "application/octet-stream")]
    public void SniffFileContentType_ByHeader_KnownOrNeutral(byte[] header, string expected)
    {
        CaseImage.SniffFileContentType(header).Should().Be(expected);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(new byte[] { 0x49, 0x49, 0x2A, 0x00 })]
    [InlineData(new byte[] { 0x4D, 0x4D, 0x00, 0x2A })]
    [InlineData(new byte[] { 0x49, 0x49, 0x2B, 0x00 })]
    [InlineData(new byte[] { 0x4D, 0x4D, 0x00, 0x2B })]
    public void SniffContentType_TiffAndBigTiff_AreTiff(byte[] header)
    {
        CaseImage.SniffContentType(header).Should().Be("image/tiff");
    }

    [Theory(Timeout = 60_000)]
    [InlineData(CaseDocumentKind.Image)]
    [InlineData(CaseDocumentKind.Wsi)]
    [InlineData(CaseDocumentKind.File)]
    public void StoredFile_StoredKind_IsCreated(CaseDocumentKind kind)
    {
        CaseDocument.StoredFile(kind, Guid.NewGuid(), Guid.NewGuid(), null, 0, null).Value.Kind.Should().Be(kind);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(CaseDocumentKind.Folder)]
    [InlineData(CaseDocumentKind.ExternalSlide)]
    public void StoredFile_KindWithoutAFile_Refused(CaseDocumentKind kind)
    {
        CaseDocument.StoredFile(kind, Guid.NewGuid(), Guid.NewGuid(), null, 0, null).Error.Should().Be(CaseErrors.DocumentInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Cover_IgnoresSlidesAndFiles()
    {
        var caseId = Guid.NewGuid();
        var file = CaseDocument.StoredFile(CaseDocumentKind.File, Guid.NewGuid(), caseId, null, 0, null).Value;
        var slide = CaseDocument.StoredFile(CaseDocumentKind.Wsi, Guid.NewGuid(), caseId, null, 1, null).Value;
        var image = CaseDocument.Image(Guid.NewGuid(), caseId, null, 2, null).Value;

        CaseDocumentTree.Cover([file, slide, image]).Should().Be(image.Id);
        CaseDocumentTree.Cover([file, slide]).Should().BeNull();
    }
}
