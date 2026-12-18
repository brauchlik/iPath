using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// W1: the answers a sender gave in a case's form. Rules R1 to R9 of the W1 report (project archive). Questionnaire and Response are JSON
// text: the form of the version the answers were made on (a retired version stays readable) and the stored response, which is
// untrusted and shown only through LhcForm and responseToText. TextMode and Templates are the effective ones (QCOMM1: the home community's own, else global).
public sealed record CaseResponseDto(
    Guid QuestionnaireId,
    string QuestionnaireName,
    Guid VersionId,
    int VersionNumber,
    QuestionnaireVersionStatus VersionStatus,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    string Questionnaire,
    string Response,
    DateTimeOffset SavedOn);

// R1: exactly the callers who see the case (ContentAccess.VisibleCases), no wider; a case they do not see answers 404.
public sealed record GetCaseResponses(Guid CaseId) : IQuery<Result<IReadOnlyList<CaseResponseDto>, Error>>;

public static class GetCaseResponsesHandler
{
    public static async Task<Result<IReadOnlyList<CaseResponseDto>, Error>> Handle(
        GetCaseResponses query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await ContentAccess.ViewableCases(db, actor.Value).AnyAsync(c => c.Id == query.CaseId, ct))
        {
            return CaseErrors.NotFound;
        }

        return await CaseResponseReader.ReadAsync(db, query.CaseId, ct);
    }
}

// The rows of GetCaseResponses without the access check: the caller has decided that the reader may see the case (the case page's route above, and the new-case mail,
// which uses the same rows so that a mail reads what the page reads).
internal static class CaseResponseReader
{
    public static async Task<List<CaseResponseDto>> ReadAsync(IAppDbContext db, Guid caseId, CancellationToken ct)
    {
        var rows = await db.QuestionnaireResponses.AsNoTracking()
            .Where(r => r.CaseId == caseId)
            .Join(db.QuestionnaireVersions, r => r.VersionId, v => v.Id, (r, v) => new { Response = r, Version = v })
            .Join(db.Questionnaires, x => x.Response.QuestionnaireId, q => q.Id, (x, q) => new { x.Response, x.Version, Questionnaire = q })
            .OrderBy(x => x.Questionnaire.Name)
            .ThenBy(x => x.Response.Id)
            .ToListAsync(ct);

        // QCOMM1: the text mode and templates that apply in the case's group's home community.
        var groupId = await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.GroupId).SingleOrDefaultAsync(ct);
        var texts = await CommunityTexts.OfGroupAsync(db, groupId, rows.Select(x => x.Questionnaire.Id).Distinct().ToList(), ct);
        return rows.Select(x =>
        {
            var text = texts.For(x.Questionnaire);
            return new CaseResponseDto(
                x.Questionnaire.Id,
                x.Questionnaire.Name,
                x.Version.Id,
                x.Version.Number,
                x.Version.Status,
                text.TextMode,
                text.Templates,
                x.Version.Json,
                x.Response.Json,
                x.Response.ModifiedOn);
        }).ToList();
    }
}

// R2 to R7. Version: the case's version the caller saw. VersionId null: the questionnaire's active version. Response: the
// QuestionnaireResponse JSON as text.
public sealed record SaveCaseResponse(Guid CaseId, Guid QuestionnaireId, int? Version, Guid? VersionId, string? Response);

