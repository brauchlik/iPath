using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// Every questionnaire call is for system admins and questionnaire admins only (Permission.ManageQuestionnaires, QROLE1): anyone else gets 403
// before the questionnaire is looked at, so only they can learn that one does not exist (404 Questionnaire.NotFound).

public sealed record QuestionnaireRow(
    Guid Id,
    string FhirId,
    string Name,
    QuestionnaireUsage Usage,
    bool Active,
    int VersionNumber,
    DateTimeOffset ModifiedOn)
{
    // CTPL1: the other usages the form is offered for (a comment template has Annotation here).
    public IReadOnlyList<QuestionnaireUsage> AlsoUsages { get; init; } = [];

    // QL1: the communities and groups that link it, one entry per link.
    public IReadOnlyList<QuestionnaireUsedByDto> UsedBy { get; init; } = [];
}

// Filter: all (default), active or inactive. Search matches the name and the FHIR id, in any case. Usage: the forms offered for one usage (main or additional), or all when null.
public sealed record ListQuestionnaires(ListRequest List, string? Usage = null) : IQuery<Result<PagedResult<QuestionnaireRow>, Error>>;

public static class ListQuestionnairesHandler
{
    private static readonly SortWhitelist<Questionnaire> Sorts = new SortWhitelist<Questionnaire>("name", q => q.Id)
        .By("name", q => q.Name.ToUpper())
        .By("fhirId", q => q.FhirId)
        .By("usage", q => q.Usage)
        .By("active", q => q.Active)
        .By("version", q => q.CurrentVersionNumber)
        .By("updated", q => q.ModifiedOn);

    public static async Task<Result<PagedResult<QuestionnaireRow>, Error>> Handle(
        ListQuestionnaires query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var questionnaires = db.Questionnaires.AsNoTracking();
        var filter = string.IsNullOrWhiteSpace(query.List.Filter) ? "all" : query.List.Filter.Trim().ToLowerInvariant();
        switch (filter)
        {
            case "all":
                break;
            case "active":
                questionnaires = questionnaires.Where(q => q.Active);
                break;
            case "inactive":
                questionnaires = questionnaires.Where(q => !q.Active);
                break;
            default:
                return ListErrors.UnknownFilter(filter);
        }

        if (!string.IsNullOrWhiteSpace(query.Usage))
        {
            var usage = Questionnaire.ParseUsage(query.Usage);
            if (usage.IsFailure)
            {
                return usage.Error;
            }

            questionnaires = questionnaires.Where(Questionnaire.Offering(usage.Value));
        }

        if (!string.IsNullOrWhiteSpace(query.List.Search))
        {
            var text = query.List.Search.Trim().ToUpperInvariant();
            questionnaires = questionnaires.Where(q => q.Name.ToUpper().Contains(text) || q.FhirId.ToUpper().Contains(text));
        }

        var page = await Sorts.PageAsync(
            questionnaires,
            query.List,
            ordered => ordered.Select(q => new QuestionnaireRow(q.Id, q.FhirId, q.Name, q.Usage, q.Active, q.CurrentVersionNumber, q.ModifiedOn)),
            ct);
        if (page.IsFailure)
        {
            return page.Error;
        }

        var ids = page.Value.Items.Select(r => r.Id).ToList();
        var usedBy = await QuestionnaireUsedBy.ForAsync(db, ids, ct);
        var also = (await db.Questionnaires.AsNoTracking().Where(q => ids.Contains(q.Id)).ToListAsync(ct)).ToDictionary(q => q.Id, q => q.AlsoUsages);
        return page.Value with
        {
            Items = page.Value.Items.Select(r => r with { UsedBy = usedBy.GetValueOrDefault(r.Id) ?? [], AlsoUsages = also.GetValueOrDefault(r.Id) ?? [] }).ToList(),
        };
    }
}

public sealed record GetQuestionnaire(Guid QuestionnaireId) : IQuery<Result<QuestionnaireDto, Error>>;

public static class GetQuestionnaireHandler
{
    public static async Task<Result<QuestionnaireDto, Error>> Handle(
        GetQuestionnaire query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        return actor.IsFailure ? actor.Error : await QuestionnaireDtos.LoadAsync(db, query.QuestionnaireId, ct);
    }
}

// Newest first.
public sealed record ListQuestionnaireVersions(Guid QuestionnaireId) : IQuery<Result<IReadOnlyList<QuestionnaireVersionDto>, Error>>;

public static class ListQuestionnaireVersionsHandler
{
    public static async Task<Result<IReadOnlyList<QuestionnaireVersionDto>, Error>> Handle(
        ListQuestionnaireVersions query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await db.Questionnaires.AnyAsync(q => q.Id == query.QuestionnaireId, ct))
        {
            return QuestionnaireErrors.NotFound;
        }

        var versions = await db.QuestionnaireVersions.AsNoTracking()
            .Where(v => v.QuestionnaireId == query.QuestionnaireId)
            .OrderByDescending(v => v.Number)
            .ToListAsync(ct);
        var names = await QuestionnaireDtos.NamesAsync(db, versions.Select(v => v.CreatedBy), ct);
        return versions.Select(v => QuestionnaireDtos.ToDto(v, names)).ToList();
    }
}

// Version null: the active one. The file is the stored JSON, named after the FHIR id and the version.
public sealed record DownloadQuestionnaire(Guid QuestionnaireId, int? Version) : IQuery<Result<QuestionnaireFileDto, Error>>;

public static class DownloadQuestionnaireHandler
{
    public static async Task<Result<QuestionnaireFileDto, Error>> Handle(
        DownloadQuestionnaire query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var questionnaire = await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == query.QuestionnaireId, ct);
        if (questionnaire is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        var number = query.Version ?? questionnaire.CurrentVersionNumber;
        var json = await db.QuestionnaireVersions.AsNoTracking()
            .Where(v => v.QuestionnaireId == questionnaire.Id && v.Number == number)
            .Select(v => v.Json)
            .SingleOrDefaultAsync(ct);
        return json is null
            ? QuestionnaireErrors.VersionNotFound
            : new QuestionnaireFileDto($"{questionnaire.FhirId}-v{number}.json", Encoding.UTF8.GetBytes(json));
    }
}
