using iPath.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Files;

// Where a group lives, for placing a file: its community and group (id and name) and the storage profile of that community (null: the server default).
public sealed record GroupHome(Guid CommunityId, string CommunityName, Guid GroupId, string GroupName, string? StorageProfile);

// STORE3: the ONE place that builds a BlobPlacement (community / group / case by their live names). The upload, the import, `move-legacy-images`,
// `move-blobs` and the case.json job all come through here, so no second layout implementation exists; the folder names themselves are made by DriveNames.
public static class BlobPlacements
{
    public static async Task<GroupHome?> GroupHomeAsync(IAppDbContext db, Guid groupId, CancellationToken ct)
    {
        var home = await db.Groups.AsNoTracking().Where(g => g.Id == groupId)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { CommunityId = c.Id, CommunityName = c.Name, GroupName = g.Name, c.Settings.StorageProfile })
            .SingleOrDefaultAsync(ct);
        return home is null ? null : new GroupHome(home.CommunityId, home.CommunityName, groupId, home.GroupName, home.StorageProfile);
    }

    public static BlobPlacement For(GroupHome home, Guid caseId, string caseTitle, DateTimeOffset caseDate, string fileName) =>
        new(home.CommunityId, home.CommunityName, home.GroupId, home.GroupName, caseId, caseTitle, caseDate, fileName);

    // From the live rows of the case (the title and date as they are now). Null: the case or its group is gone.
    public static async Task<(GroupHome Home, BlobPlacement Placement)?> ForCaseAsync(IAppDbContext db, Guid caseId, string fileName, CancellationToken ct)
    {
        var found = await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => new { c.GroupId, c.Title, c.EnteredOn }).SingleOrDefaultAsync(ct);
        if (found is null || await GroupHomeAsync(db, found.GroupId, ct) is not { } home)
        {
            return null;
        }

        return (home, For(home, caseId, found.Title, found.EnteredOn, fileName));
    }
}
