using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Memberships;

public static class SearchErrors
{
    public const int MinLength = 3;
    public const int MaxLength = 100;
    public const int Limit = 10;

    public static readonly Error TextLength = Error.Validation(
        "Search.TextLength",
        "Text",
        $"Type at least {MinLength} and at most {MaxLength} characters.");
}

// A person found for "Add": no email, ever. Banned: this group or community has banned them (the Add refuses until the ban is
// lifted). Listed: they already have an active row here.
public sealed record CandidateDto(Guid UserId, string? UserName, string? FirstName, string? FamilyName, string? Organisation, bool Banned, bool Listed);

internal static class CandidateSearch
{
    public static Result<string, Error> Normalize(string? text)
    {
        var normalized = (text ?? string.Empty).Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
        return normalized.Length is < SearchErrors.MinLength or > SearchErrors.MaxLength ? SearchErrors.TextLength : normalized;
    }

    // Accounts that can act, whose user name, first name, family name or full name starts with the text.
    // NAMES1: only a system admin matches an address-shaped user name; everyone else finds such a person by the full name.
    public static IQueryable<User> Matching(UserManager<User> users, IAppDbContext db, string text, bool anyUserName) =>
        users.Users.Where(User.CanActWhere).Where(u => ((anyUserName || !u.NormalizedUserName!.Contains("@")) && u.NormalizedUserName!.StartsWith(text)
                || db.UserProfiles.Any(p => p.Id == u.Id
                    && (p.Data.FirstName!.ToUpper().StartsWith(text)
                        || p.Data.FamilyName!.ToUpper().StartsWith(text)
                        || (p.Data.FirstName + " " + p.Data.FamilyName).ToUpper().StartsWith(text)))));

    public static async Task<List<(User User, string? FirstName, string? FamilyName, string? Organisation)>> NamesAsync(
        IQueryable<User> found,
        IAppDbContext db,
        CancellationToken ct)
    {
        var page = await found.AsNoTracking().OrderBy(u => u.NormalizedUserName).Take(SearchErrors.Limit).ToListAsync(ct);
        var ids = page.Select(u => u.Id).ToList();
        var profiles = await db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Data.FirstName, p.Data.FamilyName, p.Data.Organisation })
            .ToDictionaryAsync(p => p.Id, ct);
        return page.Select(u =>
        {
            profiles.TryGetValue(u.Id, out var p);
            return (u, p?.FirstName, p?.FamilyName, p?.Organisation);
        }).ToList();
    }
}

// "Add user" of a group's Members: by default the home community's members; AllUsers searches every account that can act. Only
// callers who manage the group's members. A POST body (the text names people); rate-limited at the endpoint.
public sealed record SearchGroupCandidates(Guid GroupId, string? Text, bool AllUsers) : IQuery<Result<IReadOnlyList<CandidateDto>, Error>>;

