using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Live;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Memberships;

public static class MembershipErrors
{
    public static readonly Error DuplicateItem = Error.Validation("Membership.DuplicateItem", "Items", "A row is named twice.");

    // The row is not as the client loaded it (changed meanwhile): the whole Save is refused so that a stale Save never lifts a ban.
    public static Error Stale(Guid groupOrCommunityId, Guid userId) => new(
        ErrorType.Conflict,
        "Membership.Stale",
        "A row was changed by someone else since it was loaded; reload and check your changes.",
        Data: new Dictionary<string, object?> { ["scopeId"] = groupOrCommunityId, ["userId"] = userId });

    public static readonly Error TooManyItems = Error.Validation("Membership.TooManyItems", "Items", "Too many changes in one save.");

    public const int MaxItems = 500;
}

// One changed row. Role null or "None" removes the row. BanReason is read only for Banned.
public sealed record GroupMemberChange(Guid GroupId, Guid UserId, string? Role, bool Consultant, string? BanReason, string? ExpectedRole = null, bool ExpectedConsultant = false);

// The one engine behind the two group Saves (user's groups, group's members). All or nothing: every item is checked first
// (scope, who may set the role, mode, account, consultant, ban reason), and only when none was refused are the rows changed.
// Rows that are not named stay untouched.
internal static class GroupMembershipSaver
{
    public static async Task<Error?> ApplyAsync(
        IReadOnlyList<GroupMemberChange> items,
        GroupScope scope,
        UserManager<User> users,
        IAppDbContext db,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (items.Count > MembershipErrors.MaxItems)
        {
            return MembershipErrors.TooManyItems;
        }

        if (items.Select(i => (i.GroupId, i.UserId)).Distinct().Count() != items.Count)
        {
            return MembershipErrors.DuplicateItem;
        }

        var groupIds = items.Select(i => i.GroupId).Distinct().ToList();
        var userIds = items.Select(i => i.UserId).Distinct().ToList();
        var groups = await db.Groups.Where(g => groupIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, ct);
        var rows = (await db.GroupMembers.Where(m => groupIds.Contains(m.GroupId) && userIds.Contains(m.UserId)).ToListAsync(ct))
            .ToDictionary(m => (m.GroupId, m.UserId));
        var accounts = await users.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var consultants = await db.UserProfiles.Where(p => userIds.Contains(p.Id) && p.Data.IsConsultant).Select(p => p.Id).ToListAsync(ct);
        var targets = await GroupTargets.LoadAsync(db, groups.Values.Select(g => g.CommunityId).Distinct().ToList(), userIds, ct);

        var plan = new List<Func<Task>>();
        foreach (var item in items)
        {
            if (!groups.TryGetValue(item.GroupId, out var group))
            {
                return scope.Actor.IsSystemAdmin ? GroupErrors.NotFound : AccessRules.Forbidden;
            }

            // Defence in depth, before the stale and the unchanged check (which GroupScope.Authorize does not see): GroupScopeLayersTests.
            if (!scope.InScope(group))
            {
                return AccessRules.Forbidden;
            }

            var parsed = MemberRoles.ParseGroup(item.Role);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            var target = parsed.Value;
            var expected = MemberRoles.ParseGroup(item.ExpectedRole);
            if (expected.IsFailure)
            {
                return expected.Error;
            }

            rows.TryGetValue((group.Id, item.UserId), out var row);
            var current = row?.Role;
            if (expected.Value != current || item.ExpectedConsultant != (row?.Consultant ?? false))
            {
                return MembershipErrors.Stale(group.Id, item.UserId);
            }

            var unchanged = current == target
                && (target is null
                    || (target == GroupRole.Banned
                        ? !item.Consultant && (string.IsNullOrWhiteSpace(item.BanReason) || GroupMember.CleanBanReason(item.BanReason) is { IsSuccess: true } reason && reason.Value == row!.BanReason)
                        : row!.Consultant == item.Consultant));
            if (unchanged)
            {
                continue;
            }

            if (scope.Check(group, current, target, targets.Of(group.CommunityId, item.UserId), accounts.GetValueOrDefault(item.UserId)) is { } refused)
            {
                return refused;
            }

            var user = accounts[item.UserId];
            if (target is null)
            {
                plan.Add(() => Remove(db, group, row!, user, now, ct));
                continue;
            }

            var consultant = target != GroupRole.Banned && item.Consultant;
            if (consultant && row?.Consultant != true && !consultants.Contains(user.Id))
            {
                return GroupErrors.ConsultantNotAvailable;
            }

            var check = GroupMember.Check(current, target.Value, item.Consultant, item.BanReason);
            if (check is not null)
            {
                return check;
            }

            var demoted = current == GroupRole.Moderator && target != GroupRole.Moderator;
            plan.Add(async () =>
            {
                if (demoted)
                {
                    await GroupCommands.RecordLegacyRemovalAsync(db, group, user.Id, LegacyRemovalKind.Moderator, now, ct);
                }

                if (row is null)
                {
                    db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(now), group.Id, user.Id, target.Value, consultant, item.BanReason, now).Value);
                }
                else
                {
                    row.Change(target.Value, consultant, item.BanReason, now);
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

    private static async Task Remove(IAppDbContext db, Group group, GroupMember row, User user, DateTimeOffset now, CancellationToken ct)
    {
        await GroupCommands.RecordLegacyRemovalAsync(db, group, row.UserId, LegacyRemovalKind.Member, now, ct);
        if (row.Role == GroupRole.Moderator)
        {
            await GroupCommands.RecordLegacyRemovalAsync(db, group, row.UserId, LegacyRemovalKind.Moderator, now, ct);
        }

        row.Remove(now);
        db.GroupMembers.Remove(row);
        db.RaiseLive(LiveEvent.CountsReset(user.Id, now));
        AdminChanges.Membership(user);
    }
}

public sealed record GroupMembershipRow(
    Guid Id,
    Guid GroupId,
    string Name,
    Guid CommunityId,
    string CommunityName,
    GroupMembershipMode MembershipMode,
    GroupRole Role,
    bool Consultant,
    string? BanReason,
    IReadOnlyList<string> AllowedRoles,
    bool CanEditConsultant,
    bool ConsultantAvailable,
    bool BannedInCommunity);

public sealed record GroupMemberRow(
    Guid Id,
    Guid UserId,
    string? UserName,
    string? FirstName,
    string? FamilyName,
    string? Organisation,
    string? Email,
    GroupRole Role,
    bool Consultant,
    string? BanReason,
    IReadOnlyList<string> AllowedRoles,
    bool CanEditConsultant,
    bool ConsultantAvailable,
    bool BannedInCommunity,
    bool Inherited);

// Filter: all, member, moderator, banned, consultant. CommunityId narrows the groups (extra filter of the grid).
public sealed record ListUserGroupMemberships(Guid UserId, ListRequest List, Guid? CommunityId = null)
    : IQuery<Result<PagedResult<GroupMembershipRow>, Error>>;

public static class ListUserGroupMembershipsHandler
{
    private static SortWhitelist<GroupMember> Sorts(IAppDbContext db) => new SortWhitelist<GroupMember>("group", m => m.Id)
        .By("group", m => db.Groups.Where(g => g.Id == m.GroupId).Select(g => g.NormalizedName).FirstOrDefault())
        .By("community", m => db.Groups.Where(g => g.Id == m.GroupId).Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => c.NormalizedName).FirstOrDefault())
        .By("role", m => m.Role)
        .By("consultant", m => m.Consultant);

    public static async Task<Result<PagedResult<GroupMembershipRow>, Error>> Handle(
        ListUserGroupMemberships query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var scope = await GroupScope.ForSystemAdminAsync(authorizer, ct);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        if (scope.Value.MayLookUpAnyAccount && await users.FindByIdAsync(query.UserId.ToString()) is null)
        {
            return AccountErrors.NotFound;
        }

        var filtered = MembershipFilters.Apply(db.GroupMembers.AsNoTracking().Where(m => m.UserId == query.UserId), query.List.Filter);
        if (filtered.IsFailure)
        {
            return filtered.Error;
        }

        var actor = scope.Value.Actor;
        var administered = scope.Value.Administered;
        var moderated = scope.Value.Moderated;
        var rows = filtered.Value.Where(m => db.Groups.Any(g => g.Id == m.GroupId
            && (actor.IsSystemAdmin || administered.Contains(g.CommunityId) || moderated.Contains(g.Id))
            && (query.CommunityId == null || g.CommunityId == query.CommunityId)));
        if (!string.IsNullOrWhiteSpace(query.List.Search))
        {
            var text = query.List.Search.Trim().ToUpperInvariant();
            rows = rows.Where(m => db.Groups.Any(g => g.Id == m.GroupId && g.NormalizedName.Contains(text)));
        }

        var paged = await Sorts(db).PageAsync(rows, query.List, ct);
        if (paged.IsFailure)
        {
            return paged.Error;
        }

        var ids = paged.Value.Items.Select(m => m.GroupId).ToList();
        var groups = await db.Groups.AsNoTracking()
            .Where(g => ids.Contains(g.Id))
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { Group = g, CommunityName = c.Name })
            .ToDictionaryAsync(x => x.Group.Id, ct);
        var homes = paged.Value.Items.Select(m => groups[m.GroupId].Group.CommunityId).Distinct().ToList();
        var targets = await GroupTargets.LoadAsync(db, homes, [query.UserId], ct);
        var available = await db.UserProfiles.AsNoTracking().Where(p => p.Id == query.UserId).Select(p => p.Data.IsConsultant).FirstOrDefaultAsync(ct);
        var items = paged.Value.Items.Select(m =>
        {
            var g = groups[m.GroupId];
            var who = targets.Of(g.Group.CommunityId, query.UserId);
            var communityBanned = who.CommunityBanned;
            var allowed = scope.Value.AllowedRoles(g.Group, m.Role, who);
            var inScope = scope.Value.InScope(g.Group);
            return new GroupMembershipRow(
                m.GroupId,
                m.GroupId,
                g.Group.Name,
                g.Group.CommunityId,
                g.CommunityName,
                g.Group.MembershipMode,
                m.Role,
                m.Consultant,
                m.BanReason,
                allowed,
                inScope && allowed.Count > 0 && m.Role != GroupRole.Banned,
                available,
                communityBanned);
        }).ToList();
        return new PagedResult<GroupMembershipRow>(items, paged.Value.Page, paged.Value.PageSize, paged.Value.TotalCount);
    }
}

internal static class MembershipFilters
{
    public static Result<IQueryable<GroupMember>, Error> Apply(IQueryable<GroupMember> rows, string? filter) => filter?.ToLowerInvariant() switch
    {
        null or "" or "all" => Result<IQueryable<GroupMember>, Error>.Success(rows),
        "member" => Result<IQueryable<GroupMember>, Error>.Success(rows.Where(m => m.Role == GroupRole.Member)),
        "moderator" => Result<IQueryable<GroupMember>, Error>.Success(rows.Where(m => m.Role == GroupRole.Moderator)),
        "banned" => Result<IQueryable<GroupMember>, Error>.Success(rows.Where(m => m.Role == GroupRole.Banned)),
        "consultant" => Result<IQueryable<GroupMember>, Error>.Success(rows.Where(m => m.Consultant)),
        _ => ListErrors.UnknownFilter(filter),
    };
}

// The desired state of the named rows of one user. See GroupMembershipSaver.
public sealed record UserGroupItem(Guid GroupId, string? Role, bool Consultant, string? BanReason, string? ExpectedRole = null, bool ExpectedConsultant = false);

public sealed record SetUserGroupMemberships(Guid UserId, IReadOnlyList<UserGroupItem>? Items);

public static class SetUserGroupMembershipsHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetUserGroupMemberships command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var scope = await GroupScope.ForSystemAdminAsync(authorizer, ct);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        // The items are decided first (a refused one answers 403 whether or not the person exists); an item naming a missing person
        // fails in the saver, so only an empty set reaches the existence check, and only for a caller who may look up any account.
        var changes = (command.Items ?? []).Select(i => new GroupMemberChange(i.GroupId, command.UserId, i.Role, i.Consultant, i.BanReason, i.ExpectedRole, i.ExpectedConsultant)).ToList();
        if (await GroupMembershipSaver.ApplyAsync(changes, scope.Value, users, db, clock.UtcNow, ct) is { } failure)
        {
            return failure;
        }

