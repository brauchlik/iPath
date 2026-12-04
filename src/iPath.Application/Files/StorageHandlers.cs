using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Files;

// STORE1: the storage profiles in the admin area (Admin > System > Storage). System admins only (ManageStorage). Nothing here returns a secret: the
// DTOs have no field for it, only SecretSet / SecretSetOn / SecretUnreadable. Saving a profile, removing one, choosing the default and checking a
// draft are sensitive functions (the verified session, ADMIN2FA1); reading, checking a saved profile and assigning communities are not.
public sealed record StorageFieldDto(string Name, bool Required, string Kind, int MaxLength);

public sealed record StorageTypeDto(string Name, IReadOnlyList<StorageFieldDto> Fields, bool HasSecret, bool NeedsPlacement, IReadOnlyList<string> LocationFields);

public sealed record StorageCommunityDto(Guid Id, string Name);

// Source: "configuration" (Files:Profiles:*, read-only here) or "settings" (made in the admin area). Status: "ready", or the reason the profile cannot be
// used now ("SecretUnreadable", "TypeUnknown", "SecretMissing"). Blobs: stored files that name the profile. Communities: those that chose it.
public sealed record StorageProfileDto(
    string Id,
    string Type,
    string Source,
    IReadOnlyDictionary<string, string> Fields,
    bool SecretSet,
    DateTimeOffset? SecretSetOn,
    bool SecretUnreadable,
    string Status,
    bool IsDefault,
    bool CanBeDefault,
    int Blobs,
    IReadOnlyList<StorageCommunityDto> Communities,
    StorageSyncStatus? Sync = null,
    StorageUploadsDto? Uploads = null);

// STORE4: the originals saved in the local spool that the background upload has not stored in the profile yet. Pending: all of them (failed ones included);
// OldestOn: when the oldest was uploaded to iPath (the UI shows its age); Failed: those flagged after repeated failures (the file stays in the spool and is retried slowly).
public sealed record StorageUploadsDto(int Pending, DateTimeOffset? OldestOn, int Failed)
{
    public static readonly StorageUploadsDto None = new(0, null, 0);
}

// AllCommunities: what the multi-select of the profile editor offers, with the profile each one has now (null: the server default).
public sealed record StorageCommunityChoiceDto(Guid Id, string Name, string? StorageProfile);

public sealed record StorageSettingsDto(
    IReadOnlyList<StorageProfileDto> Profiles,
    string DefaultProfile,
    string DefaultSource,
    IReadOnlyList<StorageTypeDto> Types,
    IReadOnlyList<StorageCommunityChoiceDto> AllCommunities,
    string Version);

public sealed record StorageCheckDto(bool Ok, string Reason, string? Message);

public static class StorageProfileRules
{
    public const string Ready = "ready";

    public const string SourceConfiguration = "configuration";

    public const string SourceSettings = "settings";

    // The reason a stored profile cannot be used now, or null. The key ring that protected its secret may be gone; the type may be one this build lacks.
    public static string? UnavailableReason(IStorageProfileType? type, StorageProfileData data, ISecretProtector protector)
    {
        if (type is null)
        {
            return "TypeUnknown";
        }

        if (!type.HasSecret)
        {
            return null;
        }

        return data.SecretProtected is null ? "SecretMissing" : protector.Unprotect(data.SecretProtected) is null ? "SecretUnreadable" : null;
    }

    public static string? EffectiveDefault(SystemSettings? row, IStorageProfiles profiles) => row?.GetDefaultStorageProfile() ?? profiles.ConfigurationDefault;
}

