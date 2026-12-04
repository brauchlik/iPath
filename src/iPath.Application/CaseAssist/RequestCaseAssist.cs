using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.CaseAssist;

public static class AssistErrors
{
    public static readonly Error Off = Error.Conflict("Assist.Off", "Case assist is not switched on for this group, or no usable model is configured.");

    public static readonly Error TooManyAtOnce = Error.TooManyRequests("Assist.TooManyAtOnce", "Too many case assist calls at once.");

    public static readonly Error Unavailable = Error.Unavailable("Assist.Unavailable", "No suggestions are available right now.");

    public static readonly Error LeakCheck = Error.Unprocessable("Assist.LeakCheck", "The text seems to contain a name, e-mail address, phone number or birth date, so it was not sent to an AI.");

    public static readonly Error TooManyImages = Error.Validation("Assist.TooManyImages", "imageIds", "Too many images for one request.");

    public static readonly Error ImageNotOfCase = Error.Validation("Assist.ImageNotOfCase", "imageIds", "An image is not a picture or slide of this case.");

    public static readonly Error FormNotOffered = Error.Validation("Assist.FormNotOffered", "questionnaireId", "That questionnaire is not offered for the case's body site.");
}

public sealed record AssistSiteDto(string Code);

public sealed record AssistFormDto(Guid QuestionnaireId, Guid VersionId);

// Source: "local" (the provider is inside the organisation's network) or "cloud". Each of BodySite, Form and Response may be null; Response
// holds only the filled items (a FHIR QuestionnaireResponse of the form named in Form). Nothing of it is stored.
public sealed record AssistDto(string Source, AssistSiteDto? BodySite, AssistFormDto? Form, JsonObject? Response, int ImagesUsed);

// The sender's own draft only; every other case answers 404 Case.NotFound. ImageIds: pictures or slides of this case (at most Ai:MaxImages).
// QuestionnaireId: skip the classify step and fill that form (it must be offered for the saved body site). Lang: the language of the body site titles.
public sealed record RequestCaseAssist(Guid CaseId, IReadOnlyList<Guid>? ImageIds, Guid? QuestionnaireId, string? Lang) : IQuery<Result<AssistDto, Error>>;

