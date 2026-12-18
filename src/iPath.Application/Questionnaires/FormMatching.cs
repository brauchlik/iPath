using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// W2 (rules M1 to M5 of the W2 report (project archive)), QL1: the case forms of a body site inside the group's effective links. One function
// for the wizard's read and the response write, so the two never differ.
internal static class FormMatching
{
    public sealed record MatchedForm(Questionnaire Questionnaire);

    public sealed record Match(string? Level, IReadOnlyList<MatchedForm> Forms);

    private static readonly Match None = new(null, []);

    // QL1: first the links whose body site filter names the case's code or its three-character parent (no filter: all), then M1 to M5 on
    // what is left. Walks up from the code (C77.3, then C77); the first level any linked, active questionnaire of the usage names wins. A
    // questionnaire without body sites is not matched (M3). Within a level: the link's priority, then SortOrder, name, id.
    // K1b: usage is the questionnaire usage asked for (the case description for W2's callers; a comment type's usage for comment forms).
    public static async Task<Match> ForSiteAsync(IAppDbContext db, Guid groupId, string? site, QuestionnaireUsage usage, CancellationToken ct)
    {
        var code = Topography.Parse(site);
        if (code is null)
        {
            return None;
        }

        var levels = Topography.Levels(code);
        var links = (await QuestionnaireLinkResolver.EffectiveLinksAsync(db, groupId, usage, ct))
            .Where(l => l.BodySiteFilter is not { Count: > 0 } filter || levels.Any(level => filter.Contains(level, StringComparer.Ordinal)))
            .ToList();
        var ids = links.Select(l => l.QuestionnaireId).ToList();
        var candidates = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Active && ids.Contains(q.Id))
            .Where(Questionnaire.Offering(usage))
            .ToListAsync(ct);
        var linked = candidates.Join(links, q => q.Id, l => l.QuestionnaireId, (q, l) => (Questionnaire: q, Link: l)).ToList();
        foreach (var level in levels)
        {
            var forms = linked
                .Where(x => x.Questionnaire.Settings.BodySites.Contains(level, StringComparer.Ordinal))
                .OrderBy(x => x.Link.Priority)
                .ThenBy(x => x.Questionnaire.SortOrder)
                .ThenBy(x => x.Questionnaire.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Questionnaire.Id)
                .Select(x => new MatchedForm(x.Questionnaire))
                .ToList();
            if (forms.Count > 0)
            {
                return new Match(level, forms);
            }
        }

        return None;
    }

    // The version a form offers for input is always the active one. Null when the questionnaire has none.
    public static async Task<QuestionnaireVersion?> OfferedVersionAsync(IAppDbContext db, MatchedForm form, CancellationToken ct) =>
        await db.QuestionnaireVersions.AsNoTracking()
            .SingleOrDefaultAsync(
                v => v.QuestionnaireId == form.Questionnaire.Id && v.Status == QuestionnaireVersionStatus.Active,
                ct);

    // The matched forms with their offered version (a questionnaire without one is left out). QCOMM1: with the text mode and templates of the
    // group's home community (CommunityTexts), so the wizard, the comment forms and the AI step read the forms as the case page will.
    public static async Task<IReadOnlyList<MatchedFormDto>> OffersAsync(IAppDbContext db, Guid groupId, Match match, CancellationToken ct)
    {
        var ids = match.Forms.Select(f => f.Questionnaire.Id).ToList();
        var versions = await db.QuestionnaireVersions.AsNoTracking()
            .Where(v => ids.Contains(v.QuestionnaireId))
            .ToListAsync(ct);
        var texts = await CommunityTexts.OfGroupAsync(db, groupId, ids, ct);
        var offers = new List<MatchedFormDto>();
        foreach (var form in match.Forms)
        {
            var version = versions.SingleOrDefault(v => v.QuestionnaireId == form.Questionnaire.Id && v.Status == QuestionnaireVersionStatus.Active);
            if (version is null)
            {
                continue;
            }

            var text = texts.For(form.Questionnaire);
            offers.Add(new MatchedFormDto(
                form.Questionnaire.Id,
                form.Questionnaire.Name,
                version.Id,
                version.Number,
                text.TextMode,
                text.Templates,
                version.Json));
        }

        return offers;
    }
}

// One form the Forms wizard offers: the active version of the questionnaire. Questionnaire is the FHIR Questionnaire as text.
public sealed record MatchedFormDto(
    Guid QuestionnaireId,
    string Name,
    Guid VersionId,
    int VersionNumber,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    string Questionnaire);

// Site: the code asked for (cleaned); MatchedAt: the level that matched (the site or its three-character parent), null when none did.
public sealed record GroupFormsDto(string? Site, string? MatchedAt, IReadOnlyList<MatchedFormDto> Forms);

// M6: whoever sees the group (404 otherwise). A blank site has no body-site forms (WIZ3: the group then offers its community's General form); a site that is not a topography code is 400 Case.BodySiteInvalid.
public sealed record GetGroupForms(Guid GroupId, string? Site) : IQuery<Result<GroupFormsDto, Error>>;

public static class GetGroupFormsHandler
{
    public static async Task<Result<GroupFormsDto, Error>> Handle(
        GetGroupForms query,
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

        var site = Case.ValidBodySite(query.Site);
        if (site.IsFailure)
        {
            return site.Error;
        }

        var match = await FormMatching.ForSiteAsync(db, query.GroupId, site.Value, QuestionnaireUsage.CaseDescription, ct);
        var forms = await FormMatching.OffersAsync(db, query.GroupId, match, ct);
        if (forms.Count > 0)
        {
            return new GroupFormsDto(site.Value, match.Level, forms);
        }

        return new GroupFormsDto(site.Value, null, await GeneralFormFallbackAsync(db, group, ct));
    }

    // WIZ3 (WIZ4: every group): with no body-site form (no site, or none matches), a group whose community has a General form offers it.
    internal static async Task<IReadOnlyList<MatchedFormDto>> GeneralFormFallbackAsync(IAppDbContext db, Group group, CancellationToken ct)
    {
        var formId = await db.Communities.AsNoTracking().Where(c => c.Id == group.CommunityId).Select(c => c.Settings.GeneralFormQuestionnaireId).SingleAsync(ct);
        if (formId is null)
        {
            return [];
        }

        var form = await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == formId && q.Active, ct);
        return form is null ? [] : await FormMatching.OffersAsync(db, group.Id, new FormMatching.Match(null, [new FormMatching.MatchedForm(form)]), ct);
    }
}
