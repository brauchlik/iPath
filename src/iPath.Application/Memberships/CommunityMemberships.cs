using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Memberships;

public sealed record CommunityMemberChange(Guid CommunityId, Guid UserId, string? Role, string? BanReason, string? ExpectedRole = null);

// The engine behind the two community Saves. All or nothing, rows not named stay untouched; making or removing an Admin
// (also Admin to or from Banned) is the system admin's.
internal static class CommunityMembershipSaver
{
    public static async Task<Error?> ApplyAsync(
        IReadOnlyList<CommunityMemberChange> items,
        CommunityScope scope,
        UserManager<User> users,
        IAppDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (items.Count > MembershipErrors.MaxItems)
        {
            return MembershipErrors.TooManyItems;
        }

        if (items.Select(i => (i.CommunityId, i.UserId)).Distinct().Count() != items.Count)
        {
            return MembershipErrors.DuplicateItem;
        }

        var communityIds = items.Select(i => i.CommunityId).Distinct().ToList();
        var userIds = items.Select(i => i.UserId).Distinct().ToList();
        var known = (await db.Communities.Where(c => communityIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var rows = (await db.CommunityMemberships.Where(m => communityIds.Contains(m.CommunityId) && userIds.Contains(m.UserId)).ToListAsync(ct))
            .ToDictionary(m => (m.CommunityId, m.UserId));
        var accounts = await users.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);

        var plan = new List<Func<Task>>();
        foreach (var item in items)
        {
            if (!scope.InScope(item.CommunityId))
            {
                return AccessRules.Forbidden;
            }

            var parsed = MemberRoles.ParseCommunity(item.Role);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            var target = parsed.Value;
            var expected = MemberRoles.ParseCommunity(item.ExpectedRole);
            if (expected.IsFailure)
            {
                return expected.Error;
            }

            rows.TryGetValue((item.CommunityId, item.UserId), out var row);
            var current = row?.Role;
            if (expected.Value != current)
            {
                return MembershipErrors.Stale(item.CommunityId, item.UserId);
            }

            var unchanged = current == target
                && (target != CommunityRole.Banned
                    || string.IsNullOrWhiteSpace(item.BanReason)
                    || CommunityMembership.CleanBanReason(item.BanReason) is { IsSuccess: true } reason && reason.Value == row!.BanReason);
            if (unchanged)
            {
                continue;
            }

            if (scope.CanSet(item.CommunityId, current, target) is { } refused)
            {
                return refused;
            }

            if (!known.Contains(item.CommunityId))
            {
                return CommunityErrors.NotFound(item.CommunityId);
            }

            if (scope.Check(item.CommunityId, current, target, accounts.GetValueOrDefault(item.UserId)) is { } check)
            {
                return check;
            }

            var user = accounts[item.UserId];

            if (target is null)
            {
                plan.Add(() =>
                {
                    row!.Remove(now);
                    db.CommunityMemberships.Remove(row);
                    db.RaiseLive(LiveEvent.CountsReset(user.Id, now));
                    AdminChanges.Membership(user);
                    return Task.CompletedTask;
                });
                continue;
            }

            if (CommunityMembership.Check(target.Value, item.BanReason) is { } invalid)
            {
                return invalid;
            }

            plan.Add(async () =>
            {
                if (row is null)
                {
                    db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(now), item.CommunityId, user.Id, target.Value, item.BanReason, now).Value);
                    if (target != CommunityRole.Banned)
                    {
                        await PendingApplications.CloseAsync(db, item.CommunityId, user.Id, ApplicationGrantVia.SetRole, now, ct);
                    }
                }
                else
                {
                    row.ChangeRole(target.Value, item.BanReason, now);
                }

                db.RaiseLive(LiveEvent.CountsReset(user.Id, now));
                AdminChanges.Membership(user);
            });
        }

        foreach (var step in plan)
        {
            await step();
        }

        return null;
    }
}

public sealed record CommunityMembershipRow(
    Guid Id,
    Guid CommunityId,
    string Name,
    CommunityRole Role,
    string? BanReason,
    IReadOnlyList<string> AllowedRoles);