        return scope.Value.MayLookUpAnyAccount && changes.Count == 0 && await users.FindByIdAsync(command.UserId.ToString()) is null ? AccountErrors.NotFound : Unit.Value;
    }
}

// The members' view of one group: callers who manage its members (moderators, home community admins, system admins). Email only
// for a system admin (A5 keeps it out of member lists). Every effective member is listed: the explicit rows and, in Inherit and
// Inherit + delta, the community's members without a row (inherited, read-only but for Ban and, for admins, Moderator).
public sealed record ListGroupMembers(Guid GroupId, ListRequest List) : IQuery<Result<GroupMembersPage, Error>>;

public sealed record GroupMembersPage(
    IReadOnlyList<GroupMemberRow> Items,
    int Page,
    int PageSize,
    int TotalCount,
    GroupMembershipMode MembershipMode,
    bool CanAdd,
    bool CanSearchAllUsers);

// One row of the group's member list: an explicit row (Role set) or an inherited member (Role null: effective through the community
// and without a row of the group). Member-initialised on purpose: EF unions two projections only when each member maps to a column.
public sealed record MemberListItem
{
    public Guid UserId { get; init; }

    public GroupRole? Role { get; init; }

    public bool Consultant { get; init; }

    public string? BanReason { get; init; }
}

