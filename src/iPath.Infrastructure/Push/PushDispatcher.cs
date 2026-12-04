using System.Collections.Concurrent;
using System.Threading.Channels;
using iPath.Application.Devices;
using iPath.Application.Push;
using iPath.Application.Accounts;
using iPath.Infrastructure.Persistence;
using iPath.Domain.Notifications;
using iPath.Domain.Devices;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Push;

// A bell row that committed: whose it is, its id and its kind. Nothing else is ever handed to the push code.
public sealed record PushItem(Guid OwnerId, Guid NotificationId, NotificationKind Kind);

// PUSH1: after a bell row has committed (AppDbContext hands the rows over), one content-free data push goes to each active phone of the owner that has a token.
// - Optional: with push off (the default) Enqueue returns at once; nothing is queued, read or sent.
// - Never in the way: the rows come after the commit, Enqueue returns at once and the work runs here, apart from the request. The queue is bounded (the oldest entries are dropped),
//   an entry older than MaxAge is dropped unsent, a failing or slow FCM costs one short timeout per push and is never retried. A lost push is fine, a second one is fine,
//   a rolled-back row sends none. Failures never reach the save, the request or the stream.
// - A phone gets at most one push per MinInterval; the rest are not sent (the app shows the bell when it is opened; the collapse key is the kind).
// - Only active devices of an account that can act are sent to; a device that has expired loses its token here, one that FCM calls unregistered loses it too.
public sealed class PushDispatcher : BackgroundService
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);
    private const int Capacity = 1000;

    private readonly PushCatalog _catalog;
    private readonly IPushSender _sender;
    private readonly MobileSettings _mobile;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<PushDispatcher> _logger;
    private readonly Channel<(PushItem Item, long At)> _queue;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastSent = new();
    private int _pending;

    // The longest one push may take (a hanging sender is cut off). Push:SendCap (a time span) changes it; the tests use a short one.
    private readonly TimeSpan _sendCap;

    public PushDispatcher(PushCatalog catalog, IPushSender sender, MobileSettings mobile, IServiceScopeFactory scopes, TimeProvider time, ILogger<PushDispatcher> logger, IConfiguration configuration)
    {
        _sendCap = configuration.GetValue("Push:SendCap", TimeSpan.FromSeconds(15));
        _catalog = catalog;
        _sender = sender;
        _mobile = mobile;
        _scopes = scopes;
        _time = time;
        _logger = logger;

        // The oldest entries go first when it is full; a dropped one still counts as handled.
        _queue = Channel.CreateBounded<(PushItem, long)>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Decrement(ref _pending));
    }

    public void Invalidate() => _catalog.Invalidate();

    public void Enqueue(IReadOnlyList<PushItem> items)
    {
        if (items.Count == 0 || _catalog.KnownOff)
        {
            return;
        }

        foreach (var item in items)
        {
            Interlocked.Increment(ref _pending);
            _queue.Writer.TryWrite((item, _time.GetTimestamp()));
        }
    }

    // Completion hook (tests): waits until everything handed over so far has been handled.
    public async Task IdleAsync()
    {
        while (Volatile.Read(ref _pending) > 0)
        {
            await Task.Delay(5);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (item, at) in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await HandleAsync(item, at, stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Only a stop of the host ends the loop; a timeout of one push (or any other failure) is logged by kind and type and the next entry goes on.
                    _logger.LogWarning("A {Kind} push was not handled ({ExceptionType})", item.Kind, e.GetType().Name);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down: what is still queued is lost, which is fine.
        }
    }

    private async Task HandleAsync(PushItem item, long enqueuedAt, CancellationToken ct)
    {
        if (_time.GetElapsedTime(enqueuedAt) > MaxAge)
        {
            PushMetrics.Count(item.Kind, "stale");
            return;
        }

        var push = await _catalog.GetAsync(ct);
        if (!push.IsOn)
        {
            return;
        }

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        // A person who cannot act (locked, banned, disabled, not taken over) gets nothing.
        if (!await users.Users.AsNoTracking().Where(User.CanActWhere).AnyAsync(u => u.Id == item.OwnerId, ct))
        {
            return;
        }

        var devices = await db.Devices.AsNoTracking().Where(d => d.AccountId == item.OwnerId && d.RemovedOn == null && d.PushToken != null).ToListAsync(ct);
        var now = _time.GetUtcNow();
        var message = new PushMessage(item.Kind, item.NotificationId);
        foreach (var device in devices)
        {
            if (device.IsExpired(now, _mobile.TokenUnusedFor))
            {
                await ClearIfStillAsync(db, device, ct);
                continue;
            }

            if (!MayPush(device.Id, now))
            {
                PushMetrics.Count(item.Kind, "collapsed");
                continue;
            }

            // The sender has its own short timeout; this bounds a whole push even if it hangs.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_sendCap);
            PushSendOutcome outcome;
            try
            {
                outcome = await _sender.SendAsync(push, device.PushToken!, message, limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The cap fired (not a stop of the host): this push failed, the loop goes on.
                _logger.LogWarning("A {Kind} push timed out", item.Kind);
                outcome = PushSendOutcome.Failed;
            }

            switch (outcome)
            {
                case PushSendOutcome.Sent:
                    PushMetrics.Count(item.Kind, "sent");
                    break;
                case PushSendOutcome.TokenInvalid:
                    await ClearIfStillAsync(db, device, ct);
                    PushMetrics.Count(item.Kind, "token_invalid");
                    break;
                default:
                    PushMetrics.Count(item.Kind, "failed");
                    break;
            }
        }
    }

    // Clears the token that was read, and only that one: a new token the app put meanwhile stays (a conditional update, not a save of a loaded row).
    private static Task<int> ClearIfStillAsync(AppDbContext db, Device device, CancellationToken ct)
    {
        var id = device.Id;
        var old = device.PushToken;
        return db.Devices.Where(d => d.Id == id && d.PushToken == old).ExecuteUpdateAsync(s => s.SetProperty(d => d.PushToken, (string?)null), ct);
    }

    // One push per device per MinInterval. The table is pruned when it grows: an entry older than the interval says nothing.
    private bool MayPush(Guid deviceId, DateTimeOffset now)
    {
        if (_lastSent.TryGetValue(deviceId, out var last) && now - last < MinInterval)
        {
            return false;
        }

        _lastSent[deviceId] = now;
        if (_lastSent.Count > 4096)
        {
            foreach (var (id, at) in _lastSent)
            {
                if (now - at >= MinInterval)
                {
                    _lastSent.TryRemove(id, out _);
                }
            }
        }

        return true;
    }
}
