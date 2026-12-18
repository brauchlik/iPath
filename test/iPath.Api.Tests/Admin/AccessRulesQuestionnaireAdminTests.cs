using iPath.Application.Authorization;

namespace iPath.Api.Tests.Admin;

// QROLE1: the rule table for the global role QuestionnaireAdmin, over every Permission (a new permission lands here by itself): the questionnaires
// and the own 2FA, besides what every signed-in account may; nothing else, also not as admin of the community a call names. Admin and Developer
// are not changed by the role (the HTTP matrix keeps them).
public sealed class AccessRulesQuestionnaireAdminTests
{
    private static readonly Permission[] EveryAccount = [Permission.OwnAccount, Permission.ReadCommunity, Permission.UseContent];

    public static TheoryData<Permission> Permissions() => new(Enum.GetValues<Permission>());

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Permissions))]
    public void QuestionnaireAdminOnly_ManageQuestionnairesAndOwnTwoFactor_EverythingElseDenied(Permission permission)
    {
        var questionnaireAdmin = new Actor(Guid.CreateVersion7(), IsSystemAdmin: false, IsDeveloper: false, AdminOf: null, IsQuestionnaireAdmin: true);
        var expected = permission is Permission.ManageQuestionnaires or Permission.ManageTwoFactor || EveryAccount.Contains(permission);

        AccessRules.Allows(questionnaireAdmin, permission, Guid.CreateVersion7()).Should().Be(expected);
        AccessRules.Allows(questionnaireAdmin, permission, null).Should().Be(expected);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Permissions))]
    public void TheRole_AddsNothingToAdminOrDeveloper_OnTheirOtherPermissions(Permission permission)
    {
        var community = Guid.CreateVersion7();
        foreach (var (isAdmin, isDeveloper) in new[] { (true, false), (false, true), (true, true) })
        {
            var without = new Actor(Guid.CreateVersion7(), isAdmin, isDeveloper, null);
            var with = without with { IsQuestionnaireAdmin = true };
            var gained = permission is Permission.ManageQuestionnaires or Permission.ManageTwoFactor;
            AccessRules.Allows(with, permission, community).Should().Be(AccessRules.Allows(without, permission, community) || gained);
        }

        AccessRules.Allows(new Actor(Guid.CreateVersion7(), false, false, null), Permission.ManageQuestionnaires, null).Should().BeFalse("a plain user");
        AccessRules.Allows(new Actor(Guid.CreateVersion7(), true, false, null), Permission.ManageQuestionnaires, null).Should().BeTrue("a system admin");
    }
}
