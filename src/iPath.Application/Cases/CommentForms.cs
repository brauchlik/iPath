using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// K1b, rule table P (form rows), E and F of the K1b report (project archive). The form of a comment is calculated: the active
// questionnaires whose usage matches the comment type and that name the case's body site (nearest ICD-O level wins, admin order,
// FormMatching). The answers are stored with the comment (CommentResponse) on the questionnaire's active version.
public sealed record CommentFormInput(Guid QuestionnaireId, Guid? VersionId, string? Response);

// What a comment carries: Response is the QuestionnaireResponse JSON as text (untrusted: shown only through LhcForm and responseToText).
// The questionnaire the version belongs to is in CaseDto.CommentForms, once per version.
public sealed record CommentFormDto(Guid QuestionnaireId, Guid VersionId, string Response);

public sealed record CommentFormVersionDto(
    Guid VersionId,
    Guid QuestionnaireId,
    string Name,
    int VersionNumber,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    string Questionnaire);

internal static class CommentForms
{
    // The row to add for a new comment, or why it is refused: a questionnaire the case's body site and the type's usage do not match
    // (or a Note, or a case without a body site) 409 NotTheCommentForm, a version other than the active one 409 VersionNotAllowed,
    // bad JSON 400 Response.Invalid.
    public static async Task<Result<(Guid QuestionnaireId, Guid VersionId, string Json), Error>> CheckNewAsync(
        IAppDbContext db,
        Case @case,
        CommentType type,
        CommentFormInput input,
        CancellationToken ct)
    {
        if (CommentTypeSettings.Usage(type) is not { } usage)
        {
            return CaseErrors.ResponseNotTheCommentForm;
        }

        var match = await FormMatching.ForSiteAsync(db, @case.GroupId, @case.BodySiteCode, usage, ct);
        var form = match.Forms.SingleOrDefault(f => f.Questionnaire.Id == input.QuestionnaireId);
        if (form is null)
        {
            return CaseErrors.ResponseNotTheCommentForm;
        }

        var offered = await FormMatching.OfferedVersionAsync(db, form, ct);
        if (offered is null || (input.VersionId is { } versionId && versionId != offered.Id))
        {
            return CaseErrors.ResponseVersionNotAllowed;
        }

        var json = QuestionnaireResponse.Validate(input.Response, CommentResponse.MaxBytes);
        return json.IsFailure ? json.Error : (input.QuestionnaireId, offered.Id, json.Value);
    }

    public static Task<Dictionary<Guid, CommentResponse>> OfAsync(IAppDbContext db, IReadOnlyCollection<Guid> commentIds, CancellationToken ct) =>
        db.CommentResponses.AsNoTracking().Where(r => commentIds.Contains(r.CommentId)).ToDictionaryAsync(r => r.CommentId, ct);

    public static CommentFormDto? Dto(CommentResponse? response) =>
        response is null ? null : new CommentFormDto(response.QuestionnaireId, response.VersionId, response.Json);

    // The forms (once per version) of the answers a reader is shown, with the text mode and templates of the case's group's home community (QCOMM1).
    public static async Task<IReadOnlyList<CommentFormVersionDto>> VersionsAsync(IAppDbContext db, Guid groupId, IEnumerable<CommentResponse> responses, CancellationToken ct)
    {
        var versionIds = responses.Select(r => r.VersionId).Distinct().ToList();
        if (versionIds.Count == 0)
        {
            return [];
        }

        var rows = await db.QuestionnaireVersions.AsNoTracking()
            .Where(v => versionIds.Contains(v.Id))
            .Join(db.Questionnaires, v => v.QuestionnaireId, q => q.Id, (v, q) => new { Version = v, Questionnaire = q })
            .ToListAsync(ct);
        var texts = await CommunityTexts.OfGroupAsync(db, groupId, rows.Select(x => x.Questionnaire.Id).Distinct().ToList(), ct);
        return rows
            .OrderBy(x => x.Questionnaire.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Version.Number)
            .Select(x =>
            {
                var text = texts.For(x.Questionnaire);
                return new CommentFormVersionDto(x.Version.Id, x.Questionnaire.Id, x.Questionnaire.Name, x.Version.Number, text.TextMode, text.Templates, x.Version.Json);
            })
            .ToList();
    }
}

// F: the forms a comment of this type offers on this case, for whoever sees the case (404 otherwise). A case without a body site, or
// without a matching form, offers none (free text). Note or an unknown type: 400 Comment.UnknownType.
public sealed record GetCaseCommentForms(Guid CaseId, string? Type) : IQuery<Result<GroupFormsDto, Error>>;

public static class GetCaseCommentFormsHandler
{
    public static async Task<Result<GroupFormsDto, Error>> Handle(
        GetCaseCommentForms query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var @case = await ContentAccess.VisibleCases(db, actor.Value).AsNoTracking().SingleOrDefaultAsync(c => c.Id == query.CaseId, ct);
        if (@case is null)
        {
            return CaseErrors.NotFound;
        }

        var type = CommentTypeSettings.Parse(query.Type);
        if (type.IsFailure)
        {
            return type.Error;
        }

        if (CommentTypeSettings.Usage(type.Value) is not { } usage)
        {
            return CaseErrors.CommentUnknownType;
        }

        var match = await FormMatching.ForSiteAsync(db, @case.GroupId, @case.BodySiteCode, usage, ct);
        var forms = await FormMatching.OffersAsync(db, @case.GroupId, match, ct);
        return new GroupFormsDto(@case.BodySiteCode, forms.Count > 0 ? match.Level : null, forms);
    }
}
