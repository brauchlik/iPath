using iPath.Application.Abstractions;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// WSI1: the Slide Scan upload (a file stored as kind Wsi) is switched on per community (default off) and per group (inherit, on or off). The group's own value counts, else the community's.
// Always read at the time of use (a fresh query on every call), never cached: switching it off takes effect at the next upload, link use, chunk or complete.
public static class SlideScanSetting
{
    public static bool Effective(bool? group, bool community) => group ?? community;

    public static bool Effective(Group group, Community community) => Effective(group.SlideScanUpload, community.SlideScanUpload);

    // The effective value for the group a case belongs to; false when the group (or its community) is gone.
    public static async Task<bool> IsOnAsync(IAppDbContext db, Guid groupId, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct);
        if (group is null)
        {
            return false;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == group.CommunityId, ct);
        return community is not null && Effective(group, community);
    }

    // The same for the group of a case; false when the case is gone.
    public static async Task<bool> IsOnForCaseAsync(IAppDbContext db, Guid caseId, CancellationToken ct) =>
        await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => (Guid?)c.GroupId).SingleOrDefaultAsync(ct) is { } groupId
        && await IsOnAsync(db, groupId, ct);
}

// The group's own value (null: inherits the community), the value that counts, and the community's own value (what "inherit" comes to); api-for-ui.md section 7y.
public sealed record SlideScanSettingDto(bool? Own, bool Effective, bool Community)
{
    public static SlideScanSettingDto Of(Group group, Community community) => new(group.SlideScanUpload, SlideScanSetting.Effective(group, community), community.SlideScanUpload);

    // The wire form of the group's three-way switch ("inherit", "on", "off"; case does not matter); null when it is anything else.
    public static bool TryParse(string? value, out bool? own)
    {
        own = null;
        switch (value?.Trim().ToLowerInvariant())
        {
            case "inherit":
                return true;
            case "on":
                own = true;
                return true;
            case "off":
                own = false;
                return true;
            default:
                return false;
        }
    }
}