public static class RequestCaseAssistHandler
{
    public static async Task<Result<AssistDto, Error>> Handle(
        RequestCaseAssist request,
        IAuthorizer authorizer,
        IAppDbContext db,
        ICaseAssistModels models,
        IValueSetCatalog catalog,
        IAssistImages images,
        ICaseAssistAudit audit,
        AssistLimits limits,
        IOperationClock clock,
        TimeProvider time,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = await CaseEntry.FindAsync(db, actor.Value, request.CaseId, ct);
        if (found is null || found.State != CaseState.Draft || found.OwnerId != actor.Value.UserId)
        {
            return CaseErrors.NotFound;
        }

        var group = await db.Groups.AsNoTracking().SingleAsync(g => g.Id == found.GroupId, ct);
        var system = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var (state, providerName) = CaseAssistPolicy.Resolve(system, group, models);
        if (state != AssistState.On)
        {
            if (state == AssistState.ExternalNotAllowed)
            {
                await audit.WriteAsync(actor.Value.UserId, found.Id, Refusal(group.Id, providerName!, models, "ExternalNotAllowed", null));
            }

            return AssistErrors.Off;
        }

        var model = models.Find(providerName!);
        if (model is null)
        {
            return AssistErrors.Off;
        }

        if ((request.ImageIds?.Count ?? 0) > limits.MaxImages)
        {
            return AssistErrors.TooManyImages;
        }

        var sources = new List<AssistImageSource>();
        foreach (var id in request.ImageIds?.Distinct() ?? [])
        {
            var stored = await db.CaseImages.AsNoTracking()
                .Where(i => i.Id == id && i.CaseId == found.Id)
                .Join(db.CaseDocuments, i => i.Id, d => d.Id, (i, d) => new AssistImageSource(i.Id, d.Kind, i.StorageProfileId, i.BlobKey, i.ContentType))
                .SingleOrDefaultAsync(ct);
            if (stored is null || stored.Kind is not (CaseDocumentKind.Image or CaseDocumentKind.Wsi))
            {
                return AssistErrors.ImageNotOfCase;
            }

            sources.Add(stored);
        }

        if ((await AssistUsage.TodayAsync(db, limits, clock.UtcNow, ct)).CapReached)
        {
            return AssistErrors.Unavailable;
        }

        var assistCase = new AssistCase(
            Cut(found.Title, Case.TitleMaxLength),
            Cut(found.Subtitle, Case.SubtitleMaxLength),
            Cut(found.CaseType, Case.CaseTypeMaxLength),
            Cut(found.Description, limits.MaxTextChars));
        if (assistCase.IsEmpty)
        {
            return new AssistDto(Source(model), null, null, null, 0);
        }

        var leaks = LeakCheck.Scan(assistCase);
        if (leaks.Count > 0)
        {
            await audit.WriteAsync(actor.Value.UserId, found.Id, Refusal(group.Id, model.Provider, models, "LeakCheck", leaks));
            return AssistErrors.LeakCheck;
        }

        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        var formSource = new AssistFormSource(db, group);
        if (request.QuestionnaireId is { } only && (await formSource.ForSiteAsync(found.BodySiteCode, ct)).All(f => f.QuestionnaireId != only))
        {
            return AssistErrors.FormNotOffered;
        }

        var jpegs = new List<ReadOnlyMemory<byte>>();
        if (model.AcceptsImages)
        {
            foreach (var source in sources)
            {
                if (await images.PrepareAsync(source, limits.ImageEdge, ct) is { } jpeg)
                {
                    jpegs.Add(jpeg);
                }
            }
        }

        var topography = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        var input = new AssistInput(
            assistCase,
            Sites(catalog, topography, request.Lang, limits.MaxSiteCandidates),
            await AssistFormSource.AllAsync(db, group, ct),
            formSource,
            found.BodySiteCode,
            jpegs,
            request.QuestionnaireId);

        // A provider's own TimeoutSeconds replaces Ai:TimeoutSeconds for the whole request.
        limits = limits with { Timeout = model.Timeout ?? limits.Timeout };
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(limits.Timeout + TimeSpan.FromSeconds(5));
        AssistResult result;
        try
        {
            result = await CaseAssistCore.SuggestAsync(input, model, limits, time, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await audit.WriteAsync(actor.Value.UserId, found.Id, Refusal(group.Id, model.Provider, models, nameof(ModelOutcome.Timeout), null));
            return AssistErrors.Unavailable;
        }

        foreach (var call in result.Calls)
        {
            await audit.WriteAsync(actor.Value.UserId, found.Id, new AssistAuditEntry(
                group.Id,
                call.Step == AssistStep.Classify ? "classify" : "fill",
                call.Provider,
                call.Model,
                call.ModelVersion,
                AssistPromptTexts.Version,
                model.External,
                call.InputTokens,
                call.OutputTokens,
                call.Images,
                (long)call.Elapsed.TotalMilliseconds,
                call.Outcome.ToString(),
                call.KeptAnswers,
                call.KeptSite,
                call.KeptForm,
                call.Dropped,
                null));
        }

        if (result.Calls.Count > 0 && result.Calls.All(c => c.Outcome != ModelOutcome.Ok))
        {
            return AssistErrors.Unavailable;
        }

        return new AssistDto(
            Source(model),
            result.BodySite is { } code ? new AssistSiteDto(code) : null,
            result.Form is { } form ? new AssistFormDto(form.QuestionnaireId, form.VersionId) : null,
            result.Response,
            jpegs.Count);
    }

    private static string Source(ICaseAssistModel model) => model.External ? "cloud" : "local";

    private static string Cut(string? text, int max)
    {
        var value = text ?? string.Empty;
        return value.Length > max ? value[..max] : value;
    }

    private static AssistAuditEntry Refusal(Guid groupId, string provider, ICaseAssistModels models, string outcome, IReadOnlyDictionary<string, int>? leaks) =>
        new(groupId, null, provider, null, null, AssistPromptTexts.Version, models.Usable.FirstOrDefault(p => p.Name == provider)?.External ?? false, 0, 0, 0, 0, outcome, 0, false, false, 0, leaks);

    // The candidate body sites: every pickable code of the effective set (three-character group codes included), titles in the language asked
    // for. Above the limit only the group codes are offered. Empty when the set is not loaded (then there is no body site suggestion).
    private static IReadOnlyList<SiteCandidate> Sites(IValueSetCatalog catalog, string setId, string? lang, int max)
    {
        var language = string.IsNullOrWhiteSpace(lang) ? "en" : lang.Trim().ToLowerInvariant();
        var codes = catalog.Codes(setId, language)?
            .Where(c => c.Pickable && Topography.Parse(c.Code) == c.Code)
            .Select(c => new SiteCandidate(c.Code, c.Title))
            .ToList() ?? [];
        return codes.Count > max ? codes.Where(c => c.Code.Length == 3).ToList() : codes;
    }
}
