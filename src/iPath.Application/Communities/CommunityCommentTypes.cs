using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// K1a (rule table S): the community's "active" flag of one case-level comment type; null returns it to the default (Comment on,
// FinalAssessment and FollowUp off). System admins and admins of that community (Permission.EditCommunity), 403 before the
// community is looked up. Note or an unknown type: 400 Comment.UnknownType.
public sealed record CommunityCommentTypeDto(string Type, bool? Own, bool Effective, bool? OwnMorphology, bool EffectiveMorphology)
{
    public static IReadOnlyList<CommunityCommentTypeDto> Of(Community community) => CommentTypeSettings.Configurable
        .Select(t => new CommunityCommentTypeDto(
            t.ToString(),
            community.CommentTypeActive(t),
            CommentTypeSettings.Active(t, null, community.CommentTypeActive(t)),
            community.CommentTypeMorphology(t),
            CommentTypeSettings.MorphologyOn(t, null, community.CommentTypeMorphology(t))))
        .ToList();
}

public sealed record SetCommunityCommentType(Guid CommunityId, string? Type, bool? Active);

public static class SetCommunityCommentTypeHandler
{
    public static async Task<Result<IReadOnlyList<CommunityCommentTypeDto>, Error>> Handle(
        SetCommunityCommentType command,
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

        var type = CommentTypeSettings.Parse(command.Type);
        if (type.IsFailure)
        {
            return type.Error;
        }

        var set = community.SetCommentTypeActive(type.Value, command.Active, clock.UtcNow);
        if (set.IsFailure)
        {
            return set.Error;
        }

        return Result<IReadOnlyList<CommunityCommentTypeDto>, Error>.Success(CommunityCommentTypeDto.Of(community));
    }
}
