using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Authorization;

// What a signed-in caller wants to do. Community-scoped permissions are decided for one community.
public enum Permission
{
    // Every signed-in account that may act: its own account (/me, profile, password) and reading a community.
    OwnAccount,
    ReadCommunity,

    // Every signed-in account that may act. Which groups, cases, images and comments it reaches is decided by
    // ContentAccess (effective members, moderators, community admins of the home community), never here.
    UseContent,

    // System admin only.
    ManageUsers,

    // TOKEN1: listing, creating and revoking API tokens (system admin only).
    ManageApiTokens,

    // ADMIN2FA1: the own authenticator app and the code check of the session (system admin; QROLE1: and the questionnaire admin, whose
    // role needs 2FA too).
    ManageTwoFactor,
    CreateCommunity,
    ChangeCommunitySlug,
    ManageCommunityAdmins,
    EditGeneralTerms,
    ManageSettings,

    // Q1: the questionnaires of the admin section (list, upload, versions, settings, active). QROLE1: system admin or questionnaire admin; the
    // questionnaire admin who is no system admin needs a verified 2FA session for every one of these calls (Authorizer.AuthorizeAsync).
    ManageQuestionnaires,

    // D1: the draft trash (list, purge).
    ManageTrash,

    // FB1: reading, exporting and deleting feedback.
    ManageFeedback,

    // CT1: writing news, the front page and pages (system admin only; reading them needs no permission).
    ManageContent,

    // System admin, or an admin of that community.
    EditCommunity,
    ManageMembers,
    EditCommunityTerms,
    ManageApplications,

    // Groups of that community: create, Own members, moderators.
    ManageGroups,

    // The settings of one group (description, blind opinions): its moderators besides the community's admins and the system
    // admin. Asked with AuthorizeGroupAsync, which knows the group's moderators.
    EditGroupSettings,

    // TASK1a: proposing, assigning and cancelling the tasks of a group's cases and reading the group's task list: the group's moderators
    // and the system admin (not the home community's admins: they hold the group's settings, not its task desk). Asked with
    // AuthorizeGroupAsync.
    ManageTasks,

    // Adding and removing a group's members: its moderators besides the same admins (AuthorizeGroupAsync). Appointing and
    // removing moderators stays ManageGroups.
    ManageGroupMembers,

    // Developer (independent of Admin).
    ViewDeveloperTools,

    // E1: outgoing mail settings, pause and resume, send now, the mail log, suspended alerts, the test mail: system admin only.
    ManageMail,

    // GOOGLE1: the Google and OpenID Connect sign-in settings and their check: system admin only.
    ManageSignInProviders,

    // PUSH1: the push notification settings (Firebase project and service-account key): system admin only.
    ManagePush,

    // S1: the event log (a read over the audit table): system admins or developers, an or, like feedback.
    ViewEventLog,
    ViewValueSetStatus,

    // STORE1: the storage profiles, the server default and which communities use which profile: system admin only.
    ManageStorage,

    // Developer and system admin both: the legacy import (P1b).
    ImportLegacyContent,

    // EMAILIN1: the mailboxes cases are made from, fetching now, and the import log: system admin only.
    ManageEmailImport,

    // IMG1: the overview of the old images (counts per import status): system admin only.
    ViewLegacyImages,
}

// Who is asking, as the database says now (not as the cookie said at sign-in), so a role change counts from the
// next request on. AdminOf: the community the request is about, if the caller is one of its admins. IsQuestionnaireAdmin (QROLE1): the
// global role QuestionnaireAdmin; actors built outside a request (jobs, links, the mail import) leave it false, it gives them nothing.
public sealed record Actor(Guid UserId, bool IsSystemAdmin, bool IsDeveloper, Guid? AdminOf, bool IsQuestionnaireAdmin = false);

public static class AccessRules
{
    public static readonly Error Forbidden = Error.Forbidden("Authorization.Forbidden", "You are not allowed to do this.");

