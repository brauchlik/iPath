using iPath.Application.Abstractions;
using iPath.Application.Questionnaires;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.CaseAssist;

// The wizard's own rule (FormMatching, then the community's General form) for the forms a body site offers; the questionnaire is the active version.
internal sealed class AssistFormSource(IAppDbContext db, Group group) : IAssistForms
{
    public async Task<IReadOnlyList<FormCandidate>> ForSiteAsync(string? site, CancellationToken ct)
    {
        var match = await FormMatching.ForSiteAsync(db, group.Id, site, QuestionnaireUsage.CaseDescription, ct);
        var offers = await FormMatching.OffersAsync(db, group.Id, match, ct);
        var sites = match.Forms.ToDictionary(f => f.Questionnaire.Id, f => f.Questionnaire.Settings.BodySites);
        if (offers.Count == 0)
        {
            offers = await GetGroupFormsHandler.GeneralFormFallbackAsync(db, group, ct);
            var ids = offers.Select(o => o.QuestionnaireId).ToList();
            sites = (await db.Questionnaires.AsNoTracking().Where(q => ids.Contains(q.Id)).ToListAsync(ct)).ToDictionary(q => q.Id, q => q.Settings.BodySites);
        }

        return offers.Select(o => new FormCandidate(o.QuestionnaireId, o.VersionId, o.Name, sites.GetValueOrDefault(o.QuestionnaireId) ?? [], o.Questionnaire)).ToList();
    }

    // Every questionnaire the group offers for case descriptions, for the classify prompt (no questions).
    public static async Task<IReadOnlyList<FormCandidate>> AllAsync(IAppDbContext db, Group group, CancellationToken ct)
    {
        var links = await QuestionnaireLinkResolver.EffectiveLinksAsync(db, group.Id, QuestionnaireUsage.CaseDescription, ct);
        var ids = links.Select(l => l.QuestionnaireId).Distinct().ToList();
        var forms = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Active && ids.Contains(q.Id))
            .Where(Questionnaire.Offering(QuestionnaireUsage.CaseDescription))
            .ToListAsync(ct);
        var withVersion = await db.QuestionnaireVersions.AsNoTracking()
            .Where(v => ids.Contains(v.QuestionnaireId) && v.Status == QuestionnaireVersionStatus.Active)
            .Select(v => new { v.QuestionnaireId, v.Id })
            .ToListAsync(ct);
        return forms
            .Join(withVersion, q => q.Id, v => v.QuestionnaireId, (q, v) => new FormCandidate(q.Id, v.Id, q.Name, q.Settings.BodySites, string.Empty))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.QuestionnaireId)
            .ToList();
    }
}
