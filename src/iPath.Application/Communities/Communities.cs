using iPath.Application.TaskAssignments;
using iPath.Application.Mail;
using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Files;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

public sealed record CommunityDto(
    Guid Id,
    string Name,
    string? Description,
    string Slug,
    string? PortalText,
    bool AcceptsRegistrations,
    DateTimeOffset CreatedOn,
    string? CreatedBy,
    DateTimeOffset ModifiedOn,
    string? ModifiedBy,
    int Version,
    int? CommentGraceMinutes,
    string? StorageProfile,
    IReadOnlyList<string> StorageProfiles,
    IReadOnlyList<CommunityCommentTypeDto>? CommentTypes = null,
    ValueSetChoiceDto? ValueSets = null,
    TaskSettingsDto? Tasks = null,
    bool? SlideScanUpload = null,
    string? ApplicationAlertAddress = null,
    bool? CaseDetailsInMailSubject = null,
    bool? CaseTitleInMailSubject = null,
    bool? CaseContentInMails = null,
    bool? ShowCaseType = null,
    bool? ShowSubtitle = null,
    string? SummaryTemplate = null,
    string? TitleTemplate = null)
{
    // Who created or changed a community is for those who may edit it; everyone else sees when, not who.
    public CommunityDto WithoutPeople() => this with { CreatedBy = null, ModifiedBy = null, StorageProfiles = [], CommentTypes = null, ValueSets = null, Tasks = null, SlideScanUpload = null, ApplicationAlertAddress = null, CaseDetailsInMailSubject = null, CaseTitleInMailSubject = null, CaseContentInMails = null, ShowCaseType = null, ShowSubtitle = null, SummaryTemplate = null, TitleTemplate = null };

    public static CommunityDto From(Community community, IReadOnlyList<string>? storageProfiles = null) => new(
        community.Id,
        community.Name,
        community.Description,
        community.Slug,
        community.PortalText,
        community.AcceptsRegistrations,
        community.CreatedOn,
        community.CreatedBy,
        community.ModifiedOn,
        community.ModifiedBy,
        community.Version,
        community.CommentGraceMinutes,
        community.StorageProfile,
        storageProfiles ?? [],
        CommunityCommentTypeDto.Of(community),
        ValueSetChoiceDto.Of(community),
        TaskSettingsDto.Of(community),
        community.SlideScanUpload,
        community.ApplicationAlertAddress,
        community.CaseDetailsInMailSubject,
        community.CaseTitleInMailSubject,
        community.CaseContentInMails,
        community.ShowCaseType,
        community.ShowSubtitle,
        community.SummaryTemplate,
        community.TitleTemplate);

    // For an entity whose changes are not saved yet: the audit values it will get on save come from the same operation
    // clock and current user, so the response equals what a later read returns.
    public static CommunityDto Saving(Community community, bool isNew, DateTimeOffset now, string userId, IReadOnlyList<string>? storageProfiles = null) => new(
        community.Id,
        community.Name,
        community.Description,
        community.Slug,
        community.PortalText,
        community.AcceptsRegistrations,
        isNew ? now : community.CreatedOn,
        isNew ? userId : community.CreatedBy,
        now,
        userId,
        community.Version,
        community.CommentGraceMinutes,
        community.StorageProfile,
        storageProfiles ?? [],
        CommunityCommentTypeDto.Of(community),
        ValueSetChoiceDto.Of(community),
        TaskSettingsDto.Of(community),
        community.SlideScanUpload,
        community.ApplicationAlertAddress,
        community.CaseDetailsInMailSubject,
        community.CaseTitleInMailSubject,
        community.CaseContentInMails,
        community.ShowCaseType,
        community.ShowSubtitle,
        community.SummaryTemplate,
        community.TitleTemplate);
}

// System admin only (21 §5): name, description, slug, portal text, accepts registrations.
public sealed record CreateCommunity(
    string? Name,
    string? Description,
    string? Slug,
    string? PortalText = null,
    bool AcceptsRegistrations = false);

