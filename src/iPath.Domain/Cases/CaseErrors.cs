using iPath.Domain.Common;

namespace iPath.Domain.Cases;

public static class CaseErrors
{
    public static readonly Error TitleRequired =
        Error.Validation("Case.TitleRequired", nameof(Case.Title), "Title is required.");

    public static readonly Error TitleLength = Error.Validation(
        "Case.TitleLength",
        nameof(Case.Title),
        $"Title must not be longer than {Case.TitleMaxLength} characters.");

    public static readonly Error SubtitleLength = Error.Validation(
        "Case.SubtitleLength",
        nameof(Case.Subtitle),
        $"Subtitle must not be longer than {Case.SubtitleMaxLength} characters.");

    public static readonly Error SubtitleLineBreak =
        Error.Validation("Case.SubtitleLineBreak", nameof(Case.Subtitle), "Subtitle must be a single line.");

    public static readonly Error AccessionNoLength = Error.Validation(
        "Case.AccessionNoLength",
        nameof(Case.AccessionNo),
        $"Accession no. must not be longer than {Case.AccessionNoMaxLength} characters.");

    public static readonly Error DescriptionLength = Error.Validation(
        "Case.DescriptionLength",
        nameof(Case.Description),
        $"Description must not be longer than {Case.DescriptionMaxLength} characters.");

    public static readonly Error UnknownDescriptionFormat =
        Error.Validation("Case.UnknownDescriptionFormat", nameof(Case.DescriptionFormat), "Unknown description format.");

    public static readonly Error CodeLength = Error.Validation(
        "Case.CodeLength",
        nameof(Case.CaseType),
        $"Case type must not be longer than {Case.CaseTypeMaxLength} and body site code not longer than {Case.BodySiteCodeMaxLength} characters.");

    public static readonly Error BodySiteInvalid = Error.Validation(
        "Case.BodySiteInvalid",
        nameof(Case.BodySiteCode),
        "The body site must be an ICD-O-3 topography code such as C77 or C77.3.");

    public static readonly Error BodySiteQualifierInvalid = Error.Validation(
        "Case.BodySiteQualifierInvalid",
        nameof(Case.BodySiteQualifiers),
        "One of the body site qualifiers is not valid for this body site.");

    public static readonly Error CaseTypeNotInList = Error.Validation(
        "Case.CaseTypeNotInList",
        nameof(Case.CaseType),
        "The case type must be one of the group's case types.");

    // WIZ3: the first publication needs a title, free text of the sender's own, or a questionnaire with answers.
    public static readonly Error ContentRequired = Error.Validation(
        "Case.ContentRequired",
        nameof(Case.Title),
        "Give the case a title, some text of your own or answer a questionnaire before it is published.");

    public static readonly Error RemovalReasonRequired = Error.Validation(
        "Case.RemovalReasonRequired",
        nameof(Case.RemovalReason),
        $"A reason of 1 to {Case.RemovalReasonMaxLength} characters is required.");

    public static readonly Error ResponseInvalid = Error.Validation(
        "Response.Invalid",
        "response",
        "The response must be a JSON object with resourceType \"QuestionnaireResponse\", at most 256 KB and not nested too deeply.");

    public static readonly Error ResponseNotTheCaseForm = Error.Conflict(
        "Response.NotTheCaseForm",
        "This questionnaire is not a form this case may use.");

    public static readonly Error ResponseNotTheCommentForm = Error.Conflict(
        "Response.NotTheCommentForm",
        "This questionnaire is not a form this comment may use.");

    public static readonly Error ResponseVersionNotAllowed = Error.Conflict(
        "Response.VersionNotAllowed",
        "A response attaches only to the questionnaire's active version, or stays on the version it was made on.");

    public static readonly Error NotADraft =
        Error.Conflict("Case.NotADraft", "Only a draft can be discarded; unpublish a published case instead.");

    public static readonly Error VersionConflict = Error.Conflict(
        "Case.VersionConflict",
        "The case was changed by someone else since it was loaded. Load it again and repeat the change.");

    public static readonly Error TooManyImages =
        Error.Conflict("Case.TooManyImages", "The case has as many images as it may have.");

    public static readonly Error ImagesChanged = Error.Conflict(
        "Case.ImagesChanged",
        "The case's images changed since they were loaded. Load the case again and repeat the change.");

    public static readonly Error InvalidTransition =
        Error.Conflict("Case.InvalidTransition", "The case cannot change to this state from its current state.");

    // Also the answer for a case the caller may not see, so its existence is not revealed.
    public static readonly Error NotFound = Error.NotFound("Case.NotFound", "The case was not found.");

