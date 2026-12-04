using iPath.Domain.Cases;

namespace iPath.Domain.Tests.Cases;

public sealed class CaseDocumentTests
{
    private static readonly Guid CaseId = Guid.NewGuid();

    [Fact(Timeout = 60_000)]
    public void Folder_ParentFolderOfAnotherCase_ReturnsParentNotAFolderOfTheCase()
    {
        var foreign = Folder(Guid.NewGuid(), null, 0);

        CaseDocument.Folder(Guid.NewGuid(), CaseId, foreign, 0, "Levels", null, null).Error
            .Should().Be(CaseErrors.ParentNotAFolderOfTheCase);
    }

    [Fact(Timeout = 60_000)]
    public void Image_ParentIsAnImage_ReturnsParentNotAFolderOfTheCase()
    {
        var image = Image(null, 0);

        CaseDocument.Image(Guid.NewGuid(), CaseId, image, 0, null).Error.Should().Be(CaseErrors.ParentNotAFolderOfTheCase);
    }

    [Theory(Timeout = 60_000)]
    [InlineData(null)]
    [InlineData("   ")]
    public void Folder_WithoutTitle_ReturnsFolderTitleInvalid(string? title)
    {
        CaseDocument.Folder(Guid.NewGuid(), CaseId, null, 0, title, null, null).Error.Should().Be(CaseErrors.FolderTitleInvalid);
    }

    [Fact(Timeout = 60_000)]
    public void Folder_NestedInAFolderOfTheSameCase_Created()
    {
        var outer = Folder(CaseId, null, 0);

        var inner = CaseDocument.Folder(Guid.NewGuid(), CaseId, outer, 0, "Inner", "Text", null).Value;

        inner.Should().BeEquivalentTo(new { ParentId = (Guid?)outer.Id, Kind = CaseDocumentKind.Folder, Title = "Inner", Description = "Text" });
    }

    [Fact(Timeout = 60_000)]
    public void DepthFirst_Tree_EachNodeThenItsChildrenSiblingsBySortOrder()
    {
        var folder = Folder(CaseId, null, 0);
        var inFolder = Image(folder, 1);
        var subfolder = Folder(CaseId, folder, 0);
        var inSubfolder = Image(subfolder, 0);
        var rootImage = Image(null, 1);

        CaseDocumentTree.DepthFirst([rootImage, inSubfolder, inFolder, subfolder, folder])
            .Should().Equal(folder, subfolder, inSubfolder, inFolder, rootImage);
    }

    [Fact(Timeout = 60_000)]
    public void Cover_ImageAtTheRoot_TheFirstRootImageEvenAfterAFolder()
    {
        var folder = Folder(CaseId, null, 0);
        var inFolder = Image(folder, 0);
        var second = Image(null, 2);
        var first = Image(null, 1);

        CaseDocumentTree.Cover([folder, inFolder, second, first]).Should().Be(first.Id);
    }

    [Fact(Timeout = 60_000)]
    public void Cover_NoImageAtTheRoot_TheFirstImageDepthFirst()
    {
        var first = Folder(CaseId, null, 0);
        var nested = Folder(CaseId, first, 0);
        var deep = Image(nested, 0);
        var shallow = Image(first, 1);
        var later = Folder(CaseId, null, 1);
        var inLater = Image(later, 0);

        CaseDocumentTree.Cover([inLater, later, shallow, deep, nested, first]).Should().Be(deep.Id);
    }