public static class StorageView
{
    // The page as it is NOW: from the row (also a row changed by this request and not saved yet), the environment's profiles and the database's counts.
    public static async Task<StorageSettingsDto> BuildAsync(IAppDbContext db, IStorageProfiles profiles, ISecretProtector protector, SystemSettings? row, string version, CancellationToken ct)
    {
        var blobCounts = await db.CaseImages.AsNoTracking().GroupBy(i => i.StorageProfileId).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Id, g => g.Count, ct);
        var uploads = await db.PendingUploads.AsNoTracking().GroupBy(p => p.StorageProfileId)
            .Select(g => new { Id = g.Key, Pending = g.Count(), Oldest = g.Min(p => p.CreatedOn), Failed = g.Count(p => p.FailedOn != null) })
            .ToDictionaryAsync(g => g.Id, g => new StorageUploadsDto(g.Pending, g.Oldest, g.Failed), ct);
        var communities = await db.Communities.AsNoTracking().OrderBy(c => c.Name).Select(c => new StorageCommunityChoiceDto(c.Id, c.Name, c.Settings.StorageProfile)).ToListAsync(ct);
        var types = profiles.Types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        var defaultId = StorageProfileRules.EffectiveDefault(row, profiles)!;
        var list = new List<StorageProfileDto>();
        foreach (var configured in profiles.ConfigurationProfiles)
        {
            types.TryGetValue(configured.Type, out var type);
            list.Add(Dto(configured.Id, configured.Type, StorageProfileRules.SourceConfiguration, configured.Fields, null, type is null ? "TypeUnknown" : null, type, defaultId, blobCounts, communities, await profiles.SyncStatusAsync(configured.Id, configured.Type, ct), uploads.GetValueOrDefault(configured.Id) ?? StorageUploadsDto.None));
        }

        foreach (var stored in row?.GetStorageProfiles() ?? [])
        {
            types.TryGetValue(stored.Type, out var type);
            list.Add(Dto(stored.Id, stored.Type, StorageProfileRules.SourceSettings, stored.Fields, stored, StorageProfileRules.UnavailableReason(type, stored, protector), type, defaultId, blobCounts, communities, await profiles.SyncStatusAsync(stored.Id, stored.Type, ct), uploads.GetValueOrDefault(stored.Id) ?? StorageUploadsDto.None));
        }

        return new StorageSettingsDto(
            [.. list.OrderBy(p => p.Id, StringComparer.Ordinal)],
            defaultId,
            row?.GetDefaultStorageProfile() is not null ? "settings" : "configuration",
            [.. profiles.Types.Select(t => new StorageTypeDto(t.Name, [.. t.Fields.Select(f => new StorageFieldDto(f.Name, f.Required, f.Kind.ToString(), f.MaxLength))], t.HasSecret, t.NeedsPlacement, t.LocationFields))],
            communities,
            version);
    }

    private static StorageProfileDto Dto(
        string id,
        string typeName,
        string source,
        IReadOnlyDictionary<string, string> fields,
        StorageProfileData? stored,
        string? unavailable,
        IStorageProfileType? type,
        string defaultId,
        IReadOnlyDictionary<string, int> blobCounts,
        IReadOnlyList<StorageCommunityChoiceDto> communities,
        StorageSyncStatus? sync,
        StorageUploadsDto? uploads) =>
        new(
            id,
            typeName,
            source,
            fields,
            stored?.SecretProtected is not null,
            stored?.SecretSetOn,
            unavailable == "SecretUnreadable",
            unavailable ?? StorageProfileRules.Ready,
            id == defaultId,
            unavailable is null && type is { NeedsPlacement: false },
            blobCounts.GetValueOrDefault(id),
            [.. communities.Where(c => c.StorageProfile == id).Select(c => new StorageCommunityDto(c.Id, c.Name))],
            sync,
            uploads);

    internal static async Task<(int Blobs, int Communities)> UsageAsync(IAppDbContext db, string profileId, CancellationToken ct) =>
        (await db.CaseImages.AsNoTracking().CountAsync(i => i.StorageProfileId == profileId, ct),
            await db.Communities.AsNoTracking().CountAsync(c => c.Settings.StorageProfile == profileId, ct));
}

public sealed record GetStorageSettings : IQuery<Result<StorageSettingsDto, Error>>;

public static class GetStorageSettingsHandler
{
    public static async Task<Result<StorageSettingsDto, Error>> Handle(
        GetStorageSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return await StorageView.BuildAsync(db, profiles, protector, row, row?.Version ?? VersionToken.Of(default), ct);
    }
}

// Add or replace one profile. Fields: every field of the type (a missing one is empty). Secret: null keeps the stored one, a text replaces it; ClearSecret
// drops it. The secret is write-only: the print of this record hides it.
public sealed record SaveStorageProfile(string Id, string? Version, string? Type, IReadOnlyDictionary<string, string>? Fields, string? Secret, bool ClearSecret)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Type = ").Append(Type);
        return true;
    }
}