    public static readonly Error NotPublished =
        Error.Conflict("Case.NotPublished", "Comments can be written on published cases only.");

    public static readonly Error NotTrashed = Error.NotFound("Case.NotTrashed", "The trash holds no such draft.");

    public static readonly Error BlindOpinionsHaveComments = Error.Conflict(
        "Case.BlindOpinionsHaveComments",
        "Opinions cannot be hidden once the case has comments: the others have seen them already.");

    public static readonly Error BlindOpinionsNotOffered = Error.Conflict(
        "Case.BlindOpinionsNotOffered",
        "This group does not offer blind opinions; only switching them off is possible.");

    public static readonly Error NotBlind =
        Error.Conflict("Case.NotBlind", "The case does not hide opinions; every comment is shown already.");

    // Also the answer for a comment the caller may not see, so its existence is not revealed.
    public static readonly Error CommentNotFound = Error.NotFound("Comment.NotFound", "The comment was not found.");

    public static readonly Error CommentIdInvalid = Error.Validation("Comment.IdInvalid", "Id", "The comment id must not be empty.");

    public static readonly Error ViewRegionInvalid =
        Error.Validation("Comment.ViewRegionInvalid", "viewRegion", "The view must be a rectangle inside the image, given as fractions between 0 and 1.");

    public static readonly Error ViewRegionNeedsDocument =
        Error.Validation("Comment.ViewRegionNeedsDocument", "viewRegion", "A view belongs to a comment on a slide.");

    public static readonly Error ViewRegionNotOnThisDocument =
        Error.Validation("Comment.ViewRegionNotOnThisDocument", "viewRegion", "Only a comment on a whole-slide image can carry a view.");

    public static readonly Error ViewThumbnailInvalid =
        Error.Validation("Comment.ViewThumbnailInvalid", "viewRegion.thumbnail", "The view's picture must be a JPEG of at most 24 KB and 200 x 200 pixels, as base64.");

    public static readonly Error CommentLocked =
        Error.Conflict("Comment.Locked", "The comment is locked: its grace time has ended or its author locked it.");

    public static readonly Error CommentRemoved =
        Error.Conflict("Comment.Removed", "The comment was removed.");

    public static readonly Error CommentUnknownType =
        Error.Validation("Comment.UnknownType", "type", "The comment type is not known.");

    public static readonly Error CommentTypeNotAllowedHere =
        Error.Validation("Comment.TypeNotAllowedHere", "type", "A Note belongs on an image; the other types belong on the case.");

    public static readonly Error CommentTypeNotActive =
        Error.Conflict("Comment.TypeNotActive", "This comment type is not switched on for the group.");

    public static readonly Error MorphologyInvalid =
        Error.Validation("Comment.MorphologyInvalid", "morphologyCode", "The morphology code must look like 8140/3.");

    public static readonly Error MorphologyNotAllowed =
        Error.Validation("Comment.MorphologyNotAllowed", "morphologyCode", "This morphology code is not allowed here: the field is off for the comment type, or the code is not in the morphology value set.");

    public static readonly Error CommentNotAnOpinion =
        Error.Conflict("Comment.NotAnOpinion", "Only an opinion on a case with blind opinions can be locked.");

    public static readonly Error CommentRequired =
        Error.Validation("Comment.TextRequired", nameof(Comment.Text), "The comment text is required.");

    public static readonly Error CommentLength = Error.Validation(
        "Comment.TextLength",
        nameof(Comment.Text),
        $"A comment must not be longer than {Comment.TextMaxLength} characters.");

    public static readonly Error FolderTitleInvalid = Error.Validation(
        "Document.FolderTitleInvalid",
        nameof(CaseDocument.Title),
        $"A folder needs a title of at most {CaseDocument.TitleMaxLength} characters.");

    public static readonly Error FolderDescriptionLength = Error.Validation(
        "Document.FolderDescriptionLength",
        nameof(CaseDocument.Description),
        $"A folder description must not be longer than {CaseDocument.DescriptionMaxLength} characters.");

    public static readonly Error DocumentTitleLength = Error.Validation(
        "Document.TitleLength",
        nameof(CaseDocument.Title),
        $"A title must not be longer than {CaseDocument.TitleMaxLength} characters.");

    public static readonly Error DocumentDescriptionLength = Error.Validation(
        "Document.DescriptionLength",
        nameof(CaseDocument.Description),
        $"A description must not be longer than {CaseDocument.DescriptionMaxLength} characters.");

    public static readonly Error DocumentMagnificationLength = Error.Validation(
        "Document.MagnificationLength",
        nameof(CaseDocument.Magnification),
        $"A magnification must not be longer than {CaseDocument.MagnificationMaxLength} characters.");

