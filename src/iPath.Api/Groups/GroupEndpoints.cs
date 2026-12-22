using iPath.Api.Communities;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.ApiTokens;
using iPath.Application.Cases;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Application.Questionnaires;
using iPath.Application.TaskAssignments;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Groups;

public sealed record CreateGroupRequest(string? Name, string? MembershipMode);

public sealed record GroupNameRequest(string? Name);

public sealed record GroupDescriptionRequest(string? Description);

public sealed record GroupBlindOpinionsRequest(string? Mode);

public sealed record GroupCaseTemplateRequest(string? Text);

public sealed record GroupCaseTypesRequest(IReadOnlyList<string?>? CaseTypes);

public sealed record CommentTypeActiveRequest(bool? Active);

// X12: the one request of the group settings panel. A field that is left out is not touched; commentTypes maps a type to inherit, on or off.
public sealed record GroupSettingsRequest(
    int? Version,
    string? Name,
    string? Description,
    string? BlindOpinions,
    string? CaseTemplate,
    IReadOnlyList<string?>? CaseTypes,
    IReadOnlyDictionary<string, string?>? CommentTypes,
    IReadOnlyDictionary<string, string?>? MorphologyField = null,
    string? MorphologyValueSet = null,
    string? TopographyValueSet = null,
    TaskSettingsInput? Tasks = null,
    bool? CaseAssist = null,
    string? CaseAssistModel = null,
    string? SlideScan = null,
    string? ShowCaseType = null,
    string? ShowSubtitle = null);

