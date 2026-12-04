using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

public sealed record AdminGroupRow(
    Guid Id,
    string Name,
    Guid CommunityId,
    string CommunityName,
    GroupMembershipMode MembershipMode,
    int MemberCount,
    int ModeratorCount);

// One call for the admin groups list. Scope: a system admin sees every group; a community admin the groups of the communities they
// administer; a moderator the groups they moderate. Anyone else gets 403. CommunityId narrows within the scope.
public sealed record ListAdminGroups(ListRequest List, Guid? CommunityId) : IQuery<Result<PagedResult<AdminGroupRow>, Error>>;

public static class ListAdminGroupsHandler
{
    private static SortWhitelist<Group> Sorts(IAppDbContext db) => new SortWhitelist<Group>("name", g => g.Id)
        .By("name", g => g.NormalizedName)
        .By("community", g => db.Communities.Where(c => c.Id == g.CommunityId).Select(c => c.NormalizedName).FirstOrDefault())
        .By("mode", g => g.MembershipMode)
        .By("members", g => EffectiveMembers.Pairs(db).Count(p => p.GroupId == g.Id))
        .By("moderators", g => EffectiveMembers.ModeratorRows(db).Count(m => m.GroupId == g.Id));

    public static async Task<Result<PagedResult<AdminGroupRow>, Error>> Handle(
        ListAdminGroups query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        var administered = ContentAccess.AdministeredCommunityIdsOf(db, userId);
        var moderated = ContentAccess.ModeratedGroupIdsOf(db, userId);
        var isSystemAdmin = actor.Value.IsSystemAdmin;
        if (!isSystemAdmin && !await administered.AnyAsync(ct) && !await moderated.AnyAsync(ct))
        {
            return AccessRules.Forbidden;
        }

        var groups = db.Groups.AsNoTracking()
            .Where(g => isSystemAdmin || administered.Contains(g.CommunityId) || moderated.Contains(g.Id));
        if (query.CommunityId is { } communityId)
        {
            groups = groups.Where(g => g.CommunityId == communityId);
        }

        if (!string.IsNullOrWhiteSpace(query.List.Search))
        {
            var text = query.List.Search.Trim().ToUpperInvariant();
            groups = groups.Where(g => g.NormalizedName.Contains(text));
        }

        return await Sorts(db).PageAsync(
            groups,
            query.List,
            ordered => ordered.Select(g => new AdminGroupRow(
                g.Id,
                g.Name,
                g.CommunityId,
                db.Communities.Where(c => c.Id == g.CommunityId).Select(c => c.Name).FirstOrDefault()!,
                g.MembershipMode,
                EffectiveMembers.Pairs(db).Count(p => p.GroupId == g.Id),
                EffectiveMembers.ModeratorRows(db).Count(m => m.GroupId == g.Id))),
            ct);
    }
}
