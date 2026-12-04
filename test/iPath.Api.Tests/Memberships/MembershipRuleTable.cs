using System.Net;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Memberships;

// M1: the rule table of the M1 report (project archive) ("Rule table"), written down here by hand, independent of the production rules
// (MembershipRules.cs). Every route that writes a group or community membership row is driven through it for every actor, target kind
// and group mode, so a route that bypasses the shared rule answers differently from the table and fails.
public enum RuleActor
{
    Anonymous,
    PlainUser,

    // A member of the group (and of its community) without any right over it.
    GroupMember,

    // Moderator of this group (a member of its community).
    Moderator,

    // Moderator of another group of the same community.
    ModeratorElsewhere,

    // Admin of the group's (or the) home community.
    HomeAdmin,

    // Admin of another community.
    OtherAdmin,

    SystemAdmin,

    // Moderator of this group, or for community routes admin of the community, whose account an admin locked.
    Locked,

    // Moderator of this group who is banned from its community (decision 5: out of every group there).
    CommunityBannedModerator,
}

public enum GroupTargetKind
{
    CommunityMember,
    Outsider,
    CommunityBanned,

    // No such account.
    Missing,

    // A person of the community whose row is a Moderator row.
    ModeratorRow,

    // The acting moderator's own Moderator row.
    Self,

    // A person of the community whose account an admin locked (cannot act).
    CannotAct,
}

public enum GroupAction
{
    AddMember,
    AddModerator,
    Ban,
    LiftBan,

    // Banned to Member (re-admits the person).
    Unban,
    Remove,
    Consultant,
    ChangeBanReason,
    Demote,
}

public enum GroupRoute
{
    GridSave,
    UserSave,
}

public enum CommunityTargetKind
{
    Outsider,
    Member,
    Admin,
    Banned,

    // The acting community admin's own Admin row.
    Self,
    Missing,

    // An account an admin locked: no row for the adds, a Member row for ban and removal, a Banned row for lifting.
    CannotAct,
}

public enum CommunityAction
{
    AddMember,
    AddAdmin,
    Ban,
    LiftBan,

    // Banned to Member.
    Unban,
    Remove,
    ChangeBanReason,
}

public enum CommunityRoute
{
    GridSave,
    UserSave,
    AddById,
    Grant,
    SetRole,
    Delete,
}