public static class CreateCommunityHandler
{
    public static async Task<Result<CommunityDto, Error>> Handle(
        CreateCommunity command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        ICurrentUser currentUser,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.CreateCommunity, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var values = new CommunityValues(command.Name, command.Description, command.Slug, command.PortalText, command.AcceptsRegistrations);
        var created = Community.Create(Guid.CreateVersion7(clock.UtcNow), values, clock.UtcNow);
        if (created.IsFailure)
        {
            return created.Error;
        }

        var community = created.Value;
        if (await UniquenessAsync(db, community.Id, community.Name, community.Slug, ct) is { } taken)
        {
            return taken;
        }

        db.Communities.Add(community);
        return CommunityDto.Saving(community, isNew: true, clock.UtcNow, currentUser.UserId);
    }

    // Name and slug, each in any spelling, against every other community; the unique indexes back this up.
    internal static async Task<Error?> UniquenessAsync(IAppDbContext db, Guid id, string name, string slug, CancellationToken ct)
    {
        var normalizedName = Community.Normalize(name);
        if (await db.Communities.AnyAsync(c => c.Id != id && c.NormalizedName == normalizedName, ct))
        {
            return CommunityErrors.NameTaken(name);
        }

        return await db.Communities.AnyAsync(c => c.Id != id && c.Slug == slug, ct) ? CommunityErrors.SlugTaken : null;
    }
}

// The community's one settings request (V2): a full replacement of the editable fields, carrying the version of the read (409
// Conflict.Concurrency when it is stale, 400 Settings.VersionRequired when it is missing). Slug null keeps the current one; the slug, the
// comment grace time and the storage profile are the system admin's, so a community admin's request naming a different value is refused
// as a whole (403). CommentGraceMinutes null: the system default; StorageProfile null: the server default.
public sealed record EditCommunity(
    Guid CommunityId,
    int? Version,
    string? Name,
    string? Description,
    string? Slug,
    string? PortalText,
    bool AcceptsRegistrations,
    int? CommentGraceMinutes,
    string? StorageProfile,
    IReadOnlyDictionary<string, string?>? MorphologyField = null,
    string? MorphologyValueSet = null,
    string? TopographyValueSet = null,
    bool? SlideScanUpload = null,
    string? ApplicationAlertAddress = null,
    bool? CaseDetailsInMailSubject = null,
    bool? CaseTitleInMailSubject = null,
    bool? CaseContentInMails = null,
    bool? ShowCaseType = null,
    bool? ShowSubtitle = null,
    string? SummaryTemplate = null,
    string? TitleTemplate = null);