public sealed record CommunityMemberRow(
    Guid Id,
    Guid UserId,
    string UserName,
    string? FirstName,
    string? FamilyName,
    string? Organisation,
    string? Email,
    CommunityRole Role,
    string? BanReason,
    IReadOnlyList<string> AllowedRoles);

internal static class CommunityFilters
{
    public static Result<IQueryable<CommunityMembership>, Error> Apply(IQueryable<CommunityMembership> rows, string? filter) => filter?.ToLowerInvariant() switch
    {
        null or "" or "all" => Result<IQueryable<CommunityMembership>, Error>.Success(rows),
        "member" => Result<IQueryable<CommunityMembership>, Error>.Success(rows.Where(m => m.Role == CommunityRole.Member)),
        "admin" => Result<IQueryable<CommunityMembership>, Error>.Success(rows.Where(m => m.Role == CommunityRole.Admin)),
        "banned" => Result<IQueryable<CommunityMembership>, Error>.Success(rows.Where(m => m.Role == CommunityRole.Banned)),
        _ => ListErrors.UnknownFilter(filter),
    };
}

// Filter: all, member, admin, banned.
public sealed record ListUserCommunityMemberships(Guid UserId, ListRequest List) : IQuery<Result<PagedResult<CommunityMembershipRow>, Error>>;

public static class ListUserCommunityMembershipsHandler
{
    private static SortWhitelist<CommunityMembership> Sorts(IAppDbContext db) => new SortWhitelist<CommunityMembership>("community", m => m.Id)
        .By("community", m => db.Communities.Where(c => c.Id == m.CommunityId).Select(c => c.NormalizedName).FirstOrDefault())
        .By("role", m => m.Role);

    public static async Task<Result<PagedResult<CommunityMembershipRow>, Error>> Handle(
        ListUserCommunityMemberships query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var scope = await CommunityScope.ForSystemAdminAsync(authorizer, ct);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        if (await users.FindByIdAsync(query.UserId.ToString()) is null)
        {
            return AccountErrors.NotFound;
        }

        var filtered = CommunityFilters.Apply(db.CommunityMemberships.AsNoTracking().Where(m => m.UserId == query.UserId), query.List.Filter);
        if (filtered.IsFailure)
        {
            return filtered.Error;
        }

        var isSystemAdmin = scope.Value.Actor.IsSystemAdmin;
        var administered = scope.Value.Administered;
        var rows = filtered.Value.Where(m => isSystemAdmin || administered.Contains(m.CommunityId));
        if (!string.IsNullOrWhiteSpace(query.List.Search))
        {
            var text = query.List.Search.Trim().ToUpperInvariant();
            rows = rows.Where(m => db.Communities.Any(c => c.Id == m.CommunityId && c.NormalizedName.Contains(text)));
        }

        var paged = await Sorts(db).PageAsync(rows, query.List, ct);
        if (paged.IsFailure)
        {
            return paged.Error;
        }

        var ids = paged.Value.Items.Select(m => m.CommunityId).ToList();
        var names = await db.Communities.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var items = paged.Value.Items
            .Select(m => new CommunityMembershipRow(m.CommunityId, m.CommunityId, names[m.CommunityId], m.Role, m.BanReason, scope.Value.AllowedRoles(m.CommunityId, m.Role)))
            .ToList();
        return new PagedResult<CommunityMembershipRow>(items, paged.Value.Page, paged.Value.PageSize, paged.Value.TotalCount);
    }
}

public sealed record UserCommunityItem(Guid CommunityId, string? Role, string? BanReason, string? ExpectedRole = null);

public sealed record SetUserCommunityMemberships(Guid UserId, IReadOnlyList<UserCommunityItem>? Items);

public static class SetUserCommunityMembershipsHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetUserCommunityMemberships command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var scope = await CommunityScope.ForSystemAdminAsync(authorizer, ct);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        // As for the user's groups: the items first, the existence check only for an empty set.
        var changes = (command.Items ?? []).Select(i => new CommunityMemberChange(i.CommunityId, command.UserId, i.Role, i.BanReason, i.ExpectedRole)).ToList();
        if (await CommunityMembershipSaver.ApplyAsync(changes, scope.Value, users, db, clock.UtcNow, ct) is { } failure)
        {
            return failure;
        }

        return changes.Count == 0 && await users.FindByIdAsync(command.UserId.ToString()) is null ? AccountErrors.NotFound : Unit.Value;
    }
}

