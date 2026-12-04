using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.ApiTokens;
using iPath.Domain.Common;

namespace iPath.Application.ApiTokens;

// Who may make an API token, and for whom: the rules in one place, used when a token is made and on every request.
// The creator is a system admin. The subject is the account the token acts as: oneself, or any account that can act and is no other system admin
// (TOKEN2: keeps the reach of a token that is not its creator's own to the rights of an ordinary account).
public static class ApiTokenPolicy
{
    public static bool AccountMayUse(Actor actor) => actor.IsSystemAdmin;

    // Null: the account may be the subject of a token made by the creator. The caller supplies what needs the database.
    public static Error? SubjectRefusal(User subject, Guid creatorId, bool subjectIsAdmin, Error? termsRefusal)
    {
        if (subject.ActRefusal() is not null || termsRefusal is not null)
        {
            return ApiTokenErrors.SubjectCannotAct;
        }

        return subject.Id != creatorId && subjectIsAdmin ? ApiTokenErrors.SubjectIsAdmin : null;
    }
}
