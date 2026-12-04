using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Live;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Notifications;

// LIVE1: turns the events a committed save raised into signals on the open streams. The recipients are decided here, per
// recipient, with the rules the lists and counts use (ContentAccess.AcrossGroups for the case, VisibleComments for the comment), and
// only among the owners that have a stream open: nobody else is looked at. The author never gets the event. A failure here is
// logged by kind and never reaches the request whose change is already committed.
// Enqueue is called by the save that committed and returns at once: the work runs after the response in its own scope with its own
// token (a disconnecting publisher cannot drop the events of the others), and costs nothing when no stream is open. IdleAsync is the
// completion hook (tests; shutdown): it waits for what is running now. Stopping the host cancels what is left and waits briefly.
public sealed class LiveEventDispatcher(NotificationBroadcaster broadcaster, IServiceScopeFactory scopes, ILogger<LiveEventDispatcher> logger) : IHostedService
{
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private Task _tail = Task.CompletedTask;

    // UPLOAD2: the cases that have a CaseFilesChanged queued that has not started yet. Another one for the same case adds nothing (the client refetches the case, and the one that runs later sees everything
    // committed by then), so 40 files into one case are not 40 recipient computations on the one serialized queue that comments and new cases also wait in.
    private readonly HashSet<Guid> _pendingFiles = [];

    public void Enqueue(IReadOnlyList<LiveEvent> events)
    {
        if (events.Count == 0 || _stop.IsCancellationRequested || broadcaster.OwnersWithStream().Count == 0)
        {
            return;
        }

        // One after the other, in the order raised: a recipient sees a case before its comments.
        lock (_lock)
        {
            var queued = events.Where(e => e.Kind != LiveEventKind.CaseFilesChanged || e.CaseId is not { } caseId || _pendingFiles.Add(caseId)).ToList();
            if (queued.Count == 0)
            {
                return;
            }

            _tail = _tail.ContinueWith(_ => RunAsync(queued, _stop.Token), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    public async Task IdleAsync()
    {
        while (true)
        {
            Task now;
            lock (_lock)
            {
                now = _tail;
            }

            await now;
            lock (_lock)
            {
                if (ReferenceEquals(now, _tail))
                {
                    return;
                }
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();
        try
        {
            await IdleAsync().WaitAsync(StopGrace, cancellationToken);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            logger.LogWarning("Live events still running at shutdown were abandoned");
        }
    }

    private async Task RunAsync(IReadOnlyList<LiveEvent> events, CancellationToken ct)
    {
        // Started: an event for the same case from now on is queued again (it may carry a change this run's recipients were not computed for).
        lock (_lock)
        {
            foreach (var queued in events.Where(e => e.Kind == LiveEventKind.CaseFilesChanged && e.CaseId is not null))
            {
                _pendingFiles.Remove(queued.CaseId!.Value);
            }
        }

        var clock = Stopwatch.StartNew();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var recipients = await DispatchAsync(db, events, ct);
            logger.LogInformation("Live events {Events} sent to {Recipients} streams owners in {ElapsedMs} ms", events.Count, recipients, clock.ElapsedMilliseconds);
        }
        catch (Exception e)
        {
            logger.LogWarning("Live events not sent: {ExceptionType}", e.GetType().Name);
        }
    }

    public async Task<int> DispatchAsync(IAppDbContext db, IReadOnlyList<LiveEvent> events, CancellationToken ct)
    {
        var sent = 0;
        foreach (var liveEvent in events)
        {
            try
            {
                sent += await DispatchAsync(db, liveEvent, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Live event {Kind} not sent: {ExceptionType}", liveEvent.Kind, e.GetType().Name);
            }
        }

        return sent;
    }

    private async Task<int> DispatchAsync(IAppDbContext db, LiveEvent liveEvent, CancellationToken ct)
    {
        var open = broadcaster.OwnersWithStream();
        if (open.Count == 0)
        {
            return 0;
        }

        var signal = LiveSignal.Of(liveEvent);
        if (liveEvent.Kind == LiveEventKind.CountsReset && liveEvent.UserId is null && liveEvent.GroupId is { } resetGroup)
        {
            // A group that came into being with members it did not get from a membership row: the open streams of its members now.
            var members = await EffectiveMembers.Pairs(db)
                .Where(p => p.GroupId == resetGroup && open.Contains(p.UserId))
                .Select(p => p.UserId)
                .ToListAsync(ct);
            foreach (var member in members)
            {
                broadcaster.PublishLive(member, signal);
            }

            return members.Count;
        }

        if (liveEvent.Kind is LiveEventKind.CaseVisited or LiveEventKind.CountsReset)
        {
            if (liveEvent.UserId is { } own && open.Contains(own))
            {
                broadcaster.PublishLive(own, signal);
                return 1;
            }

            return 0;
        }

        var candidates = open.Where(id => id != liveEvent.ActorId).ToList();
        if (candidates.Count == 0 || liveEvent.CaseId is not { } caseId)
        {
            return 0;
        }

        var admins = await db.UserRoles
            .Where(r => candidates.Contains(r.UserId) && db.Roles.Any(role => role.Id == r.RoleId && role.Name == Roles.Admin))
            .Select(r => r.UserId)
            .ToListAsync(ct);
        var received = 0;
        foreach (var candidate in candidates)
        {
            var actor = new Actor(candidate, admins.Contains(candidate), false, null);
            if (await MaySeeAsync(db, actor, liveEvent, caseId, ct))
            {
                broadcaster.PublishLive(candidate, signal);
                received++;
            }
        }

        return received;
    }

    private static async Task<bool> MaySeeAsync(IAppDbContext db, Actor actor, LiveEvent liveEvent, Guid caseId, CancellationToken ct)
    {
        if (liveEvent.Kind == LiveEventKind.CaseFilesChanged)
        {
            // UPLOAD2: everyone who can see the case now (a draft: its owner), whatever its state; nobody is left out as the actor.
            return await ContentAccess.AcrossGroups(db, actor).AnyAsync(c => c.Id == caseId, ct);
        }

        var isNew = liveEvent.Kind == LiveEventKind.CasePosted;
        if (!await ContentAccess.AcrossGroups(db, actor).AnyAsync(c => c.Id == caseId && c.State == CaseState.Published && (!isNew || c.OwnerId != actor.UserId), ct))
        {
            return false;
        }

        return liveEvent.Kind != LiveEventKind.CommentPosted
            || liveEvent.CommentId is { } commentId
            && await ContentAccess.VisibleComments(db, actor.UserId, liveEvent.At).AnyAsync(m => m.Id == commentId, ct);
    }
}