public sealed record ListCommunityMemberRows(Guid CommunityId, ListRequest List) : IQuery<Result<PagedResult<CommunityMemberRow>, Error>>;

public static class ListCommunityMemberRowsHandler
{
    private static SortWhitelist<CommunityMembership> Sorts(IAppDbContext db) => new SortWhitelist<CommunityMembership>("name", m => m.Id)
        .By("name", m => db.UserNames.Where(u => u.Id == m.UserId).Select(u => u.UserName!.ToUpper()).FirstOrDefault())
        .By("organisation", m => db.UserProfiles.Where(p => p.Id == m.UserId).Select(p => p.Data.Organisation).FirstOrDefault())
        .By("role", m => m.Role);

    public static async Task<Result<PagedResult<CommunityMemberRow>, Error>> Handle(
        ListCommunityMemberRows query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMembers, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == query.CommunityId, ct))
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        var scope = CommunityScope.For(actor.Value, query.CommunityId);
        var filtered = CommunityFilters.Apply(db.CommunityMemberships.AsNoTracking().Where(m => m.CommunityId == query.CommunityId), query.List.Filter);
        if (filtered.IsFailure)
        {
            return filtered.Error;
        }

        var rows = filtered.Value;
        if (!string.IsNullOrWhiteSpace(query.List.Search))
        {
            var text = query.List.Search.Trim().ToUpperInvariant();
            var anyUserName = actor.Value.IsSystemAdmin;
            rows = rows.Where(m =>
                db.UserNames.Any(u => u.Id == m.UserId && (anyUserName || !u.UserName!.Contains("@")) && u.UserName!.ToUpper().Contains(text))
                || db.UserProfiles.Any(p => p.Id == m.UserId
                    && (p.Data.FirstName!.ToUpper().Contains(text) || p.Data.FamilyName!.ToUpper().Contains(text) || p.Data.Organisation!.ToUpper().Contains(text))));
        }

        var paged = await Sorts(db).PageAsync(rows, query.List, ct);
        if (paged.IsFailure)
        {
            return paged.Error;
        }

        var ids = paged.Value.Items.Select(m => m.UserId).ToList();
        var accounts = await users.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.UserName, u.Email }).ToDictionaryAsync(u => u.Id, ct);
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Data.FirstName, p.Data.FamilyName, p.Data.Organisation })
            .ToDictionaryAsync(p => p.Id, ct);
        var items = paged.Value.Items.Select(m =>
        {
            var account = accounts[m.UserId];
            profiles.TryGetValue(m.UserId, out var profile);
            return new CommunityMemberRow(
                m.UserId,
                m.UserId,
                account.UserName!,
                profile?.FirstName,
                profile?.FamilyName,
                profile?.Organisation,
                actor.Value.IsSystemAdmin ? account.Email : null,
                m.Role,
                m.BanReason,
                scope.AllowedRoles(query.CommunityId, m.Role));
        }).ToList();
        return new PagedResult<CommunityMemberRow>(items, paged.Value.Page, paged.Value.PageSize, paged.Value.TotalCount);
    }
}

public sealed record CommunityMemberItem(Guid UserId, string? Role, string? BanReason, string? ExpectedRole = null);

public sealed record SetCommunityMembers(Guid CommunityId, IReadOnlyList<CommunityMemberItem>? Items);

public static class SetCommunityMembersHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetCommunityMembers command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMembers, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Communities.AnyAsync(c => c.Id == command.CommunityId, ct))
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var scope = CommunityScope.For(actor.Value, command.CommunityId);
        var changes = (command.Items ?? []).Select(i => new CommunityMemberChange(command.CommunityId, i.UserId, i.Role, i.BanReason, i.ExpectedRole)).ToList();
        return await CommunityMembershipSaver.ApplyAsync(changes, scope, users, db, clock.UtcNow, ct) is { } failure ? failure : Unit.Value;
    }
}
