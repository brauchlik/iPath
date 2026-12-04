using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

public sealed record AdminCommunityItem(Guid Id, string Name, string Slug, bool AcceptsRegistrations, int MemberCount, int GroupCount);

public sealed record AdminGroupItem(Guid Id, string Name, GroupMembershipMode MembershipMode, int MemberCount, int ModeratorCount);

// The communities the caller administers: all of them for a system admin, an empty list for everyone else.
public sealed record ListAdminCommunities : IQuery<Result<IReadOnlyList<AdminCommunityItem>, Error>>;

public static class ListAdminCommunitiesHandler
{
    public static async Task<Result<IReadOnlyList<AdminCommunityItem>, Error>> Handle(
        ListAdminCommunities query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ReadCommunity, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var administered = ContentAccess.AdministeredCommunityIdsOf(db, actor.Value.UserId);
        var items = await db.Communities
            .AsNoTracking()
            .Where(c => actor.Value.IsSystemAdmin || administered.Contains(c.Id))
            .Select(c => new AdminCommunityItem(
                c.Id,
                c.Name,
                c.Slug,
                c.Settings.AcceptsRegistrations,
                EffectiveMembers.CommunityRows(db).Count(m => m.CommunityId == c.Id),
                db.Groups.Count(g => g.CommunityId == c.Id)))
            .ToListAsync(ct);
        return items.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public sealed record ListCommunityGroups(Guid CommunityId) : IQuery<Result<IReadOnlyList<AdminGroupItem>, Error>>;

public static class ListCommunityGroupsHandler
{
    public static async Task<Result<IReadOnlyList<AdminGroupItem>, Error>> Handle(
        ListCommunityGroups query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageGroups, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == query.CommunityId, ct))
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        
        var items = await db.Groups
            .AsNoTracking()
            .Where(g => g.CommunityId == query.CommunityId)
            .Select(g => new AdminGroupItem(
                g.Id,
                g.Name,
                g.MembershipMode,
                EffectiveMembers.Pairs(db).Count(p => p.GroupId == g.Id),
                EffectiveMembers.ModeratorRows(db).Count(m => m.GroupId == g.Id)))
            .ToListAsync(ct);
        return items.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
