using System.Collections.Concurrent;
using System.Security.Cryptography;
using iPath.Application.Files;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Files;

// STORE1: two storage types that need no outside service, registered next to the real ones: "Fake" (a plain store, like the folder store) and
// "FakeLayout" (needs a placement, like Google Drive). Both keep their bytes in memory, per profile id. The secret decides what the check says:
// it holding "bad-key" fails as KeyInvalid, "no-delegation" as DelegationMissing, anything else is fine.
public sealed class FakeStorage
{
    public ConcurrentDictionary<(string Profile, string Key), byte[]> Blobs { get; } = new();

    public ConcurrentBag<(string Profile, BlobPlacement Placement)> Placements { get; } = [];

    public IEnumerable<string> KeysOf(string profile) => Blobs.Keys.Where(k => k.Profile == profile).Select(k => k.Key);
}

internal class FakeStore(string profile, FakeStorage data, string? secret) : IBlobStore, IStorageSelfCheck
{
    public Task<Stream?> OpenReadAsync(string key, CancellationToken ct) =>
        Task.FromResult<Stream?>(data.Blobs.TryGetValue((profile, key), out var bytes) ? new MemoryStream(bytes) : null);

    public async Task<BlobWritten> WriteAsync(string key, Stream content, CancellationToken ct)
    {
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, ct);
        data.Blobs[(profile, key)] = copy.ToArray();
        return new BlobWritten(copy.Length, Convert.ToHexStringLower(SHA256.HashData(copy.ToArray())));
    }

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        data.Blobs.TryRemove((profile, key), out _);
        return Task.CompletedTask;
    }

    public Task<StorageCheckResult> CheckAsync(CancellationToken ct) => Task.FromResult(secret switch
    {
        not null when secret.Contains("bad-key", StringComparison.Ordinal) => StorageCheckResult.Failure("KeyInvalid", "The key is not a valid service account key."),
        not null when secret.Contains("no-delegation", StringComparison.Ordinal) => StorageCheckResult.Failure("DelegationMissing", "Domain-wide delegation is not granted."),
        _ => StorageCheckResult.Success,
    });
}

internal sealed class FakeLayoutStore(string profile, FakeStorage data, string? secret) : FakeStore(profile, data, secret), IPlacedBlobStore
{
    private readonly string _profile = profile;
    private readonly FakeStorage _data = data;

    public async Task<BlobWritten> WriteAsync(string key, BlobPlacement placement, Stream content, CancellationToken ct)
    {
        _data.Placements.Add((_profile, placement));
        return await WriteAsync(key, content, ct);
    }
}

internal sealed class FakeStorageType(string name, bool placed, FakeStorage data) : IStorageProfileType
{
    public string Name => name;

    public IReadOnlyList<StorageFieldInfo> Fields { get; } = [new("bucket", Required: true)];

    public bool HasSecret => true;

    public bool NeedsPlacement => placed;

    public IReadOnlyList<string> LocationFields { get; } = ["bucket"];

    public Result<IReadOnlyDictionary<string, string>, Error> Normalize(IReadOnlyDictionary<string, string> fields)
    {
        var bucket = fields.GetValueOrDefault("bucket")?.Trim();
        return string.IsNullOrEmpty(bucket) ? StorageErrors.Field("bucket", "Enter the bucket.") : new Dictionary<string, string> { ["bucket"] = bucket };
    }

    public Result<Unit, Error> ValidateSecret(string secret) => secret.Length is > 0 and <= 200 ? Unit.Value : StorageErrors.SecretRequired;

    public IBlobStore Create(StorageProfileConfig config) =>
        placed ? new FakeLayoutStore(config.Id, data, config.Secret) : new FakeStore(config.Id, data, config.Secret);
}

public static class StorageFakes
{
    public static void Register(IServiceCollection services)
    {
        var data = new FakeStorage();
        services.AddSingleton(data);
        services.AddSingleton<IStorageProfileType>(new FakeStorageType("Fake", placed: false, data));
        services.AddSingleton<IStorageProfileType>(new FakeStorageType("FakeLayout", placed: true, data));
    }
}
