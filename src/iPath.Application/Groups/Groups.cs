using iPath.Application.CaseAssist;
using iPath.Application.TaskAssignments;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.ValueSets;
using iPath.Application.Cases;
using iPath.Application.Live;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

public sealed record GroupPersonDto(Guid UserId, string? UserName);

// IsMember: an effective member (by the group's mode). CanManage: may create groups in the community, manage Own members
// and moderators (community admin of the home community, or system admin).
// CanConfigure: may set the group's description and blind opinions setting (moderator, home-community admin, system admin).
// CanStartCase (R34): may start a case here: a member, or an admin who manages the group without being a member.
public sealed record GroupAccessDto(bool IsMember, bool IsModerator, bool CanManage, bool CanConfigure, bool CanStartCase);

public sealed record GroupListItemDto(
    Guid Id,
    string Name,
    Guid CommunityId,
    string CommunityName,
    string CommunitySlug,
    GroupMembershipMode MembershipMode,
    GroupAccessDto Access,
    int UnreadCount,
    int TotalCount,
    int NewCasesCount,
    int NewCommentsCount);

// Members: the Own group's member rows, for those who manage them (moderators, home-community admins, system admins); null otherwise and for an Inherit group (its members
// are the community's). MemberCount: how many effective members the group has, for everyone who sees the group. Description: the
// short text of the group's block. BlindOpinions: Never, Optional or Default (what the wizard offers and pre-fills). CaseTemplate: W1, the
// group's template for the free text (null: none). HasGeneralForm: the home community links a General form (the form itself: GET .../general-form).
// CaseTypes (W2): the case-type chips of the wizard (empty: none).
// ShowCaseType, ShowSubtitle (CFIELD1): the effective values (group override, else community) the wizard and the mobile app go by; CaseFields: the group's own values for the settings page.
public sealed record GroupDto(
    Guid Id,
    string Name,
    Guid CommunityId,
    string CommunityName,
    string CommunitySlug,
    GroupMembershipMode MembershipMode,
    GroupAccessDto Access,
    IReadOnlyList<GroupPersonDto> Moderators,
    IReadOnlyList<GroupPersonDto>? Members,
    int MemberCount,
    string? Description,
    BlindOpinionsMode BlindOpinions,
    string? CaseTemplate,
    bool HasGeneralForm,
    IReadOnlyList<string> CaseTypes,
    IReadOnlyList<CommentTypeSettingDto> CommentTypes,
    int Version,
    ValueSetChoiceDto ValueSets,
    TaskSettingsDto? Tasks = null,
    bool CaseAssist = false,
    CaseAssistSettingDto? CaseAssistSetting = null,
    SlideScanSettingDto? SlideScan = null,
    bool ShowCaseType = true,
    bool ShowSubtitle = true,
    CaseFieldSettingsDto? CaseFields = null);

// AI1a: the group's own case assist settings (a null Model takes the system's choice). CaseAssist on GroupDto is what counts for the wizard.
public sealed record CaseAssistSettingDto(bool On, string? Model);

// K1a: per case-level comment type, the group's own value (null: inherits the community) and the value that counts.
// K1c: the same for the morphology field (on or off; no code list).
public sealed record CommentTypeSettingDto(CommentType Type, bool? Own, bool Effective, bool? OwnMorphology, bool EffectiveMorphology);

// The caller's own groups: the ones they are an effective member of (a moderator is one), nothing else (R34): the groups an admin
// only manages are not listed here. Sorted by community, then name.
// UnreadCount: the published cases that are new or have new comments for the caller (CaseReadState). TotalCount: the published cases the caller can see.
// Both are counted for all groups in one query each. UIMOB3: NewCasesCount (published cases the caller never opened, inside the new window) and NewCommentsCount (published cases with
// new comments for the caller) are the two reasons behind UnreadCount, counted apart (a case can be in both, so they do not add up to UnreadCount); one grouped query each.
public sealed record ListMyGroups : IQuery<Result<IReadOnlyList<GroupListItemDto>, Error>>;

