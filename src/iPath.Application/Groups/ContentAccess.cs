using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// Member-initialised on purpose: EF unions two projections only when each member maps to a column.
public sealed record GroupUser
{
    public Guid GroupId { get; init; }

    public Guid UserId { get; init; }
}

// The effective-members resolver: the one rule for who is a member of which group, and for who moderates it. One query of
// (group, user) pairs; every access check, list and count derives from it.
//   Own: the group's Member and Moderator rows.
//   Inherit: the members of the home community (not the community's Banned rows).
//   Inherit + delta: both of those.
// A Banned row of the group excludes the user in every mode, and a Banned row of the home community shuts the user out of
// every group of that community, Own groups included (their group rows stay; lifting the ban restores them). A moderator is a Moderator row whose user is an effective member
// (so a moderator of an Inherit group who left the community no longer moderates).
public static class EffectiveMembers
{
    public static IQueryable<CommunityMembership> CommunityRows(IAppDbContext db) =>
        db.CommunityMemberships.Where(m => m.Role != CommunityRole.Banned);

    public static IQueryable<Guid> CommunityIdsOf(IAppDbContext db, Guid userId) =>
        CommunityRows(db).Where(m => m.UserId == userId).Select(m => m.CommunityId);

    public static IQueryable<GroupUser> Pairs(IAppDbContext db)
    {
        var fromRows = db.Groups
            .Where(g => g.MembershipMode != GroupMembershipMode.Inherit)
            .Join(db.GroupMembers.Where(m => m.Role != GroupRole.Banned), g => g.Id, m => m.GroupId, (g, m) => new GroupUser { GroupId = g.Id, UserId = m.UserId });
        var fromCommunity = db.Groups
            .Where(g => g.MembershipMode != GroupMembershipMode.Own)
            .Join(CommunityRows(db), g => g.CommunityId, c => c.CommunityId, (g, c) => new GroupUser { GroupId = g.Id, UserId = c.UserId });
        var banned = db.GroupMembers.Where(m => m.Role == GroupRole.Banned);
        var communityBans = db.CommunityMemberships.Where(m => m.Role == CommunityRole.Banned);
        return fromRows.Union(fromCommunity)
            .Where(p => !banned.Any(b => b.GroupId == p.GroupId && b.UserId == p.UserId)
                && !db.Groups.Any(g => g.Id == p.GroupId && communityBans.Any(c => c.CommunityId == g.CommunityId && c.UserId == p.UserId)));
    }

    public static IQueryable<Guid> GroupIdsOf(IAppDbContext db, Guid userId) =>
        Pairs(db).Where(p => p.UserId == userId).Select(p => p.GroupId);

    // The same rule for one group, also one that is not saved yet (a group just created): the saved rows are read, the mode is
    // taken from the object.
    public static async Task<bool> IsMemberAsync(IAppDbContext db, Group group, Guid userId, CancellationToken ct)
    {
        var rowRole = await db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == userId).Select(m => (GroupRole?)m.Role).FirstOrDefaultAsync(ct);
        if (rowRole == GroupRole.Banned)
        {
            return false;
        }

        var communityRole = await db.CommunityMemberships.Where(m => m.CommunityId == group.CommunityId && m.UserId == userId).Select(m => (CommunityRole?)m.Role).FirstOrDefaultAsync(ct);
        if (communityRole == CommunityRole.Banned)
        {
            return false;
        }

        return (group.MembershipMode != GroupMembershipMode.Inherit && rowRole is not null)
            || (group.MembershipMode != GroupMembershipMode.Own && communityRole is not null);
    }

    public static IQueryable<GroupMember> ModeratorRows(IAppDbContext db) =>
        db.GroupMembers.Where(m => m.Role == GroupRole.Moderator
            && Pairs(db).Any(p => p.GroupId == m.GroupId && p.UserId == m.UserId));

    public static IQueryable<Guid> ModeratedGroupIdsOf(IAppDbContext db, Guid userId) =>
        ModeratorRows(db).Where(m => m.UserId == userId).Select(m => m.GroupId);

    public static Task<int> MemberCountAsync(IAppDbContext db, Guid groupId, CancellationToken ct) =>
        Pairs(db).CountAsync(p => p.GroupId == groupId, ct);
}

// Who reaches which groups and cases (decisions 21 §5, 22 §3.1). The authorizer has already refused callers who may
// not act; the Developer role adds nothing here.
public static class ContentAccess
{
    public static IQueryable<Guid> ModeratedGroupIdsOf(IAppDbContext db, Guid userId) =>
        EffectiveMembers.ModeratedGroupIdsOf(db, userId);

    public static IQueryable<Guid> AdministeredCommunityIdsOf(IAppDbContext db, Guid userId) =>
        db.CommunityMemberships.Where(m => m.UserId == userId && m.Role == CommunityRole.Admin).Select(m => m.CommunityId);