public static class ListGroupMembersHandler
{
    private static SortWhitelist<MemberListItem> Sorts(IAppDbContext db) => new SortWhitelist<MemberListItem>("name", m => m.UserId)
        .By("name", m => db.UserNames.Where(u => u.Id == m.UserId).Select(u => u.UserName!.ToUpper()).FirstOrDefault())
        .By("organisation", m => db.UserProfiles.Where(p => p.Id == m.UserId).Select(p => p.Data.Organisation).FirstOrDefault())
        .By("role", m => m.Role)
        .By("consultant", m => m.Consultant);

    // The whole list from the resolver: the group's explicit rows (also Banned) and every effective member who has no row (the
    // community's members of an Inherit or Inherit + delta group). A community-banned member is no effective member, so only their
    // explicit row, if any, is listed. Paged, searched and filtered in the database; never materialised.
    private static IQueryable<MemberListItem> ListOf(IAppDbContext db, Guid groupId)
    {
        var explicitRows = db.GroupMembers.Where(m => m.GroupId == groupId)
            .Select(m => new MemberListItem { UserId = m.UserId, Role = m.Role, Consultant = m.Consultant, BanReason = m.BanReason });
        var inherited = EffectiveMembers.Pairs(db)
            .Where(p => p.GroupId == groupId && !db.GroupMembers.Any(m => m.GroupId == groupId && m.UserId == p.UserId))
            .Select(p => new MemberListItem { UserId = p.UserId, Role = null, Consultant = false, BanReason = null });
        return explicitRows.Concat(inherited);
    }

