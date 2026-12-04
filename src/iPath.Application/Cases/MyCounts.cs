using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// The two sidebar badges, across all the caller's groups with the one definition of "unread" (CaseReadState): cases never opened,
// and cases with comments of others posted after the caller's last visit, both only within the new window (CaseListSettings) (a case that is both counts in both).
public sealed record MyCountsDto(int NewCases, int NewComments);

public sealed record GetMyCounts : IQuery<Result<MyCountsDto, Error>>;

public static class GetMyCountsHandler
{
    public static async Task<Result<MyCountsDto, Error>> Handle(
        GetMyCounts query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CaseListSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return await MyCounts.LoadAsync(db, actor.Value, clock.UtcNow, settings, ct);
    }
}

internal static class MyCounts
{
    // The one computation of the two sidebar badges, shared by GET /api/cases/counts and the group-scoped counts (LIVE1).
    public static async Task<MyCountsDto> LoadAsync(IAppDbContext db, Actor actor, DateTimeOffset now, CaseListSettings settings, CancellationToken ct)
    {
        var userId = actor.UserId;
        var published = ContentAccess.AcrossGroups(db, actor).Where(c => c.State == CaseState.Published);
        var newCases = await published.CountAsync(CaseReadState.IsNew(db, userId, now, settings), ct);
        // PERF1: the cases with new comments as one uncorrelated set, joined once (see CaseReadState.Unread).
        var freshIds = CaseReadState.NewComments(db, userId, now, settings).Select(m => m.CaseId);
        var newComments = await published.CountAsync(c => freshIds.Contains(c.Id), ct);
        return new MyCountsDto(newCases, newComments);
    }
}