    // Groups whose every case the user sees: assigned moderator, or admin of the home community.
    public static IQueryable<Guid> ManagedGroupIdsOf(IAppDbContext db, Guid userId)
    {
        var moderated = ModeratedGroupIdsOf(db, userId);
        var administered = AdministeredCommunityIdsOf(db, userId);
        return db.Groups.Where(g => moderated.Contains(g.Id) || administered.Contains(g.CommunityId)).Select(g => g.Id);
    }

    // The groups that are the user's own: effective member, moderator or community admin. A system admin's own groups
    // are the same; it reaches every other group too (VisibleGroups), without them being listed as its own.
    public static IQueryable<Group> GroupsOf(IAppDbContext db, Guid userId)
    {
        var members = EffectiveMembers.GroupIdsOf(db, userId);
        var managed = ManagedGroupIdsOf(db, userId);
        return db.Groups.Where(g => members.Contains(g.Id) || managed.Contains(g.Id));
    }

    public static IQueryable<Group> VisibleGroups(IAppDbContext db, Actor actor) =>
        actor.IsSystemAdmin ? db.Groups : GroupsOf(db, actor.UserId);

    // The manager's and member's inbox across groups (New cases, New comments, the sidebar counts, the lists' other chips): the
    // cases the caller sees in the groups that are its own (members, moderated, administered). One scope for the lists and the
    // counts, so they agree. "My cases" and Drafts are not this: they list what the caller created (CaseList.OwnCases).
    public static IQueryable<Case> AcrossGroups(IAppDbContext db, Actor actor)
    {
        var own = GroupsOf(db, actor.UserId).Select(g => g.Id);
        return VisibleCases(db, actor).Where(c => own.Contains(c.GroupId));
    }

    // Draft: the owner only (CE1: a draft is the sender's own until published; not moderators, admins or the system
    // admin), and only until it is moved to the trash (D1: then nobody; the system admin's trash list is its own query).
    // Published: effective members, the owner too (one who left the group no longer sees it). Unpublished: the owner.
    // Every state but Draft, Removed included: the group's moderators and the home community's admins. System admin:
    // every state but another's Draft.
    public static IQueryable<Case> VisibleCases(IAppDbContext db, Actor actor)
    {
        var userId = actor.UserId;
        if (actor.IsSystemAdmin)
        {
            return db.Cases.Where(c => c.State != CaseState.Draft || (c.OwnerId == userId && c.TrashedOn == null));
        }

        var members = EffectiveMembers.GroupIdsOf(db, userId);
        var managed = ManagedGroupIdsOf(db, userId);
        return db.Cases.Where(c => (c.State != CaseState.Draft && managed.Contains(c.GroupId))
            || (c.State == CaseState.Published && members.Contains(c.GroupId))
            || (c.OwnerId == userId && ((c.State == CaseState.Draft && c.TrashedOn == null) || c.State == CaseState.Unpublished)));
    }

    // D1 item 5: what the caller may VIEW: everything VisibleCases gives, and the caller's own Published cases even when they are no
    // longer an effective member of the group (left, removed, banned in the group or community). Only the places that read one case
    // by its id use this (case, comments, images and files, responses, the notification list, the visit mark); lists, neighbours, search,
    // counts, rooms and every write stay on VisibleCases, so the owner clause never reaches another case of the group or any write.
    public static IQueryable<Case> ViewableCases(IAppDbContext db, Actor actor)
    {
        var seen = VisibleCases(db, actor).Select(c => c.Id);
        var userId = actor.UserId;
        return db.Cases.Where(c => seen.Contains(c.Id) || (c.OwnerId == userId && c.State == CaseState.Published));
    }

    // CGRACE1, drafts: a comment is a draft until its grace time (EditableUntil) is over, and only its author sees it. A draft its author deleted is never published, not
    // even as a tombstone (RemovedOn before EditableUntil: nobody else ever saw it), and nobody sees that either. This is the one place for the rule, whatever
    // the reader (the case page, the counts, the list's activity and unread marks, the sync, the live signal, the room view, the case.json backup, the reveal of hidden
    // opinions): VisibleComments applies it first, and a reader that has no viewer (a room guest, the backup) passes Guid.Empty, which is nobody's comment.
    // CommentReadPathTests names the readers and fails for a new one that does not use it.
    public static IQueryable<Comment> NotDrafts(IQueryable<Comment> comments, Guid viewerId, DateTimeOffset now) =>
        comments.Where(m => !(m.RemovedOn != null && m.RemovedOn < m.EditableUntil) && (m.AuthorId == viewerId || m.EditableUntil <= now));