public static class SearchGroupCandidatesHandler
{
    public static async Task<Result<IReadOnlyList<CandidateDto>, Error>> Handle(
        SearchGroupCandidates query,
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

        // Group moderators add only people of the group's community; the whole directory is for the admins. Decided from the database
        // (the actor), before any search.
        var moderates = await ContentAccess.ModeratedGroupIdsOf(db, actor.Value.UserId).ContainsAsync(group.Id, ct);
        var byAdmin = GroupScope.For(actor.Value, group, moderates).ByAdmin(group);
        if (query.AllUsers && !byAdmin)
        {
            return AccessRules.Forbidden;
        }

        var text = CandidateSearch.Normalize(query.Text);
        if (text.IsFailure)
        {
            return text.Error;
        }

        var found = CandidateSearch.Matching(users, db, text.Value, actor.Value.IsSystemAdmin);
        if (!query.AllUsers)
        {
            var communityId = group.CommunityId;
            found = found.Where(u => EffectiveMembers.CommunityRows(db).Any(m => m.UserId == u.Id && m.CommunityId == communityId));
        }

        var people = await CandidateSearch.NamesAsync(found, db, ct);
        var ids = people.Select(p => p.User.Id).ToList();
        var rows = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == group.Id && ids.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId, m => m.Role, ct);
        var communityBanned = (await db.CommunityMemberships.AsNoTracking()
                .Where(m => m.CommunityId == group.CommunityId && m.Role == CommunityRole.Banned && ids.Contains(m.UserId))
                .Select(m => m.UserId)
                .ToListAsync(ct))
            .ToHashSet();
        var inherited = await InheritedAsync(db, group, ids, ct);
        return people
            .Select(p => new CandidateDto(
                p.User.Id,
                byAdmin ? p.User.UserName : PersonNames.ShownUserName(p.User.UserName, p.FirstName, p.FamilyName),
                p.FirstName,
                p.FamilyName,
                p.Organisation,
                (rows.TryGetValue(p.User.Id, out var role) && role == GroupRole.Banned) || communityBanned.Contains(p.User.Id),
                (rows.TryGetValue(p.User.Id, out role) && role != GroupRole.Banned) || inherited.Contains(p.User.Id)))
            .ToList();
    }

    // Inherit + delta: the effective members through the community are listed already (the Save refuses a Member row for them).
    // Pure Inherit is left out: Add there makes a Moderator row.
    internal static async Task<HashSet<Guid>> InheritedAsync(IAppDbContext db, Group group, List<Guid> userIds, CancellationToken ct)
    {
        if (group.MembershipMode != GroupMembershipMode.InheritDelta)
        {
            return [];
        }

        var groupId = group.Id;
        return (await EffectiveMembers.Pairs(db).Where(p => p.GroupId == groupId && userIds.Contains(p.UserId)).Select(p => p.UserId).ToListAsync(ct)).ToHashSet();
    }
}

// "Add user" of a community's Members: every account that can act. Community admins and system admins only.
public sealed record SearchCommunityCandidates(Guid CommunityId, string? Text) : IQuery<Result<IReadOnlyList<CandidateDto>, Error>>;

public static class SearchCommunityCandidatesHandler
{
    public static async Task<Result<IReadOnlyList<CandidateDto>, Error>> Handle(
        SearchCommunityCandidates query,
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

        var text = CandidateSearch.Normalize(query.Text);
        if (text.IsFailure)
        {
            return text.Error;
        }

        var people = await CandidateSearch.NamesAsync(CandidateSearch.Matching(users, db, text.Value, actor.Value.IsSystemAdmin), db, ct);
        var ids = people.Select(p => p.User.Id).ToList();
        var rows = await db.CommunityMemberships.AsNoTracking()
            .Where(m => m.CommunityId == query.CommunityId && ids.Contains(m.UserId))
            .ToDictionaryAsync(m => m.UserId, m => m.Role, ct);
        return people
            .Select(p => new CandidateDto(
                p.User.Id,
                p.User.UserName!,
                p.FirstName,
                p.FamilyName,
                p.Organisation,
                rows.TryGetValue(p.User.Id, out var role) && role == CommunityRole.Banned,
                rows.TryGetValue(p.User.Id, out role) && role != CommunityRole.Banned))
            .ToList();
    }
}

public sealed record GroupChoiceDto(Guid GroupId, string Name, Guid CommunityId, string CommunityName, GroupMembershipMode MembershipMode, bool Banned, bool Listed);

// "Add to group" of a user's Groups: the groups in the caller's scope whose name contains the text.
public sealed record SearchGroupChoices(Guid UserId, string? Text) : IQuery<Result<IReadOnlyList<GroupChoiceDto>, Error>>;

