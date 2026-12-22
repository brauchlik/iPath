using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// SUMTPL1: the web wizard asks the server for the title suggestion (the same template rules as the mail).
public sealed record GetCaseTitleSuggestion(Guid CaseId, string? Lang) : IQuery<Result<string, Error>>;

public static class GetCaseTitleSuggestionHandler
{
    public static async Task<Result<string, Error>> Handle(
        GetCaseTitleSuggestion query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IValueSetCatalog catalog,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure) return actor.Error;
        var found = await CaseEntry.FindAsync(db, actor.Value, query.CaseId, ct);
        if (found is null) return CaseErrors.NotFound;
        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor) return AccessRules.Forbidden;
        var language = ValueSetQueryChecks.Language(query.Lang);
        if (language is null) return ValueSetErrors.BadLanguage;
        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == found.GroupId, ct);
        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var template = CaseSummaryTemplates.EffectiveTitle(system, community);
        var fields = await new CaseTemplateValues(catalog).ForCaseAsync(found, group, community, language, db, ct);
        return CaseSummaryTemplates.RenderTitle(template, fields);
    }
}

public sealed record CaseTemplatePreviewDto(string Summary, string Title);

public sealed record PreviewCaseTemplates(Guid? CommunityId, string? SummaryTemplate, string? TitleTemplate, string? Lang) : IQuery<Result<CaseTemplatePreviewDto, Error>>;

public static class PreviewCaseTemplatesHandler
{
    public static async Task<Result<CaseTemplatePreviewDto, Error>> Handle(
        PreviewCaseTemplates query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IValueSetCatalog catalog,
        CancellationToken ct)
    {
        if (query.CommunityId is { } communityId)
        {
            var allowed = await authorizer.AuthorizeAsync(Permission.EditCommunity, communityId, ct);
            if (allowed.IsFailure) return allowed.Error;
        }
        else
        {
            var allowed = await authorizer.AuthorizeAsync(Permission.ManageSettings, null, ct);
            if (allowed.IsFailure) return allowed.Error;
        }

        var language = ValueSetQueryChecks.Language(query.Lang);
        if (language is null) return ValueSetErrors.BadLanguage;
        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        Community? community = null;
        Group? group = null;
        Case? @case = null;
        if (query.CommunityId is { } id)
        {
            community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (community is null) return CommunityErrors.NotFound(id);
            var groupIds = await db.Groups.AsNoTracking().Where(g => g.CommunityId == id).Select(g => g.Id).ToListAsync(ct);
            @case = await db.Cases.AsNoTracking().Where(c => groupIds.Contains(c.GroupId) && c.State != CaseState.Removed)
                .OrderByDescending(c => c.EnteredOn).ThenByDescending(c => c.Id).FirstOrDefaultAsync(ct);
            if (@case is not null) group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == @case.GroupId, ct);
        }

        var summaryTemplate = string.IsNullOrWhiteSpace(query.SummaryTemplate)
            ? (community is null ? system?.SummaryTemplate ?? CaseSummaryTemplates.SummaryDefault : CaseSummaryTemplates.EffectiveSummary(system, community))
            : CaseSummaryTemplates.Validate(query.SummaryTemplate, false, "CaseTemplate.Invalid", "summaryTemplate") is { IsSuccess: true } s ? s.Value : null;
        if (summaryTemplate is null) return CaseSummaryTemplates.Validate(query.SummaryTemplate, false, "CaseTemplate.Invalid", "summaryTemplate").Error!;
        var titleTemplate = string.IsNullOrWhiteSpace(query.TitleTemplate)
            ? (community is null ? system?.TitleTemplate ?? CaseSummaryTemplates.TitleDefault : CaseSummaryTemplates.EffectiveTitle(system, community))
            : CaseSummaryTemplates.Validate(query.TitleTemplate, true, "CaseTemplate.Invalid", "titleTemplate") is { IsSuccess: true } t ? t.Value : null;
        if (titleTemplate is null) return CaseSummaryTemplates.Validate(query.TitleTemplate, true, "CaseTemplate.Invalid", "titleTemplate").Error!;

        CaseTemplateFields fields;
        if (@case is not null && group is not null && community is not null)
        {
            fields = await new CaseTemplateValues(catalog).ForCaseAsync(@case, group, community, language, db, ct);
        }
        else
        {
            fields = new CaseTemplateFields(Title: "Example case", Subtitle: "Subtitle", Accession: "A-1", BodySite: "Breast", BodySiteCode: "C50", CaseType: "Biopsy", MaterialKind: "Biopsy", Age: "54", Sex: "female");
        }

        return new CaseTemplatePreviewDto(CaseSummaryTemplates.RenderSummary(summaryTemplate, fields), CaseSummaryTemplates.RenderTitle(titleTemplate, fields));
    }
}
