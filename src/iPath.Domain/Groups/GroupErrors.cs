using iPath.Domain.Common;

namespace iPath.Domain.Groups;

public static class GroupErrors
{
    public static readonly Error NameRequired =
        Error.Validation("Group.NameRequired", nameof(Group.Name), "Name is required.");

    public static readonly Error NameLength = Error.Validation(
        "Group.NameLength",
        nameof(Group.Name),
        $"Name must be between {Group.NameMinLength} and {Group.NameMaxLength} characters.");

    public static readonly Error DescriptionLength = Error.Validation(
        "Group.DescriptionLength",
        nameof(Group.Description),
        $"The description must not be longer than {Group.DescriptionMaxLength} characters.");

    public static readonly Error CaseTemplateLength = Error.Validation(
        "Group.CaseTemplateLength",
        nameof(Group.CaseTemplate),
        $"The case template must not be longer than {Group.CaseTemplateMaxLength} characters.");

    public static readonly Error CaseTypeInvalid = Error.Validation(
        "Group.CaseTypeInvalid",
        nameof(Group.CaseTypes),
        $"Each case type must be 1 to {Cases.Case.CaseTypeMaxLength} characters, and each only once.");

    public static readonly Error TooManyCaseTypes = Error.Validation(
        "Group.TooManyCaseTypes",
        nameof(Group.CaseTypes),
        $"At most {Group.MaxCaseTypes} case types.");

    public static Error BlindCasesExist(int count) => new(
        ErrorType.Conflict,
        "Group.BlindCasesExist",
        $"Not possible: {count} cases in this group still have blind opinions on.",
        Data: new Dictionary<string, object?> { ["count"] = count });

    public static readonly Error UnknownBlindMode =
        Error.Validation("Group.UnknownBlindMode", nameof(Group.BlindOpinions), "The blind opinions setting must be Never, Optional or Default.");

    public static readonly Error UnknownMode =
        Error.Validation("Group.UnknownMode", nameof(Group.MembershipMode), "The membership mode must be Own, Inherit or InheritDelta.");

    public static readonly Error NameTaken =
        Error.Conflict("Group.NameTaken", "The community already has a group with this name.");

    // Members of an Inherit group are the community's members; they are managed on the community.
    public static readonly Error MembersInherited =
        Error.Conflict("Group.MembersInherited", "This group's members are the community's members; manage them on the community.");

    // A member or moderator is added only when their account can act (the authorizer's rule).
    public static readonly Error UserBanned =
        Error.Conflict("Group.UserBanned", "The user's account is banned; they cannot be added to the group.");

    public static readonly Error UserDisabled =
        Error.Conflict("Group.UserDisabled", "The user's account is disabled; they cannot be added to the group.");

    public static readonly Error UserUnconfirmed =
        Error.Conflict("Group.UserUnconfirmed", "The user has not confirmed their email address; they cannot be added to the group.");

    public static readonly Error UserCannotAct =
        Error.Conflict("Group.UserCannotAct", "The user's account cannot act (locked, or not taken over yet); they cannot be added to the group.");

    public static readonly Error UnknownRole =
        Error.Validation("Group.UnknownRole", "Role", "The role must be Member, Moderator or Banned.");

    public static readonly Error BanReasonRequired =
        Error.Validation("Group.BanReasonRequired", "BanReason", "A ban needs a reason.");

    public static readonly Error BanReasonLength = Error.Validation(
        "Group.BanReasonLength",
        "BanReason",
        $"The reason must not be longer than {GroupMember.BanReasonMaxLength} characters.");

    public static readonly Error ConsultantOnBanned =
        Error.Validation("Group.ConsultantOnBanned", "Consultant", "A banned user cannot be a consultant.");

    public static readonly Error ConsultantNotAvailable =
        Error.Conflict("Group.ConsultantNotAvailable", "The user is not available as consultant (profile).");

    public static readonly Error UserBannedInCommunity =
        Error.Conflict("Group.UserBannedInCommunity", "The user is banned from the community, so the group's row cannot be changed; lift the community ban first.");

    public static readonly Error MemberThroughCommunity =
        Error.Conflict("Group.MemberThroughCommunity", "The user is a member through the community; this group needs no Member row for them (remove the row instead).");

    public static readonly Error ModeratorNeedsCommunity =
        Error.Conflict("Group.ModeratorNeedsCommunity", "A moderator of an Inherit group must be a member of the community.");

    // Also the answer for a group the caller may not see, so its existence is not revealed.
    public static readonly Error NotFound =
        Error.NotFound("Group.NotFound", "The group was not found.");
}
