using iPath.Application.Files;
using iPath.Application.Mail;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Files;

// The storage profiles in force: those of the environment (FileSettings) plus those made in the admin area (the settings row). BlobStorage asks for
// Current on every call; the set is rebuilt when AppDbContext saved the settings (Invalidate) and, as a safety net for another process, every 30 seconds.
// So a change takes effect without a restart, and a read by profile id never depends on the default.
// A stored profile that cannot be used (its secret cannot be read, its type is not in this build) is not in Stores: reads of it are logged and treated as
// missing, writes aimed at it go to the default. A store whose definition did not change is reused, so its token and folder caches survive a reload.
public sealed class StorageProfileCatalog : IStorageProfiles
{
    private static readonly long RefreshAfterMilliseconds = 30_000;

    private readonly FileSettings _settings;
    private readonly IReadOnlyDictionary<string, IStorageProfileType> _types;
    private readonly IServiceScopeFactory _scopes;
    private readonly ISecretProtector _protector;
    private readonly ILogger<StorageProfileCatalog> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Signature, IBlobStore Store)> _built = [];
    private readonly IReadOnlyList<ConfiguredStorageProfile> _configured;
    private StorageSnapshot? _current;
    private long _loadedAt;
    private volatile bool _dirty = true;
    private int _loadFailing;

    private readonly IReadOnlyDictionary<string, IStorageProfileStatus> _status;

    public StorageProfileCatalog(FileSettings settings, IEnumerable<IStorageProfileType> types, IEnumerable<IStorageProfileStatus> status, IServiceScopeFactory scopes, ISecretProtector protector, ILogger<StorageProfileCatalog> logger)
    {
        _status = status.ToDictionary(s => s.Type, StringComparer.Ordinal);
        _settings = settings;
        _types = types.ToDictionary(t => t.Name, StringComparer.Ordinal);
        _scopes = scopes;
        _protector = protector;
        _logger = logger;
        _configured = [.. settings.Profiles.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new ConfiguredStorageProfile(p.Key, FileSettings.FileSystemType, new Dictionary<string, string> { [FileSystemStorageType.RootField] = p.Value.Root }))];
    }

    public IReadOnlyList<IStorageProfileType> Types => [.. _types.Values.OrderBy(t => t.Name, StringComparer.Ordinal)];

    public IReadOnlyList<ConfiguredStorageProfile> ConfigurationProfiles => _configured;

    public string ConfigurationDefault => _settings.DefaultProfile;

    public bool IsReserved(string profileId) => profileId == FileSettings.LegacyImagesProfile;

    public void Invalidate() => _dirty = true;

    // STORE3: whether a save should queue case.json writes. Reads the last loaded set and never loads (it is asked inside every save, possibly inside a
    // transaction); before the first load it says yes, and the case.json pass drops what no profile needs.
    public bool MayKeepCaseJson => _current is not { } loaded || loaded.CaseJson.Count > 0;

    public async Task<StorageSyncStatus?> SyncStatusAsync(string profileId, string type, CancellationToken ct) =>
        _status.TryGetValue(type, out var source) ? await source.StatusAsync(profileId, ct) : null;

    public string? UnavailableReason(string profileId) => Current.Unavailable.GetValueOrDefault(profileId);

    public StorageSnapshot Current
    {
        get
        {
            var snapshot = _current;
            if (snapshot is not null && !_dirty && Environment.TickCount64 - _loadedAt < RefreshAfterMilliseconds)
            {
                return snapshot;
            }

            lock (_gate)
            {
                if (_current is null || _dirty || Environment.TickCount64 - _loadedAt >= RefreshAfterMilliseconds)
                {
                    _dirty = false;
                    _current = Load(_current);
                    _loadedAt = Environment.TickCount64;
                }

                return _current;
            }
        }
    }

    public async Task<StorageCheckResult> CheckAsync(string type, string profileId, IReadOnlyDictionary<string, string> fields, string? secret, CancellationToken ct)
    {
        if (!_types.TryGetValue(type, out var profileType))
        {
            return StorageCheckResult.Failure("TypeUnknown", "This storage type is not available in this build.");
        }

        IBlobStore store;
        try
        {
            store = profileType.Create(new StorageProfileConfig(profileId, fields, secret));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The key cannot be parsed or a setting is refused by the adapter: the message of such an error never carries the key.
            return StorageCheckResult.Failure("KeyInvalid", "The key or the settings could not be used.");
        }

        try
        {
            return await StorageCheck.RunAsync(store, ct);
        }
        catch (StorageException e)
        {
            return StorageCheckResult.Failure(e.Reason, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or TimeoutException)
        {
            // The message of an IO error can name a path of this server; the admin of this server may see it, a secret is never in it.
            return StorageCheckResult.Failure("Failed", $"{e.GetType().Name}: {e.Message}");
        }
    }

    private StorageSnapshot Load(StorageSnapshot? previous)
    {
        SystemSettings? row = null;
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            row = db.SystemSettings.AsNoTracking().SingleOrDefault();
            Interlocked.Exchange(ref _loadFailing, 0);
        }
        catch (Exception e)
        {
            // The database is not reachable or not migrated yet (a CLI command, the start): the profiles of the environment still work.
            if (Interlocked.Exchange(ref _loadFailing, 1) == 0)
            {
                _logger.LogWarning("The storage profiles of the settings could not be read ({Error}); using the previous set", e.GetType().Name);
            }

            if (previous is not null)
            {
                return previous;
            }
        }

        var stores = new Dictionary<string, IBlobStore>(StringComparer.Ordinal);
        var unavailable = new Dictionary<string, string>(StringComparer.Ordinal);
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in _configured)
        {
            stores[profile.Id] = Reuse(profile.Id, $"{profile.Type}|{profile.Fields[FileSystemStorageType.RootField]}", () => _types[profile.Type].Create(new StorageProfileConfig(profile.Id, profile.Fields, null)), live);
        }

        var needsPlacement = new HashSet<string>(StringComparer.Ordinal);
        var caseJson = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stored in row?.GetStorageProfiles() ?? [])
        {
            if (stores.ContainsKey(stored.Id))
            {
                continue;
            }

            _types.TryGetValue(stored.Type, out var type);
            if (StorageProfileRules.UnavailableReason(type, stored, _protector) is { } reason)
            {
                unavailable[stored.Id] = reason;
                continue;
            }

            var secret = stored.SecretProtected is { } sealedSecret ? _protector.Unprotect(sealedSecret) : null;
            var signature = $"{stored.Type}|{string.Join('|', stored.Fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value}"))}|{stored.SecretProtected}";
            try
            {
                stores[stored.Id] = Reuse(stored.Id, signature, () => type!.Create(new StorageProfileConfig(stored.Id, stored.Fields, secret)), live);
                if (type!.NeedsPlacement)
                {
                    needsPlacement.Add(stored.Id);
                }

                if (type.WritesCaseJson(stored.Fields))
                {
                    caseJson.Add(stored.Id);
                }
            }
            catch (Exception e)
            {
                // A key that cannot be parsed, a field the adapter refuses: the profile is listed as not usable, the others carry on.
                unavailable[stored.Id] = "NotConfigured";
                _logger.LogWarning("Storage profile {StorageProfileId} could not be set up ({Error})", stored.Id, e.GetType().Name);
            }
        }

        foreach (var gone in _built.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _built.Remove(gone);
        }

        var defaultId = _settings.DefaultProfile;
        if (row?.GetDefaultStorageProfile() is { } chosen)
        {
            if (stores.ContainsKey(chosen) && !needsPlacement.Contains(chosen))
            {
                defaultId = chosen;
            }
            else
            {
                _logger.LogWarning("The chosen default storage profile {StorageProfileId} cannot be used; the default of the configuration is used", chosen);
            }
        }

        var readOnly = new Dictionary<string, IBlobStore>(StringComparer.Ordinal);
        if (_settings.LegacyImagesFolder is { } share)
        {
            readOnly[FileSettings.LegacyImagesProfile] = Reuse(FileSettings.LegacyImagesProfile, $"legacy|{share}", () => new ReadOnlyLegacyImageStore(new FileSystemProfile(share)), live);
        }

        return new StorageSnapshot(stores, readOnly, defaultId, unavailable, needsPlacement, caseJson);
    }

    private IBlobStore Reuse(string id, string signature, Func<IBlobStore> create, HashSet<string> live)
    {
        live.Add(id);
        if (_built.TryGetValue(id, out var known) && known.Signature == signature)
        {
            return known.Store;
        }

        var store = create();
        _built[id] = (signature, store);
        return store;
    }
}

