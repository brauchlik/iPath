using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.CaseAssist;
using iPath.Application.TaskAssignments;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.TaskAssignments;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Groups;

// A group the caller does not see answers 404 (Group.NotFound), as for every group read. Success answers 200.

// The group's name: the same rule and the same validation as when a group is created (400 Group.NameRequired / Group.NameLength),
// unique within the home community (409 Group.NameTaken). Audited.
public sealed record SetGroupName(Guid GroupId, string? Name);

public sealed record GroupNameDto(string Name);

public static class SetGroupNameHandler
{
    public static async Task<Result<GroupNameDto, Error>> Handle(
        SetGroupName command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var valid = Group.ValidName(command.Name);
        if (valid.IsFailure)
        {
            return valid.Error;
        }

        var normalized = Group.Normalize(valid.Value);
        if (await db.Groups.AnyAsync(g => g.CommunityId == group.CommunityId && g.NormalizedName == normalized && g.Id != group.Id, ct))
        {
            return GroupErrors.NameTaken;
        }

        var renamed = group.Rename(valid.Value, clock.UtcNow);
        return renamed.IsFailure ? renamed.Error : new GroupNameDto(group.Name);
    }
}

// The short description in the group's block. Moderators of the group, admins of the home community and system admins set it
// (Permission.EditGroupSettings, one rule for every group setting; a member gets 403). Blank clears it; control characters are dropped, and
// more than 2000 characters (400 Group.DescriptionLength) is refused. Line breaks are kept, any number (I1: imported descriptions).
public sealed record SetGroupDescription(Guid GroupId, string? Description);

public sealed record GroupDescriptionDto(string? Description);

public static class SetGroupDescriptionHandler
{
    public static async Task<Result<GroupDescriptionDto, Error>> Handle(
        SetGroupDescription command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var set = group.SetDescription(command.Description, clock.UtcNow);
        return set.IsFailure ? set.Error : new GroupDescriptionDto(group.Description);
    }
}

// The group's blind opinions setting (Never, Optional or Default, any case; anything else 400 Group.UnknownBlindMode). The same
// people set it as the description: the group's moderators, admins of the home community and system admins; a member gets 403.
// Never is refused (409 Group.BlindCasesExist) while a case of the group has blind opinions on; no case ever changes.
public sealed record SetGroupBlindOpinions(Guid GroupId, string? Mode);

public sealed record GroupBlindOpinionsDto(BlindOpinionsMode BlindOpinions);

public static class SetGroupBlindOpinionsHandler
{
    public static async Task<Result<GroupBlindOpinionsDto, Error>> Handle(
        SetGroupBlindOpinions command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var mode = Group.ParseBlindMode(command.Mode);
        if (mode.IsFailure)
        {
            return mode.Error;
        }

        // Never means no case has blind opinions on; the setting changes no case, so it waits until none is left.
        if (mode.Value == BlindOpinionsMode.Never && group.BlindOpinions != BlindOpinionsMode.Never)
        {
            var blind = await db.Cases.CountAsync(c => c.GroupId == group.Id && c.CommentsHiddenUntilOwnComment, ct);
            if (blind > 0)
            {
                return GroupErrors.BlindCasesExist(blind);
            }
        }

        var set = group.SetBlindOpinions(mode.Value, clock.UtcNow);
        return set.IsFailure ? set.Error : new GroupBlindOpinionsDto(group.BlindOpinions);
    }
}

// W1 (rules G1 to G5): the text "Insert the group's template" puts into a new case's free text. The same people set it as the
// description (Permission.EditGroupSettings); blank clears it; plain text, line breaks kept, at most 4000 characters.
public sealed record SetGroupCaseTemplate(Guid GroupId, string? Text);

public sealed record GroupCaseTemplateDto(string? CaseTemplate);

public static class SetGroupCaseTemplateHandler
{
    public static async Task<Result<GroupCaseTemplateDto, Error>> Handle(
        SetGroupCaseTemplate command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var set = group.SetCaseTemplate(command.Text, clock.UtcNow);
        return set.IsFailure ? set.Error : new GroupCaseTemplateDto(group.CaseTemplate);
    }
}