public static class SearchGroupChoicesHandler
{
    public static async Task<Result<IReadOnlyList<GroupChoiceDto>, Error>> Handle(
        SearchGroupChoices query,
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

        var text = (query.Text ?? string.Empty).Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
        if (text.Length is < 1 or > SearchErrors.MaxLength)
        {
            return SearchErrors.TextLength;
        }

        var actor = scope.Value.Actor;
        var administered = scope.Value.Administered;
        var moderated = scope.Value.Moderated;
        var groups = await db.Groups.AsNoTracking()
            .Where(g => g.NormalizedName.Contains(text) && (actor.IsSystemAdmin || administered.Contains(g.CommunityId) || moderated.Contains(g.Id)))
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { Group = g, CommunityName = c.Name })
            .OrderBy(x => x.Group.NormalizedName)
            .Take(SearchErrors.Limit)
            .ToListAsync(ct);
        var ids = groups.Select(g => g.Group.Id).ToList();
        var rows = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == query.UserId && ids.Contains(m.GroupId)).ToDictionaryAsync(m => m.GroupId, m => m.Role, ct);
        var homes = groups.Select(g => g.Group.CommunityId).Distinct().ToList();
        var communityBanned = (await db.CommunityMemberships.AsNoTracking()
                .Where(m => m.UserId == query.UserId && m.Role == CommunityRole.Banned && homes.Contains(m.CommunityId))
                .Select(m => m.CommunityId)
                .ToListAsync(ct))
            .ToHashSet();
        var userId = query.UserId;
        var deltaIds = groups.Where(g => g.Group.MembershipMode == GroupMembershipMode.InheritDelta).Select(g => g.Group.Id).ToList();
        var inherited = (await EffectiveMembers.GroupIdsOf(db, userId).Where(id => deltaIds.Contains(id)).ToListAsync(ct)).ToHashSet();
        return groups
            .Select(g => new GroupChoiceDto(
                g.Group.Id,
                g.Group.Name,
                g.Group.CommunityId,
                g.CommunityName,
                g.Group.MembershipMode,
                (rows.TryGetValue(g.Group.Id, out var role) && role == GroupRole.Banned) || communityBanned.Contains(g.Group.CommunityId),
                (rows.TryGetValue(g.Group.Id, out role) && role != GroupRole.Banned) || inherited.Contains(g.Group.Id)))
            .ToList();
    }
}

public sealed record CommunityChoiceDto(Guid CommunityId, string Name, bool Banned, bool Listed);

// "Add to community" of a user's Communities: a system admin's every community, a community admin's their own.
public sealed record SearchCommunityChoices(Guid UserId, string? Text) : IQuery<Result<IReadOnlyList<CommunityChoiceDto>, Error>>;

public static class SearchCommunityChoicesHandler
{
    public static async Task<Result<IReadOnlyList<CommunityChoiceDto>, Error>> Handle(
        SearchCommunityChoices query,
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

        var text = (query.Text ?? string.Empty).Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
        if (text.Length is < 1 or > SearchErrors.MaxLength)
        {
            return SearchErrors.TextLength;
        }

        var isSystemAdmin = scope.Value.Actor.IsSystemAdmin;
        var administered = scope.Value.Administered;
        var communities = await db.Communities.AsNoTracking()
            .Where(c => c.NormalizedName.Contains(text) && (isSystemAdmin || administered.Contains(c.Id)))
            .OrderBy(c => c.NormalizedName)
            .Take(SearchErrors.Limit)
            .ToListAsync(ct);
        var ids = communities.Select(c => c.Id).ToList();
        var rows = await db.CommunityMemberships.AsNoTracking().Where(m => m.UserId == query.UserId && ids.Contains(m.CommunityId)).ToDictionaryAsync(m => m.CommunityId, m => m.Role, ct);
        return communities
            .Select(c => new CommunityChoiceDto(
                c.Id,
                c.Name,
                rows.TryGetValue(c.Id, out var role) && role == CommunityRole.Banned,
                rows.TryGetValue(c.Id, out role) && role != CommunityRole.Banned))
            .ToList();
    }
}