// A consistent view of the profiles for one call. Unavailable: stored profiles that exist but cannot be used now, with the reason.
public sealed record StorageSnapshot(
    IReadOnlyDictionary<string, IBlobStore> Stores,
    IReadOnlyDictionary<string, IBlobStore> ReadOnly,
    string DefaultProfileId,
    IReadOnlyDictionary<string, string> Unavailable,
    IReadOnlySet<string> NeedsPlacement,
    IReadOnlySet<string>? CaseJsonProfiles = null)
{
    // STORE3: the profiles that keep a case.json backup (usable, and the setting is on).
    public IReadOnlySet<string> CaseJson => CaseJsonProfiles ?? new HashSet<string>();

    public static StorageSnapshot Fixed(IReadOnlyDictionary<string, IBlobStore> stores, string defaultProfileId, IReadOnlyDictionary<string, IBlobStore>? readOnly) =>
        new(stores, readOnly ?? new Dictionary<string, IBlobStore>(), defaultProfileId, new Dictionary<string, string>(), new HashSet<string>());
}

// The check of a profile: write a tiny object, read it back, delete it (a store with a better check of its own says why it failed).
public static class StorageCheck
{
    public static async Task<StorageCheckResult> RunAsync(IBlobStore store, CancellationToken ct)
    {
        if (store is IStorageSelfCheck own)
        {
            return await own.CheckAsync(ct);
        }

        var key = $"checks/{Guid.NewGuid():N}";
        var payload = System.Text.Encoding.ASCII.GetBytes("iPath storage check");
        try
        {
            var written = await store.WriteAsync(key, new MemoryStream(payload), ct);
            try
            {
                await using var read = await store.OpenReadAsync(key, ct);
                if (read is null)
                {
                    return StorageCheckResult.Failure("ReadMismatch", "The test object was written but could not be read back.");
                }

                using var copy = new MemoryStream();
                await read.CopyToAsync(copy, ct);
                if (!copy.ToArray().AsSpan().SequenceEqual(payload) || written.Size != payload.Length)
                {
                    return StorageCheckResult.Failure("ReadMismatch", "The test object read back differs from what was written.");
                }
            }
            finally
            {
                await store.DeleteAsync(key, CancellationToken.None);
            }

            return StorageCheckResult.Success;
        }
        catch (StorageException e)
        {
            return StorageCheckResult.Failure(e.Reason, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return StorageCheckResult.Failure("WriteFailed", $"{e.GetType().Name}: {e.Message}");
        }
    }
}
