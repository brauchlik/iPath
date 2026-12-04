using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Questionnaires;

// New questionnaire from an uploaded file. FhirId and Name override the file's id and title (the admin may edit them before
// this first save; the stored JSON then takes the id, so a file whose own id breaks the id rule is fine with a valid override); Usage
// defaults to CaseDescription. The questionnaire starts active. An id that exists answers 409 Questionnaire.FhirIdTaken.
public sealed record CreateQuestionnaire(ReadUpload File, string? FhirId, string? Name, string? Usage);

public static class CreateQuestionnaireHandler
{
    public static async Task<Result<QuestionnaireCreatedDto, Error>> Handle(
        CreateQuestionnaire command,
        IAuthorizer authorizer,
        IAppDbContext db,
        QuestionnaireLimits limits,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var upload = await command.File(ct);
        if (upload.Refusal is not null)
        {
            return upload.Refusal;
        }

        var file = await QuestionnaireUpload.ReadAsync(upload.Body!, limits.MaxBytes, ct);
        if (file.IsFailure)
        {
            return file.Error;
        }

        var usage = QuestionnaireUsage.CaseDescription;
        if (!string.IsNullOrWhiteSpace(command.Usage))
        {
            var parsed = Questionnaire.ParseUsage(command.Usage);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            usage = parsed.Value;
        }

        var created = Questionnaire.Create(
            Guid.CreateVersion7(clock.UtcNow),
            Guid.CreateVersion7(clock.UtcNow),
            file.Value,
            command.FhirId,
            command.Name,
            usage,
            upload.FileName,
            clock.UtcNow);
        if (created.IsFailure)
        {
            return created.Error;
        }

        var fhirId = created.Value.Questionnaire.FhirId;
        if (await db.Questionnaires.AnyAsync(q => q.FhirId == fhirId, ct))
        {
            return QuestionnaireErrors.FhirIdTaken;
        }

        db.Questionnaires.Add(created.Value.Questionnaire);
        db.QuestionnaireVersions.Add(created.Value.Version);
        return new QuestionnaireCreatedDto(created.Value.Questionnaire.Id, fhirId, created.Value.Questionnaire.Name, created.Value.Version.ItemCount);
    }
}

// A new version of a known questionnaire; the active one is retired. A file with another FHIR id answers
// 409 Questionnaire.FhirIdMismatch (fileId, fhirId) unless ImportAnyway, which stores the file with the questionnaire's id.
public sealed record AddQuestionnaireVersion(Guid QuestionnaireId, ReadUpload File, bool ImportAnyway);

