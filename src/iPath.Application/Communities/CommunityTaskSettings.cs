using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.TaskAssignments;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.TaskAssignments;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// TASK1a: the community's task settings, which its groups inherit unless they set their own. System admins and admins of that community
// (Permission.EditCommunity), 403 before the community is looked up; 400 for a strategy, hours or attempts out of range. Null returns a value to the default.
public sealed record SetCommunityTaskSettings(Guid CommunityId, string? Strategy, int? TimeoutHours, int? MaxAttempts);

public static class SetCommunityTaskSettingsHandler
{
    public static async Task<Result<TaskSettingsDto, Error>> Handle(
        SetCommunityTaskSettings command,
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

        var values = TaskSettings.Check(command.Strategy, command.TimeoutHours, command.MaxAttempts);
        if (values.IsFailure)
        {
            return values.Error;
        }

        community.SetTaskSettings(values.Value.Strategy, values.Value.TimeoutHours, values.Value.MaxAttempts, clock.UtcNow);
        return TaskSettingsDto.Of(community);
    }
}