public static class EditCommunityHandler
{
    public static async Task<Result<CommunityDto, Error>> Handle(
        EditCommunity command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        ICurrentUser currentUser,
        IBlobStorage blobs,
        IValueSetCatalog catalog,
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

        if (command.Version is null)
        {
            return ConcurrencyErrors.VersionRequired;
        }

        if (command.Version != community.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var values = Community.Validate(new CommunityValues(
            command.Name,
            command.Description,
            command.Slug ?? community.Slug,
            command.PortalText,
            command.AcceptsRegistrations,
            // REG1: left out keeps the stored address; an empty text clears it.
            command.ApplicationAlertAddress ?? community.ApplicationAlertAddress));
        if (values.IsFailure)
        {
            return values.Error;
        }

        if (values.Value.Slug != community.Slug && !AccessRules.Allows(actor.Value, Permission.ChangeCommunitySlug, community.Id))
        {
            return AccessRules.Forbidden;
        }

        if (await CreateCommunityHandler.UniquenessAsync(db, community.Id, values.Value.Name!, values.Value.Slug!, ct) is { } taken)
        {
            return taken;
        }

        var storageProfile = string.IsNullOrWhiteSpace(command.StorageProfile) ? null : command.StorageProfile.Trim();
        var systemAdminOnly = command.CommentGraceMinutes != community.CommentGraceMinutes || storageProfile != community.StorageProfile;
        if (systemAdminOnly && !actor.Value.IsSystemAdmin)
        {
            return AccessRules.Forbidden;
        }

        if (command.CommentGraceMinutes is < 0 or > Community.CommentGraceMaxMinutes)
        {
            return CommunityErrors.InvalidCommentGrace;
        }

        // Only a change is checked: a profile that was removed from the configuration must not lock the community's other settings (uploads fall back to the default).
        if (storageProfile is not null && storageProfile != community.StorageProfile && !blobs.ProfileIds.Contains(storageProfile))
        {
            return CommunityErrors.StorageProfileUnknown;
        }

        var morphology = CommentTypeSettings.ParseMorphologyField(command.MorphologyField);
        if (morphology.IsFailure)
        {
            return morphology.Error;
        }

        var sets = CommunityValueSets.Check(catalog, community, command.MorphologyValueSet, command.TopographyValueSet);
        if (sets.IsFailure)
        {
            return sets.Error;
        }

        community.Edit(values.Value, clock.UtcNow);
        foreach (var (type, on) in morphology.Value)
        {
            community.SetCommentTypeMorphology(type, on, clock.UtcNow);
        }

        CommunityValueSets.Apply(community, sets.Value, clock.UtcNow);
        community.SetCommentGraceMinutes(command.CommentGraceMinutes, clock.UtcNow);
        community.SetStorageProfile(storageProfile, clock.UtcNow);
        if (command.SlideScanUpload is { } slideScan)
        {
            community.SetSlideScanUpload(slideScan, clock.UtcNow);
        }

        if (command.CaseDetailsInMailSubject is { } caseDetails)
        {
            community.SetCaseDetailsInMailSubject(caseDetails, clock.UtcNow);
        }

        if (command.CaseTitleInMailSubject is { } caseTitle)
        {
            community.SetCaseTitleInMailSubject(caseTitle, clock.UtcNow);
        }

        if (command.CaseContentInMails is { } caseContent)
        {
            community.SetCaseContentInMails(caseContent, clock.UtcNow);
        }

        if (command.ShowCaseType is { } showCaseType)
        {
            community.SetShowCaseType(showCaseType, clock.UtcNow);
        }

        if (command.ShowSubtitle is { } showSubtitle)
        {
            community.SetShowSubtitle(showSubtitle, clock.UtcNow);
        }

        if (command.SummaryTemplate is not null)
        {
            var summary = CaseSummaryTemplates.Validate(command.SummaryTemplate, false, "Community.CaseTemplateInvalid", "summaryTemplate");
            if (summary.IsFailure) return summary.Error;
            community.SetSummaryTemplate(string.IsNullOrWhiteSpace(command.SummaryTemplate) ? null : summary.Value, clock.UtcNow);
        }

        if (command.TitleTemplate is not null)
        {
            var title = CaseSummaryTemplates.Validate(command.TitleTemplate, true, "Community.CaseTemplateInvalid", "titleTemplate");
            if (title.IsFailure) return title.Error;
            community.SetTitleTemplate(string.IsNullOrWhiteSpace(command.TitleTemplate) ? null : title.Value, clock.UtcNow);
        }

        var profiles = actor.Value.IsSystemAdmin ? blobs.ProfileIds.ToList() : [];
        return community.DomainEvents.Count > 0
            ? CommunityDto.Saving(community, isNew: false, clock.UtcNow, currentUser.UserId, profiles)
            : CommunityDto.From(community, profiles);
    }
}

public sealed record GetCommunity(Guid Id) : IQuery<Result<CommunityDto, Error>>;

public static class GetCommunityHandler
{
    public static async Task<Result<CommunityDto, Error>> Handle(GetCommunity query, IAuthorizer authorizer, IAppDbContext db, IBlobStorage blobs, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ReadCommunity, query.Id, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == query.Id, ct);
        if (community is null)
        {
            return CommunityErrors.NotFound(query.Id);
        }