// K1a (rule table S): the group's "active" flag of one case-level comment type; null inherits the community. The same people set it
// as every group setting (Permission.EditGroupSettings, 404 for a group the caller does not see, then 403). Note or an unknown
// type: 400 Comment.UnknownType.
public sealed record SetGroupCommentType(Guid GroupId, string? Type, bool? Active);

public static class SetGroupCommentTypeHandler
{
    public static async Task<Result<IReadOnlyList<CommentTypeSettingDto>, Error>> Handle(
        SetGroupCommentType command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var type = CommentTypeSettings.Parse(command.Type);
        if (type.IsFailure)
        {
            return type.Error;
        }

        var set = group.SetCommentTypeActive(type.Value, command.Active, clock.UtcNow);
        if (set.IsFailure)
        {
            return set.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        return Result<IReadOnlyList<CommentTypeSettingDto>, Error>.Success(CommentTypeSettingsView.Of(group, community));
    }
}

internal static class CommentTypeSettingsView
{
    public static IReadOnlyList<CommentTypeSettingDto> Of(Group group, Community community) =>
        CommentTypeSettings.Configurable
            .Select(type => new CommentTypeSettingDto(
                type,
                group.CommentTypeActive(type),
                CommentTypeSettings.Active(type, group.CommentTypeActive(type), community.CommentTypeActive(type)),
                group.CommentTypeMorphology(type),
                CommentTypeSettings.MorphologyOn(type, group.CommentTypeMorphology(type), community.CommentTypeMorphology(type))))
            .ToList();
}

// W2 (rules K1, K2): the case-type chips of the wizard. The same people set it as every group setting; an empty list clears it.
public sealed record SetGroupCaseTypes(Guid GroupId, IReadOnlyList<string?>? CaseTypes);

public sealed record GroupCaseTypesDto(IReadOnlyList<string> CaseTypes);

public static class SetGroupCaseTypesHandler
{
    public static async Task<Result<GroupCaseTypesDto, Error>> Handle(
        SetGroupCaseTypes command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var set = group.SetCaseTypes(command.CaseTypes, clock.UtcNow);
        return set.IsFailure ? set.Error : new GroupCaseTypesDto(group.CaseTypes);
    }
}

// X12: the one request of the settings panel's Save (rules V1, V5 to V7). Version is the GroupDto.version the page was loaded with; a
// field that is left out is not touched; CommentTypes maps a case-level type to inherit, on or off. The first refused field refuses the
// whole request and nothing is saved. A group the caller does not see answers 404, a member without the right 403, then 409
// Conflict.Concurrency for a stale version.
public sealed record UpdateGroupSettings(
    Guid GroupId,
    int? Version,
    string? Name,
    string? Description,
    string? BlindOpinions,
    string? CaseTemplate,
    IReadOnlyList<string?>? CaseTypes,
    IReadOnlyDictionary<string, string?>? CommentTypes,
    IReadOnlyDictionary<string, string?>? MorphologyField = null,
    string? MorphologyValueSet = null,
    string? TopographyValueSet = null,
    TaskSettingsInput? Tasks = null,
    bool? CaseAssist = null,
    string? CaseAssistModel = null,
    string? SlideScan = null,
    string? ShowCaseType = null,
    string? ShowSubtitle = null);

public sealed record GroupSettingsDto(
    int Version,
    string Name,
    string? Description,
    BlindOpinionsMode BlindOpinions,
    string? CaseTemplate,
    IReadOnlyList<string> CaseTypes,
    IReadOnlyList<CommentTypeSettingDto> CommentTypes,
    ValueSetChoiceDto ValueSets,
    TaskSettingsDto Tasks,
    CaseAssistSettingDto CaseAssist,
    SlideScanSettingDto SlideScan,
    CaseFieldSettingsDto CaseFields);

public static class UpdateGroupSettingsHandler
{
    public static async Task<Result<GroupSettingsDto, Error>> Handle(
        UpdateGroupSettings command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IValueSetCatalog catalog,
        ICaseAssistModels assistModels,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var group = await ContentAccess.VisibleGroups(db, actor.Value).SingleOrDefaultAsync(g => g.Id == command.GroupId, ct);
        if (group is null)
        {
            return GroupErrors.NotFound;
        }

        var allowed = await authorizer.AuthorizeGroupAsync(Permission.EditGroupSettings, group, ct);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        // AI1a: only a system admin switches case assist on or chooses its model (the group's moderators and community admins keep every other setting).
        if ((command.CaseAssist is not null || command.CaseAssistModel is not null) && !actor.Value.IsSystemAdmin)
        {
            return AccessRules.Forbidden;
        }

        // WSI1: Slide Scan upload. The group's moderators may only take it away from the group (inherit or off), never switch it on or raise it: on, and any change that makes the
        // effective value rise, are for the home community's admins and system admins. The first refusal refuses the whole request.
        var community = await db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, ct);
        if (command.SlideScan is not null)
        {
            if (!SlideScanSettingDto.TryParse(command.SlideScan, out var slideScan))
            {
                return SettingsErrors.SlideScanInvalid;
            }

            var mayOptIn = AccessRules.Allows(allowed.Value, Permission.EditCommunity, group.CommunityId);
            if (!mayOptIn && slideScan != group.SlideScanUpload
                && (slideScan == true || (SlideScanSetting.Effective(slideScan, community.SlideScanUpload) && !SlideScanSetting.Effective(group, community))))
            {
                return AccessRules.Forbidden;
            }
        }

