using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Admin;

// IMG1: where the old images stand, as counts. Never a path, a folder or a file name; Reachable only says whether the
// configured folder can be seen from here.
public sealed record LegacyImageStatusCount(LegacyImageStatus Status, int Count);

public sealed record LegacyImagesOverviewDto(bool Enabled, bool Reachable, IReadOnlyList<LegacyImageStatusCount> Counts, int Total, int Files);

public interface ILegacyImagesShare
{
    bool Enabled { get; }

    bool Reachable { get; }
}

public sealed record GetLegacyImagesOverview : IQuery<Result<LegacyImagesOverviewDto, Error>>;

public static class GetLegacyImagesOverviewHandler
{
    public static async Task<Result<LegacyImagesOverviewDto, Error>> Handle(
        GetLegacyImagesOverview query,
        IAuthorizer authorizer,
        IAppDbContext db,
        ILegacyImagesShare share,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ViewLegacyImages, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var found = (await db.CaseImages.AsNoTracking()
                .Where(i => i.ImportStatus != null)
                .GroupBy(i => i.ImportStatus!.Value)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .ToDictionary(x => x.Status, x => x.Count);
        var files = await db.CaseImages.AsNoTracking()
            .Where(i => i.ImportStatus != null)
            .Join(db.CaseDocuments.Where(d => d.Kind == CaseDocumentKind.File), i => i.Id, d => d.Id, (i, _) => i.Id)
            .CountAsync(ct);
        var counts = Enum.GetValues<LegacyImageStatus>().Select(s => new LegacyImageStatusCount(s, found.GetValueOrDefault(s))).ToList();
        return new LegacyImagesOverviewDto(share.Enabled, share.Reachable, counts, counts.Sum(c => c.Count), files);
    }
}
