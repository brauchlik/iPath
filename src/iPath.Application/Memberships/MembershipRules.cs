using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Memberships;

public static class MemberRoles
{
    public const string None = "None";

    public static Result<GroupRole?, Error> ParseGroup(string? role)
    {
        if (string.IsNullOrWhiteSpace(role) || string.Equals(role.Trim(), None, StringComparison.OrdinalIgnoreCase))
        {
            return (GroupRole?)null;
        }

        return Enum.TryParse<GroupRole>(role.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !role.Any(char.IsDigit)
            ? parsed
            : GroupErrors.UnknownRole;
    }

    public static Result<CommunityRole?, Error> ParseCommunity(string? role)
    {
        if (string.IsNullOrWhiteSpace(role) || string.Equals(role.Trim(), None, StringComparison.OrdinalIgnoreCase))
        {
            return (CommunityRole?)null;
        }

        return Enum.TryParse<CommunityRole>(role.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !role.Any(char.IsDigit)
            ? parsed
            : CommunityErrors.UnknownRole;
    }
}

// The person a group row is about, as the group's home community knows them: a member there (any role but Banned), or banned
// there. Read from the database before the account is looked up, so the rules answer the same for a missing account and an
// outsider.
internal readonly record struct GroupTarget(bool CommunityMember, bool CommunityBanned)
{
    public static readonly GroupTarget InheritedMember = new(CommunityMember: true, CommunityBanned: false);
}

internal sealed class GroupTargets(Dictionary<(Guid CommunityId, Guid UserId), CommunityRole> roles)
{
    public GroupTarget Of(Guid communityId, Guid userId) => roles.TryGetValue((communityId, userId), out var role)
        ? new GroupTarget(role != CommunityRole.Banned, role == CommunityRole.Banned)
        : default;

    public static async Task<GroupTargets> LoadAsync(IAppDbContext db, IReadOnlyCollection<Guid> communityIds, IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        new((await db.CommunityMemberships.AsNoTracking()
                .Where(m => communityIds.Contains(m.CommunityId) && userIds.Contains(m.UserId))
                .Select(m => new { m.CommunityId, m.UserId, m.Role })
                .ToListAsync(ct))
            .ToDictionary(m => (m.CommunityId, m.UserId), m => m.Role));

    public static async Task<GroupTarget> OfAsync(IAppDbContext db, Guid communityId, Guid userId, CancellationToken ct) =>
        (await LoadAsync(db, [communityId], [userId], ct)).Of(communityId, userId);
}

// The one rule table for group rows (the M1 report (project archive), "Rule table"), used by the two Saves (the group's and the user's). Who: a system admin everything; a home community's admin the groups of that community
// (outsiders and moderators included); a moderator the groups they moderate, and there only people of the home community, never
// a Moderator row (not another's, not their own). CanSet decides both the roles a row offers (AllowedRoles) and what a route
// accepts. Authorize answers 403 from the caller's scope and the community rows alone, before the account is looked up.
internal sealed record GroupScope(Actor Actor, HashSet<Guid> Administered, HashSet<Guid> Moderated)
{
    private static readonly GroupRole?[] Targets = [null, GroupRole.Member, GroupRole.Moderator, GroupRole.Banned];

    // Also who may search every account for this group (decision 1 of the third round; never by email).
    public bool ByAdmin(Group group) => Actor.IsSystemAdmin || Administered.Contains(group.CommunityId);

    public bool InScope(Group group) => ByAdmin(group) || Moderated.Contains(group.Id);

    // X8 (H1 rule A): the user views (/api/admin/users/{id}/...) are the system admin's alone, decided before any account is looked up;
    // community admins and moderators use the group's and the community's own views.
    public static async Task<Result<GroupScope, Error>> ForSystemAdminAsync(IAuthorizer authorizer, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        return actor.IsFailure ? actor.Error : new GroupScope(actor.Value, [], []);
    }

    public static GroupScope For(Actor actor, Group group, bool moderates) =>
        new(actor, actor.AdminOf == group.CommunityId ? [group.CommunityId] : [], moderates ? [group.Id] : []);

    // A caller who may search every account may learn whether one exists; a moderator may not (the uniform 403 or 404).
    public bool MayLookUpAnyAccount => Actor.IsSystemAdmin || Administered.Count > 0;

    // Called for any change of a row (the role, or only a flag or a reason), not only for a new role.
    public Error? CanSet(Group group, GroupRole? current, GroupRole? target, GroupTarget who) =>
        Authorize(group, current, target, who) ?? Conflict(group, current, target, who);

    // Every check a write route makes: who may, the account, then the row's state. A missing account is a 404 only for a caller
    // whom Authorize let through.
    public Error? Check(Group group, GroupRole? current, GroupRole? target, GroupTarget who, User? user)
    {
        if (Authorize(group, current, target, who) is { } forbidden)
        {
            return forbidden;
        }

        if (user is null)
        {
            return AccountErrors.NotFound;
        }

        if (Conflict(group, current, target, who) is { } conflict)
        {
            return conflict;
        }

        // Granting membership or the Moderator role needs an account that can act; taking rights away (a ban, a removal, Moderator to
        // Member) never does. A moderator gets one answer for every account state, which no list shows them.
        if (!Grants(current, target) || GroupCommands.TargetRefusal(user) is not { } refusal)
        {
            return null;
        }

        return ByAdmin(group) ? refusal : GroupErrors.UserCannotAct;
    }

    private static bool Grants(GroupRole? current, GroupRole? target) =>
        target is GroupRole.Member or GroupRole.Moderator && current != target && !(current == GroupRole.Moderator && target == GroupRole.Member);

    public IReadOnlyList<string> AllowedRoles(Group group, GroupRole? current, GroupTarget who) => !InScope(group)
        ? []
        : Targets.Where(t => t != current && CanSet(group, current, t, who) is null).Select(t => t?.ToString() ?? MemberRoles.None).ToList();

    // Whether "Add" can create any row here: a Member or a Moderator row for an outsider or for a person of the community.
    public bool CanAdd(Group group) =>
        new GroupTarget[] { default, GroupTarget.InheritedMember }.Any(who =>
            new GroupRole?[] { GroupRole.Member, GroupRole.Moderator }.Any(t => CanSet(group, null, t, who) is null));

    private Error? Authorize(Group group, GroupRole? current, GroupRole? target, GroupTarget who)
    {
        // Defence in depth: the callers build the scope from the one group (or the system admin's), and the saver and the handler's
        // permission check refuse first, so this layer cannot fire over HTTP; GroupScopeLayersTests pins it alone.
        if (!InScope(group))
        {
            return AccessRules.Forbidden;
        }

        if (ByAdmin(group))
        {
            return null;
        }

        // A moderator: never to or from Moderator; a new row, or a banned row made a member again, only for a person of the
        // home community.
        if (current == GroupRole.Moderator || target == GroupRole.Moderator)
        {
            return AccessRules.Forbidden;
        }

        return !who.CommunityMember && (current is null || (current == GroupRole.Banned && target == GroupRole.Member)) ? AccessRules.Forbidden : null;
    }

    private static Error? Conflict(Group group, GroupRole? current, GroupRole? target, GroupTarget who)
    {
        // Pure Inherit takes no Member or Banned rows, only moderators; an existing Banned row there is read-only.
        if (group.MembershipMode == GroupMembershipMode.Inherit && (target is GroupRole.Member or GroupRole.Banned || current == GroupRole.Banned))
        {
            return GroupErrors.MembersInherited;
        }

        if (who.CommunityBanned)
        {
            return GroupErrors.UserBannedInCommunity;
        }

        if (target == GroupRole.Moderator && group.MembershipMode == GroupMembershipMode.Inherit && !who.CommunityMember)
        {
            return GroupErrors.ModeratorNeedsCommunity;
        }

        // Inherit + delta: a person of the community is a member through it; a Member row would only tie them to the group when
        // they leave the community. An existing Member row keeps its flags editable.
        return target == GroupRole.Member && current != GroupRole.Member && group.MembershipMode != GroupMembershipMode.Own && who.CommunityMember
            ? GroupErrors.MemberThroughCommunity
            : null;
    }
}

// The same for community rows, used by the two Saves, add, remove, set role and grant: a system admin everything; a
// community's admin their community, except Admin rows (making, removing, banning or unbanning an Admin is the system admin's).
internal sealed record CommunityScope(Actor Actor, HashSet<Guid> Administered)
{
    private static readonly CommunityRole?[] Targets = [null, CommunityRole.Member, CommunityRole.Admin, CommunityRole.Banned];

    public bool InScope(Guid communityId) => Actor.IsSystemAdmin || Administered.Contains(communityId);

    // X8 (H1 rule A): as GroupScope.ForSystemAdminAsync.
    public static async Task<Result<CommunityScope, Error>> ForSystemAdminAsync(IAuthorizer authorizer, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        return actor.IsFailure ? actor.Error : new CommunityScope(actor.Value, []);
    }

    public static CommunityScope For(Actor actor, Guid communityId) => new(actor, actor.AdminOf == communityId ? [communityId] : []);

    public Error? CanSet(Guid communityId, CommunityRole? current, CommunityRole? target)
    {
        if (!InScope(communityId))
        {
            return AccessRules.Forbidden;
        }

        return (current == CommunityRole.Admin || target == CommunityRole.Admin) && !Actor.IsSystemAdmin ? AccessRules.Forbidden : null;
    }

    // Every check a community write route makes, in the group's order: who may (403), the account (404), then granting membership or
    // Admin needs an account that can act (a ban, a removal or Admin to Member never does).
    public Error? Check(Guid communityId, CommunityRole? current, CommunityRole? target, User? user)
    {
        if (CanSet(communityId, current, target) is { } forbidden)
        {
            return forbidden;
        }

        if (user is null)
        {
            return AccountErrors.NotFound;
        }

        var grants = target is CommunityRole.Member or CommunityRole.Admin && current != target && !(current == CommunityRole.Admin && target == CommunityRole.Member);
        return grants && user.ActRefusal() is not null ? CommunityErrors.UserCannotAct : null;
    }

    public IReadOnlyList<string> AllowedRoles(Guid communityId, CommunityRole? current) => !InScope(communityId)
        ? []
        : Targets.Where(t => t != current && CanSet(communityId, current, t) is null).Select(t => t?.ToString() ?? MemberRoles.None).ToList();
}
