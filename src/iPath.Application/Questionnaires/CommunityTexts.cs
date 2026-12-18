using iPath.Application.Abstractions;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// QCOMM1: reads the community link rows that decide how answers read (QuestionnaireText.EffectiveText). The deciding community is always the
// home community of the case's group, also for a form the group links itself (no override per group). A questionnaire without a link row
// in that community reads with its global setting.
internal sealed class CommunityTexts
{
    private readonly IReadOnlyDictionary<Guid, CommunityQuestionnaireLink> _links;

    private CommunityTexts(IReadOnlyDictionary<Guid, CommunityQuestionnaireLink> links) => _links = links;

    public static readonly CommunityTexts None = new(new Dictionary<Guid, CommunityQuestionnaireLink>());

    public EffectiveQuestionnaireText For(Questionnaire questionnaire) => QuestionnaireText.EffectiveText(questionnaire, _links.GetValueOrDefault(questionnaire.Id));

    public static async Task<CommunityTexts> OfCommunityAsync(IAppDbContext db, Guid communityId, IReadOnlyCollection<Guid> questionnaireIds, CancellationToken ct)
    {
        if (questionnaireIds.Count == 0)
        {
            return None;
        }

        var rows = await db.CommunityQuestionnaireLinks.AsNoTracking()
            .Where(l => l.CommunityId == communityId && questionnaireIds.Contains(l.QuestionnaireId))
            .ToListAsync(ct);
        return new CommunityTexts(rows.GroupBy(l => l.QuestionnaireId).ToDictionary(g => g.Key, g => QuestionnaireText.LinkFor(g)!));
    }

    public static async Task<CommunityTexts> OfGroupAsync(IAppDbContext db, Guid groupId, IReadOnlyCollection<Guid> questionnaireIds, CancellationToken ct)
    {
        if (questionnaireIds.Count == 0)
        {
            return None;
        }

        var communityId = await db.Groups.AsNoTracking().Where(g => g.Id == groupId).Select(g => (Guid?)g.CommunityId).SingleOrDefaultAsync(ct);
        return communityId is { } id ? await OfCommunityAsync(db, id, questionnaireIds, ct) : None;
    }
}
