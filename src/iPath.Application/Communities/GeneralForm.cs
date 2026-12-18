using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Questionnaires;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// W1, rules C1 to C5 of the W1 report (project archive). The community's General form (mockup 17) is one questionnaire of usage
// CaseDescription, kept in the community's settings JSON and inherited by its groups.
public sealed record GeneralFormChoiceDto(Guid Id, string Name);

public sealed record CommunityGeneralFormDto(Guid? QuestionnaireId, string? Name, IReadOnlyList<GeneralFormChoiceDto> Choices);

internal static class GeneralForms
{
    public static async Task<CommunityGeneralFormDto> ForAdminAsync(IAppDbContext db, Community community, CancellationToken ct)
    {
        var choices = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Active && q.Usage == QuestionnaireUsage.CaseDescription)
            .OrderBy(q => q.Name)
            .Select(q => new GeneralFormChoiceDto(q.Id, q.Name))
            .ToListAsync(ct);
        var linked = community.GeneralFormQuestionnaireId is { } id
            ? await db.Questionnaires.AsNoTracking().Where(q => q.Id == id).Select(q => q.Name).SingleOrDefaultAsync(ct)
            : null;
        return new CommunityGeneralFormDto(community.GeneralFormQuestionnaireId, linked, choices);
    }
}

// C1: system admins and admins of that community (Permission.EditCommunity), 403 before the target is looked up.
public sealed record GetCommunityGeneralForm(Guid CommunityId) : IQuery<Result<CommunityGeneralFormDto, Error>>;

public static class GetCommunityGeneralFormHandler
{
    public static async Task<Result<CommunityGeneralFormDto, Error>> Handle(
        GetCommunityGeneralForm query,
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
        return community is null ? CommunityErrors.NotFound(query.CommunityId) : await GeneralForms.ForAdminAsync(db, community, ct);
    }
}

// C2: null clears the link; anything else must be an active CaseDescription questionnaire.
public sealed record SetCommunityGeneralForm(Guid CommunityId, Guid? QuestionnaireId);

public static class SetCommunityGeneralFormHandler
{
    public static async Task<Result<CommunityGeneralFormDto, Error>> Handle(
        SetCommunityGeneralForm command,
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

        if (command.QuestionnaireId is { } id
            && !await db.Questionnaires.AnyAsync(q => q.Id == id && q.Active && q.Usage == QuestionnaireUsage.CaseDescription, ct))
        {
            return CommunityErrors.GeneralFormInvalid;
        }

        community.SetGeneralForm(command.QuestionnaireId, clock.UtcNow);
        return await GeneralForms.ForAdminAsync(db, community, ct);
    }
}

// C4: the active version of the home community's form, for whoever sees the group; null (204) when there is none or its
// questionnaire is inactive. Questionnaire is the FHIR Questionnaire as text.
public sealed record GroupGeneralFormDto(
    Guid QuestionnaireId,
    string Name,
    Guid VersionId,
    int VersionNumber,
    QuestionnaireTextMode TextMode,
    IReadOnlyList<QuestionnaireTextTemplate> Templates,
    string Questionnaire);

public sealed record GetGroupGeneralForm(Guid GroupId) : IQuery<Result<GroupGeneralFormDto?, Error>>;

public static class GetGroupGeneralFormHandler
{
    public static async Task<Result<GroupGeneralFormDto?, Error>> Handle(
        GetGroupGeneralForm query,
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

        var formId = await db.Communities.AsNoTracking().Where(c => c.Id == group.CommunityId).Select(c => c.Settings.GeneralFormQuestionnaireId).SingleAsync(ct);
        if (formId is null)
        {
            return (GroupGeneralFormDto?)null;
        }

        var form = await db.Questionnaires.AsNoTracking()
            .Where(q => q.Id == formId && q.Active)
            .Join(db.QuestionnaireVersions.Where(v => v.Status == QuestionnaireVersionStatus.Active), q => q.Id, v => v.QuestionnaireId, (q, v) => new { Questionnaire = q, Version = v })
            .SingleOrDefaultAsync(ct);
        if (form is null)
        {
            return (GroupGeneralFormDto?)null;
        }

        // QCOMM1: the text mode and templates of the group's home community where it has its own.
        var text = (await CommunityTexts.OfCommunityAsync(db, group.CommunityId, [form.Questionnaire.Id], ct)).For(form.Questionnaire);
        return new GroupGeneralFormDto(
            form.Questionnaire.Id,
            form.Questionnaire.Name,
            form.Version.Id,
            form.Version.Number,
            text.TextMode,
            text.Templates,
            form.Version.Json);
    }
}