        var dto = CommunityDto.From(community, actor.Value.IsSystemAdmin ? blobs.ProfileIds.ToList() : []);
        return AccessRules.Allows(actor.Value, Permission.EditCommunity, community.Id) ? dto : dto.WithoutPeople();
    }
}

// The topography and morphology value sets of a community, checked and applied as one step: the part of EditCommunity that the value-set
// endpoints (TOKEN1) share, so a token that may set value sets cannot reach the other settings.
public static class CommunityValueSets
{
    public sealed record Checked((bool Touched, string? Id) Morphology, (bool Touched, string? Id) Topography);

    // null leaves a set as it is, "" returns it to the default, an id must be one the catalog holds, of the right kind. Morphology first.
    public static Result<Checked, Error> Check(IValueSetCatalog catalog, Community community, string? morphology, string? topography)
    {
        var morphologySet = ValueSetChoice.Check(catalog, ValueSetKind.Morphology, morphology, community.ValueSetOf(ValueSetKind.Morphology));
        if (morphologySet.IsFailure)
        {
            return morphologySet.Error;
        }

        var topographySet = ValueSetChoice.Check(catalog, ValueSetKind.Topography, topography, community.ValueSetOf(ValueSetKind.Topography));
        if (topographySet.IsFailure)
        {
            return topographySet.Error;
        }

        return new Checked(morphologySet.Value, topographySet.Value);
    }

    public static void Apply(Community community, Checked sets, DateTimeOffset now)
    {
        if (sets.Morphology.Touched)
        {
            community.SetValueSet(ValueSetKind.Morphology, sets.Morphology.Id, now);
        }

        if (sets.Topography.Touched)
        {
            community.SetValueSet(ValueSetKind.Topography, sets.Topography.Id, now);
        }
    }
}

// Version: the community's settings version, which a change names (the same counter as EditCommunity).
public sealed record CommunityValueSetsDto(int Version, string? Morphology, string? Topography, string EffectiveMorphology, string EffectiveTopography)
{
    public static CommunityValueSetsDto Of(Community community)
    {
        var choice = ValueSetChoiceDto.Of(community);
        return new(community.Version, choice.Morphology, choice.Topography, choice.EffectiveMorphology, choice.EffectiveTopography);
    }
}

public sealed record GetCommunityValueSets(Guid CommunityId) : IQuery<Result<CommunityValueSetsDto, Error>>;

public static class GetCommunityValueSetsHandler
{
    public static async Task<Result<CommunityValueSetsDto, Error>> Handle(GetCommunityValueSets query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.EditCommunity, query.CommunityId, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var community = await db.Communities.AsNoTracking().SingleOrDefaultAsync(c => c.Id == query.CommunityId, ct);
        return community is null ? CommunityErrors.NotFound(query.CommunityId) : CommunityValueSetsDto.Of(community);
    }
}

// Only the two value sets. Null leaves one as it is, "" returns it to the default (as in EditCommunity). Stale version: 409.
public sealed record SetCommunityValueSets(Guid CommunityId, int? Version, string? Morphology, string? Topography);

public static class SetCommunityValueSetsHandler
{
    public static async Task<Result<CommunityValueSetsDto, Error>> Handle(
        SetCommunityValueSets command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        IValueSetCatalog catalog,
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

        if (command.Version is null)
        {
            return ConcurrencyErrors.VersionRequired;
        }

        if (command.Version != community.Version)
        {
            return ConcurrencyErrors.Stale;
        }

        var sets = CommunityValueSets.Check(catalog, community, command.Morphology, command.Topography);
        if (sets.IsFailure)
        {
            return sets.Error;
        }

        CommunityValueSets.Apply(community, sets.Value, clock.UtcNow);
        return CommunityValueSetsDto.Of(community);
    }
}
