using iPath.Domain.Common;

namespace iPath.Application.Files;

// STORE1: storage profile types (the open registry) and what the admin area needs of the live profiles. A type is one class that knows its
// fields, how to check them and how to make the adapter (IBlobStore); a new type (S3, STORE2) is one more registration, nothing else changes.
public enum StorageFieldKind
{
    Text,

    // An absolute path on the server.
    Path,

    // STORE3: a switch, stored as "true" or "false"; a profile saved before the field existed reads as the field's default (on).
    Flag,
}

// One non-secret field of a type. The name is the key in the stored fields and in the API; the UI looks its label up by type and name.
public sealed record StorageFieldInfo(string Name, bool Required, StorageFieldKind Kind = StorageFieldKind.Text, int MaxLength = 500);

// What a type needs to make its adapter: the non-secret fields and the plain secret (null when the type has none). Never logged: the record's print hides the secret.
public sealed record StorageProfileConfig(string Id, IReadOnlyDictionary<string, string> Fields, string? Secret)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }
}

public interface IStorageProfileType
{
    // "FileSystem", "GoogleDrive", ...
    string Name { get; }

    IReadOnlyList<StorageFieldInfo> Fields { get; }

    // The type has one write-only secret (the service account key); the admin editor shows a field for it.
    bool HasSecret { get; }

    // The store keeps its files by community, group and case, readable by people (Google Drive): it needs a BlobPlacement for every write and is not
    // offered as the server default (imports and seeds write without a case).
    bool NeedsPlacement { get; }

    // Fields that say WHERE files are: while a blob row names the profile, changing one is refused (the admin moves nothing in STORE1).
    IReadOnlyList<string> LocationFields { get; }

    // The fields as they will be stored (trimmed, normalised), or what is wrong with them. Every field of Fields, no others.
    Result<IReadOnlyDictionary<string, string>, Error> Normalize(IReadOnlyDictionary<string, string> fields);

    // Called only for a new secret.
    Result<Unit, Error> ValidateSecret(string secret);

    IBlobStore Create(StorageProfileConfig config);

    // STORE3: whether the profile keeps a case.json backup next to the files of every case (only a type with a readable layout can).
    bool WritesCaseJson(IReadOnlyDictionary<string, string> fields) => false;
}

// A store that can check itself better than "write, read, delete": the answer names the reason (key invalid, delegation missing, folder not found).
public interface IStorageSelfCheck
{
    Task<StorageCheckResult> CheckAsync(CancellationToken ct);
}

// Reason: a stable code (Ok, Failed, WriteFailed, ReadMismatch, KeyInvalid, DelegationMissing, FolderNotFound, FolderNotWritable, Unavailable, NotConfigured ...);
// Message: one line for the admin, never a secret, key or token.
public sealed record StorageCheckResult(bool Ok, string Reason, string? Message = null)
{
    public static readonly StorageCheckResult Success = new(true, "Ok");

    public static StorageCheckResult Failure(string reason, string? message = null) => new(false, reason, message);
}

// A store failed in a way the admin can act on. Reason is a stable code, the message is safe to show and to log (no key, token or secret).
public class StorageException(string reason, string message, bool retryable = false, Exception? inner = null) : IOException(message, inner)
{
    public string Reason => reason;

    public bool Retryable => retryable;
}

// A type with work that follows the application's changes (Google Drive renames its folders when a community, group or case is renamed): how far it is.
// Pending: renames and removals waiting; Failed: those that failed and are retried; LastError: a code, never a secret.
public sealed record StorageSyncStatus(int Pending, int Failed, string? LastError);

public interface IStorageProfileStatus
{
    string Type { get; }

    Task<StorageSyncStatus> StatusAsync(string profileId, CancellationToken ct);
}

// A profile of the environment (Files:Profiles:*): shown, never changed in the admin area.
public sealed record ConfiguredStorageProfile(string Id, string Type, IReadOnlyDictionary<string, string> Fields);

// The live profiles as the admin area sees them. Implemented by the catalog in Infrastructure; BlobStorage reads the same snapshot.
public interface IStorageProfiles
{
    IReadOnlyList<IStorageProfileType> Types { get; }

    IReadOnlyList<ConfiguredStorageProfile> ConfigurationProfiles { get; }

    // Files:DefaultProfile (or "local").
    string ConfigurationDefault { get; }

    // Ids the admin cannot use for a profile (the legacy image share).
    bool IsReserved(string profileId);

    // After a committed save of the settings (AppDbContext) and after the admin changed them: the next read of the profile set loads it again.
    void Invalidate();

    // Null: the profile is in use as it is stored; else the reason it cannot be used now (its secret cannot be read, its type is unknown here).
    string? UnavailableReason(string profileId);

    // Null for a type without follow-up work.
    Task<StorageSyncStatus?> SyncStatusAsync(string profileId, string type, CancellationToken ct);

    // The profile (not saved yet, or as saved) checked: authenticate, write a tiny object, read it, delete it.
    Task<StorageCheckResult> CheckAsync(string type, string profileId, IReadOnlyDictionary<string, string> fields, string? secret, CancellationToken ct);
}

// STORE1 Drive: where a file belongs by name, for a store that keeps a readable layout. The names are as they are now; renames follow later.
public sealed record BlobPlacement(Guid CommunityId, string CommunityName, Guid GroupId, string GroupName, Guid CaseId, string CaseTitle, DateTimeOffset CaseDate, string FileName);

// A store with a readable layout (NeedsPlacement). A write without placement is refused by BlobStorage; the plain WriteAsync of IBlobStore throws.
public interface IPlacedBlobStore : IBlobStore
{
    Task<BlobWritten> WriteAsync(string key, BlobPlacement placement, Stream content, CancellationToken ct);
}

// STORE4: a store that can say, without reading the file, whether it already holds a key (the Drive index). The upload job asks before it sends, so a crash between
// "the profile confirmed" and "the row was cleared" never makes a second upload.
public interface IBlobPresence
{
    Task<BlobWritten?> FindAsync(string key, CancellationToken ct);
}