    private static Result<IQueryable<MemberListItem>, Error> Filter(IQueryable<MemberListItem> rows, string? filter) => filter?.ToLowerInvariant() switch
    {
        null or "" or "all" => Result<IQueryable<MemberListItem>, Error>.Success(rows),
        "member" => Result<IQueryable<MemberListItem>, Error>.Success(rows.Where(m => m.Role == GroupRole.Member || m.Role == null)),
        "moderator" => Result<IQueryable<MemberListItem>, Error>.Success(rows.Where(m => m.Role == GroupRole.Moderator)),
        "banned" => Result<IQueryable<MemberListItem>, Error>.Success(rows.Where(m => m.Role == GroupRole.Banned)),
        "consultant" => Result<IQueryable<MemberListItem>, Error>.Success(rows.Where(m => m.Consultant)),
        "inherited" => Result<IQueryable<MemberListItem>, Error>.Success(rows.Where(m => m.Role == null)),
        _ => ListErrors.UnknownFilter(filter),
    };

    public static async Task<Result<GroupMembersPage, Error>> Handle(
        ListGroupMembers query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var (actor, group) = await GroupCommands.AuthorizeAsync(authorizer, db, query.GroupId, ct, Permission.ManageGroupMembers);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var moderates = await ContentAccess.ModeratedGroupIdsOf(db, actor.Value.UserId).ContainsAsync(group.Id, ct);
        var scope = GroupScope.For(actor.Value, group, moderates);
        var filtered = Filter(ListOf(db, group.Id), query.List.Filter);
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
            .Select(p => new { p.Id, p.Data.FirstName, p.Data.FamilyName, p.Data.Organisation, p.Data.IsConsultant })
            .ToDictionaryAsync(p => p.Id, ct);
        var targets = await GroupTargets.LoadAsync(db, [group.CommunityId], ids, ct);
        var items = paged.Value.Items.Select(m =>
        {
            var account = accounts[m.UserId];
            profiles.TryGetValue(m.UserId, out var profile);
            var who = targets.Of(group.CommunityId, m.UserId);
            var communityBanned = who.CommunityBanned;
            var inheritedRow = m.Role is null;
            var allowed = scope.AllowedRoles(group, m.Role, who);
            return new GroupMemberRow(
                m.UserId,
                m.UserId,
                scope.ByAdmin(group) ? account.UserName : PersonNames.ShownUserName(account.UserName, profile?.FirstName, profile?.FamilyName),
                profile?.FirstName,
                profile?.FamilyName,
                profile?.Organisation,
                actor.Value.IsSystemAdmin ? account.Email : null,
                m.Role ?? GroupRole.Member,
                m.Consultant,
                m.BanReason,
                allowed,
                !inheritedRow && allowed.Count > 0 && m.Role != GroupRole.Banned,
                profile?.IsConsultant ?? false,
                communityBanned,
                inheritedRow);
        }).ToList();
        return new GroupMembersPage(items, paged.Value.Page, paged.Value.PageSize, paged.Value.TotalCount, group.MembershipMode, scope.CanAdd(group), scope.ByAdmin(group));
    }
}

public sealed record GroupMemberItem(Guid UserId, string? Role, bool Consultant, string? BanReason, string? ExpectedRole = null, bool ExpectedConsultant = false);

public sealed record SetGroupMembers(Guid GroupId, IReadOnlyList<GroupMemberItem>? Items);

public static class SetGroupMembersHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        SetGroupMembers command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var (actor, group) = await GroupCommands.AuthorizeAsync(authorizer, db, command.GroupId, ct, Permission.ManageGroupMembers);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var moderates = await ContentAccess.ModeratedGroupIdsOf(db, actor.Value.UserId).ContainsAsync(group.Id, ct);
        var scope = GroupScope.For(actor.Value, group, moderates);
        var changes = (command.Items ?? []).Select(i => new GroupMemberChange(group.Id, i.UserId, i.Role, i.Consultant, i.BanReason, i.ExpectedRole, i.ExpectedConsultant)).ToList();
        return await GroupMembershipSaver.ApplyAsync(changes, scope, users, db, clock.UtcNow, ct) is { } failure ? failure : Unit.Value;
    }
}
