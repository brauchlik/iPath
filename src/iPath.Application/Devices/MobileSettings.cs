namespace iPath.Application.Devices;

// Mobile:* (MOB1). AllowedOrigins: the origins of the app's web view (CORS, and the pairing call's origin check). SyncOverlapSeconds: how far
// before the start of a sync the next one reads again, so a transaction that commits after its stamp is not missed (the MOB3 design note (project archive)).
// SyncActivityDays: the activity window of the caller's own and commented cases in the sync's scope.
public sealed record MobileSettings(
    int TokenUnusedDays,
    int MaxDevicesPerAccount,
    string MinimumAppVersion,
    IReadOnlyList<string> AllowedOrigins,
    int SyncOverlapSeconds = MobileSettings.DefaultSyncOverlapSeconds,
    int SyncActivityDays = MobileSettings.DefaultSyncActivityDays)
{
    public const int DefaultTokenUnusedDays = 90;
    public const int DefaultMaxDevicesPerAccount = 5;
    public const string DefaultMinimumAppVersion = "0";
    public const string DefaultAllowedOrigin = "https://localhost";
    public const int DefaultSyncOverlapSeconds = 300;
    public const int DefaultSyncActivityDays = 60;

    // Written to Device.LastUsedOn at most this often by a bearer request.
    public static readonly TimeSpan LastUsedGranularity = TimeSpan.FromMinutes(5);

    public TimeSpan TokenUnusedFor => TimeSpan.FromDays(TokenUnusedDays);

    public TimeSpan SyncOverlap => TimeSpan.FromSeconds(SyncOverlapSeconds);
}
