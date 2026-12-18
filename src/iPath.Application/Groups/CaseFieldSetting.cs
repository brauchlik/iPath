using iPath.Application.Abstractions;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// CFIELD1: whether the case wizard and case edit offer a case type and a subtitle. A community switch each (default on), a group override each
// (inherit, on or off); the group's own value counts, else the community's. Only what the forms offer: a value already saved stays and is shown in the case view,
// and the server takes a value that is sent anyway.
public static class CaseFieldSetting
{
    public static bool Effective(bool? group, bool community) => group ?? community;

    public static bool ShowCaseType(Group group, Community community) => Effective(group.ShowCaseType, community.ShowCaseType);

    public static bool ShowSubtitle(Group group, Community community) => Effective(group.ShowSubtitle, community.ShowSubtitle);

    // Read at the time of use, never cached. True when the group (or its community) is gone: nothing is hidden then.
    public static async Task<bool> ShowCaseTypeAsync(IAppDbContext db, Guid groupId, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == groupId, ct);
        if (group is null)
        {
            return true;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == group.CommunityId, ct);
        return community is null || ShowCaseType(group, community);
    }
}

// One switch of a group: the group's own value (null: inherits the community), the value that counts, and the community's own value (what "inherit" comes to).
public sealed record InheritedSwitchDto(bool? Own, bool Effective, bool Community)
{
    public static InheritedSwitchDto Of(bool? own, bool community) => new(own, CaseFieldSetting.Effective(own, community), community);
}

// The two switches for the group settings page (api-for-ui.md section 7y2).
public sealed record CaseFieldSettingsDto(InheritedSwitchDto ShowCaseType, InheritedSwitchDto ShowSubtitle)
{
    public static CaseFieldSettingsDto Of(Group group, Community community) =>
        new(InheritedSwitchDto.Of(group.ShowCaseType, community.ShowCaseType), InheritedSwitchDto.Of(group.ShowSubtitle, community.ShowSubtitle));

    // The wire form of a group's three-way switch ("inherit", "on", "off"; case does not matter); false when it is anything else.
    public static bool TryParse(string? value, out bool? own) => SlideScanSettingDto.TryParse(value, out own);
}
