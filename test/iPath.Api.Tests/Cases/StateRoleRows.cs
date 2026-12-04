using iPath.Domain.Cases;

namespace iPath.Api.Tests.Cases;

// TEST2: CaseAccessTests keeps every state and role row of the case rules. The theories of the write endpoints (edit, publish, discard,
// upload, folders, responses, body site) use these twelve: each state, and in it the roles where the rule changes: a draft is its
// owner's alone, also for staff; a member reads Published only; staff read Removed and meet 409 there; an admin of another
// community reaches nothing. Left out: a member of another community and the developer role (an outsider, as NonMember is) and
// the moderator of another group (the scene makes that account no member, so it is an outsider too).
public static class StateRoleRows
{
    private static readonly (CaseState State, ContentRole Role)[] Rows =
    [
        (CaseState.Draft, ContentRole.Owner),
        (CaseState.Draft, ContentRole.Moderator),
        (CaseState.Draft, ContentRole.SystemAdmin),
        (CaseState.Published, ContentRole.Owner),
        (CaseState.Published, ContentRole.Member),
        (CaseState.Published, ContentRole.NonMember),
        (CaseState.Published, ContentRole.CommunityAdminHome),
        (CaseState.Published, ContentRole.CommunityAdminOther),
        (CaseState.Unpublished, ContentRole.Member),
        (CaseState.Unpublished, ContentRole.Moderator),
        (CaseState.Removed, ContentRole.Owner),
        (CaseState.Removed, ContentRole.SystemAdmin),
    ];

    public static TheoryData<CaseState, ContentRole> Representative()
    {
        var data = new TheoryData<CaseState, ContentRole>();
        foreach (var (state, role) in Rows)
        {
            data.Add(state, role);
        }

        return data;
    }
}
