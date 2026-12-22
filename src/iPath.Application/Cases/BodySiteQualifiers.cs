using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// BSQ1: the optional qualifier axes a body site has in a group's effective topography set, with their answers.
public sealed record GetBodySiteQualifiers(Guid GroupId, string? Site, string? Lang) : IQuery<Result<IReadOnlyList<BodySiteQualifierAxisDto>, Error>>;

public static class GetBodySiteQualifiersHandler
{
    public static async Task<Result<IReadOnlyList<BodySiteQualifierAxisDto>, Error>> Handle(
        GetBodySiteQualifiers query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IValueSetCatalog catalog,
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

        var site = Case.ValidBodySite(query.Site);
        if (site.IsFailure)
        {
            return site.Error;
        }

        var language = ValueSetQueryChecks.Language(query.Lang);
        if (language is null)
        {
            return ValueSetErrors.BadLanguage;
        }

        if (site.Value is null)
        {
            return Result<IReadOnlyList<BodySiteQualifierAxisDto>, Error>.Success([]);
        }

        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        var set = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        return Result<IReadOnlyList<BodySiteQualifierAxisDto>, Error>.Success(catalog.QualifierAxes(set, site.Value, language));
    }
}
