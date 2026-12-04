using System.Globalization;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// Helpers of the group member writes (the Save in GroupMemberships.cs, the candidate search, the rules). The authorizer is asked for the
// group's home community before the group is looked at, so a caller without the right gets 403 whether or not the group exists: a
// missing group has no community, and only a system admin passes then.
internal static class GroupCommands
{
    public static async Task<(Result<Actor, Error> Actor, Group? Group)> AuthorizeAsync(
        IAuthorizer authorizer,
        IAppDbContext db,
        Guid groupId,
        CancellationToken ct,
        Permission permission = Permission.ManageGroups)
    {
        var group = await db.Groups.SingleOrDefaultAsync(g => g.Id == groupId, ct);
        var actor = group is null
            ? await authorizer.AuthorizeAsync(Permission.ManageGroups, null, ct)
            : await authorizer.AuthorizeGroupAsync(permission, group, ct);
        return (actor, actor.IsFailure ? null : group);
    }

    // A member or moderator of an imported group who came from the legacy import is recorded by the group's and the user's legacy ids,
    // for information only: the structure import re-adds such members (the maintainer, 2 Nov; LegacyRemoval).
    public static async Task RecordLegacyRemovalAsync(IAppDbContext db, Group group, Guid userId, LegacyRemovalKind kind, DateTimeOffset now, CancellationToken ct)
    {
        if (group.LegacyId is not { } legacyGroupId)
        {
            return;
        }

        var key = await db.UserLogins
            .Where(l => l.UserId == userId && l.LoginProvider == LoginProviders.Legacy)
            .Select(l => l.ProviderKey)
            .SingleOrDefaultAsync(ct);
        if (!int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var legacyUserId)
            || await db.LegacyRemovals.AnyAsync(r => r.Kind == kind && r.LegacyGroupId == legacyGroupId && r.LegacyId == legacyUserId, ct))
        {
            return;
        }

        db.LegacyRemovals.Add(LegacyRemoval.OfGroupUser(Guid.CreateVersion7(now), kind, legacyGroupId, legacyUserId));
    }

    // Members and moderators may come from outside the home community (decision 21 §4, external experts).
    public static Error? TargetRefusal(User user) => user.ActRefusal() switch
    {
        null => null,
        _ when user.Status == AccountStatus.Banned => GroupErrors.UserBanned,
        _ when user.Status == AccountStatus.Disabled => GroupErrors.UserDisabled,
        _ when !user.EmailConfirmed => GroupErrors.UserUnconfirmed,
        _ => GroupErrors.UserCannotAct,
    };
}
