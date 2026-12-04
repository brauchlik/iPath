using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// D1: the community's comment grace time in minutes (0 to a week); null: the system default (Comments:GraceTime). The
// system admin's, like the storage profile. New comments take it; posted ones keep the end they got.
public sealed record SetCommentGraceTime(Guid CommunityId, int? Minutes);

public sealed record CommentGraceTimeDto(Guid CommunityId, int? Minutes);

public static class SetCommentGraceTimeHandler
{
    public static async Task<Result<CommentGraceTimeDto, Error>> Handle(
        SetCommentGraceTime command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSettings, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.SingleOrDefaultAsync(c => c.Id == command.CommunityId, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(command.CommunityId);
        }

        var set = community.SetCommentGraceMinutes(command.Minutes, clock.UtcNow);
        return set.IsFailure ? set.Error : new CommentGraceTimeDto(community.Id, community.CommentGraceMinutes);
    }
}
