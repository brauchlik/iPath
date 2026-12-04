using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// Position: 1-based, the case's place in the list (newest first), counted among the published cases the caller sees, like
// the list's totalCount; it tells the UI which page of the list holds the case.
public sealed record CaseNeighboursDto(Guid? PreviousId, Guid? NextId, int Position);

// Previous / Next of a case in its group's list (ListGroupCases: the published cases the caller sees, newest first,
// without the search, filters and sort of the list). A group the caller may not see is 404 Group.NotFound; a case the
// caller may not see, one of another group, or a draft is 404 Case.NotFound. An unpublished case (its sender's, or a
// moderator's) has its place among the published ones.
public sealed record GetCaseNeighbours(Guid GroupId, Guid CaseId) : IQuery<Result<CaseNeighboursDto, Error>>;

public static class GetCaseNeighboursHandler
{
    public static async Task<Result<CaseNeighboursDto, Error>> Handle(
        GetCaseNeighbours query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await ContentAccess.VisibleGroups(db, actor.Value).AnyAsync(g => g.Id == query.GroupId, ct))
        {
            return GroupErrors.NotFound;
        }

        // A keyset over the list's order (newest first, Id as the tie-break), compared in SQL on both providers. A draft
        // opens in the wizard, not on the case page.
        var visible = ContentAccess.VisibleCases(db, actor.Value).Where(c => c.GroupId == query.GroupId);
        var browsable = visible.Where(c => c.State == CaseState.Published);
        var anchor = await visible.Where(c => c.Id == query.CaseId && c.State != CaseState.Draft).Select(c => new { c.Id, c.EnteredOn }).SingleOrDefaultAsync(ct);
        if (anchor is null)
        {
            return CaseErrors.NotFound;
        }

        var (id, entered) = (anchor.Id, anchor.EnteredOn);
        var previous = await browsable
            .Where(c => c.EnteredOn > entered || (c.EnteredOn == entered && c.Id.CompareTo(id) > 0))
            .OrderBy(c => c.EnteredOn)
            .ThenBy(c => c.Id)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(ct);
        var next = await browsable
            .Where(c => c.EnteredOn < entered || (c.EnteredOn == entered && c.Id.CompareTo(id) < 0))
            .OrderByDescending(c => c.EnteredOn)
            .ThenByDescending(c => c.Id)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(ct);
        var before = await browsable.CountAsync(c => c.EnteredOn > entered || (c.EnteredOn == entered && c.Id.CompareTo(id) > 0), ct);
        return new CaseNeighboursDto(previous, next, before + 1);
    }
}