public static class ListMyGroupsHandler
{
    public static async Task<Result<IReadOnlyList<GroupListItemDto>, Error>> Handle(
        ListMyGroups query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CaseListSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        var mine = EffectiveMembers.GroupIdsOf(db, userId);
        var published = ContentAccess.VisibleCases(db, actor.Value).Where(c => c.State == CaseState.Published && mine.Contains(c.GroupId));
        var totals = await published
            .GroupBy(c => c.GroupId)
            .Select(g => new { GroupId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.GroupId, x => x.Count, ct);
        var unread = await CaseReadState.Unread(db, published, userId, clock.UtcNow, settings)
            .GroupBy(c => c.GroupId)
            .Select(g => new { GroupId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.GroupId, x => x.Count, ct);
        var newCases = await published.Where(CaseReadState.IsNew(db, userId, clock.UtcNow, settings))
            .GroupBy(c => c.GroupId)
            .Select(g => new { GroupId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.GroupId, x => x.Count, ct);
        var newComments = await CaseReadState.WithNewComments(db, published, userId, clock.UtcNow, settings)
            .GroupBy(c => c.GroupId)
            .Select(g => new { GroupId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.GroupId, x => x.Count, ct);
        var moderated = ContentAccess.ModeratedGroupIdsOf(db, userId);
        var administered = ContentAccess.AdministeredCommunityIdsOf(db, userId);
        var groups = await db.Groups.Where(g => mine.Contains(g.Id))
            .AsNoTracking()
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { Group = g, Community = c })
            .Select(x => new
            {
                x.Group.Id,
                x.Group.Name,
                x.Group.CommunityId,
                CommunityName = x.Community.Name,
                x.Community.Slug,
                x.Group.MembershipMode,
                IsMember = true,
                IsModerator = moderated.Contains(x.Group.Id),
                IsCommunityAdmin = administered.Contains(x.Group.CommunityId),
            })
            .ToListAsync(ct);
        return groups
            .Select(g => new GroupListItemDto(
                g.Id,
                g.Name,
                g.CommunityId,
                g.CommunityName,
                g.Slug,
                g.MembershipMode,
                new GroupAccessDto(g.IsMember, g.IsModerator, actor.Value.IsSystemAdmin || g.IsCommunityAdmin, actor.Value.IsSystemAdmin || g.IsModerator || g.IsCommunityAdmin, true),
                unread.GetValueOrDefault(g.Id),
                totals.GetValueOrDefault(g.Id),
                newCases.GetValueOrDefault(g.Id),
                newComments.GetValueOrDefault(g.Id)))
            .OrderBy(g => g.CommunityName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

// LIVE1: one group's two numbers (the same as its row in ListMyGroups, counted with the same VisibleCases filter) and the caller's two sidebar badges, in
// one small answer: what the client refetches when a live event names the group. A group the caller may not see answers 404,
// like one that does not exist.
public sealed record GroupCountsDto(Guid GroupId, int UnreadCount, int TotalCount, MyCountsDto Totals, int NewCasesCount, int NewCommentsCount);

public sealed record GetGroupCounts(Guid GroupId) : IQuery<Result<GroupCountsDto, Error>>;

public static class GetGroupCountsHandler
{
    public static async Task<Result<GroupCountsDto, Error>> Handle(
        GetGroupCounts query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CaseListSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        if (!await ContentAccess.VisibleGroups(db, actor.Value).AnyAsync(g => g.Id == query.GroupId, ct))
        {
            return GroupErrors.NotFound;
        }

        var now = clock.UtcNow;
        var published = ContentAccess.VisibleCases(db, actor.Value).Where(c => c.State == CaseState.Published && c.GroupId == query.GroupId);
        var total = await published.CountAsync(ct);
        var unread = await CaseReadState.Unread(db, published, userId, now, settings).CountAsync(ct);
        var newCases = await published.CountAsync(CaseReadState.IsNew(db, userId, now, settings), ct);
        var newComments = await CaseReadState.WithNewComments(db, published, userId, now, settings).CountAsync(ct);
        return new GroupCountsDto(query.GroupId, unread, total, await MyCounts.LoadAsync(db, actor.Value, now, settings, ct), newCases, newComments);
    }
}

// A group the caller may not see answers 404, like a group that does not exist.
public sealed record GetGroup(Guid GroupId) : IQuery<Result<GroupDto, Error>>;

public static class GetGroupHandler
{
    public static async Task<Result<GroupDto, Error>> Handle(
        GetGroup query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        ICaseAssistModels assistModels,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).AsNoTracking().SingleOrDefaultAsync(g => g.Id == query.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        // AI1a: whether the wizard may offer case assist (system on, group on, a usable provider that may be called).
        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var caseAssist = CaseAssistPolicy.Resolve(system, group, assistModels).State == AssistState.On;
        return await GroupDetails.LoadAsync(db, users, actor.Value, group, ct, caseAssist: caseAssist);
    }
}

// The caller's flags come from the resolver's rules (ContentAccess), the same that decide access.
internal static class GroupDetails
{
    public static async Task<GroupDto> LoadAsync(
        IAppDbContext db,
        UserManager<User> users,
        Actor actor,
        Group group,
        CancellationToken ct,
        Community? community = null,
        bool caseAssist = false)
    {
        community ??= await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        var userId = actor.UserId;
        var isMember = await EffectiveMembers.IsMemberAsync(db, group, userId, ct);
        var isModerator = await ContentAccess.ModeratedGroupIdsOf(db, userId).ContainsAsync(group.Id, ct);
        var canManage = actor.IsSystemAdmin || await ContentAccess.AdministeredCommunityIdsOf(db, userId).ContainsAsync(group.CommunityId, ct);
        var moderators = await PeopleAsync(db, users, EffectiveMembers.ModeratorRows(db).Where(m => m.GroupId == group.Id).Select(m => m.UserId), ct);
        var members = (canManage || isModerator) && group.MembershipMode != GroupMembershipMode.Inherit
            ? await PeopleAsync(db, users, db.GroupMembers.Where(m => m.GroupId == group.Id && m.Role != GroupRole.Banned && EffectiveMembers.Pairs(db).Any(p => p.GroupId == m.GroupId && p.UserId == m.UserId)).Select(m => m.UserId), ct)
            : null;
        return new GroupDto(
            group.Id,
            group.Name,
            community.Id,
            community.Name,
            community.Slug,
            group.MembershipMode,
            new GroupAccessDto(isMember, isModerator, canManage, canManage || isModerator, await ContentAccess.MayStartCaseAsync(db, actor, group, ct)),
            moderators,
            members,
            await MemberCountAsync(db, group, ct),
            group.Description,
            group.BlindOpinions,
            group.CaseTemplate,
            community.GeneralFormQuestionnaireId is not null,
            group.CaseTypes,
            CommentTypeSettingsView.Of(group, community),
            group.Version,
            ValueSetChoiceDto.Of(group, community),
            TaskSettingsDto.Of(group, community),
            caseAssist,
            new CaseAssistSettingDto(group.CaseAssist, group.CaseAssistModel),
            SlideScanSettingDto.Of(group, community),
            CaseFieldSetting.ShowCaseType(group, community),
            CaseFieldSetting.ShowSubtitle(group, community),
            CaseFieldSettingsDto.Of(group, community));
    }

    private static Task<int> MemberCountAsync(IAppDbContext db, Group group, CancellationToken ct) => EffectiveMembers.MemberCountAsync(db, group.Id, ct);

    // Everyone who may read the group sees these names, so they are display-safe (X6, N1b rule A1); the grids that admins use keep the raw name.
    private static async Task<IReadOnlyList<GroupPersonDto>> PeopleAsync(IAppDbContext db, UserManager<User> users, IQueryable<Guid> ids, CancellationToken ct)
    {
        var rows = await users.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.UserName,
                Profile = db.UserProfiles.Where(p => p.Id == u.Id).Select(p => new { p.Data.FirstName, p.Data.FamilyName }).FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows
            .Select(r => new GroupPersonDto(r.Id, PersonNames.ShownUserName(r.UserName, r.Profile?.FirstName, r.Profile?.FamilyName)))
            .OrderBy(p => p.UserName ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

// Community admins of that community and system admins. MembershipMode: "Own" or "Inherit".
public sealed record CreateGroup(Guid CommunityId, string? Name, string? MembershipMode);

public static class CreateGroupHandler
{
    public static async Task<Result<GroupDto, Error>> Handle(
        CreateGroup command,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageGroups, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var mode = Group.ParseMode(command.MembershipMode);
        if (mode.IsFailure)
        {
            return mode.Error;
        }

        var created = Group.Create(Guid.CreateVersion7(clock.UtcNow), command.CommunityId, command.Name, mode.Value, legacyId: null, clock.UtcNow);
        if (created.IsFailure)
        {
            return created.Error;
        }

        var group = created.Value;
        if (await db.Groups.AnyAsync(g => g.CommunityId == group.CommunityId && g.NormalizedName == group.NormalizedName, ct))
        {
            return GroupErrors.NameTaken;
        }

        db.Groups.Add(group);
        if (mode.Value != GroupMembershipMode.Own)
        {
            // The community's members are the group's members at once, without a row each: tell the open streams (LIVE2).
            db.RaiseLive(LiveEvent.CountsResetForGroup(group.Id, clock.UtcNow));
        }

        return await GroupDetails.LoadAsync(db, users, actor.Value, group, ct, community);
    }
}