public static class SaveStorageProfileHandler
{
    public static async Task<Result<StorageSettingsDto, Error>> Handle(
        SaveStorageProfile command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        var id = command.Id;
        if (!iPath.Domain.Cases.CaseImage.IsValidStorageProfileId(id))
        {
            return StorageErrors.IdInvalid;
        }

        if (profiles.IsReserved(id))
        {
            return StorageErrors.IdReserved;
        }

        if (profiles.ConfigurationProfiles.Any(p => p.Id == id))
        {
            return StorageErrors.ExistsInConfiguration;
        }

        var type = profiles.Types.FirstOrDefault(t => t.Name == command.Type);
        if (type is null)
        {
            return StorageErrors.TypeUnknown;
        }

        var stored = row?.GetStorageProfiles().FirstOrDefault(p => p.Id == id);
        if (stored is not null && stored.Type != type.Name)
        {
            return StorageErrors.TypeChanged;
        }

        if (stored is null && (row?.GetStorageProfiles().Count ?? 0) >= SystemSettings.MaxStorageProfiles)
        {
            return StorageErrors.TooMany;
        }

        var normalized = type.Normalize(command.Fields ?? new Dictionary<string, string>());
        if (normalized.IsFailure)
        {
            return normalized.Error;
        }

        if (command.ClearSecret && command.Secret is not null)
        {
            return StorageErrors.SecretBoth;
        }

        if (!type.HasSecret && (command.Secret is not null || command.ClearSecret))
        {
            return StorageErrors.SecretNotUsed;
        }

        var protectedSecret = stored?.SecretProtected;
        var setOn = stored?.SecretSetOn;
        var secretChanged = false;
        if (command.Secret is { } plain)
        {
            var valid = type.ValidateSecret(plain);
            if (valid.IsFailure)
            {
                return valid.Error;
            }

            protectedSecret = protector.Protect(plain);
            setOn = clock.UtcNow;
            secretChanged = true;
        }
        else if (command.ClearSecret)
        {
            protectedSecret = null;
            setOn = null;
            secretChanged = stored?.SecretProtected is not null;
        }

        if (type.HasSecret && protectedSecret is null)
        {
            return StorageErrors.SecretRequired;
        }

        var changedFields = stored is null
            ? normalized.Value.Keys.ToList()
            : normalized.Value.Where(f => !stored.Fields.TryGetValue(f.Key, out var was) || was != f.Value).Select(f => f.Key).ToList();

        // Where the files are cannot change while anything points here (the admin moves nothing in STORE1).
        if (stored is not null && changedFields.Intersect(type.LocationFields).Any())
        {
            var (blobs, communities) = await StorageView.UsageAsync(db, id, ct);
            if (blobs > 0 || communities > 0)
            {
                return StorageErrors.InUse("The location cannot change", blobs, communities);
            }
        }

        // Another stored profile of the same file-system root is the caller type's concern (Normalize cannot see the others); same-root clashes are checked here.
        if (type.LocationFields.Count > 0 && row?.GetStorageProfiles() is { } others)
        {
            var location = string.Join('\n', type.LocationFields.Select(f => normalized.Value.GetValueOrDefault(f, string.Empty)));
            if (others.Any(o => o.Id != id && o.Type == type.Name && string.Join('\n', type.LocationFields.Select(f => o.Fields.GetValueOrDefault(f, string.Empty))) == location)
                || profiles.ConfigurationProfiles.Any(o => o.Type == type.Name && string.Join('\n', type.LocationFields.Select(f => o.Fields.GetValueOrDefault(f, string.Empty))) == location))
            {
                return StorageErrors.Field(type.LocationFields[0], "Another profile already uses this location.");
            }
        }

        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        row.SaveStorageProfile(new StorageProfileData(id, type.Name, normalized.Value, protectedSecret, setOn), changedFields, secretChanged, clock.UtcNow);
        if (isNew)
        {
            db.SystemSettings.Add(row);
        }

        var changed = isNew || row.DomainEvents.Count > 0;
        return await StorageView.BuildAsync(db, profiles, protector, row, changed ? VersionToken.Of(clock.UtcNow) : row.Version, ct);
    }
}

public sealed record RemoveStorageProfile(string Id, string? Version);