        // CFIELD1: inherit, on or off for each; no further rule (the group's moderators may set both).
        if ((command.ShowCaseType is not null && !CaseFieldSettingsDto.TryParse(command.ShowCaseType, out _))
            || (command.ShowSubtitle is not null && !CaseFieldSettingsDto.TryParse(command.ShowSubtitle, out _)))
        {
            return SettingsErrors.CaseFieldInvalid;
        }

        if (command.Version is null)
        {
            return ConcurrencyErrors.VersionRequired;
        }

        if (command.Version != group.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var refused = await ApplyAsync(command, group, db, catalog, assistModels, clock.UtcNow, ct);
        if (refused is not null)
        {
            return refused;
        }

        return new GroupSettingsDto(
            group.Version,
            group.Name,
            group.Description,
            group.BlindOpinions,
            group.CaseTemplate,
            group.CaseTypes,
            CommentTypeSettingsView.Of(group, community),
            ValueSetChoiceDto.Of(group, community),
            TaskSettingsDto.Of(group, community),
            new CaseAssistSettingDto(group.CaseAssist, group.CaseAssistModel),
            SlideScanSettingDto.Of(group, community),
            CaseFieldSettingsDto.Of(group, community));
    }

    // Everything that can refuse is checked before the first change, so a refusal leaves the group as it was.
    private static async Task<Error?> ApplyAsync(UpdateGroupSettings command, Group group, IAppDbContext db, IValueSetCatalog catalog, ICaseAssistModels assistModels, DateTimeOffset now, CancellationToken ct)
    {
        string? normalizedName = null;
        if (command.Name is not null)
        {
            var name = Group.ValidName(command.Name);
            if (name.IsFailure)
            {
                return name.Error;
            }

            normalizedName = Group.Normalize(name.Value);
            if (await db.Groups.AnyAsync(g => g.CommunityId == group.CommunityId && g.NormalizedName == normalizedName && g.Id != group.Id, ct))
            {
                return GroupErrors.NameTaken;
            }
        }

        BlindOpinionsMode? blind = null;
        if (command.BlindOpinions is not null)
        {
            var mode = Group.ParseBlindMode(command.BlindOpinions);
            if (mode.IsFailure)
            {
                return mode.Error;
            }

            blind = mode.Value;
            if (mode.Value == BlindOpinionsMode.Never && group.BlindOpinions != BlindOpinionsMode.Never)
            {
                var blindCases = await db.Cases.CountAsync(c => c.GroupId == group.Id && c.CommentsHiddenUntilOwnComment, ct);
                if (blindCases > 0)
                {
                    return GroupErrors.BlindCasesExist(blindCases);
                }
            }
        }

        var types = new List<(CommentType Type, bool? Active)>();
        foreach (var (name, value) in command.CommentTypes ?? new Dictionary<string, string?>())
        {
            var type = CommentTypeSettings.Parse(name);
            if (type.IsFailure)
            {
                return type.Error;
            }

            if (!CommentTypeSettings.IsConfigurable(type.Value) || value is not ("inherit" or "on" or "off"))
            {
                return CaseErrors.CommentUnknownType;
            }

            types.Add((type.Value, value == "inherit" ? null : value == "on"));
        }

        var morphology = CommentTypeSettings.ParseMorphologyField(command.MorphologyField);
        if (morphology.IsFailure)
        {
            return morphology.Error;
        }

        var morphologySet = ValueSetChoice.Check(catalog, ValueSetKind.Morphology, command.MorphologyValueSet, group.ValueSetOf(ValueSetKind.Morphology));
        if (morphologySet.IsFailure)
        {
            return morphologySet.Error;
        }

        var topographySet = ValueSetChoice.Check(catalog, ValueSetKind.Topography, command.TopographyValueSet, group.ValueSetOf(ValueSetKind.Topography));
        if (topographySet.IsFailure)
        {
            return topographySet.Error;
        }

        // TASK1a: the block sets all three values together; null returns a value to the community's.
        (AssignmentStrategy? Strategy, int? TimeoutHours, int? MaxAttempts)? taskSettings = null;
        if (command.Tasks is { } tasks)
        {
            var checkedTasks = TaskSettings.Check(tasks.Strategy, tasks.TimeoutHours, tasks.MaxAttempts);
            if (checkedTasks.IsFailure)
            {
                return checkedTasks.Error;
            }

            taskSettings = checkedTasks.Value;
        }

        // AI1a: null leaves a value; an empty model returns to the system's choice; a named model must be a usable provider (only a change is checked).
        var assistOn = command.CaseAssist ?? group.CaseAssist;
        var assistModel = command.CaseAssistModel is null ? group.CaseAssistModel : command.CaseAssistModel.Trim() is { Length: > 0 } named ? named : null;
        if (assistModel != group.CaseAssistModel && assistModel is not null && assistModels.Usable.All(p => p.Name != assistModel))
        {
            return SettingsErrors.CaseAssistModelUnknown;
        }

        // WSI1: parsed above (the permission check came first); null leaves the value.
        var slideScanSet = SlideScanSettingDto.TryParse(command.SlideScan, out var slideScanOwn);

        // Nothing has changed yet: the last checks (lengths, the list) too, so a refusal never follows a change.
        if (command.Description is not null && Group.ValidDescription(command.Description) is { IsFailure: true } description)
        {
            return description.Error;
        }

        if (command.CaseTemplate is not null && Group.ValidCaseTemplate(command.CaseTemplate) is { IsFailure: true } template)
        {
            return template.Error;
        }

        if (command.CaseTypes is not null && Group.ValidCaseTypes(command.CaseTypes) is { IsFailure: true } caseTypes)
        {
            return caseTypes.Error;
        }

        if (command.Name is not null)
        {
            group.Rename(command.Name, now);
        }

        if (command.Description is not null)
        {
            group.SetDescription(command.Description, now);
        }

        if (blind is { } b)
        {
            group.SetBlindOpinions(b, now);
        }

        if (command.CaseTemplate is not null)
        {
            group.SetCaseTemplate(command.CaseTemplate, now);
        }

        if (command.CaseTypes is not null)
        {
            group.SetCaseTypes(command.CaseTypes, now);
        }

        foreach (var (type, active) in types)
        {
            group.SetCommentTypeActive(type, active, now);
        }

        group.SetCaseAssist(assistOn, assistModel, now);

        if (command.SlideScan is not null && slideScanSet)
        {
            group.SetSlideScanUpload(slideScanOwn, now);
        }

        if (CaseFieldSettingsDto.TryParse(command.ShowCaseType, out var showCaseType) && command.ShowCaseType is not null)
        {
            group.SetShowCaseType(showCaseType, now);
        }

        if (CaseFieldSettingsDto.TryParse(command.ShowSubtitle, out var showSubtitle) && command.ShowSubtitle is not null)
        {
            group.SetShowSubtitle(showSubtitle, now);
        }

        if (taskSettings is { } values)
        {
            group.SetTaskSettings(values.Strategy, values.TimeoutHours, values.MaxAttempts, now);
        }

        foreach (var (type, on) in morphology.Value)
        {
            group.SetCommentTypeMorphology(type, on, now);
        }

        if (morphologySet.Value.Touched)
        {
            group.SetValueSet(ValueSetKind.Morphology, morphologySet.Value.Id, now);
        }

        if (topographySet.Value.Touched)
        {
            group.SetValueSet(ValueSetKind.Topography, topographySet.Value.Id, now);
        }

        return null;
    }
}