    public static bool Allows(Actor actor, Permission permission, Guid? communityId) => permission switch
    {
        Permission.OwnAccount or Permission.ReadCommunity or Permission.UseContent => true,
        Permission.ViewDeveloperTools => actor.IsDeveloper,

        // the architect, 7 Nov: feedback is for system admins OR developers (the Developer role of mockup 21). An or, unlike ImportLegacyContent.
        Permission.ManageFeedback or Permission.ViewEventLog or Permission.ViewValueSetStatus => actor.IsSystemAdmin || actor.IsDeveloper,
        Permission.ImportLegacyContent => actor.IsDeveloper && actor.IsSystemAdmin,

        // QROLE1: the questionnaire admin maintains the questionnaires and sets up the own 2FA that role needs; nothing else (the default below).
        Permission.ManageQuestionnaires or Permission.ManageTwoFactor => actor.IsSystemAdmin || actor.IsQuestionnaireAdmin,
        Permission.EditCommunity or Permission.ManageMembers or Permission.EditCommunityTerms or Permission.ManageApplications
            or Permission.ManageGroups or Permission.EditGroupSettings or Permission.ManageGroupMembers =>
            actor.IsSystemAdmin || (communityId is { } id && actor.AdminOf == id),
        _ => actor.IsSystemAdmin,
    };
}

// The one place that decides who may do what; every handler of a signed-in use case asks it first, before it looks at
// the target. So a caller without the right gets 403 whether or not the target exists, and only a caller with the right
// can get a 404.
public interface IAuthorizer
{
    Task<Result<Actor, Error>> AuthorizeAsync(Permission permission, Guid? communityId, CancellationToken ct);

    // For a permission on one group that its moderators hold as well (EditGroupSettings, ManageGroupMembers): the same rule as above for the home
    // community's admins and the system admin, plus an assigned moderator of this group.
    Task<Result<Actor, Error>> AuthorizeGroupAsync(Permission permission, Group group, CancellationToken ct);
}

public sealed class Authorizer(ICurrentUser currentUser, UserManager<User> users, IAppDbContext db, IAdminStepUp stepUp) : IAuthorizer
{
    public async Task<Result<Actor, Error>> AuthorizeAsync(Permission permission, Guid? communityId, CancellationToken ct)
    {
        var actor = await ActorAsync(communityId, ct);
        if (actor.IsFailure)
        {
            return actor;
        }

        if (!AccessRules.Allows(actor.Value, permission, communityId))
        {
            return AccessRules.Forbidden;
        }

        // QROLE1: the questionnaire admin's role needs 2FA like a system admin's sensitive functions (Kurt, 18 Dec): 2FA set up and a code shown
        // in this session, on every questionnaire call. A system admin keeps the rules of ADMIN2FA1 (the questionnaires are not on its list).
        if (permission == Permission.ManageQuestionnaires && !actor.Value.IsSystemAdmin
            && await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        return actor;
    }

    public async Task<Result<Actor, Error>> AuthorizeGroupAsync(Permission permission, Group group, CancellationToken ct)
    {
        var actor = await ActorAsync(group.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor;
        }

        var moderates = permission is Permission.EditGroupSettings or Permission.ManageGroupMembers or Permission.ManageTasks
            && await Groups.EffectiveMembers.ModeratedGroupIdsOf(db, actor.Value.UserId).ContainsAsync(group.Id, ct);
        return moderates || AccessRules.Allows(actor.Value, permission, group.CommunityId) ? actor : AccessRules.Forbidden;
    }

    private async Task<Result<Actor, Error>> ActorAsync(Guid? communityId, CancellationToken ct)
    {
        var user = currentUser.AccountId is { } id ? await users.FindByIdAsync(id.ToString()) : null;
        if (user is null)
        {
            return AccountErrors.NotSignedIn;
        }

        // The cookie is revalidated only every few minutes; a ban, an admin lock or a new password (the security stamp) in between
        // already counts here, from the row loaded above.
        if (user.ActRefusal() is { } refusal)
        {
            return refusal;
        }

        if (currentUser.SecurityStamp is { Length: > 0 } stamp && stamp != user.SecurityStamp)
        {
            return AccountErrors.NotSignedIn;
        }

        var roles = await users.GetRolesAsync(user);
        var adminOf = communityId is { } community
            && await db.CommunityMemberships.AnyAsync(
                m => m.UserId == user.Id && m.CommunityId == community && m.Role == CommunityRole.Admin,
                ct)
                ? communityId
                : null;
        return new Actor(user.Id, roles.Contains(Roles.Admin), roles.Contains(Roles.Developer), adminOf, roles.Contains(Roles.QuestionnaireAdmin));
    }
}
