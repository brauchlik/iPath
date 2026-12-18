using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// QL1. The links of a community: system admins and admins of that community (Permission.EditCommunity, 403 before the target is
// looked up, like the General form). Read through the admin endpoint only; members see the offers, never the setup.
public sealed record GetCommunityQuestionnaireLinks(Guid CommunityId) : IQuery<Result<QuestionnaireLinksDto, Error>>;

public static class GetCommunityQuestionnaireLinksHandler
{
    public static async Task<Result<QuestionnaireLinksDto, Error>> Handle(
        GetCommunityQuestionnaireLinks query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.EditCommunity, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == query.CommunityId, ct);
        return community is null
            ? CommunityErrors.NotFound(query.CommunityId)
            : await QuestionnaireLinkViews.OfCommunityAsync(db, community.Id, community.Version, null, ct);
    }
}

// Replaces the links of one usage in one call; Version is the community's settings version the editor loaded (409 when stale). An
// empty list leaves the community with no links for the usage, which offers nothing.
public sealed record SetCommunityQuestionnaireLinks(Guid CommunityId, int? Version, string? Usage, IReadOnlyList<QuestionnaireLinkInput>? Links);

public static class SetCommunityQuestionnaireLinksHandler
{
    public static async Task<Result<QuestionnaireLinksDto, Error>> Handle(
        SetCommunityQuestionnaireLinks command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.EditCommunity, command.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        if (command.Version is null)
        {
            return ConcurrencyErrors.VersionRequired;
        }

        if (command.Version != community.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var usage = Questionnaire.ParseUsage(command.Usage);
        if (usage.IsFailure)
        {
            return QuestionnaireLinkErrors.UnknownUsage;
        }

        var existing = await db.CommunityQuestionnaireLinks.Where(l => l.CommunityId == community.Id && l.Usage == usage.Value).ToListAsync(ct);
        var checkedLinks = await CheckAsync(db, usage.Value, command.Links, existing.Select(l => l.QuestionnaireId).ToHashSet(), true, ct);
        if (checkedLinks.IsFailure)
        {
            return checkedLinks.Error;
        }

        var wanted = checkedLinks.Value.ToDictionary(l => l.QuestionnaireId);
        foreach (var row in existing)
        {
            if (wanted.TryGetValue(row.QuestionnaireId, out var link))
            {
                row.Apply(link);
            }
            else
            {
                db.CommunityQuestionnaireLinks.Remove(row);
            }
        }

        var kept = existing.Select(l => l.QuestionnaireId).ToHashSet();
        var added = checkedLinks.Value.Where(l => !kept.Contains(l.QuestionnaireId)).ToList();

        // QCOMM1: a new row of a questionnaire the community already links for another usage takes that pair's own text, so all rows of the pair agree.
        var addedIds = added.Select(l => l.QuestionnaireId).ToList();
        var siblings = addedIds.Count == 0
            ? []
            : await db.CommunityQuestionnaireLinks.AsNoTracking()
                .Where(l => l.CommunityId == community.Id && l.Usage != usage.Value && addedIds.Contains(l.QuestionnaireId))
                .ToListAsync(ct);
        foreach (var link in added)
        {
            var row = CommunityQuestionnaireLink.Create(Guid.CreateVersion7(clock.UtcNow), community.Id, usage.Value, link);
            if (QuestionnaireText.LinkFor(siblings.Where(l => l.QuestionnaireId == link.QuestionnaireId)) is { } sibling)
            {
                row.SetText(sibling.Text);
            }

            db.CommunityQuestionnaireLinks.Add(row);
        }

        community.RecordQuestionnaireLinks(usage.Value, checkedLinks.Value.Select(l => l.QuestionnaireId).ToList(), clock.UtcNow);
        return await QuestionnaireLinkViews.OfCommunityAsync(db, community.Id, community.Version, (usage.Value, checkedLinks.Value), ct);
    }

    internal static async Task<Result<IReadOnlyList<CheckedLink>, Error>> CheckAsync(
        IAppDbContext db,
        QuestionnaireUsage usage,
        IReadOnlyList<QuestionnaireLinkInput>? links,
        IReadOnlySet<Guid> alreadyLinked,
        bool withBodySiteFilter,
        CancellationToken ct)
    {
        var ids = (links ?? []).Select(l => l.QuestionnaireId).Distinct().ToList();
        var questionnaires = await db.Questionnaires.AsNoTracking().Where(q => ids.Contains(q.Id)).ToDictionaryAsync(q => q.Id, ct);
        return QuestionnaireLinks.Check(
            usage,
            links?.Select(l => new LinkRequest(l.QuestionnaireId, l.BodySiteFilter)).ToList(),
            questionnaires,
            alreadyLinked,
            withBodySiteFilter);
    }
}

// The links of a group. Read and edited by those who edit the group's settings (Permission.EditGroupSettings: the group's moderators,
// the home community's admins, system admins); a group the caller does not see is 404, a member without the right 403.
public sealed record GetGroupQuestionnaireLinks(Guid GroupId) : IQuery<Result<QuestionnaireLinksDto, Error>>;

public static class GetGroupQuestionnaireLinksHandler
{
    public static async Task<Result<QuestionnaireLinksDto, Error>> Handle(
        GetGroupQuestionnaireLinks query,
        IAuthorizer authorizer,
        IAppDbContext db,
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

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        return allowed.IsFailure ? allowed.Error : await QuestionnaireLinkViews.OfGroupAsync(db, group, null, ct);
    }
}

// An empty list takes the usage back to the community's links (inherit). The group's body site filters do not exist: a group that
// overrides a usage also leaves the community's filters behind.
public sealed record SetGroupQuestionnaireLinks(Guid GroupId, int? Version, string? Usage, IReadOnlyList<QuestionnaireLinkInput>? Links);

public static class SetGroupQuestionnaireLinksHandler
{
    public static async Task<Result<QuestionnaireLinksDto, Error>> Handle(
        SetGroupQuestionnaireLinks command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        if (command.Version is null)
        {
            return ConcurrencyErrors.VersionRequired;
        }

        if (command.Version != group.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var usage = Questionnaire.ParseUsage(command.Usage);
        if (usage.IsFailure)
        {
            return QuestionnaireLinkErrors.UnknownUsage;
        }

        var existing = await db.GroupQuestionnaireLinks.Where(l => l.GroupId == group.Id && l.Usage == usage.Value).ToListAsync(ct);
        var checkedLinks = await SetCommunityQuestionnaireLinksHandler.CheckAsync(db, usage.Value, command.Links, existing.Select(l => l.QuestionnaireId).ToHashSet(), false, ct);
        if (checkedLinks.IsFailure)
        {
            return checkedLinks.Error;
        }

        var wanted = checkedLinks.Value.ToDictionary(l => l.QuestionnaireId);
        foreach (var row in existing)
        {
            if (wanted.TryGetValue(row.QuestionnaireId, out var link))
            {
                row.Apply(link);
            }
            else
            {
                db.GroupQuestionnaireLinks.Remove(row);
            }
        }

        var kept = existing.Select(l => l.QuestionnaireId).ToHashSet();
        foreach (var link in checkedLinks.Value.Where(l => !kept.Contains(l.QuestionnaireId)))
        {
            db.GroupQuestionnaireLinks.Add(GroupQuestionnaireLink.Create(Guid.CreateVersion7(clock.UtcNow), group.Id, usage.Value, link));
        }

        group.RecordQuestionnaireLinks(usage.Value, checkedLinks.Value.Select(l => l.QuestionnaireId).ToList(), clock.UtcNow);
        return await QuestionnaireLinkViews.OfGroupAsync(db, group, (usage.Value, checkedLinks.Value), ct);
    }
}