public static class RemoveStorageProfileHandler
{
    public static async Task<Result<StorageSettingsDto, Error>> Handle(
        RemoveStorageProfile command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        if (profiles.ConfigurationProfiles.Any(p => p.Id == command.Id))
        {
            return StorageErrors.FromConfiguration;
        }

        if (row is null || row.GetStorageProfiles().All(p => p.Id != command.Id))
        {
            return StorageErrors.NotFound;
        }

        if (StorageProfileRules.EffectiveDefault(row, profiles) == command.Id)
        {
            return StorageErrors.DefaultRemoval;
        }

        var (blobs, communities) = await StorageView.UsageAsync(db, command.Id, ct);
        if (blobs > 0 || communities > 0)
        {
            return StorageErrors.InUse("The profile cannot be removed", blobs, communities);
        }

        row.RemoveStorageProfile(command.Id, clock.UtcNow);
        return await StorageView.BuildAsync(db, profiles, protector, row, VersionToken.Of(clock.UtcNow), ct);
    }
}

// ProfileId null: back to the default of the server configuration.
public sealed record SetDefaultStorageProfile(string? ProfileId, string? Version);

public static class SetDefaultStorageProfileHandler
{
    public static async Task<Result<StorageSettingsDto, Error>> Handle(
        SetDefaultStorageProfile command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        var choice = string.IsNullOrWhiteSpace(command.ProfileId) ? null : command.ProfileId.Trim();
        if (choice is not null)
        {
            var found = Find(profiles, row, protector, choice);
            if (found is null || found.Value.Unavailable is not null)
            {
                return StorageErrors.DefaultUnknown;
            }

            if (found.Value.Type.NeedsPlacement)
            {
                return StorageErrors.DefaultNeedsPlacement;
            }
        }

        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        row.SetDefaultStorageProfile(choice, clock.UtcNow);
        if (isNew)
        {
            db.SystemSettings.Add(row);
        }

        var changed = isNew || row.DomainEvents.Count > 0;
        return await StorageView.BuildAsync(db, profiles, protector, row, changed ? VersionToken.Of(clock.UtcNow) : row.Version, ct);
    }

    // A profile of the environment or a stored one, with the reason it is not usable (null: ready).
    internal static (IStorageProfileType Type, string? Unavailable)? Find(IStorageProfiles profiles, SystemSettings? row, ISecretProtector protector, string id)
    {
        if (profiles.ConfigurationProfiles.FirstOrDefault(p => p.Id == id) is { } configured)
        {
            var type = profiles.Types.FirstOrDefault(t => t.Name == configured.Type);
            return type is null ? null : (type, null);
        }

        if (row?.GetStorageProfiles().FirstOrDefault(p => p.Id == id) is { } stored)
        {
            var type = profiles.Types.FirstOrDefault(t => t.Name == stored.Type);
            return type is null ? null : (type, StorageProfileRules.UnavailableReason(type, stored, protector));
        }

        return null;
    }
}

// The communities that use the profile, as the system admin wants them (the multi-select of the profile's editor): every listed community gets this profile, a
// community that had it and is not listed goes back to the server default. It writes the communities' own storageProfile (the community edit page shows the same
// truth); new uploads go where the community says, files already stored stay where they are and stay readable. Two communities may share a profile.
public sealed record SetStorageProfileCommunities(string ProfileId, IReadOnlyList<Guid>? CommunityIds);

