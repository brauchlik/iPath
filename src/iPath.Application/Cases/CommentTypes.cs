using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.TaskAssignments;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// K1a, rule table P (the K1a report (project archive)). Who may write which comment type on a case the caller sees, and which
// types the group has switched on. Only new comments are checked here: editing or deleting an existing comment never
// looks at its type (rule table E).
//   Note: images only, everyone who may comment. Comment: everyone who may comment.
//   FinalAssessment: the group's moderators, members whose own membership row has Consultant (and whose profile opt-in
//   is on, M1 does not clear the row flag when it is switched off), home-community admins, system admins.
//   FollowUp: the case sender (still an effective member), home-community admins, system admins.
internal static class CommentTypes
{
    public static async Task<bool> MayWriteAsync(IAppDbContext db, Actor actor, Case @case, Guid communityId, CommentType type, CancellationToken ct)
    {
        if (type is CommentType.Note or CommentType.Comment)
        {
            return true;
        }

        if (await IsAdminAsync(db, actor, communityId, ct))
        {
            return true;
        }

        return type == CommentType.FinalAssessment
            ? await ContentAccess.ModeratedGroupIdsOf(db, actor.UserId).ContainsAsync(@case.GroupId, ct) || await IsConsultantAsync(db, actor, @case.GroupId, ct)
            : @case.OwnerId == actor.UserId && await EffectiveMembers.GroupIdsOf(db, actor.UserId).ContainsAsync(@case.GroupId, ct);
    }

    public static async Task<IReadOnlyList<CommentType>> WritableAsync(IAppDbContext db, Actor actor, Case @case, Guid communityId, CancellationToken ct)
    {
        var active = await ActiveAsync(db, @case.GroupId, ct);
        var writable = new List<CommentType>();
        foreach (var type in CommentTypeSettings.Configurable)
        {
            if (active.Contains(type) && await MayWriteAsync(db, actor, @case, communityId, type, ct))
            {
                writable.Add(type);
            }
        }

        return writable;
    }

    public static async Task<HashSet<CommentType>> ActiveAsync(IAppDbContext db, Guid groupId, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == groupId, ct);
        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        return CommentTypeSettings.Configurable
            .Where(type => CommentTypeSettings.Active(type, group.CommentTypeActive(type), community.CommentTypeActive(type)))
            .ToHashSet();
    }

    // K1c: the code to store, or why it is refused. Blank is no code. A malformed code is 400 MorphologyInvalid; a code on a type whose
    // morphology field is off (a Note never has one) or, when the effective morphology value set is loaded, outside it, 400 MorphologyNotAllowed.
    // Without a loaded set the pattern is all that can be checked.
    public static async Task<Result<string?, Error>> CheckCodeAsync(IAppDbContext db, IValueSetCatalog catalog, Guid groupId, CommentType type, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return Result<string?, Error>.Success(null);
        }

        var parsed = Morphology.Parse(code);
        if (parsed is null)
        {
            return CaseErrors.MorphologyInvalid;
        }

        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == groupId, ct);
        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        if (!CommentTypeSettings.MorphologyOn(type, group.CommentTypeMorphology(type), community.CommentTypeMorphology(type)))
        {
            return CaseErrors.MorphologyNotAllowed;
        }

        var set = ValueSetChoiceDto.Effective(ValueSetKind.Morphology, group, community);
        return catalog.KindOf(set) == ValueSetKind.Morphology && !catalog.Contains(set, parsed)
            ? CaseErrors.MorphologyNotAllowed
            : Result<string?, Error>.Success(parsed);
    }

    // K1c: the writable types whose morphology field is on, for the comment box.
    public static IReadOnlyList<CommentType> MorphologyTypes(Group group, Community community, IEnumerable<CommentType> types) =>
        types.Where(type => CommentTypeSettings.MorphologyOn(type, group.CommentTypeMorphology(type), community.CommentTypeMorphology(type))).ToList();

    private static async Task<bool> IsAdminAsync(IAppDbContext db, Actor actor, Guid communityId, CancellationToken ct) =>
        actor.IsSystemAdmin || await ContentAccess.AdministeredCommunityIdsOf(db, actor.UserId).ContainsAsync(communityId, ct);

    // TASK1a: the one definition of "available as consultant in this group" (row flag, profile opt-in, effective member), shared with the tasks.
    private static Task<bool> IsConsultantAsync(IAppDbContext db, Actor actor, Guid groupId, CancellationToken ct) =>
        Consultants.IsAsync(db, actor.UserId, groupId, ct);
}
