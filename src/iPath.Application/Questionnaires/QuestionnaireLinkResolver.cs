using iPath.Application.Abstractions;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// One link as the matching sees it: the group's own, or the community's it inherits.
internal sealed record EffectiveLink(Guid QuestionnaireId, int Priority, IReadOnlyList<string>? BodySiteFilter);

// QL1: override, not merge. For one usage a group that has links of its own uses only those; without any it inherits the community's.
// Per usage, so a group can override Annotation and inherit the rest.
internal static class QuestionnaireLinkResolver
{
    // The flagged decision: a community (and so a group) with no links offers nothing. Flip to offer every active questionnaire of the
    // usage instead (the behaviour before QL1).
    public static readonly bool NoLinksOffersEverything = false;

    // EffectiveLinks(group, usage): the one function every consumer uses.
    public static async Task<IReadOnlyList<EffectiveLink>> EffectiveLinksAsync(IAppDbContext db, Guid groupId, QuestionnaireUsage usage, CancellationToken ct)
    {
        var own = await db.GroupQuestionnaireLinks.AsNoTracking()
            .Where(l => l.GroupId == groupId && l.Usage == usage)
            .OrderBy(l => l.Priority)
            .Select(l => new EffectiveLink(l.QuestionnaireId, l.Priority, null))
            .ToListAsync(ct);
        if (own.Count > 0)
        {
            return own;
        }

        var inherited = await db.Groups.AsNoTracking()
            .Where(g => g.Id == groupId)
            .Join(db.CommunityQuestionnaireLinks.Where(l => l.Usage == usage), g => g.CommunityId, l => l.CommunityId, (g, l) => l)
            .OrderBy(l => l.Priority)
            .Select(l => new { l.QuestionnaireId, l.Priority, l.BodySiteFilter })
            .ToListAsync(ct);
        if (inherited.Count > 0 || !NoLinksOffersEverything)
        {
            return inherited.Select(l => new EffectiveLink(l.QuestionnaireId, l.Priority, l.BodySiteFilter)).ToList();
        }

        var all = await db.Questionnaires.AsNoTracking().Where(q => q.Active).Where(Questionnaire.Offering(usage)).Select(q => q.Id).ToListAsync(ct);
        return all.Select(id => new EffectiveLink(id, 0, null)).ToList();
    }
}