// Endpoints only require a login; the handlers decide. Reads of groups answer 404 for a group the caller may not see;
// the management commands answer 403 for a caller without the right before the group is looked at (A5's rule). Changes
// to one group's member rows take turns on GroupKey (the gate; MembershipEndpoints), so two saves meet the stale check, not the index.
public static class GroupEndpoints
{
    public static IEndpointRouteBuilder MapGroupEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/communities/{id:guid}/groups", async (Guid id, CreateGroupRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
            {
                var command = new CreateGroup(id, request.Name, request.MembershipMode);
                var result = await gate.RunAsync(CommunityEndpoints.CommunityKey(id), () => bus.InvokeAsync<Result<GroupDto, Error>>(command, ct), ct);
                return result.ToHttpResult(dto => TypedResults.Created($"/api/groups/{dto.Id}", dto));
            })
            .WithTags("Groups")
            .Produces<GroupDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        routes.MapGet("/communities/{id:guid}/groups", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<AdminGroupItem>, Error>>(new ListCommunityGroups(id), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Groups")
            .Produces<IReadOnlyList<AdminGroupItem>>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        routes.MapGet("/admin/groups", async (
                int? page, int? pageSize, string? sort, bool? desc, string? search, Guid? community, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<AdminGroupRow>, Error>>(
                    new ListAdminGroups(new ListRequest(page ?? 1, pageSize ?? 25, sort, desc ?? false, search), community), ct)).ToHttpResult(TypedResults.Ok))
            .WithTags("Groups")
            .Produces<PagedResult<AdminGroupRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);

        var group = routes.MapGroup("/groups").WithTags("Groups");

        group.MapGet("/", async (IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<GroupListItemDto>, Error>>(new ListMyGroups(), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<IReadOnlyList<GroupListItemDto>>();

        group.MapGet("/{id:guid}/counts", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupCountsDto, Error>>(new GetGroupCounts(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<GroupCountsDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupDto, Error>>(new GetGroup(id), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<GroupDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/body-site-qualifiers", async (Guid id, string? site, string? lang, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<iPath.Application.ValueSets.BodySiteQualifierAxisDto>, Error>>(new GetBodySiteQualifiers(id, site, lang), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<IReadOnlyList<iPath.Application.ValueSets.BodySiteQualifierAxisDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/cases", async (
                Guid id,
                string? search,
                bool? mine,
                bool? unread,
                string? sort,
                int? page,
                int? pageSize,
                string? after,
                bool? drafts,
                bool? @new,
                bool? newComments,
                string? lang,
                IMessageBus bus,
                CancellationToken ct) =>
            {
                var query = new ListGroupCases(id, search, mine ?? false, unread ?? false, sort, page ?? 1, pageSize ?? 25, after, drafts ?? false, @new ?? false, newComments ?? false, lang);
                return (await bus.InvokeAsync<Result<CaseListPageDto, Error>>(query, ct)).ToHttpResult(TypedResults.Ok);
            })
            .AllowedForDevices()
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<CaseListPageDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/{id:guid}/cases/read", async (Guid id, ICurrentUser currentUser, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync($"visits:{currentUser.UserId}", () => bus.InvokeAsync<Result<MarkedReadDto, Error>>(new MarkGroupRead(id), ct), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedForDevices()
            .Produces<MarkedReadDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/cases/{caseId:guid}/neighbours", async (Guid id, Guid caseId, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<CaseNeighboursDto, Error>>(new GetCaseNeighbours(id, caseId), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<CaseNeighboursDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/settings", async (Guid id, GroupSettingsRequest r, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupSettingsDto, Error>>(
                    new UpdateGroupSettings(id, r.Version, r.Name, r.Description, r.BlindOpinions, r.CaseTemplate, r.CaseTypes, r.CommentTypes, r.MorphologyField, r.MorphologyValueSet, r.TopographyValueSet, r.Tasks, r.CaseAssist, r.CaseAssistModel, r.SlideScan, r.ShowCaseType, r.ShowSubtitle), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<GroupSettingsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}/name", async (Guid id, GroupNameRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupNameDto, Error>>(new SetGroupName(id, request.Name), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<GroupNameDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/{id:guid}/description", async (Guid id, GroupDescriptionRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupDescriptionDto, Error>>(new SetGroupDescription(id, request.Description), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<GroupDescriptionDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/blind-opinions", async (Guid id, GroupBlindOpinionsRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupBlindOpinionsDto, Error>>(new SetGroupBlindOpinions(id, request.Mode), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<GroupBlindOpinionsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/case-template", async (Guid id, GroupCaseTemplateRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupCaseTemplateDto, Error>>(new SetGroupCaseTemplate(id, request.Text), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<GroupCaseTemplateDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/case-types", async (Guid id, GroupCaseTypesRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupCaseTypesDto, Error>>(new SetGroupCaseTypes(id, request.CaseTypes), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<GroupCaseTypesDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/{id:guid}/questionnaire-links", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireLinksDto, Error>>(new GetGroupQuestionnaireLinks(id), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<QuestionnaireLinksDto>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}/questionnaire-links", async (Guid id, QuestionnaireLinksRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<QuestionnaireLinksDto, Error>>(new SetGroupQuestionnaireLinks(id, request.Version, request.Usage, request.Links), ct))
                    .ToHttpResult(TypedResults.Ok))
            .Produces<QuestionnaireLinksDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // K1a: whether a case-level comment type is on for the group; null inherits the community.
        group.MapPut("/{id:guid}/comment-types/{type}", async (Guid id, string type, CommentTypeActiveRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<CommentTypeSettingDto>, Error>>(new SetGroupCommentType(id, type, request.Active), ct)).ToHttpResult(TypedResults.Ok))
            .Produces<IReadOnlyList<CommentTypeSettingDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // W2 (rules M1 to M6): the case forms of a body site, nearest level first; an empty list when none matches.
        group.MapGet("/{id:guid}/forms", async (Guid id, string? site, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupFormsDto, Error>>(new GetGroupForms(id, site), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<GroupFormsDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // C4: the home community's General form, as the active version; 204 when the community has none.
        group.MapGet("/{id:guid}/general-form", async (Guid id, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupGeneralFormDto?, Error>>(new GetGroupGeneralForm(id), ct))
                    .ToHttpResult(form => form is null ? TypedResults.NoContent() : TypedResults.Ok(form)))
            .AllowedForTokens(ApiScopes.CasesRead)
            .Produces<GroupGeneralFormDto>()
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return routes;
    }

    internal static string GroupKey(Guid id) => $"group:{id}";
}
