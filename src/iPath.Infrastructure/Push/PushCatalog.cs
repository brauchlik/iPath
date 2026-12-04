using iPath.Application.Abstractions;
using iPath.Application.Mail;
using iPath.Application.Push;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Push;

// PUSH1: the effective push settings (PushResolver), kept for MaxAge and dropped at once by Invalidate (the settings' save does that after the commit). The bell is written all the
// time and must not ask the database each time. One process (ADR 0001): another instance would pick a change up after MaxAge. A database that cannot be read keeps the last
// state, or "off" before the first one: a failing read never turns into a push or a failing request.
public sealed class PushCatalog(IServiceScopeFactory scopes, IPushKeyProtector protector, IPushConfiguration configuration, TimeProvider time, ILogger<PushCatalog> logger) : IPushStatus
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private EffectivePush? _current;
    private long _validUntil;
    private long _epoch;

    // True only while a fresh state says push is not on: the callers then do nothing at all (no queue entry, no database read).
    public bool KnownOff => _current is { IsOn: false } && time.GetTimestamp() < Interlocked.Read(ref _validUntil);

    public async ValueTask<EffectivePush> GetAsync(CancellationToken ct)
    {
        var state = _current;
        if (state is null || time.GetTimestamp() >= Interlocked.Read(ref _validUntil))
        {
            state = await RefreshAsync(ct);
        }

        return state;
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _epoch);
        Interlocked.Exchange(ref _validUntil, 0);
    }

    private long Deadline(TimeSpan age) => time.GetTimestamp() + (long)(age.TotalSeconds * time.TimestampFrequency);

    private async Task<EffectivePush> RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_current is { } fresh && time.GetTimestamp() < Interlocked.Read(ref _validUntil))
            {
                return fresh;
            }

            var epoch = Interlocked.Read(ref _epoch);
            SystemSettingsData? settings = null;
            var failed = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                settings = (await scope.ServiceProvider.GetRequiredService<IAppDbContext>().SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.Settings;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                failed = true;
                logger.LogWarning("The push settings could not be read ({ExceptionType}); the last known state stays in force", e.GetType().Name);
            }

            if (failed)
            {
                Interlocked.Exchange(ref _validUntil, Deadline(RetryAfterFailure));
                return _current ??= EffectivePush.Off;
            }

            _current = PushResolver.Resolve(settings, protector, configuration);

            // A change committed while this read ran leaves the state stale at once, so the next call reads again.
            Interlocked.Exchange(ref _validUntil, epoch == Interlocked.Read(ref _epoch) ? Deadline(MaxAge) : 0);
            return _current;
        }
        finally
        {
            _gate.Release();
        }
    }
}
