using iPath.Api.Groups;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Communities;
using iPath.Application.TaskAssignments;
using iPath.Application.Questionnaires;
using iPath.Domain.Common;
using iPath.Domain.Questionnaires;
using Microsoft.AspNetCore.Identity;
using Wolverine;

namespace iPath.Api.Communities;

// Every field must be present (a missing one is a 400, never a silent clear); null clears the description or the portal
// text, and keeps the slug.
public sealed record GeneralFormRequest(Guid? QuestionnaireId);

// QL1: the whole new list of one usage, in offer order, and the settings version the editor loaded.
public sealed record QuestionnaireLinksRequest(int? Version, string? Usage, IReadOnlyList<QuestionnaireLinkInput>? Links);

// QCOMM1: the community's own text mode and templates of one linked questionnaire (blank mode, empty templates: the global setting).
public sealed record CommunityQuestionnaireTextRequest(int? Version, string? TextMode, IReadOnlyList<QuestionnaireTemplateInput>? Templates);

public sealed record EditCommunityRequest
{
    public int? Version { get; init; }

    public required string? Name { get; init; }

    public required string? Description { get; init; }

    public required string? Slug { get; init; }

    public required string? PortalText { get; init; }

    public required bool AcceptsRegistrations { get; init; }

    public required int? CommentGraceMinutes { get; init; }

    public required string? StorageProfile { get; init; }

    // K1c: type name to inherit, on or off (a type left out is not touched); the chosen value set ids (null = untouched, "" = the default).
    public IReadOnlyDictionary<string, string?>? MorphologyField { get; init; }

    public string? MorphologyValueSet { get; init; }

    public string? TopographyValueSet { get; init; }

    // WSI1: Slide Scan upload on or off (null = untouched). Community admins and system admins.
    public bool? SlideScanUpload { get; init; }

    // REG1: the contact that gets the "new application" notice instead of the community admins (null = untouched, "" = none: the admins).
    public string? ApplicationAlertAddress { get; init; }

    // NOTIF2: the new-case mail's subject names body site and case type (default on); null = untouched. Community admins and system admins.
    public bool? CaseDetailsInMailSubject { get; init; }

    // NOTIF4: the new-case mail's subject names the case title (default on, MailContentDefaults); null = untouched. Community admins and system admins.
    public bool? CaseTitleInMailSubject { get; init; }

    // NOTIF4: the new-case mail may carry the case description (default on, MailContentDefaults); null = untouched. Community admins and system admins.
    public bool? CaseContentInMails { get; init; }

    // CFIELD1: the wizard and case edit offer a case type / a subtitle (default on); null = untouched. A group may override each. Community admins and system admins.
    public bool? ShowCaseType { get; init; }

    public bool? ShowSubtitle { get; init; }

    // SUMTPL1: community overrides; empty clears, null untouched.
    public string? SummaryTemplate { get; init; }

    public string? TitleTemplate { get; init; }
}

// TOKEN1: only the two value sets; the community version of the read. null = unchanged, "" = back to the default.
public sealed record CommunityValueSetsRequest(int? Version, string? Morphology, string? Topography);

public sealed record AddMemberRequest(Guid? UserId, string? Email);

public sealed record MemberRoleRequest(string? Role);

public sealed record TermsRequest(string? Text);

public sealed record ApplyRequest(string? Message, int? GeneralTermsVersion, int? CommunityTermsVersion);

// Endpoints only require a login (the fallback policy) or, for the entry page, the registration page and the current
// terms, nothing; who may do what is decided in
// each handler by the authorizer. Changes to one community's members take turns (the account gate), so two adds of the
// same user meet the handler's check, not the unique index; one series of terms takes turns in the same way.
public static class CommunityEndpoints
{
    public static IEndpointRouteBuilder MapCommunityEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/communities").WithTags("Communities");