    public static readonly Error DocumentStainInvalid = Error.Validation(
        "Document.StainInvalid",
        nameof(CaseDocument.Stain),
        "A stain must contain printable text.");

    public static readonly Error DocumentStainLength = Error.Validation(
        "Document.StainLength",
        nameof(CaseDocument.Stain),
        $"A stain must not be longer than {CaseDocument.StainMaxLength} characters.");

    public static readonly Error ParentNotAFolderOfTheCase = Error.Validation(
        "Document.ParentNotAFolderOfTheCase",
        nameof(CaseDocument.ParentId),
        "The parent must be a folder of the same case.");

    public static readonly Error DocumentNotAFolder =
        Error.Conflict("Document.NotAFolder", "The document is not a folder.");

    // Also the answer for a folder of a case the caller may not see, or of another case.
    public static readonly Error FolderNotFound = Error.NotFound("Folder.NotFound", "The folder was not found.");

    public static readonly Error FolderNotEmpty = Error.Conflict("Folder.NotEmpty", "The folder still holds files. Remove them first.");

    public static readonly Error DocumentInvalid =
        Error.Validation("Document.Invalid", nameof(CaseDocument.SortOrder), "The document's order is invalid.");

    // Also the answer for an image of a case the caller may not see.
    public static readonly Error ImageNotFound = Error.NotFound("Image.NotFound", "The image was not found.");

    public static readonly Error FileNotFound = Error.NotFound("File.NotFound", "The file was not found.");

    public static readonly Error UnknownThumbnailSize =
        Error.Validation("Image.UnknownSize", "Size", "The thumbnail size must be small, medium or large.");

    public static readonly Error FileNameInvalid = Error.Validation(
        "Image.FileNameInvalid",
        nameof(CaseImage.OriginalFileName),
        $"The file name is required and must not be longer than {CaseImage.OriginalFileNameMaxLength} characters.");

    public static readonly Error UnsupportedImageType = Error.Validation(
        "Image.UnsupportedType",
        nameof(CaseImage.ContentType),
        "The image type must be JPEG, PNG, GIF, BMP, TIFF or WebP.");

    public static readonly Error ImageInvalid =
        Error.Validation("Image.Invalid", nameof(CaseImage.BlobKey), "The image's size, storage profile or storage key is invalid.");

    public static readonly Error OriginalAlreadyStored =
        Error.Conflict("Image.OriginalAlreadyStored", "The image already has its original; it is never replaced.");

    public static readonly Error ImageTooLarge =
        Error.Validation("Image.TooLarge", "File", "The file is larger than the upload limit.");

    public static readonly Error ImageUnreadable =
        Error.Validation("Image.Unreadable", "File", "The file is not a readable image of the type its content declares.");

    public static readonly Error ImageTooManyPixels =
        Error.Validation("Image.TooManyPixels", "File", "The image has more pixels than the limit.");

    public static readonly Error FileRequired =
        Error.Validation("Image.FileRequired", "File", "One file is required, sent as multipart/form-data.");

    public static readonly Error UploadFormInvalid =
        Error.Validation("Upload.FormInvalid", "File", "The upload carries too many or too large form fields before its file.");

    public static readonly Error StoredQuotaExceeded = Error.PayloadTooLarge(
        "Upload.QuotaExceeded",
        "This upload would take you over your quota of stored files; delete files you no longer need.",
        new Dictionary<string, object?> { ["quota"] = "stored" });

    public static readonly Error DailyQuotaExceeded = Error.PayloadTooLarge(
        "Upload.QuotaExceeded",
        "This upload would take you over your daily upload quota; try again tomorrow (UTC).",
        new Dictionary<string, object?> { ["quota"] = "daily" });

    public static readonly Error TooManyUploads =
        Error.TooManyRequests("Upload.TooManyAtOnce", "Too many uploads of this user are running at the same time; wait for one to finish.");

    public static readonly Error ContentHashInvalid = Error.Validation(
        "Image.ContentHashInvalid",
        nameof(CaseImage.ContentHash),
        "The image's content hash must be a SHA-256 in 64 lower-case hexadecimal characters.");

    public static readonly Error SlideUrlInvalid = Error.Validation(
        "Document.SlideUrlInvalid",
        nameof(CaseDocument.Url),
        $"An external slide needs an absolute http or https address of at most {CaseDocument.UrlMaxLength} characters.");

    // A document that does not exist, or one of another case: the same answer.
    public static readonly Error DocumentNotFound = Error.NotFound("Document.NotFound", "The document was not found in this case.");
}
