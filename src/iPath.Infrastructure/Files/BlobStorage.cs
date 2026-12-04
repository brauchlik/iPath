using iPath.Application.Files;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// Picks the adapter by profile id. A row naming a profile this installation does not have reads as a missing blob
// (the image endpoints serve the placeholder); the id is logged, it is configuration, not personal data.
// A read-only profile (the legacy image share) is readable by id like any other, but it is never in ProfileIds, never
// takes a write (a write aimed at it goes to the default profile) and a delete aimed at it is skipped.
// STORE1: the profile set is read from the catalog on every call (the environment's profiles plus those made in the admin area), so a change in the
// admin area takes effect at once and a read by profile id never depends on the current default.
public sealed class BlobStorage : IBlobStorage
{
    private readonly Func<StorageSnapshot> _snapshot;
    private readonly ILogger<BlobStorage> _logger;
    private readonly ThrottledLog _throttle = new(TimeProvider.System);

    // The constructor the service container uses; the other two cannot be satisfied by it (a static factory and a dictionary), so there is no ambiguity.
    public BlobStorage(StorageProfileCatalog catalog, ILogger<BlobStorage> logger)
    {
        _snapshot = () => catalog.Current;
        _logger = logger;
    }

    // A fixed set from the environment's settings only (tools and tests that have no database).
    public static BlobStorage FromSettings(FileSettings settings, ILogger<BlobStorage> logger)
    {
        if (settings.LegacyImagesFolder is { } legacy && !Directory.Exists(legacy))
        {
            logger.LogWarning("The legacy image folder is configured but does not exist: its images show as placeholders");
        }

        return new BlobStorage(
            settings.Profiles.ToDictionary(p => p.Key, p => (IBlobStore)new LocalFolderBlobStore(p.Value), StringComparer.Ordinal),
            settings.DefaultProfile,
            logger,
            settings.LegacyImagesFolder is { } folder
                ? new Dictionary<string, IBlobStore>(StringComparer.Ordinal) { [FileSettings.LegacyImagesProfile] = new ReadOnlyLegacyImageStore(new FileSystemProfile(folder)) }
                : null);
    }

    // A store that cannot read by range is wrapped in a CachingBlobStore by whoever adds it; no such store exists yet.
    public BlobStorage(IReadOnlyDictionary<string, IBlobStore> stores, string defaultProfileId, ILogger<BlobStorage> logger, IReadOnlyDictionary<string, IBlobStore>? readOnly = null)
    {
        var fixedSet = StorageSnapshot.Fixed(stores, defaultProfileId, readOnly);
        _snapshot = () => fixedSet;
        _logger = logger;
    }

    public string DefaultProfileId => _snapshot().DefaultProfileId;

    public IReadOnlyCollection<string> ProfileIds => [.. _snapshot().Stores.Keys.Order(StringComparer.Ordinal)];

    public bool IsReadOnly(string profileId) => _snapshot().ReadOnly.ContainsKey(profileId);

    public Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct) => WriteAsync(null, key, null, content, ct);

    public Task<StoredBlob> WriteAsync(string? profileId, string key, Stream content, CancellationToken ct) => WriteAsync(profileId, key, null, content, ct);

    public async Task<StoredBlob> WriteAsync(string? profileId, string key, BlobPlacement? placement, Stream content, CancellationToken ct)
    {
        var (id, store) = Target(profileId, placement);
        var written = store is IPlacedBlobStore placed && placement is not null
            ? await placed.WriteAsync(key, placement, content, ct)
            : await store.WriteAsync(key, content, ct);

        return new StoredBlob(id, written.Size, written.Sha256);
    }

    // STORE4: a profile with a remote store (behind the cache: Google Drive, S3) saves the upload in the local spool and returns at once; the upload job sends it later.
    // A store that is already local, or a spool that is full (or not there), writes directly like WriteAsync.
    public async Task<StoredBlob> WriteDeferredAsync(string? profileId, string key, BlobPlacement? placement, Stream content, CancellationToken ct)
    {
        var (id, store) = Target(profileId, placement);
        if (store is CachingBlobStore { CanDefer: true } caching)
        {
            var written = await caching.WriteDeferredAsync(key, content, ct);
            return new StoredBlob(id, written.Size, written.Sha256, Deferred: true);
        }

        return await WriteAsync(profileId, key, placement, content, ct);
    }

    private (string Id, IBlobStore Store) Target(string? profileId, BlobPlacement? placement)
    {
        var snapshot = _snapshot();
        var id = profileId is not null && snapshot.Stores.ContainsKey(profileId) ? profileId : snapshot.DefaultProfileId;
        if (profileId is not null && id != profileId && snapshot.Unavailable.TryGetValue(profileId, out var reason))
        {
            _logger.LogWarning("Storage profile {StorageProfileId} cannot be used ({Reason}); the new file goes to the default profile", profileId, reason);
        }

        if (snapshot.NeedsPlacement.Contains(id) && placement is null)
        {
            throw new InvalidOperationException($"Storage profile {id} keeps files by case and needs a placement.");
        }

        return (id, snapshot.Stores[id]);
    }

    public async Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct)
    {
        var snapshot = _snapshot();
        if (snapshot.Stores.TryGetValue(profileId, out var store) || snapshot.ReadOnly.TryGetValue(profileId, out store))
        {
            try
            {
                return await store.OpenReadAsync(key, ct);
            }
            catch (StorageException e)
            {
                // A store that is down, rate limited or holds a file that is not the stored one answers like a missing blob (the placeholder); logged once a minute per profile.
                _throttle.Warn(_logger, profileId, e.Reason, "A file could not be read");
                return null;
            }
        }

        _logger.LogWarning("Blob read from storage profile {StorageProfileId}, which is not configured or not usable; treated as missing", profileId);
        return null;
    }

    public Task DeleteAsync(string profileId, string key, CancellationToken ct)
    {
        var snapshot = _snapshot();
        if (snapshot.ReadOnly.ContainsKey(profileId))
        {
            return Task.CompletedTask;
        }

        if (snapshot.Stores.TryGetValue(profileId, out var store))
        {
            return store.DeleteAsync(key, ct);
        }

        _logger.LogWarning("Blob delete in storage profile {StorageProfileId}, which is not configured or not usable; left alone", profileId);
        return Task.CompletedTask;
    }
}
