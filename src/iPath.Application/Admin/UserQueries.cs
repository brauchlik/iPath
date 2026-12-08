using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Authorization;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

public sealed record UserListItem(
    Guid Id,
    string UserName,
    string Email,
    string? FirstName,
    string? FamilyName,
    AccountStatus Status,
    bool EmailConfirmed,
    bool LockedByAdmin,
    bool Imported,
    IReadOnlyList<string> Roles,
    string? Organisation = null,
    int Groups = 0,
    bool PendingRegistration = false,
    DateTimeOffset? CreatedOn = null);

// Text: part of the user name, email, first or family name, in any case. Community: members of that community only.
// A POST body, not a query string: the search names people, and query strings end up in the proxy's access log.
public sealed record SearchUsers(string? Text, Guid? CommunityId, int Page = 1, int PageSize = 50, string? Sort = null, bool Desc = false, string? Filter = null)
    : IQuery<Result<PagedResult<UserListItem>, Error>>
{
    public const int MaxPageSize = ListRequest.MaxPageSize;
}

public static class SearchUsersHandler
{
    private sealed record UserRow(User User, string? FirstName, string? FamilyName, string? Organisation, int Groups);

    private static SortWhitelist<User> Sorts(IAppDbContext db) => new SortWhitelist<User>("userName", u => u.Id)
        .By("userName", u => u.NormalizedUserName)
        .By("email", u => u.NormalizedEmail)
        .By("name", u => db.UserProfiles.Where(p => p.Id == u.Id).Select(p => p.Data.FamilyName).FirstOrDefault())
        .By("status", u => u.Status)
        .By("created", u => u.CreatedOn);

    // The chips of the users list. Active: may sign in and is not locked.
    public static Result<IQueryable<User>, Error> ApplyFilter(IQueryable<User> accounts, IAppDbContext db, string? filter) => filter?.ToLowerInvariant() switch
    {
        null or "" or "all" => Result<IQueryable<User>, Error>.Success(accounts),
        "active" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => u.Status == AccountStatus.Active && !(u.LockoutEnd >= User.AdminLockEnd))),
        "locked" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => u.LockoutEnd >= User.AdminLockEnd)),
        "banned" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => u.Status == AccountStatus.Banned)),
        "notconfirmed" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => !u.EmailConfirmed)),
        "imported" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => u.ImportedOn != null)),
        "pending" => Result<IQueryable<User>, Error>.Success(PendingRegistrations.Where(accounts, db)),
        "admin" => Result<IQueryable<User>, Error>.Success(accounts.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && db.Roles.Any(r => r.Id == ur.RoleId && r.Name == Roles.Admin)))),
        _ => ListErrors.UnknownFilter(filter),
    };

    public const int MaxTextLength = 100;

    // The search text (cut to MaxTextLength: it feeds several contains-scans) and the community of the list; the chip counts narrow by the same, so a chip never counts more than its list shows.
    public static IQueryable<User> Narrow(IQueryable<User> accounts, IAppDbContext db, string? text, Guid? communityId)
    {
        if (communityId is { } community)
        {
            accounts = accounts.Where(u => EffectiveMembers.CommunityRows(db).Any(m => m.UserId == u.Id && m.CommunityId == community));
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            var needle = text.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
            if (needle.Length > MaxTextLength)
            {
                needle = needle[..MaxTextLength];
            }

            accounts = accounts.Where(u =>
                u.NormalizedUserName!.Contains(needle)
                || u.NormalizedEmail!.Contains(needle)
                || db.UserProfiles.Any(p => p.Id == u.Id
                    && (p.Data.FirstName!.ToUpper().Contains(needle) || p.Data.FamilyName!.ToUpper().Contains(needle) || p.Data.Organisation!.ToUpper().Contains(needle))));
        }

        return accounts;
    }

    public static readonly Error InvalidPage = Error.Validation(
        "Admin.InvalidPage",
        "PageSize",
        $"Page must be at least 1 and page size between 1 and {SearchUsers.MaxPageSize}.");

    public static async Task<Result<PagedResult<UserListItem>, Error>> Handle(
        SearchUsers query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > SearchUsers.MaxPageSize)
        {
            return InvalidPage;
        }

        var accounts = Narrow(users.Users.AsNoTracking(), db, query.Text, query.CommunityId);

        var filtered = ApplyFilter(accounts, db, query.Filter);
        if (filtered.IsFailure)
        {
            return filtered.Error;
        }

        var paged = await Sorts(db).PageAsync(
            filtered.Value,
            new ListRequest(query.Page, query.PageSize, query.Sort, query.Desc),
            ordered => ordered.Select(u => new UserRow(
                u,
                db.UserProfiles.Where(p => p.Id == u.Id).Select(p => p.Data.FirstName).FirstOrDefault(),
                db.UserProfiles.Where(p => p.Id == u.Id).Select(p => p.Data.FamilyName).FirstOrDefault(),
                db.UserProfiles.Where(p => p.Id == u.Id).Select(p => p.Data.Organisation).FirstOrDefault(),
                EffectiveMembers.Pairs(db).Count(p => p.UserId == u.Id))),
            ct);
        if (paged.IsFailure)
        {
            return paged.Error;
        }

        var page = paged.Value.Items;
        var pageIds = page.Select(p => p.User.Id).ToList();
        var roles = await RolesOfAsync(db, pageIds, ct);
        var pending = await PendingRegistrations.AmongAsync(users, db, pageIds, ct);
        var items = page
            .Select(p => ToItem(p.User, p.FirstName, p.FamilyName, roles, p.Organisation, p.Groups, pending.Contains(p.User.Id)))
            .ToList();
        return new PagedResult<UserListItem>(items, query.Page, query.PageSize, paged.Value.TotalCount);
    }

    internal static UserListItem ToItem(User user, string? firstName, string? familyName, ILookup<Guid, string> roles, string? organisation = null, int groups = 0, bool pending = false) => new(
        user.Id,
        user.UserName!,
        user.Email!,
        firstName,
        familyName,
        user.Status,
        user.EmailConfirmed,
        user.IsLockedByAdmin,
        user.ImportedOn is not null,
        roles[user.Id].Order(StringComparer.Ordinal).ToList(),
        organisation,
        groups,
        pending,
        user.CreatedOn);

    internal static async Task<ILookup<Guid, string>> RolesOfAsync(IAppDbContext db, List<Guid> userIds, CancellationToken ct) =>
        (await db.UserRoles
            .Where(ur => userIds.Contains(ur.UserId))
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, r.Name })
            .ToListAsync(ct))
        .ToLookup(x => x.UserId, x => x.Name!);
}