        group.MapPost("/", async (CreateCommunity command, IMessageBus bus, CancellationToken ct) =>
            {
                var result = await bus.InvokeAsync<Result<CommunityDto, Error>>(command, ct);
                return result.ToHttpResult(dto => TypedResults.Created($"/api/communities/{dto.Id}", dto));
            })
            .WithName("CreateCommunity")
            .Produces<CommunityDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<AdminCommunityItem>, Error>>(new ListAdminCommunities(), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<AdminCommunityItem>>();

        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
            {
                var result = await bus.InvokeAsync<Result<CommunityDto, Error>>(new GetCommunity(id), ct);
                return result.ToHttpResult(TypedResults.Ok);
            })
            .WithName("GetCommunity")
            .Produces<CommunityDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", async (Guid id, EditCommunityRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var command = new EditCommunity(id, request.Version, request.Name, request.Description, request.Slug, request.PortalText, request.AcceptsRegistrations, request.CommentGraceMinutes, request.StorageProfile, request.MorphologyField, request.MorphologyValueSet, request.TopographyValueSet, request.SlideScanUpload, request.ApplicationAlertAddress, request.CaseDetailsInMailSubject, request.CaseTitleInMailSubject, request.CaseContentInMails, request.ShowCaseType, request.ShowSubtitle, request.SummaryTemplate, request.TitleTemplate);
                var result = await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<CommunityDto, Error>>(command, ct), ct);
                return result.ToHttpResult(TypedResults.Ok);
            })
            .Produces<CommunityDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/general-form", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommunityGeneralFormDto, Error>>(new GetCommunityGeneralForm(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesRead)
            .Produces<CommunityGeneralFormDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/general-form", async (Guid id, GeneralFormRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<CommunityGeneralFormDto, Error>>(new SetCommunityGeneralForm(id, request.QuestionnaireId), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesWrite)
            .Produces<CommunityGeneralFormDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/questionnaire-links", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireLinksDto, Error>>(new GetCommunityQuestionnaireLinks(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesRead)
            .Produces<QuestionnaireLinksDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/questionnaire-links", async (Guid id, QuestionnaireLinksRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<QuestionnaireLinksDto, Error>>(new SetCommunityQuestionnaireLinks(id, request.Version, request.Usage, request.Links), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesWrite)
            .Produces<QuestionnaireLinksDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // QCOMM1: every active questionnaire for the community's admins (read only), the preview of one, and the community's own text of a linked one.
        group.MapGet("/{id:guid}/questionnaires", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommunityQuestionnairesDto, Error>>(new ListCommunityQuestionnaires(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesRead)
            .Produces<CommunityQuestionnairesDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/questionnaires/{questionnaireId:guid}", async (Guid id, Guid questionnaireId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommunityQuestionnaireDto, Error>>(new GetCommunityQuestionnaire(id, questionnaireId), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesRead)
            .Produces<CommunityQuestionnaireDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/questionnaire-links/{questionnaireId:guid}/text", async (Guid id, Guid questionnaireId, CommunityQuestionnaireTextRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<CommunityQuestionnaireDto, Error>>(new SetCommunityQuestionnaireText(id, questionnaireId, request.Version, request.TextMode, request.Templates), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityQuestionnairesWrite)
            .Produces<CommunityQuestionnaireDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // TOKEN1: the value sets alone, so a token that may set them cannot reach the rest of the community's settings (PUT /{id}).
        group.MapGet("/{id:guid}/value-sets", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CommunityValueSetsDto, Error>>(new GetCommunityValueSets(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityValueSetsRead)
            .Produces<CommunityValueSetsDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/value-sets", async (Guid id, CommunityValueSetsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<CommunityValueSetsDto, Error>>(new SetCommunityValueSets(id, request.Version, request.Morphology, request.Topography), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CommunityValueSetsWrite)
            .Produces<CommunityValueSetsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // K1a: whether a case-level comment type is on in the community; null returns it to the default.
        group.MapPut("/{id:guid}/comment-types/{type}", async (Guid id, string type, CommentTypeActiveRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<IReadOnlyList<CommunityCommentTypeDto>, Error>>(new SetCommunityCommentType(id, type, request.Active), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<CommunityCommentTypeDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // TASK1a: the strategy, timeout hours and maximum attempts of the community's groups unless a group sets its own; null returns a value to the default.
        group.MapPut("/{id:guid}/task-settings", async (Guid id, TaskSettingsInput request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<TaskSettingsDto, Error>>(new SetCommunityTaskSettings(id, request.Strategy, request.TimeoutHours, request.MaxAttempts), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<TaskSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/members", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<MemberDto>, Error>>(new ListMembers(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<MemberDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/members", async (Guid id, AddMemberRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var command = new AddMember(id, request.UserId, request.Email);
                var result = await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<AddMemberOutcome, Error>>(command, ct), ct);
                return result.ToHttpResult(outcome => outcome.Member is { } member
                    ? TypedResults.Created($"/api/communities/{id}/members/{member.UserId}", member)
                    : ResultHttpMapping.ToProblem(outcome.Refusal!));
            })
            .RequireRateLimiting(RateLimits.MemberLookup)
            .Produces<MemberDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}/members/{userId:guid}", async (Guid id, Guid userId, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<Unit, Error>>(new RemoveMember(id, userId), ct), ct))
                    .ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/members/{userId:guid}/role", async (
                Guid id,
                Guid userId,
                MemberRoleRequest request,
                IMessageBus bus,
                AccountGate gate,
                CancellationToken ct) =>
            {
                var command = new SetMemberRole(id, userId, request.Role);
                var result = await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<MemberDto, Error>>(command, ct), ct);
                return result.ToHttpResult(TypedResults.Ok);
            })
            .Produces<MemberDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Applying and granting take the community's turn, like member changes: a repeated or parallel application meets
        // the handler's check, and two grants of one application make one membership. Applying takes the applicant's
        // turn first (the one accepting the terms takes), so two applications of one account to different communities
        // meet the handler's acceptance check, not the unique index.
        group.MapPost("/{id:guid}/applications", async (
                Guid id,
                ApplyRequest request,
                HttpContext http,
                UserManager<User> users,
                IMessageBus bus,
                AccountGate gate,
                CancellationToken ct) =>
            {
                var command = new ApplyToCommunity(id, request.Message, request.GeneralTermsVersion, request.CommunityTermsVersion);
                var result = await gate.RunAsync(
                    [$"account:{users.GetUserId(http.User)}", CommunityKey(id)],
                    () => bus.InvokeAsync<Result<PendingApplicationDto, Error>>(command, ct),
                    ct);
                return result.ToHttpResult(TypedResults.Ok);
            })
            .RequireRateLimiting(RateLimits.Account)
            .Produces<PendingApplicationDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/applications", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<ApplicationDto>, Error>>(new ListApplications(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<ApplicationDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/applications/{applicationId:guid}/grant", async (
                Guid id,
                Guid applicationId,
                IMessageBus bus,
                AccountGate gate,
                CancellationToken ct) =>
            {
                var command = new GrantApplication(id, applicationId);
                var result = await gate.RunAsync(CommunityKey(id), () => bus.InvokeAsync<Result<ApplicationDto, Error>>(command, ct), ct);
                return result.ToHttpResult(TypedResults.Ok);
            })
            .Produces<ApplicationDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{id:guid}/terms", (Guid id, IMessageBus bus, CancellationToken ct) => GetTermsAsync(id, bus, ct))
            .Produces<IReadOnlyList<TermsVersionDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/terms", (Guid id, TermsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                PublishTermsAsync(id, request, bus, gate, ct))
            .Produces<TermsVersionDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var terms = routes.MapGroup("/terms").WithTags("Terms");
        terms.MapGet("/", (IMessageBus bus, CancellationToken ct) => GetTermsAsync(null, bus, ct))
            .Produces<IReadOnlyList<TermsVersionDto>>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        terms.MapGet("/current", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CurrentTermsDto, Error>>(new GetCurrentTerms(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowAnonymous()
            .AllowedBeforeTerms()
            .RequireRateLimiting(RateLimits.EntryPage)
            .Produces<CurrentTermsDto>();
        terms.MapPut("/", (TermsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                PublishTermsAsync(null, request, bus, gate, ct))
            .Produces<TermsVersionDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // What front-page registration shows: the default community, its terms and the general terms.
        routes.MapGet("/registration", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<RegistrationPageDto, Error>>(new GetRegistrationPage(), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Communities")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.EntryPage)
            .Produces<RegistrationPageDto>();

        // What a community's entry page shows before anyone signs in.
        routes.MapGet("/c/{slug}", async (string slug, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<EntryPageDto, Error>>(new GetEntryPage(slug), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Communities")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.EntryPage)
            .Produces<EntryPageDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    internal static string CommunityKey(Guid id) => $"community:{id}";

    private static async Task<IResult> GetTermsAsync(Guid? communityId, IMessageBus bus, CancellationToken ct) =>
        (await bus.InvokeAsync<Result<IReadOnlyList<TermsVersionDto>, Error>>(new GetTermsVersions(communityId), ct)).ToHttpResult(TypedResults.Ok);

    private static async Task<IResult> PublishTermsAsync(Guid? communityId, TermsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct)
    {
        var command = new PublishTerms(communityId, request.Text);
        var result = await gate.RunAsync(
            $"terms:{communityId?.ToString() ?? "general"}",
            () => bus.InvokeAsync<Result<TermsVersionDto, Error>>(command, ct),
            ct);
        return result.ToHttpResult(dto => TypedResults.Created(
            communityId is { } id ? $"/api/communities/{id}/terms" : "/api/terms",
            dto));
    }
}