public static class SetStorageProfileCommunitiesHandler
{
    public static async Task<Result<StorageSettingsDto, Error>> Handle(
        SetStorageProfileCommunities command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var found = SetDefaultStorageProfileHandler.Find(profiles, row, protector, command.ProfileId);
        if (found is null)
        {
            return StorageErrors.NotFound;
        }

        if (found.Value.Unavailable is not null)
        {
            return StorageErrors.DefaultUnknown;
        }

        var wanted = (command.CommunityIds ?? []).Distinct().ToList();
        var communities = await db.Communities.Where(c => wanted.Contains(c.Id) || c.Settings.StorageProfile == command.ProfileId).ToListAsync(ct);
        if (wanted.Any(id => communities.All(c => c.Id != id)))
        {
            return StorageErrors.CommunityNotFound;
        }

        foreach (var community in communities)
        {
            community.SetStorageProfile(wanted.Contains(community.Id) ? command.ProfileId : null, clock.UtcNow);
        }

        // Counts are read from the database after the changes are tracked but before they are saved: the answer is built from the new assignment.
        var view = await StorageView.BuildAsync(db, profiles, protector, row, row?.Version ?? VersionToken.Of(default), ct);
        var assigned = communities.Where(c => wanted.Contains(c.Id)).Select(c => new StorageCommunityDto(c.Id, c.Name)).OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        var assignedIds = assigned.Select(c => c.Id).ToHashSet();
        var changedIds = communities.Select(c => c.Id).ToHashSet();
        return view with
        {
            Profiles = [.. view.Profiles.Select(p => p.Id == command.ProfileId ? p with { Communities = assigned } : p with { Communities = [.. p.Communities.Where(c => !assignedIds.Contains(c.Id))] })],
            AllCommunities = [.. view.AllCommunities.Select(c => changedIds.Contains(c.Id) ? c with { StorageProfile = assignedIds.Contains(c.Id) ? command.ProfileId : null } : c)],
        };
    }
}

// A profile as saved (or of the environment): the check uses the stored secret.
public sealed record CheckStorageProfile(string Id);

public static class CheckStorageProfileHandler
{
    public static async Task<Result<StorageCheckDto, Error>> Handle(
        CheckStorageProfile command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (profiles.ConfigurationProfiles.FirstOrDefault(p => p.Id == command.Id) is { } configured)
        {
            return ToDto(await profiles.CheckAsync(configured.Type, configured.Id, configured.Fields, null, ct));
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (row?.GetStorageProfiles().FirstOrDefault(p => p.Id == command.Id) is not { } stored)
        {
            return StorageErrors.NotFound;
        }

        return await CheckStoredAsync(profiles, protector, stored, stored.Fields, stored.Type, ct);
    }

    internal static async Task<StorageCheckDto> CheckStoredAsync(IStorageProfiles profiles, ISecretProtector protector, StorageProfileData stored, IReadOnlyDictionary<string, string> fields, string type, CancellationToken ct)
    {
        string? secret = null;
        if (stored.SecretProtected is { } protectedSecret)
        {
            secret = protector.Unprotect(protectedSecret);
            if (secret is null)
            {
                return new StorageCheckDto(false, "SecretUnreadable", "The stored key cannot be read any more (the key ring changed). Enter it again.");
            }
        }

        return ToDto(await profiles.CheckAsync(type, stored.Id, fields, secret, ct));
    }

    internal static StorageCheckDto ToDto(StorageCheckResult result) => new(result.Ok, result.Reason, result.Message);
}

// A profile as it is typed in the editor, not saved yet (or changed): checked with the secret typed, else with the stored one of the same profile.
// Sensitive: it makes the server write to a place the caller names.
public sealed record CheckStorageDraft(string Id, string? Type, IReadOnlyDictionary<string, string>? Fields, string? Secret)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Type = ").Append(Type);
        return true;
    }
}

public static class CheckStorageDraftHandler
{
    public static async Task<Result<StorageCheckDto, Error>> Handle(
        CheckStorageDraft command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        IStorageProfiles profiles,
        ISecretProtector protector,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageStorage, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        var type = profiles.Types.FirstOrDefault(t => t.Name == command.Type);
        if (type is null)
        {
            return StorageErrors.TypeUnknown;
        }

        var fields = type.Normalize(command.Fields ?? new Dictionary<string, string>());
        if (fields.IsFailure)
        {
            return fields.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var stored = row?.GetStorageProfiles().FirstOrDefault(p => p.Id == command.Id && p.Type == type.Name);
        if (command.Secret is { } typed)
        {
            var valid = type.ValidateSecret(typed);
            if (valid.IsFailure)
            {
                return valid.Error;
            }

            return CheckStorageProfileHandler.ToDto(await profiles.CheckAsync(type.Name, command.Id, fields.Value, typed, ct));
        }

        if (stored is not null)
        {
            return await CheckStorageProfileHandler.CheckStoredAsync(profiles, protector, stored, fields.Value, type.Name, ct);
        }

        return type.HasSecret ? StorageErrors.SecretRequired : CheckStorageProfileHandler.ToDto(await profiles.CheckAsync(type.Name, command.Id, fields.Value, null, ct));
    }
}