public static class SaveCaseResponseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        SaveCaseResponse command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (found.State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        if (command.Version != found.Version)
        {
            return CaseErrors.VersionConflict;
        }

        var json = QuestionnaireResponse.Validate(command.Response);
        if (json.IsFailure)
        {
            return json.Error;
        }

        var questionnaire = await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == command.QuestionnaireId, ct);
        var existing = await db.QuestionnaireResponses.SingleOrDefaultAsync(r => r.CaseId == found.Id && r.QuestionnaireId == command.QuestionnaireId, ct);
        var offered = questionnaire is null ? null : await OfferedVersionAsync(db, found, questionnaire, ct);
        if (questionnaire is null || (existing is null && offered is null))
        {
            return CaseErrors.ResponseNotTheCaseForm;
        }

        var active = offered ?? await db.QuestionnaireVersions.AsNoTracking()
            .SingleAsync(v => v.QuestionnaireId == questionnaire.Id && v.Status == QuestionnaireVersionStatus.Active, ct);
        var versionId = command.VersionId ?? active.Id;
        var version = versionId == active.Id ? active : await ExistingVersionAsync(db, existing, versionId, ct);
        if (version is null)
        {
            return CaseErrors.ResponseVersionNotAllowed;
        }

        if (existing is null)
        {
            db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(clock.UtcNow), found.Id, questionnaire.Id, version.Id, json.Value));
        }
        else
        {
            existing.Replace(version.Id, json.Value);
        }

        found.RecordResponseSaved(questionnaire.Id, version.Number, clock.UtcNow);
        return CaseEntry.Version(found);
    }

    // A retired version only when the case's response is already on it.
    private static Task<QuestionnaireVersion?> ExistingVersionAsync(IAppDbContext db, QuestionnaireResponse? existing, Guid versionId, CancellationToken ct) =>
        existing is not null && existing.VersionId == versionId
            ? db.QuestionnaireVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId, ct)
            : Task.FromResult<QuestionnaireVersion?>(null);

    // R4' (WIZ3: one wizard for all groups): a form matched for the case's body site among the group's links (FormMatching; the version is the
    // active one); also the General form of the case's home community (its active version, W1: no longer offered by the
    // wizard, still accepted); in both, only while the questionnaire is active. Null: the questionnaire may not be attached.
    private static async Task<QuestionnaireVersion?> OfferedVersionAsync(IAppDbContext db, Case @case, Questionnaire questionnaire, CancellationToken ct)
    {
        if (!questionnaire.Active)
        {
            return null;
        }

        var match = await FormMatching.ForSiteAsync(db, @case.GroupId, @case.BodySiteCode, QuestionnaireUsage.CaseDescription, ct);
        var form = match.Forms.SingleOrDefault(f => f.Questionnaire.Id == questionnaire.Id);
        if (form is not null)
        {
            return await FormMatching.OfferedVersionAsync(db, form, ct);
        }

        var linked = await db.Groups.AsNoTracking()
            .Where(g => g.Id == @case.GroupId)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => c.Settings.GeneralFormQuestionnaireId)
            .SingleAsync(ct);
        return linked == questionnaire.Id
            ? await db.QuestionnaireVersions.AsNoTracking().SingleOrDefaultAsync(v => v.QuestionnaireId == questionnaire.Id && v.Status == QuestionnaireVersionStatus.Active, ct)
            : null;
    }
}

// W2 (R11): removes the case's response on one questionnaire, when the sender switched to another form or to "Free text only". The same
// access and guard order as SaveCaseResponse; no such response changes nothing and answers the case's version.
public sealed record RemoveCaseResponse(Guid CaseId, Guid QuestionnaireId, int? Version);

public static class RemoveCaseResponseHandler
{
    public static async Task<Result<CaseVersionDto, Error>> Handle(
        RemoveCaseResponse command,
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

        var found = await CaseEntry.FindAsync(db, actor.Value, command.CaseId, ct);
        if (found is null)
        {
            return CaseErrors.NotFound;
        }

        if (!(await ContentAccess.RightsAsync(db, actor.Value, found, ct)).IsEditor)
        {
            return AccessRules.Forbidden;
        }

        if (found.State == CaseState.Removed)
        {
            return CaseErrors.InvalidTransition;
        }

        if (command.Version != found.Version)
        {
            return CaseErrors.VersionConflict;
        }

        var existing = await db.QuestionnaireResponses.SingleOrDefaultAsync(r => r.CaseId == found.Id && r.QuestionnaireId == command.QuestionnaireId, ct);
        if (existing is not null)
        {
            db.QuestionnaireResponses.Remove(existing);
            found.RecordResponseRemoved(existing.QuestionnaireId, clock.UtcNow);
        }

        return CaseEntry.Version(found);
    }
}
