using iPath.Api.Communities;
using iPath.Api.Groups;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Abstractions;
using iPath.Application.Memberships;
using iPath.Domain.Common;
using Wolverine;

namespace iPath.Api.Memberships;

// The one grid, four views (M1). A list read is a POST with the grid's state in the body (the search names people); a Save
// sends changed rows only, all or nothing. The handlers decide who may do what; Saves take the turn of every group or community
// whose rows they change (UserViewKeys).
public sealed record MembershipSearchRequest(int? Page, int? PageSize, string? Sort, bool? Desc, string? Search, string? Filter, Guid? CommunityId)
{
    public ListRequest ToList() => new(Page ?? 1, PageSize ?? 25, Sort, Desc ?? false, Search, Filter);
}

public sealed record SetUserGroupMembershipsRequest(IReadOnlyList<UserGroupItem>? Items);

public sealed record SetUserCommunityMembershipsRequest(IReadOnlyList<UserCommunityItem>? Items);

public sealed record SetGroupMembersRequest(IReadOnlyList<GroupMemberItem>? Items);

public sealed record SetCommunityMembersRequest(IReadOnlyList<CommunityMemberItem>? Items);

public sealed record CandidateSearchRequest(string? Text, bool? AllUsers);

public sealed record ChoiceSearchRequest(string? Text);

public static class MembershipEndpoints
{
    public static IEndpointRouteBuilder MapMembershipEndpoints(this IEndpointRouteBuilder routes)
    {
        var users = routes.MapGroup("/admin/users").WithTags("Memberships");

        users.MapPost("/{id:guid}/group-memberships/search", async (Guid id, MembershipSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<GroupMembershipRow>, Error>>(new ListUserGroupMemberships(id, request.ToList(), request.CommunityId), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<GroupMembershipRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        users.MapPut("/{id:guid}/group-memberships", async (Guid id, SetUserGroupMembershipsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(
                    UserViewKeys(id, (request.Items ?? []).Select(i => GroupEndpoints.GroupKey(i.GroupId))),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new SetUserGroupMemberships(id, request.Items), ct),
                    ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        users.MapPost("/{id:guid}/group-choices", async (Guid id, ChoiceSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<GroupChoiceDto>, Error>>(new SearchGroupChoices(id, request.Text), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<IReadOnlyList<GroupChoiceDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        users.MapPost("/{id:guid}/community-memberships/search", async (Guid id, MembershipSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<CommunityMembershipRow>, Error>>(new ListUserCommunityMemberships(id, request.ToList()), ct))
                    .ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<CommunityMembershipRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        users.MapPut("/{id:guid}/community-memberships", async (Guid id, SetUserCommunityMembershipsRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(
                    UserViewKeys(id, (request.Items ?? []).Select(i => CommunityEndpoints.CommunityKey(i.CommunityId))),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new SetUserCommunityMemberships(id, request.Items), ct),
                    ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        users.MapPost("/{id:guid}/community-choices", async (Guid id, ChoiceSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<CommunityChoiceDto>, Error>>(new SearchCommunityChoices(id, request.Text), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<IReadOnlyList<CommunityChoiceDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var groups = routes.MapGroup("/groups").WithTags("Memberships");

        groups.MapPost("/{id:guid}/member-rows/search", async (Guid id, MembershipSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<GroupMembersPage, Error>>(new ListGroupMembers(id, request.ToList()), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<GroupMembersPage>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        groups.MapPut("/{id:guid}/member-rows", async (Guid id, SetGroupMembersRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(
                    GroupEndpoints.GroupKey(id),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new SetGroupMembers(id, request.Items), ct),
                    ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        groups.MapPost("/{id:guid}/member-candidates", async (Guid id, CandidateSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<CandidateDto>, Error>>(new SearchGroupCandidates(id, request.Text, request.AllUsers ?? false), ct))
                    .ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MemberSearch)
            .AllowedWhileReadOnly()
            .Produces<IReadOnlyList<CandidateDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        var communities = routes.MapGroup("/communities").WithTags("Memberships");

        communities.MapPost("/{id:guid}/member-rows/search", async (Guid id, MembershipSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<PagedResult<CommunityMemberRow>, Error>>(new ListCommunityMemberRows(id, request.ToList()), ct)).ToHttpResult(TypedResults.Ok))
            .AllowedWhileReadOnly()
            .Produces<PagedResult<CommunityMemberRow>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        communities.MapPut("/{id:guid}/member-rows", async (Guid id, SetCommunityMembersRequest request, IMessageBus bus, AccountGate gate, CancellationToken ct) =>
                (await gate.RunAsync(
                    CommunityEndpoints.CommunityKey(id),
                    () => bus.InvokeAsync<Result<Unit, Error>>(new SetCommunityMembers(id, request.Items), ct),
                    ct)).ToHttpResult(_ => TypedResults.NoContent()))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        communities.MapPost("/{id:guid}/member-candidates", async (Guid id, CandidateSearchRequest request, IMessageBus bus, CancellationToken ct) =>
                (await bus.InvokeAsync<Result<IReadOnlyList<CandidateDto>, Error>>(new SearchCommunityCandidates(id, request.Text), ct)).ToHttpResult(TypedResults.Ok))
            .RequireRateLimiting(RateLimits.MemberSearch)
            .AllowedWhileReadOnly()
            .Produces<IReadOnlyList<CandidateDto>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        return routes;
    }

    // X10 (H1 rule G): every writer of a membership row takes the turn of the row's group or community, the one the group's and the
    // community's own views take; the user's view takes the account's turn first and then those, sorted, so two requests never wait
    // for each other.
    private static string[] UserViewKeys(Guid userId, IEnumerable<string> scopeKeys) =>
        [$"account:{userId}", .. scopeKeys.Distinct().Order(StringComparer.Ordinal)];
}
