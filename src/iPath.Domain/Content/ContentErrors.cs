using iPath.Domain.Common;

namespace iPath.Domain.Content;

public static class ContentErrors
{
    public static readonly Error NewsNotFound = Error.NotFound("News.NotFound", "The news item was not found.");

    public static readonly Error NewsTitleRequired = Error.Validation("News.TitleRequired", "title", "The news needs a title.");

    public static readonly Error NewsTitleInvalid = Error.Validation("News.TitleInvalid", "title", "The title holds characters that are not allowed.");

    public static readonly Error NewsTitleLength = Error.Validation("News.TitleLength", "title", $"The title must not be longer than {News.TitleMaxLength} characters.");

    public static readonly Error NewsBodyRequired = Error.Validation("News.BodyRequired", "body", "The news needs a text.");

    public static readonly Error NewsBodyInvalid = Error.Validation("News.BodyInvalid", "body", "The text holds characters that are not allowed.");

    public static readonly Error NewsBodyLength = Error.Validation("News.TextLength", "body", $"The text must not be longer than {News.BodyMaxLength} characters.");

    public static readonly Error NewsAudienceUnknown = Error.Validation("News.AudienceUnknown", "audience", "The audience must be Public or SignedIn.");

    public static readonly Error NewsCommunityNeedsSignedIn = Error.Validation(
        "News.CommunityNeedsSignedIn",
        "audience",
        "News of one community is for signed-in members only.");

    public static readonly Error PageNotFound = Error.NotFound("Page.NotFound", "The page was not found.");

    public static readonly Error PageNameInvalid = Error.Validation(
        "Page.NameInvalid",
        "name",
        $"The name must be 1 to {Page.NameMaxLength} lower-case letters, digits and single hyphens.");

    public static readonly Error PageReserved = Error.Validation("Page.Reserved", "name", "This name is reserved.");

    public static readonly Error PageNameTaken = Error.Conflict("Page.NameTaken", "A page with this name exists already.");

    public static readonly Error PageTitleRequired = Error.Validation("Page.TitleRequired", "title", "The page needs a title.");

    public static readonly Error PageTitleInvalid = Error.Validation("Page.TitleInvalid", "title", "The title holds characters that are not allowed.");

    public static readonly Error PageTitleLength = Error.Validation("Page.TitleLength", "title", $"The title must not be longer than {Page.TitleMaxLength} characters.");

    public static readonly Error PageBodyRequired = Error.Validation("Page.BodyRequired", "body", "The page needs a text.");

    public static readonly Error PageBodyInvalid = Error.Validation("Page.BodyInvalid", "body", "The text holds characters that are not allowed.");

    public static readonly Error PageBodyLength = Error.Validation("Page.TextLength", "body", $"The text must not be longer than {Page.BodyMaxLength} characters.");
}
