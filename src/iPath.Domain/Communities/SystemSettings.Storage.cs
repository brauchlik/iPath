using System.Text.Json;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// STORE1: a storage profile made in the admin area (the profiles of the environment, Files:Profiles:*, are not stored here). Fields: the
// non-secret settings of the type by name (root folder, root folder id, user to act as, ...). SecretProtected is Data Protection output, never the
// secret itself (the Google service account key); null when the type has none or none was entered.
public sealed record StorageProfileData(string Id, string Type, IReadOnlyDictionary<string, string> Fields, string? SecretProtected, DateTimeOffset? SecretSetOn)
{
    // The generated print of a record would list the protected secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id).Append(", Type = ").Append(Type);
        return true;
    }
}

// What the audit keeps of a change: the profile, the type and the NAMES of the changed fields; "Secret" is a name, never a value.
// Action: Added, Changed, Removed.
public sealed record StorageProfileChanged(string ProfileId, string Type, string Action, IReadOnlyList<string> Fields, bool SecretChanged, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed record StorageDefaultChanged(string? OldProfile, string? NewProfile, DateTimeOffset OccurredOn) : IDomainEvent;

public sealed partial class SystemSettings
{
    public const int MaxStorageProfiles = 20;

    private static readonly JsonSerializerOptions StorageJson = new(JsonSerializerDefaults.Web);

    // The profiles made in the admin area; the profiles of the environment are the caller's to add.
    public IReadOnlyList<StorageProfileData> GetStorageProfiles()
    {
        if (string.IsNullOrWhiteSpace(Settings.StorageProfilesJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<StorageProfileData>>(Settings.StorageProfilesJson, StorageJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // Null: the Files:DefaultProfile of the environment decides.
    public string? GetDefaultStorageProfile() => Settings.DefaultStorageProfile;

    // Adds or replaces the profile of that id. fieldsChanged: the names of what differs from the stored profile (all of them when it is new).
    public void SaveStorageProfile(StorageProfileData profile, IReadOnlyList<string> fieldsChanged, bool secretChanged, DateTimeOffset now)
    {
        var profiles = GetStorageProfiles().ToList();
        var index = profiles.FindIndex(p => p.Id == profile.Id);
        var isNew = index < 0;
        if (!isNew && fieldsChanged.Count == 0 && !secretChanged && profiles[index].Type == profile.Type)
        {
            return;
        }

        if (isNew)
        {
            profiles.Add(profile);
        }
        else
        {
            profiles[index] = profile;
        }

        Raise(new StorageProfileChanged(profile.Id, profile.Type, isNew ? "Added" : "Changed", fieldsChanged, secretChanged, now));
        Settings = Settings with { StorageProfilesJson = JsonSerializer.Serialize(profiles.OrderBy(p => p.Id, StringComparer.Ordinal), StorageJson) };
    }

    public bool RemoveStorageProfile(string id, DateTimeOffset now)
    {
        var profiles = GetStorageProfiles().ToList();
        var removed = profiles.Find(p => p.Id == id);
        if (removed is null)
        {
            return false;
        }

        profiles.Remove(removed);
        Raise(new StorageProfileChanged(id, removed.Type, "Removed", [], removed.SecretProtected is not null, now));
        Settings = Settings with { StorageProfilesJson = profiles.Count == 0 ? null : JsonSerializer.Serialize(profiles, StorageJson) };
        return true;
    }

    public void SetDefaultStorageProfile(string? id, DateTimeOffset now)
    {
        if (id == Settings.DefaultStorageProfile)
        {
            return;
        }

        Raise(new StorageDefaultChanged(Settings.DefaultStorageProfile, id, now));
        Settings = Settings with { DefaultStorageProfile = id };
    }
}

public static class StorageErrors
{
    public static readonly Error IdInvalid = Error.Validation("Storage.IdInvalid", "id", $"A profile id is lower-case letters, digits and '-', at most {Cases.CaseImage.StorageProfileIdMaxLength} characters.");

    public static readonly Error IdReserved = Error.Validation("Storage.IdReserved", "id", "This id is reserved.");

    public static readonly Error TypeUnknown = Error.Validation("Storage.TypeUnknown", "type", "This is not a known storage type.");

    public static readonly Error NotFound = Error.NotFound("Storage.NotFound", "There is no such storage profile.");

    public static readonly Error FromConfiguration = Error.Conflict("Storage.FromConfiguration", "This profile comes from the server configuration; change it there.");

    public static readonly Error ExistsInConfiguration = Error.Conflict("Storage.ExistsInConfiguration", "A profile with this id exists in the server configuration.");

    public static readonly Error TooMany = Error.Validation("Storage.TooMany", "id", $"At most {SystemSettings.MaxStorageProfiles} profiles can be made here.");

    public static readonly Error TypeChanged = Error.Validation("Storage.TypeChanged", "type", "The type of a profile cannot change; make a new profile.");

    public static readonly Error SecretRequired = Error.Validation("Storage.SecretRequired", "secret", "This type needs its key or secret.");

    public static readonly Error SecretBoth = Error.Validation("Storage.SecretBoth", "secret", "Send a new secret or clear it, not both.");

    public static readonly Error SecretNotUsed = Error.Validation("Storage.SecretNotUsed", "secret", "This type has no secret.");

    public static readonly Error DefaultUnknown = Error.Validation("Storage.DefaultUnknown", "profileId", "The default must be a profile that exists and is ready.");

    public static readonly Error DefaultNeedsPlacement = Error.Validation("Storage.DefaultNeedsPlacement", "profileId", "This type stores files by community, group and case; it can be chosen for communities, not as the server default.");

    public static readonly Error DefaultRemoval = Error.Conflict("Storage.IsDefault", "The default profile cannot be removed; choose another default first.");

    public static readonly Error CommunityNotFound = Error.Validation("Storage.CommunityNotFound", "communityIds", "One of the communities does not exist.");

    // The counts are named, in the text and as members of the problem answer.
    public static Error InUse(string what, int blobs, int communities) => new(
        ErrorType.Conflict,
        "Storage.InUse",
        $"{what}: {blobs} stored file(s) and {communities} communit{(communities == 1 ? "y" : "ies")} use this profile. Files are not moved by this change; move them first or leave the profile as it is.",
        Data: new Dictionary<string, object?> { ["blobs"] = blobs, ["communities"] = communities });

    // An upload that the store could not keep (Drive limits, quota, down): the reason is a stable code, the text is safe to show.
    public static Error WriteFailed(string reason, string message) => Error.Unavailable("Storage.WriteFailed", $"{message} ({reason})");

    // A field name of the type is wrong: its own code, the field in the validation answer.
    public static Error Field(string field, string description) => Error.Validation("Storage.Field", field, description);
}
