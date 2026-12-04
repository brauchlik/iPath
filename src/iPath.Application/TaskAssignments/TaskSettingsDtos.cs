using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.TaskAssignments;

namespace iPath.Application.TaskAssignments;

// The three task settings of a group or a community (the strategy as its name, so a client without an enum converter reads it): its own value (null: inherits) and the value that counts. A group inherits the community's
// own value, then the default (strategy None, 24 hours, 3 attempts). AutoAssign is stored; it does nothing until TASK1b.
public sealed record TaskSettingsDto(
    string? Strategy,
    string EffectiveStrategy,
    int? TimeoutHours,
    int EffectiveTimeoutHours,
    int? MaxAttempts,
    int EffectiveMaxAttempts)
{
    public static TaskSettingsDto Of(Group group, Community community) => new(
        group.TaskStrategy?.ToString(),
        TaskSettings.Strategy(group.TaskStrategy, community.TaskStrategy).ToString(),
        group.TaskTimeoutHours,
        TaskSettings.TimeoutHours(group.TaskTimeoutHours, community.TaskTimeoutHours),
        group.TaskMaxAttempts,
        TaskSettings.MaxAttempts(group.TaskMaxAttempts, community.TaskMaxAttempts));

    public static TaskSettingsDto Of(Community community) => new(
        community.TaskStrategy?.ToString(),
        TaskSettings.Strategy(null, community.TaskStrategy).ToString(),
        community.TaskTimeoutHours,
        TaskSettings.TimeoutHours(null, community.TaskTimeoutHours),
        community.TaskMaxAttempts,
        TaskSettings.MaxAttempts(null, community.TaskMaxAttempts));
}

// The block of the group settings request: all three values are set together; null (or "inherit" for the strategy) returns a value to the community's.
public sealed record TaskSettingsInput(string? Strategy, int? TimeoutHours, int? MaxAttempts);