    // Blind opinions (consensus, D1). In a blind case the others' opinions show only once published (not drafts; the end of the grace time, or the author's lock,
    // which ends it) and only to a viewer who has given an opinion of their own: any comment of theirs, a draft too (they have given it, only its
    // publication waits; CGRACE1). A viewer sees their own comments always. Nobody is exempt: not the sender, not a moderator, community admin or the system
    // admin (those may reveal on demand, RevealHiddenOpinions). Outside blind cases every published comment shows. The two conditions are correlated on the
    // comment's case (not sets over all cases and all comments), so a query that starts from one group's cases never reads the rest of the database. Every read of
    // comments (details, counts, lists) goes through here; the case itself is checked by VisibleCases.
    public static IQueryable<Comment> VisibleComments(IAppDbContext db, Guid viewerId, DateTimeOffset now)
    {
        return NotDrafts(db.Comments, viewerId, now).Where(m => !db.Cases.Any(b => b.Id == m.CaseId && b.CommentsHiddenUntilOwnComment)
            || m.AuthorId == viewerId
            || db.Comments.Any(o => o.CaseId == m.CaseId && o.AuthorId == viewerId && (o.RemovedOn == null || o.RemovedBy != CommentRemover.Author)
                && (o.DocumentId == null || o.LegacyId == null || o.LegacyId >= 0)));
    }

    // K1a: an opinion its author removed before the lock is not a given opinion (no bonus); a manager's removal of a locked one keeps it.
    // The others' published opinions the viewer does not see yet ("N opinions are hidden until you give yours"); 0 outside blind cases and once the viewer has
    // given one (a draft counts). Drafts of others are not counted: nobody else knows they exist.
    public static async Task<int> HiddenOpinionCountAsync(IAppDbContext db, Case @case, Guid viewerId, DateTimeOffset now, CancellationToken ct)
    {
        if (!@case.CommentsHiddenUntilOwnComment
            || await db.Comments.AnyAsync(o => o.CaseId == @case.Id && o.AuthorId == viewerId && (o.RemovedOn == null || o.RemovedBy != CommentRemover.Author)
                && (o.DocumentId == null || o.LegacyId == null || o.LegacyId >= 0), ct))
        {
            return 0;
        }

        return await NotDrafts(db.Comments, Guid.Empty, now).CountAsync(m => m.CaseId == @case.Id && m.RemovedOn == null && m.AuthorId != viewerId
            && (m.DocumentId == null || m.LegacyId == null || m.LegacyId >= 0), ct);
    }

    // R34: who may start a case in a group: an effective member, and the admins who manage the group without being a member
    // (the system admin, the admin of the home community). Moderators are effective members already.
    public static async Task<bool> MayStartCaseAsync(IAppDbContext db, Actor actor, Group group, CancellationToken ct) =>
        actor.IsSystemAdmin
        || await AdministeredCommunityIdsOf(db, actor.UserId).ContainsAsync(group.CommunityId, ct)
        || await EffectiveMembers.IsMemberAsync(db, group, actor.UserId, ct);

    private static async Task<bool> MayStartCaseAsync(IAppDbContext db, Actor actor, Guid groupId, CancellationToken ct) =>
        await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct) is { } group
        && await MayStartCaseAsync(db, actor, group, ct);

    // The group's moderators, the home community's admins, the system admin.
    public static async Task<bool> ManagesAsync(IAppDbContext db, Actor actor, Case @case, CancellationToken ct) =>
        actor.IsSystemAdmin || await ManagedGroupIdsOf(db, actor.UserId).ContainsAsync(@case.GroupId, ct);

    // What the caller may do with a case it sees (VisibleCases): the one rule behind the write handlers and the
    // case details' "can". Editors: the owner while it may still start cases in the group (MayStartCaseAsync: a member, the system
    // admin, an admin of the group's community; CE1 fix round: an owner who left keeps reading and discarding, nothing else), the group's moderators, the home community's admins, the
    // system admin; a draft has its owner as its only editor. Publish and unpublish (decision 22 §3.1) are the editors'
    // too; discard is the owner's, for a draft.
    public static async Task<CaseRights> RightsAsync(IAppDbContext db, Actor actor, Case @case, CancellationToken ct)
    {
        var isOwner = @case.OwnerId == actor.UserId;
        var isMember = isOwner && await MayStartCaseAsync(db, actor, @case.GroupId, ct);
        var manages = await ManagesAsync(db, actor, @case, ct);
        return CaseRights.For(@case.State, isOwner, isMember, manages);
    }
}

public sealed record CaseRights(bool IsEditor, bool IsOwner, bool Edit, bool AddImages, bool Publish, bool Unpublish, bool Discard)
{
    public static CaseRights For(CaseState state, bool isOwner, bool ownerIsMember, bool manages)
    {
        var editor = (isOwner && ownerIsMember) || (manages && state != CaseState.Draft);
        var open = editor && state is not CaseState.Removed;
        return new CaseRights(
            editor,
            isOwner,
            open,
            open,
            editor && state is CaseState.Draft or CaseState.Unpublished,
            editor && state == CaseState.Published,
            isOwner && state == CaseState.Draft);
    }
}