public static class MembershipRuleTable
{
    public static readonly IReadOnlyDictionary<GroupAction, GroupRoute[]> GroupRoutes = new Dictionary<GroupAction, GroupRoute[]>
    {
        [GroupAction.AddMember] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.AddModerator] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.Ban] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.LiftBan] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.Unban] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.Remove] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.Consultant] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.ChangeBanReason] = [GroupRoute.GridSave, GroupRoute.UserSave],
        [GroupAction.Demote] = [GroupRoute.GridSave, GroupRoute.UserSave],
    };

    public static readonly IReadOnlyDictionary<CommunityAction, CommunityRoute[]> CommunityRoutes = new Dictionary<CommunityAction, CommunityRoute[]>
    {
        [CommunityAction.AddMember] = [CommunityRoute.GridSave, CommunityRoute.UserSave, CommunityRoute.AddById, CommunityRoute.Grant],
        [CommunityAction.AddAdmin] = [CommunityRoute.GridSave, CommunityRoute.UserSave, CommunityRoute.SetRole],
        [CommunityAction.Ban] = [CommunityRoute.GridSave, CommunityRoute.UserSave],
        [CommunityAction.LiftBan] = [CommunityRoute.GridSave, CommunityRoute.UserSave, CommunityRoute.Delete],
        [CommunityAction.Unban] = [CommunityRoute.GridSave, CommunityRoute.UserSave],
        [CommunityAction.Remove] = [CommunityRoute.GridSave, CommunityRoute.UserSave, CommunityRoute.Delete],
        [CommunityAction.ChangeBanReason] = [CommunityRoute.GridSave, CommunityRoute.UserSave],
    };

    // The endpoint (as the endpoint table names it) behind each route: the pin test checks that these are all the membership writers.
    public static readonly IReadOnlyDictionary<string, string> RouteEndpoints = new Dictionary<string, string>
    {
        [$"group.{GroupRoute.GridSave}"] = "PUT /api/groups/{id:guid}/member-rows",
        [$"group.{GroupRoute.UserSave}"] = "PUT /api/admin/users/{id:guid}/group-memberships",
        [$"community.{CommunityRoute.GridSave}"] = "PUT /api/communities/{id:guid}/member-rows",
        [$"community.{CommunityRoute.UserSave}"] = "PUT /api/admin/users/{id:guid}/community-memberships",
        [$"community.{CommunityRoute.AddById}"] = "POST /api/communities/{id:guid}/members",
        [$"community.{CommunityRoute.Grant}"] = "POST /api/communities/{id:guid}/applications/{applicationId:guid}/grant",
        [$"community.{CommunityRoute.SetRole}"] = "PUT /api/communities/{id:guid}/members/{userId:guid}/role",
        [$"community.{CommunityRoute.Delete}"] = "DELETE /api/communities/{id:guid}/members/{userId:guid}",
    };

    // Group rows. Order of the answer: who may (403; a moderator only for people of the home community, never a Moderator row, their own
    // included, never Moderator), the account (404, admins only), the row's state (409: pure Inherit takes no Member or Banned row and has
    // no single add; a community-banned person's row is read-only; Inherit + delta takes no Member row for a person of the community; a
    // Moderator of pure Inherit needs the community), and last: granting membership or Moderator needs an account that can act (by name
    // the uniform 404).
    public static HttpStatusCode ExpectedForGroup(GroupMembershipMode mode, GroupAction action, GroupRoute route, RuleActor actor, GroupTargetKind target)
    {
        if (actor == RuleActor.Anonymous)
        {
            return HttpStatusCode.Unauthorized;
        }

        var admin = actor is RuleActor.HomeAdmin or RuleActor.SystemAdmin;
        if (!admin && actor != RuleActor.Moderator)
        {
            return HttpStatusCode.Forbidden;
        }

        // X8 (H1): the user-side Save is the system admin's alone, decided before the account is looked at.
        if (route == GroupRoute.UserSave && actor != RuleActor.SystemAdmin)
        {
            return HttpStatusCode.Forbidden;
        }

        var ofCommunity = target is GroupTargetKind.CommunityMember or GroupTargetKind.CannotAct or GroupTargetKind.ModeratorRow or GroupTargetKind.Self;
        if (actor == RuleActor.Moderator)
        {
            if (action is GroupAction.AddModerator or GroupAction.Demote || target is GroupTargetKind.ModeratorRow or GroupTargetKind.Self)
            {
                return HttpStatusCode.Forbidden;
            }

            if (action is GroupAction.AddMember or GroupAction.Unban && !ofCommunity)
            {
                return HttpStatusCode.Forbidden;
            }
        }

        if (target == GroupTargetKind.Missing)
        {
            return HttpStatusCode.NotFound;
        }

        var before = GroupBefore(action, target);
        var after = GroupAfter(action, target);
        if (mode == GroupMembershipMode.Inherit && (after is GroupRole.Member or GroupRole.Banned || before == GroupRole.Banned))
        {
            return HttpStatusCode.Conflict;
        }

        if (target == GroupTargetKind.CommunityBanned)
        {
            return HttpStatusCode.Conflict;
        }

        if (after == GroupRole.Moderator && mode == GroupMembershipMode.Inherit && !ofCommunity)
        {
            return HttpStatusCode.Conflict;
        }

        if (mode != GroupMembershipMode.Own && after == GroupRole.Member && before != GroupRole.Member && ofCommunity)
        {
            return HttpStatusCode.Conflict;
        }

        var grants = after is GroupRole.Member or GroupRole.Moderator && before != after && !(before == GroupRole.Moderator && after == GroupRole.Member);
        if (target == GroupTargetKind.CannotAct && grants)
        {
            return HttpStatusCode.Conflict;
        }

        return HttpStatusCode.NoContent;
    }

    // Community rows. A community's admin: Member and Banned rows of their community (add, ban, lift, re-admit, remove); Admin rows (also
    // their own, also to or from Banned) and appointing are the system admin's. Granting membership or Admin needs an account that can act.
    public static HttpStatusCode ExpectedForCommunity(CommunityAction action, CommunityRoute route, RuleActor actor, CommunityTargetKind target)
    {
        if (actor == RuleActor.Anonymous)
        {
            return HttpStatusCode.Unauthorized;
        }

        if (actor is not (RuleActor.HomeAdmin or RuleActor.SystemAdmin) || (route == CommunityRoute.UserSave && actor != RuleActor.SystemAdmin))
        {
            return HttpStatusCode.Forbidden;
        }

        if (actor == RuleActor.HomeAdmin
            && (route == CommunityRoute.SetRole || action == CommunityAction.AddAdmin || target is CommunityTargetKind.Admin or CommunityTargetKind.Self))
        {
            return HttpStatusCode.Forbidden;
        }

        if (target == CommunityTargetKind.Missing)
        {
            return HttpStatusCode.NotFound;
        }

        if (target == CommunityTargetKind.CannotAct && action is CommunityAction.AddMember or CommunityAction.AddAdmin or CommunityAction.Unban)
        {
            return HttpStatusCode.Conflict;
        }

        return route switch
        {
            CommunityRoute.AddById => HttpStatusCode.Created,
            CommunityRoute.Grant or CommunityRoute.SetRole => HttpStatusCode.OK,
            _ => HttpStatusCode.NoContent,
        };
    }

    // The row a group action starts from; null: none.
    public static GroupRole? GroupBefore(GroupAction action, GroupTargetKind target) => action switch
    {
        GroupAction.AddMember or GroupAction.AddModerator => null,
        GroupAction.LiftBan or GroupAction.ChangeBanReason or GroupAction.Unban => GroupRole.Banned,
        GroupAction.Demote => GroupRole.Moderator,
        _ => target is GroupTargetKind.ModeratorRow or GroupTargetKind.Self ? GroupRole.Moderator : GroupRole.Member,
    };

    // The row an allowed action leaves.
    public static GroupRole? GroupAfter(GroupAction action, GroupTargetKind target) => action switch
    {
        GroupAction.AddMember or GroupAction.Demote or GroupAction.Unban => GroupRole.Member,
        GroupAction.AddModerator => GroupRole.Moderator,
        GroupAction.Ban or GroupAction.ChangeBanReason => GroupRole.Banned,
        GroupAction.LiftBan or GroupAction.Remove => null,
        _ => GroupBefore(action, target),
    };

    public static CommunityRole? CommunityBefore(CommunityAction action, CommunityTargetKind target) => target switch
    {
        CommunityTargetKind.Member => CommunityRole.Member,
        CommunityTargetKind.Admin or CommunityTargetKind.Self => CommunityRole.Admin,
        CommunityTargetKind.Banned => CommunityRole.Banned,
        CommunityTargetKind.CannotAct => action switch
        {
            CommunityAction.AddMember or CommunityAction.AddAdmin => null,
            CommunityAction.LiftBan or CommunityAction.Unban or CommunityAction.ChangeBanReason => CommunityRole.Banned,
            _ => CommunityRole.Member,
        },
        _ => null,
    };

    public static CommunityRole? CommunityAfter(CommunityAction action) => action switch
    {
        CommunityAction.AddMember or CommunityAction.Unban => CommunityRole.Member,
        CommunityAction.AddAdmin => CommunityRole.Admin,
        CommunityAction.Ban or CommunityAction.ChangeBanReason => CommunityRole.Banned,
        _ => null,
    };

    // Actors whose answer does not depend on the target are run against one target only (equivalence classes). The modes Inherit and
    // Inherit + delta run for the home community's admin and the moderator, against a person of the community, an outsider and an account
    // that cannot act.
    private static readonly RuleActor[] ScopedGroupActors = [RuleActor.Moderator, RuleActor.HomeAdmin, RuleActor.SystemAdmin];

    private static readonly RuleActor[] ModeActors = [RuleActor.Moderator, RuleActor.HomeAdmin];

    private static readonly GroupTargetKind[] ModeTargets = [GroupTargetKind.CommunityMember, GroupTargetKind.Outsider, GroupTargetKind.CannotAct];

    private static readonly RuleActor[] ScopedCommunityActors = [RuleActor.HomeAdmin, RuleActor.SystemAdmin];

    public static TheoryData<GroupMembershipMode, GroupAction, GroupRoute, RuleActor, GroupTargetKind> GroupCases()
    {
        var data = new TheoryData<GroupMembershipMode, GroupAction, GroupRoute, RuleActor, GroupTargetKind>();
        foreach (var (action, routes) in GroupRoutes)
        {
            foreach (var route in routes)
            {
                foreach (var actor in Enum.GetValues<RuleActor>())
                {
                    var targets = ScopedGroupActors.Contains(actor) ? Enum.GetValues<GroupTargetKind>() : [GroupTargetKind.CommunityMember];
                    foreach (var target in targets.Where(t => Applies(action, route, actor, t)))
                    {
                        data.Add(GroupMembershipMode.Own, action, route, actor, target);
                    }
                }

                foreach (var mode in new[] { GroupMembershipMode.Inherit, GroupMembershipMode.InheritDelta })
                {
                    foreach (var actor in ModeActors)
                    {
                        foreach (var target in ModeTargets)
                        {
                            data.Add(mode, action, route, actor, target);
                        }
                    }
                }
            }
        }

        return data;
    }

    public static TheoryData<CommunityAction, CommunityRoute, RuleActor, CommunityTargetKind> CommunityCases()
    {
        var data = new TheoryData<CommunityAction, CommunityRoute, RuleActor, CommunityTargetKind>();
        foreach (var (action, routes) in CommunityRoutes)
        {
            foreach (var route in routes)
            {
                foreach (var actor in Enum.GetValues<RuleActor>().Where(a => a is not (RuleActor.GroupMember or RuleActor.ModeratorElsewhere or RuleActor.CommunityBannedModerator)))
                {
                    var targets = ScopedCommunityActors.Contains(actor) ? Enum.GetValues<CommunityTargetKind>() : [Default(action)];
                    foreach (var target in targets.Where(t => Applies(action, route, actor, t)))
                    {
                        data.Add(action, route, actor, target);
                    }
                }
            }
        }

        return data;
    }

    private static CommunityTargetKind Default(CommunityAction action) => action switch
    {
        CommunityAction.AddMember or CommunityAction.AddAdmin => CommunityTargetKind.Outsider,
        CommunityAction.LiftBan or CommunityAction.ChangeBanReason or CommunityAction.Unban => CommunityTargetKind.Banned,
        _ => CommunityTargetKind.Member,
    };

    private static bool Applies(GroupAction action, GroupRoute route, RuleActor actor, GroupTargetKind target) => target switch
    {
        GroupTargetKind.Missing => action is GroupAction.AddMember or GroupAction.AddModerator,
        GroupTargetKind.Self => actor == RuleActor.Moderator && action is GroupAction.Ban or GroupAction.Remove or GroupAction.Consultant or GroupAction.Demote,
        GroupTargetKind.ModeratorRow => action is GroupAction.Ban or GroupAction.Remove or GroupAction.Consultant,
        _ => true,
    };

    private static bool Applies(CommunityAction action, CommunityRoute route, RuleActor actor, CommunityTargetKind target) => target == CommunityTargetKind.CannotAct || action switch
    {
        CommunityAction.AddMember or CommunityAction.AddAdmin =>
            target == CommunityTargetKind.Outsider || (target == CommunityTargetKind.Missing && route != CommunityRoute.Grant),
        CommunityAction.LiftBan or CommunityAction.ChangeBanReason or CommunityAction.Unban => target == CommunityTargetKind.Banned,
        _ => target is CommunityTargetKind.Member or CommunityTargetKind.Admin || (target == CommunityTargetKind.Self && actor == RuleActor.HomeAdmin),
    };
}