    [Fact(Timeout = 60_000)]
    public void Cover_NoImages_Null()
    {
        CaseDocumentTree.Cover([Folder(CaseId, null, 0)]).Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_EmptyFields_FilledThenUnchanged()
    {
        var image = Image(null, 0);

        image.ReimportCaption(" Title ", null).Value.Should().Be(CaptionReimport.Filled);
        image.ReimportCaption("Title", null).Value.Should().Be(CaptionReimport.Unchanged);
        image.Title.Should().Be("Title");
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_FieldHoldingAnotherValue_OverwrittenAndStainKept()
    {
        var image = Image(null, 0);
        image.EditStoredFile("Mine", "Mine too", "H&E");

        image.ReimportCaption(null, "Legacy").Value.Should().Be(CaptionReimport.Overwritten);

        (image.Title, image.Description, image.Stain).Should().Be((null, "Legacy", "H&E"));
    }

    [Theory(Timeout = 60_000)]
    [InlineData(CaseDocument.TitleMaxLength + 1, 0, "Document.TitleLength")]
    [InlineData(0, CaseDocument.DescriptionMaxLength + 1, "Document.DescriptionLength")]
    public void ReimportCaption_OverTheLimit_ReturnsTheLengthError(int titleLength, int descriptionLength, string code)
    {
        var image = Image(null, 0);

        image.ReimportCaption(new string('t', titleLength), new string('d', descriptionLength)).Error.Code.Should().Be(code);
    }

    [Theory(Timeout = 60_000)]
    [InlineData("40", "40")]
    [InlineData("  100x ", "100x")]
    [InlineData(".", ".")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void ReimportCaption_Magnification_TrimmedBlankIsNull(string? given, string? expected)
    {
        var image = Image(null, 0);

        image.ReimportCaption(null, null, given).IsSuccess.Should().BeTrue();

        image.Magnification.Should().Be(expected);
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_MagnificationAtAndOverTheLimit_StoredThenRefused()
    {
        var image = Image(null, 0);

        image.ReimportCaption(null, null, new string('4', CaseDocument.MagnificationMaxLength)).IsSuccess.Should().BeTrue();
        image.ReimportCaption(null, null, new string('4', CaseDocument.MagnificationMaxLength + 1)).Error.Should().Be(CaseErrors.DocumentMagnificationLength);

        image.Magnification.Should().HaveLength(CaseDocument.MagnificationMaxLength);
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_MagnificationChanged_OverwrittenAndEditStoredFileKeepsIt()
    {
        var image = Image(null, 0);
        image.ReimportCaption(null, null, "20").Value.Should().Be(CaptionReimport.Filled);

        image.ReimportCaption(null, null, "40").Value.Should().Be(CaptionReimport.Overwritten);
        image.EditStoredFile("Mine", null);

        image.Magnification.Should().Be("40");
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_Wsi_Accepted()
    {
        var image = Image(null, 0);
        image.ReclassifyAsWsi();

        image.ReimportCaption("Title", null, "40").Value.Should().Be(CaptionReimport.Filled);
        image.ReimportCaption("Title", null, "40").Value.Should().Be(CaptionReimport.Unchanged);
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_MagnificationWithFormatAndControlCharacters_Cleaned()
    {
        var image = Image(null, 0);
        var zeroWidth = ((char)0x200B).ToString();
        var lineFeed = ((char)0x0A).ToString();
        var nul = ((char)0).ToString();

        image.ReimportCaption(null, null, " 4" + zeroWidth + "0" + lineFeed).IsSuccess.Should().BeTrue();

        image.Magnification.Should().Be("40");
        image.ReimportCaption(null, null, "4" + nul).IsSuccess.Should().BeTrue();
        image.Magnification.Should().BeNull();
    }

    [Fact(Timeout = 60_000)]
    public void ReimportCaption_Folder_ReturnsDocumentInvalid()
    {
        Folder(CaseId, null, 0).ReimportCaption("x", null).Error.Should().Be(CaseErrors.DocumentInvalid);
    }

    private static CaseDocument Folder(Guid caseId, CaseDocument? parent, int sortOrder) =>
        CaseDocument.Folder(Guid.NewGuid(), caseId, parent, sortOrder, "Folder", null, null).Value;

    private static CaseDocument Image(CaseDocument? parent, int sortOrder) =>
        CaseDocument.Image(Guid.NewGuid(), CaseId, parent, sortOrder, null).Value;
}
