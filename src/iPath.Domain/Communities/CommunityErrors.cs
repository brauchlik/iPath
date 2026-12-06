using iPath.Domain.Common;

namespace iPath.Domain.Communities;

public static class CommunityErrors
{
    public static readonly Error NameRequired =
        Error.Validation("Community.NameRequired", nameof(Community.Name), "Name is required.");

    public static readonly Error NameLength = Error.Validation(
        "Community.NameLength",
        nameof(Community.Name),
        $"Name must be between {Community.NameMinLength} and {Community.NameMaxLength} characters.");

    public static readonly Error DescriptionLength = Error.Validation(
        "Community.DescriptionLength",
        nameof(Community.Description),
        $"Description must not be longer than {Community.DescriptionMaxLength} characters.");

    public static readonly Error GeneralFormInvalid = Error.Validation(
        "Community.GeneralFormInvalid",
        "questionnaireId",
        "The General form must be an active questionnaire of usage CaseDescription.");

    public static readonly Error InvalidCommentGrace = Error.Validation(
        "Community.InvalidCommentGrace",
        nameof(Community.CommentGraceMinutes),
        $"The comment grace time is between 0 and {Community.CommentGraceMaxMinutes} minutes, or empty for the system default.");

    public static readonly Error StorageProfileUnknown = Error.Validation(
        "Community.StorageProfileUnknown",
        "storageProfile",
        "The storage profile is not one of the configured profiles.");

    public static readonly Error ApplicationAlertAddress = Error.Validation(
        "Community.ApplicationAlertAddress",
        nameof(Community.ApplicationAlertAddress),
        $"The contact address for new applications must be one plain e-mail address of at most {Community.ApplicationAlertAddressMaxLength} characters.");

    public static readonly Error InvalidSlug = Error.Validation(
        "Community.InvalidSlug",
        nameof(Community.Slug),
        $"Slug must be {Community.SlugMinLength} to {Community.SlugMaxLength} characters: letters a-z, digits and single hyphens, starting and ending with a letter or digit.");

    public static readonly Error PortalTextLength = Error.Validation(
        "Community.PortalTextLength",
        nameof(Community.PortalText),
        $"Portal text must not be longer than {Community.PortalTextMaxLength} characters.");

    public static readonly Error SlugTaken =
        Error.Conflict("Community.SlugTaken", "Another community already has this slug.");

    public static readonly Error AlreadyMember =
        Error.Conflict("Community.AlreadyMember", "The user is already a member of this community.");

    public static readonly Error MembershipNotFound =
        Error.NotFound("Community.MembershipNotFound", "The user is not a member of this community.");

    public static readonly Error MemberRequired =
        Error.Validation("Community.MemberRequired", "UserId", "Name the user by id or by email address, not both.");

    public static readonly Error BanReasonRequired =
        Error.Validation("Community.BanReasonRequired", "BanReason", "A ban needs a reason.");

    public static readonly Error BanReasonLength = Error.Validation(
        "Community.BanReasonLength",
        "BanReason",
        $"The reason must not be longer than {CommunityMembership.BanReasonMaxLength} characters.");

    public static readonly Error UserBannedHere =
        Error.Conflict("Community.UserBannedHere", "The user is banned from this community; lift the ban first.");

    // One answer for every reason an account cannot act (banned, disabled, unconfirmed, locked, awaiting takeover).
    public static readonly Error UserCannotAct =
        Error.Conflict("Community.UserCannotAct", "The account cannot act (banned, disabled, unconfirmed or locked), so it cannot be made a member or an admin.");

    public static readonly Error UnknownRole =
        Error.Validation("Community.UnknownRole", "Role", "The role must be Member, Admin or Banned.");

    // The anonymous entry page: the same answer for every address that is not a community.
    public static readonly Error SlugNotFound =
        Error.NotFound("Community.NotFound", "There is no community at this address.");

    // Registration and "apply to join" need a community that accepts registrations; front-page registration also
    // needs a default community.
    public static readonly Error RegistrationClosed =
        Error.Conflict("Community.RegistrationClosed", "This community does not accept registrations.");

    public static Error NameTaken(string name) =>
        Error.Conflict("Community.NameTaken", $"A community named '{name}' already exists.");

    public static Error NotFound(Guid id) =>
        Error.NotFound("Community.NotFound", $"Community '{id}' was not found.");
}