public static class AddQuestionnaireVersionHandler
{
    public static async Task<Result<QuestionnaireVersionAddedDto, Error>> Handle(
        AddQuestionnaireVersion command,
        IAuthorizer authorizer,
        IAppDbContext db,
        QuestionnaireLimits limits,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var questionnaire = await db.Questionnaires.SingleOrDefaultAsync(q => q.Id == command.QuestionnaireId, ct);
        if (questionnaire is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        var upload = await command.File(ct);
        if (upload.Refusal is not null)
        {
            return upload.Refusal;
        }

        var file = await QuestionnaireUpload.ReadAsync(upload.Body!, limits.MaxBytes, ct);
        if (file.IsFailure)
        {
            return file.Error;
        }

        var current = await db.QuestionnaireVersions.SingleOrDefaultAsync(
            v => v.QuestionnaireId == questionnaire.Id && v.Status == QuestionnaireVersionStatus.Active,
            ct);
        // A parallel upload may have committed a new version between the reads above; the loser of the race answers 409.
        if (current is null || current.Number != questionnaire.CurrentVersionNumber)
        {
            return QuestionnaireErrors.RevisionConflict;
        }

        var added = questionnaire.AddVersion(Guid.CreateVersion7(clock.UtcNow), current, file.Value, command.ImportAnyway, upload.FileName, clock.UtcNow);
        if (added.IsFailure)
        {
            return added.Error;
        }

        db.QuestionnaireVersions.Add(added.Value);
        return new QuestionnaireVersionAddedDto(added.Value.Number, added.Value.ItemCount, file.Value.UploadedId != questionnaire.FhirId);
    }
}

// Revision: the questionnaire's revision the settings were loaded at; another one answers 409 Questionnaire.RevisionConflict.
// Never creates a version, and the FHIR id is not part of it. SortOrder (W2): the order in the Forms wizard, 0 to 9999; null keeps it.
// AlsoUsages (CTPL1): the additional usages (Annotation, FollowUp, FinalAssessment); null keeps them. A usage the form stops serving
// (its old main usage, or an additional one taken away) is refused while links of it exist: 409 Questionnaire.UsageLinked for a changed main usage,
// 409 Questionnaire.UsageInUse (with the number of links) for an additional one.
public sealed record SaveQuestionnaireSettings(
    Guid QuestionnaireId,
    int? Revision,
    string? Name,
    string? Usage,
    IReadOnlyList<string>? BodySites,
    string? TextMode,
    IReadOnlyList<QuestionnaireTemplateInput>? Templates,
    int? SortOrder = null,
    IReadOnlyList<string>? AlsoUsages = null);

public static class SaveQuestionnaireSettingsHandler
{
    public static async Task<Result<QuestionnaireSettingsDto, Error>> Handle(
        SaveQuestionnaireSettings command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var questionnaire = await db.Questionnaires.SingleOrDefaultAsync(q => q.Id == command.QuestionnaireId, ct);
        if (questionnaire is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        var usage = Questionnaire.ParseUsage(command.Usage);
        if (usage.IsFailure)
        {
            return usage.Error;
        }

        var textMode = Questionnaire.ParseTextMode(command.TextMode);
        if (textMode.IsFailure)
        {
            return textMode.Error;
        }

        List<QuestionnaireUsage>? also = null;
        if (command.AlsoUsages is not null)
        {
            also = [];
            foreach (var text in command.AlsoUsages)
            {
                var parsed = Questionnaire.ParseUsage(text);
                if (parsed.IsFailure)
                {
                    return QuestionnaireErrors.AlsoUsageInvalid;
                }

                also.Add(parsed.Value);
            }
        }

        foreach (var lost in questionnaire.UsagesLostBy(usage.Value, also))
        {
            var links = await db.CommunityQuestionnaireLinks.CountAsync(l => l.QuestionnaireId == questionnaire.Id && l.Usage == lost, ct)
                + await db.GroupQuestionnaireLinks.CountAsync(l => l.QuestionnaireId == questionnaire.Id && l.Usage == lost, ct);
            if (links > 0)
            {
                return lost == questionnaire.Usage ? QuestionnaireErrors.UsageLinked : QuestionnaireErrors.UsageInUse(lost, links);
            }
        }

        var saved = questionnaire.ChangeSettings(command.Revision, command.Name, usage.Value, command.BodySites, textMode.Value, command.Templates, clock.UtcNow, command.SortOrder, also);
        return saved.IsFailure ? saved.Error : QuestionnaireSettingsDto.Of(questionnaire);
    }
}

// Whether the questionnaire is offered. Setting what it already is changes nothing.
public sealed record SetQuestionnaireActive(Guid QuestionnaireId, bool? Active);

public static class SetQuestionnaireActiveHandler
{
    public static async Task<Result<QuestionnaireSettingsDto, Error>> Handle(
        SetQuestionnaireActive command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageQuestionnaires, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var questionnaire = await db.Questionnaires.SingleOrDefaultAsync(q => q.Id == command.QuestionnaireId, ct);
        if (questionnaire is null)
        {
            return QuestionnaireErrors.NotFound;
        }

        if (command.Active is not { } active)
        {
            return Error.Validation("Questionnaire.ActiveRequired", "active", "Say whether the questionnaire is active.");
        }

        questionnaire.SetActive(active, clock.UtcNow);
        return QuestionnaireSettingsDto.Of(questionnaire);
    }
}

// The upload is read only after the caller is known to be allowed, and never past the cap.
internal static class QuestionnaireUpload
{
    public static async Task<Result<FhirQuestionnaireFile, Error>> ReadAsync(Stream content, long maxBytes, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return QuestionnaireErrors.TooLarge(maxBytes);
            }

            buffer.Write(chunk, 0, read);
        }

        return FhirQuestionnaireFile.Parse(buffer.ToArray(), maxBytes);
    }
}
