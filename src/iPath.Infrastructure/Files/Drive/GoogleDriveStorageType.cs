using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using iPath.Application.Files;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files.Drive;

// Makes the Drive client of a profile. The one place that touches Google's credential classes, so the tests replace it with a client that talks to a fake handler.
public interface IDriveClientFactory
{
    DriveService Create(string serviceAccountKeyJson, string userToActAs);
}

// A service account key with domain-wide delegation: the signed request asks Google for a token for the named Workspace user, scope Drive.
public sealed class GoogleDriveClientFactory : IDriveClientFactory
{
    public DriveService Create(string serviceAccountKeyJson, string userToActAs)
    {
        var credential = CredentialFactory.FromJson<ServiceAccountCredential>(serviceAccountKeyJson)
            .ToGoogleCredential()
            .CreateScoped(DriveService.Scope.Drive)
            .CreateWithUser(userToActAs);
        return new DriveService(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = "iPath", GZipEnabled = false });
    }
}

// The "GoogleDrive" profile type (STORE1). Fields: userToActAs (the Workspace user the service account acts as) and rootFolderId (a folder that user may write into).
// Secret: the service account JSON key, write-only. The adapter keeps files by community, group and case, readable in Drive (NeedsPlacement), behind the
// whole-file cache; so the type is not offered as the server default.
public sealed partial class GoogleDriveStorageType(
    BlobCache cache,
    UploadSpool spool,
    DriveIndex index,
    IDriveClientFactory clients,
    DriveStoreOptions options,
    ThrottledLog throttle,
    TimeProvider time,
    ILoggerFactory loggers) : IStorageProfileType
{
    public const string TypeName = "GoogleDrive";
    public const string UserField = "userToActAs";
    public const string RootField = "rootFolderId";
    public const string CaseJsonField = "writeCaseJson";
    public const int KeyMaxLength = 20_000;

    private static readonly StorageFieldInfo[] FieldList =
        [new(UserField, Required: true, MaxLength: 200), new(RootField, Required: true, MaxLength: 120), new(CaseJsonField, Required: false, StorageFieldKind.Flag, MaxLength: 5)];

    public string Name => TypeName;

    public IReadOnlyList<StorageFieldInfo> Fields => FieldList;

    public bool HasSecret => true;

    public bool NeedsPlacement => true;

    public IReadOnlyList<string> LocationFields { get; } = [RootField];

    public Result<IReadOnlyDictionary<string, string>, Error> Normalize(IReadOnlyDictionary<string, string> fields)
    {
        var user = fields.GetValueOrDefault(UserField)?.Trim();
        if (string.IsNullOrEmpty(user) || !EmailAddress.IsValid(user))
        {
            return StorageErrors.Field(UserField, "Enter the e-mail address of the Workspace user the service account acts as.");
        }

        var root = fields.GetValueOrDefault(RootField)?.Trim();
        if (string.IsNullOrEmpty(root) || !FolderId().IsMatch(root))
        {
            return StorageErrors.Field(RootField, "Enter the id of the root folder (the last part of the folder's address in Drive).");
        }

        return new Dictionary<string, string> { [UserField] = user, [RootField] = root, [CaseJsonField] = WritesCaseJson(fields) ? "true" : "false" };
    }

    // STORE3: on unless the field says "false" (default on for Drive profiles, also for those saved before the field existed).
    public bool WritesCaseJson(IReadOnlyDictionary<string, string> fields) => !string.Equals(fields.GetValueOrDefault(CaseJsonField)?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

    // The shape of a service account key, nothing is sent anywhere: type, client e-mail, private key, and a token address at Google.
    public Result<Unit, Error> ValidateSecret(string secret)
    {
        if (secret.Length is 0 or > KeyMaxLength)
        {
            return StorageErrors.Field("secret", "Paste the service account key (the JSON file Google gave you).");
        }

        try
        {
            using var document = JsonDocument.Parse(secret);
            var root = document.RootElement;
            var tokenUri = root.TryGetProperty("token_uri", out var uri) && uri.ValueKind == JsonValueKind.String ? uri.GetString() : null;
            if (root.ValueKind != JsonValueKind.Object
                || root.TryGetProperty("type", out var type) is false || type.GetString() != "service_account"
                || root.TryGetProperty("client_email", out var email) is false || string.IsNullOrWhiteSpace(email.GetString())
                || root.TryGetProperty("private_key", out var key) is false || key.GetString()?.Contains("PRIVATE KEY", StringComparison.Ordinal) != true)
            {
                return StorageErrors.Field("secret", "This is not a service account key: it needs type, client_email and private_key.");
            }

            if (tokenUri is not null && !(Uri.TryCreate(tokenUri, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps && (parsed.Host.EndsWith(".googleapis.com", StringComparison.Ordinal) || parsed.Host.EndsWith(".google.com", StringComparison.Ordinal))))
            {
                return StorageErrors.Field("secret", "The token address of the key must be a Google address.");
            }
        }
        catch (JsonException)
        {
            return StorageErrors.Field("secret", "This is not JSON: paste the whole key file.");
        }

        return Unit.Value;
    }

    public IBlobStore Create(StorageProfileConfig config)
    {
        var service = clients.Create(config.Secret ?? throw new InvalidOperationException("No key."), config.Fields[UserField]);
        var drive = new GoogleDriveBlobStore(config.Id, service, config.Fields[RootField], index, options, throttle, time, loggers.CreateLogger<GoogleDriveBlobStore>());
        return new CachingBlobStore(drive, cache, config.Id, spool);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{10,120}$")]
    private static partial Regex FolderId();
}