public sealed record UserDetail(
    UserListItem User,
    string? BanReason,
    DateTimeOffset? LockoutEnd,
    int AccessFailedCount,
    DateTimeOffset? ImportedOn,
    DateTimeOffset? TakenOverOn,
    bool KeepOnReimport,
    IReadOnlyList<MembershipDto> Memberships,
    DateTimeOffset? LastSignInOn = null);

public sealed record GetUser(Guid UserId) : IQuery<Result<UserDetail, Error>>;

public static class GetUserHandler
{
    public static async Task<Result<UserDetail, Error>> Handle(
        GetUser query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == query.UserId, ct);
        if (user is null)
        {
            return AccountErrors.NotFound;
        }

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == user.Id, ct);
        var roles = await SearchUsersHandler.RolesOfAsync(db, [user.Id], ct);
        var memberships = await MembershipDto.OfAsync(db, user.Id, ct);
        var pending = await PendingRegistrations.AmongAsync(users, db, [user.Id], ct);
        // The latest SignedIn entry of this account (SIGNIN1), or null: sign-ins from before the audit and entries the retention sweep removed are not there.
        // One query on the (ObjectType, ObjectId) index of the audit log: it reads this account's sign-in rows only, never the whole table.
        var userKey = user.Id.ToString();
        var lastSignInOn = await db.AuditLog.AsNoTracking()
            .Where(e => e.ObjectType == DomainEventMappings.SignInObjectType && e.ObjectId == userKey && e.Action == DomainEventMappings.SignedInAction)
            .OrderByDescending(e => e.OccurredOn)
            .Select(e => (DateTimeOffset?)e.OccurredOn)
            .FirstOrDefaultAsync(ct);
        return new UserDetail(
            SearchUsersHandler.ToItem(user, profile?.FirstName, profile?.FamilyName, roles, profile?.Organisation, pending: pending.Contains(user.Id)),
            user.BanReason,
            user.LockoutEnd,
            user.AccessFailedCount,
            user.ImportedOn,
            user.TakenOverOn,
            user.KeepOnReimport,
            memberships,
            lastSignInOn);
    }
}

public sealed record UserChipCounts(int All, int Active, int Locked, int Banned, int NotConfirmed, int Imported, int Admin, int Pending = 0);

public sealed record GetUserChipCounts(string? Text = null, Guid? CommunityId = null) : IQuery<Result<UserChipCounts, Error>>;

public static class GetUserChipCountsHandler
{
    public static async Task<Result<UserChipCounts, Error>> Handle(
        GetUserChipCounts query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageUsers, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var accounts = SearchUsersHandler.Narrow(users.Users.AsNoTracking(), db, query.Text, query.CommunityId);
        async Task<int> Count(string filter) => await SearchUsersHandler.ApplyFilter(accounts, db, filter).Value.CountAsync(ct);
        return new UserChipCounts(
            await Count("all"), await Count("active"), await Count("locked"), await Count("banned"),
            await Count("notconfirmed"), await Count("imported"), await Count("admin"), await Count("pending"));
    }
}
