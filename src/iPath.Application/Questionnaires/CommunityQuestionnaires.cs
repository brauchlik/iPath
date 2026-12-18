using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// QCOMM1: what a community admin sees of the questionnaires. Every call checks Permission.EditCommunity of THAT community (403 before anything
// is looked up, like the QL1 links); only active questionnaires are shown (an inactive or unknown one is 404 Questionnaire.NotFound). Nothing
// here uploads, versions, (de)activates or changes the global settings: that stays with ManageQuestionnaires.

// TextMode and Templates: the global setting; OwnTextMode and OwnTemplates: this community's (null: none, the global one applies), only on a
// linked questionnaire. LinkedFor: the usages this community links it for (empty: not linked, so its text cannot be set here).
public sealed record CommunityQuestionnaireRowDto(
    Guid Id,
    string Name,
    QuestionnaireUsage Usage,
    IReadOnlyList<QuestionnaireUsage> AlsoUsages,
    int CurrentVersion,
    string? Language,
    IReadOnlyList<string> BodySites,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    QuestionnaireTextMode? OwnTextMode,
    IReadOnlyList<QuestionnaireTextTemplate>? OwnTemplates,
    QuestionnaireTextMode EffectiveTextMode,
    IReadOnlyList<QuestionnaireUsage> LinkedFor);

// Version: the community's settings version, to send back with a text change (409 when stale).
public sealed record CommunityQuestionnairesDto(int Version, IReadOnlyList<CommunityQuestionnaireRowDto> Items);

// The preview: the row plus the active version's FHIR JSON and the effective templates, so the page turns sample answers into text as the case page would.
public sealed record CommunityQuestionnaireDto(
    int Version,
    CommunityQuestionnaireRowDto Questionnaire,
    IReadOnlyList<QuestionnaireTextTemplate> EffectiveTemplates,
    string Fhir);

public sealed record ListCommunityQuestionnaires(Guid CommunityId) : IQuery<Result<CommunityQuestionnairesDto, Error>>;

public static class ListCommunityQuestionnairesHandler
{
    public static async Task<Result<CommunityQuestionnairesDto, Error>> Handle(
        ListCommunityQuestionnaires query,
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
        if (community is null)
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        var rows = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Active)
            .Join(db.QuestionnaireVersions.Where(v => v.Status == QuestionnaireVersionStatus.Active), q => q.Id, v => v.QuestionnaireId, (q, v) => new { Questionnaire = q, v.Json })
            .ToListAsync(ct);
        var links = await db.CommunityQuestionnaireLinks.AsNoTracking().Where(l => l.CommunityId == community.Id).ToListAsync(ct);
        var items = rows
            .OrderBy(x => x.Questionnaire.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Questionnaire.Id)
            .Select(x => CommunityQuestionnaireViews.Row(x.Questionnaire, x.Json, links.Where(l => l.QuestionnaireId == x.Questionnaire.Id).ToList()))
            .ToList();
        return new CommunityQuestionnairesDto(community.Version, items);
    }
}

public sealed record GetCommunityQuestionnaire(Guid CommunityId, Guid QuestionnaireId) : IQuery<Result<CommunityQuestionnaireDto, Error>>;

public static class GetCommunityQuestionnaireHandler
{
    public static async Task<Result<CommunityQuestionnaireDto, Error>> Handle(
        GetCommunityQuestionnaire query,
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
        if (community is null)
        {
            return CommunityErrors.NotFound(query.CommunityId);
        }

        return await CommunityQuestionnaireViews.DetailAsync(db, community.Id, community.Version, query.QuestionnaireId, null, ct);
    }
}

// Sets the community's own text mode and templates of one linked, active questionnaire, on every link row of the pair. TextMode blank and
// Templates empty: back to the global setting. Version: the community's settings version (the QL1 rule: 400 when missing, 409 when stale);
// the change is audited on the community (QuestionnaireTextChanged) and raises its version. A questionnaire the community does not link: 409
// QuestionnaireLink.NotLinked. Unknown placeholders are allowed (their line drops when the text is made).
public sealed record SetCommunityQuestionnaireText(
    Guid CommunityId,
    Guid QuestionnaireId,
    int? Version,
    string? TextMode,
    IReadOnlyList<QuestionnaireTemplateInput>? Templates);

public static class SetCommunityQuestionnaireTextHandler
{
    public static async Task<Result<CommunityQuestionnaireDto, Error>> Handle(
        SetCommunityQuestionnaireText command,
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

        if (!await db.Questionnaires.AnyAsync(q => q.Id == command.QuestionnaireId && q.Active, ct))
        {
            return QuestionnaireErrors.NotFound;
        }

        var text = CommunityTextOverride.Check(command.TextMode, command.Templates);
        if (text.IsFailure)
        {
            return text.Error;
        }

        var rows = await db.CommunityQuestionnaireLinks.Where(l => l.CommunityId == community.Id && l.QuestionnaireId == command.QuestionnaireId).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return QuestionnaireLinkErrors.NotLinked;
        }

        if (rows.Any(r => !r.Text.SameAs(text.Value)))
        {
            foreach (var row in rows)
            {
                row.SetText(text.Value);
            }

            community.RecordQuestionnaireText(command.QuestionnaireId, text.Value, clock.UtcNow);
        }

        return await CommunityQuestionnaireViews.DetailAsync(db, community.Id, community.Version, command.QuestionnaireId, rows, ct);
    }
}

internal static class CommunityQuestionnaireViews
{
    // written: the tracked rows of the pair a write has just changed, read instead of the database.
    public static async Task<Result<CommunityQuestionnaireDto, Error>> DetailAsync(
        IAppDbContext db,
        Guid communityId,
        int version,
        Guid questionnaireId,
        IReadOnlyList<CommunityQuestionnaireLink>? written,
        CancellationToken ct)
    {
        var found = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Id == questionnaireId && q.Active)
            .Join(db.QuestionnaireVersions.Where(v => v.Status == QuestionnaireVersionStatus.Active), q => q.Id, v => v.QuestionnaireId, (q, v) => new { Questionnaire = q, v.Json })
            .SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        var links = written ?? await db.CommunityQuestionnaireLinks.AsNoTracking()
            .Where(l => l.CommunityId == communityId && l.QuestionnaireId == questionnaireId)
            .ToListAsync(ct);
        var effective = QuestionnaireText.EffectiveText(found.Questionnaire, QuestionnaireText.LinkFor(links));
        return new CommunityQuestionnaireDto(version, Row(found.Questionnaire, found.Json, links), effective.Templates, found.Json);
    }

    public static CommunityQuestionnaireRowDto Row(Questionnaire q, string json, IReadOnlyList<CommunityQuestionnaireLink> links)
    {
        var link = QuestionnaireText.LinkFor(links);
        var effective = QuestionnaireText.EffectiveText(q, link);
        return new CommunityQuestionnaireRowDto(
            q.Id,
            q.Name,
            q.Usage,
            q.AlsoUsages,
            q.CurrentVersionNumber,
            LanguageOf(json),
            q.Settings.BodySites,
            q.Settings.TextMode,
            q.Settings.Templates,
            link?.TextMode,
            link?.Templates,
            effective.TextMode,
            links.Select(l => l.Usage).Distinct().Order().ToList());
    }

    // The form's own language (FHIR Questionnaire.language), shown in the list; null when it has none or the JSON cannot be read.
    private static string? LanguageOf(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("language", out var language)
                && language.ValueKind == JsonValueKind.String
                ? language.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
