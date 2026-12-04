using System.Collections.Concurrent;
using iPath.Application.Abstractions;
using iPath.Application.Jobs;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.Jobs;

// The one worker for every job type: Settings.Workers loops per type, each running the due jobs, then sleeping until
// a commit wakes it or the poll interval passes.
//
// Startup: iPath runs as one instance, so every job still Processing belongs to a process that is gone. Those are
// re-queued without counting the attempt, before the loops start; then each loop looks once right away.
//
// Claim: the job is saved as Processing with Version as the concurrency token
// (UPDATE ... WHERE id = @id AND version = @read). On Postgres a concurrent second UPDATE waits for the first to commit
// and then matches no row; SQLite has one writer, so the second sees the new version. Exactly one worker gets a row
// count of 1; the other gets DbUpdateConcurrencyException and skips the job.
//
// Attempt: the handler runs in a scope of its own, with no transaction open. A heartbeat renews LockedUntil every
// Lease / 3, guarded by the claimed Version; if the renewal matches no row, the job was released, and the attempt is
// cancelled and its outcome dropped. A success is saved with the handler's changes; a failure is settled in a fresh
// scope, so the handler's partial changes are never committed. Every outcome is saved with a version check.
//
// A database that is only busy (Sqlite's write lock) or briefly unavailable (a Postgres connection, timeout, deadlock or
// failover; DbExceptions.IsTransient) never fails a job: when that stops a claim, a load or a failure marking, the round
// ends, the job stays as it is, and the next wake-up or poll tries again. No attempt is counted and no state is added.
internal sealed class JobWorker<TJob>(
    JobQueue<TJob> queue,
    IServiceScopeFactory scopeFactory,
    TimeProvider time,
    ILogger<JobWorker<TJob>> logger) : BackgroundService
    where TJob : Job
{
    private const int BatchSize = 20;

    private readonly JobQueueSettings _settings = queue.Settings;

    // Rows that could neither be run nor marked failed; skipped until the process restarts, so one bad row cannot
    // block the queue.
    private readonly ConcurrentDictionary<Guid, byte> _unrunnable = new();

    private enum Outcome
    {
        Succeeded,
        Failed,
        Interrupted,
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Leaves the host's start-up path before the first database call.
        await Task.Yield();
        try
        {
            await ReleaseInterruptedAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (DbExceptions.IsTransient(ex))
        {
            logger.LogWarning("Releasing interrupted {JobType} jobs at startup failed ({ExceptionType}); they wait for their lease", _settings.Name, ex.GetBaseException().GetType().Name);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Releasing interrupted {JobType} jobs at startup failed; they wait for their lease", _settings.Name);
        }

        await Task.WhenAll(Enumerable.Range(0, _settings.Workers).Select(_ => RunLoopAsync(stoppingToken)));
    }

    private async Task ReleaseInterruptedAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var interrupted = await db.Set<TJob>().Where(j => j.Status == JobStatus.Processing).ToListAsync(ct);
        foreach (var job in interrupted)
        {
            job.Interrupt(Now());
        }

        await db.SaveChangesAsync(ct);
        if (interrupted.Count > 0)
        {
            logger.LogWarning("Released {Count} {JobType} jobs left processing by a previous run", interrupted.Count, _settings.Name);
        }
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunDueJobsAsync(stoppingToken);
                await WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (DbExceptions.IsTransient(ex))
                {
                    logger.LogWarning("The database was not available to the {JobType} job worker ({ExceptionType}); it tries again after the next wake-up or poll", _settings.Name, ex.GetBaseException().GetType().Name);
                }
                else
                {
                    logger.LogError(ex, "Job worker for {JobType} failed; it tries again after the next wake-up or poll", _settings.Name);
                }

                try
                {
                    await WaitAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    private async Task WaitAsync(CancellationToken stoppingToken)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var poll = Task.Delay(_settings.PollInterval, time, wait.Token);
        var wakeUp = queue.WaitForWakeUpAsync(wait.Token);
        await Task.WhenAny(poll, wakeUp);
        await wait.CancelAsync();
        stoppingToken.ThrowIfCancellationRequested();
    }

    private async Task RunDueJobsAsync(CancellationToken ct)
    {
        while (true)
        {
            var ids = await FindCandidatesAsync(ct);
            if (ids.Count == 0)
            {
                return;
            }

            foreach (var id in ids)
            {
                if (!await MayRunAsync(ct))
                {
                    return;
                }

                try
                {
                    if (!await RunAsync(id, ct))
                    {
                        return;
                    }
                }
                catch (Exception ex) when (DbExceptions.IsTransient(ex))
                {
                    // The database is busy or briefly unavailable, not the job: it stays as it is, and the next wake-up or
                    // poll tries again (no retry loop here, so a database that stays down is not hammered).
                    logger.LogWarning("The database was busy or unavailable for {JobType} job {JobId} ({ExceptionType}); trying again after the next wake-up or poll", _settings.Name, id, ex.GetBaseException().GetType().Name);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    if (!await MarkUnrunnableAsync(id, ex))
                    {
                        return;
                    }
                }
            }
        }
    }

    // The queue's own gate (the mail queue's pause). Asked only when there is a job to claim, so an idle worker costs one query.
    private async Task<bool> MayRunAsync(CancellationToken ct)
    {
        if (queue.MayRun is null)
        {
            return true;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        return await queue.MayRun(scope.ServiceProvider, ct);
    }

    private async Task<List<Guid>> FindCandidatesAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = Now();
        var skipped = _unrunnable.Keys.ToList();
        return await db.Set<TJob>()
            .AsNoTracking()
            .Where(j => (j.Status == JobStatus.Queued && j.NextAttemptOn <= now)
                || (j.Status == JobStatus.Processing && j.LockedUntil < now))
            .Where(j => !skipped.Contains(j.Id))
            .OrderBy(j => j.NextAttemptOn)
            .Select(j => j.Id)
            .Take(BatchSize)
            .ToListAsync(ct);
    }

    // False: the round must end (the attempt was released because the database was briefly unavailable).
    private async Task<bool> RunAsync(Guid id, CancellationToken ct)
    {
        int claimedVersion;
        DateTimeOffset leasedUntil;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var job = await db.Set<TJob>().SingleOrDefaultAsync(j => j.Id == id, ct);
            if (job is null)
            {
                return true;
            }

            var now = Now();
            if (job.IsAbandoned(now))
            {
                await ReleaseAbandonedAsync(db, job, now);
                return true;
            }

            if (!job.IsDue(now))
            {
                return true;
            }

            job.Start(now, _settings.Lease);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogDebug("Job {JobType} {JobId} was claimed by another worker", _settings.Name, job.Id);
                return true;
            }

            claimedVersion = job.Version;
            leasedUntil = job.LockedUntil!.Value;
        }

        return await ExecuteAsync(id, claimedVersion, leasedUntil, ct);
    }

    // Job.Interrupt as one conditional UPDATE: the release happens only if the lease is still expired in the table. The
    // heartbeat renews LockedUntil without changing Version (the attempt's own outcome save checks the claimed Version),
    // so a release judged on a row read before a renewal would otherwise still pass the Version check and let a second
    // attempt run beside the first one.
    private async Task ReleaseAbandonedAsync(AppDbContext db, TJob job, DateTimeOffset now)
    {
        var released = await db.Set<TJob>()
            .Where(j => j.Id == job.Id && j.Version == job.Version && j.Status == JobStatus.Processing && j.LockedUntil < now)
            .ExecuteUpdateAsync(
                s => s.SetProperty(j => j.Status, JobStatus.Queued)
                    .SetProperty(j => j.Attempts, j => j.Attempts - 1)
                    .SetProperty(j => j.LockedUntil, (DateTimeOffset?)null)
                    .SetProperty(j => j.NextAttemptOn, now)
                    .SetProperty(j => j.ModifiedOn, now)
                    .SetProperty(j => j.ModifiedBy, ActingUser.System)
                    .SetProperty(j => j.Version, j => j.Version + 1),
                CancellationToken.None);
        if (released == 1)
        {
            logger.LogInformation("Job {JobType} {JobId} attempt {Attempt} ended as {Outcome}; status now {Status}", _settings.Name, job.Id, job.Attempts, Outcome.Interrupted, JobStatus.Queued);
        }
        else
        {
            logger.LogDebug("Job {JobType} {JobId} was renewed or claimed before its release", _settings.Name, job.Id);
        }
    }

    private async Task<bool> ExecuteAsync(Guid id, int claimedVersion, DateTimeOffset leasedUntil, CancellationToken stoppingToken)
    {
        using var leaseLost = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(_settings.Timeout, time);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, leaseLost.Token, timeout.Token);
        using var stopHeartbeat = new CancellationTokenSource();
        var heartbeat = KeepLeaseAsync(id, claimedVersion, leasedUntil, leaseLost, stopHeartbeat.Token);

        string error;
        bool permanent;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var loaded = false;
            try
            {
                var job = await db.Set<TJob>().SingleAsync(j => j.Id == id, attempt.Token);
                loaded = true;
                await scope.ServiceProvider.GetRequiredService<IJobHandler<TJob>>().ExecuteAsync(job, attempt.Token);
                await StopAsync(stopHeartbeat, heartbeat);
                if (leaseLost.IsCancellationRequested)
                {
                    LogLeaseLost(id);
                    return true;
                }

                job.Succeed(Now());
                await SaveOutcomeAsync(db, job, Outcome.Succeeded);
                return true;
            }
            catch (Exception ex)
            {
                await StopAsync(stopHeartbeat, heartbeat);
                if (leaseLost.IsCancellationRequested)
                {
                    LogLeaseLost(id);
                    return true;
                }

                if (stoppingToken.IsCancellationRequested)
                {
                    await SettleAsync(id, claimedVersion, job => job.Interrupt(Now()), Outcome.Interrupted);
                    return true;
                }

                // The claim is saved but the handler never started: not an attempt. The job is released uncounted (if that
                // fails as well, it stays Processing and is released when its lease expires).
                if (!loaded && DbExceptions.IsTransient(ex))
                {
                    logger.LogWarning("The database was busy or unavailable for {JobType} job {JobId} before its attempt started ({ExceptionType}); releasing it", _settings.Name, id, ex.GetBaseException().GetType().Name);
                    await SettleAsync(id, claimedVersion, job => job.Interrupt(Now()), Outcome.Interrupted);

                    // The round ends: the released job is due again at once and would be claimed straight away.
                    return false;
                }

                (error, permanent) = timeout.IsCancellationRequested
                    ? ($"The attempt timed out after {_settings.Timeout}.", false)
                    : (SafeError(ex), ex is PermanentJobException);
                logger.LogWarning("Job {JobType} {JobId} attempt failed with {ExceptionType}", _settings.Name, id, ex.GetType().Name);
            }
        }

        // A fresh scope: whatever the handler changed in its own scope is dropped with it.
        await SettleAsync(id, claimedVersion, job => Settle(job, error, permanent), Outcome.Failed);
        return true;
    }

    // A PeriodicTimer, not a Task.Delay per round: its next tick is due one heartbeat after the last one, however long the
    // renewal took, so a clock that moves while a renewal is still running cannot skip a heartbeat. The owner also checks
    // its own lease: a renewal that fails (database unreachable) is retried at the next tick, but once the clock has passed
    // the last confirmed LockedUntil, another worker may already have released the job, so the attempt is cancelled.
    private async Task KeepLeaseAsync(
        Guid id,
        int claimedVersion,
        DateTimeOffset confirmedUntil,
        CancellationTokenSource leaseLost,
        CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(_settings.Heartbeat, time);
            while (await timer.WaitForNextTickAsync(stop))
            {
                var (lost, renewedUntil) = await RenewLeaseAsync(id, claimedVersion, stop);
                if (renewedUntil is { } until)
                {
                    confirmedUntil = until;
                }
                else if (lost || Now() >= confirmedUntil)
                {
                    await leaseLost.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    // Maintenance code: a set-based UPDATE that only moves the lease and leaves Version alone, so the attempt's own
    // outcome save still matches. It matches no row once another worker has changed the job (Lost). A failed renewal is
    // neither renewed nor lost.
    private async Task<(bool Lost, DateTimeOffset? RenewedUntil)> RenewLeaseAsync(Guid id, int claimedVersion, CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var lockedUntil = Now() + _settings.Lease;
            var renewed = await db.Set<TJob>()
                .Where(j => j.Id == id && j.Version == claimedVersion && j.Status == JobStatus.Processing)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.LockedUntil, lockedUntil), ct);
            return renewed == 1 ? (false, lockedUntil) : (true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Renewing the lease of job {JobType} {JobId} failed with {ExceptionType}", _settings.Name, id, ex.GetType().Name);
            return (false, null);
        }
    }

    private static async Task StopAsync(CancellationTokenSource stopHeartbeat, Task heartbeat)
    {
        await stopHeartbeat.CancelAsync();
        await heartbeat;
    }

    private async Task SettleAsync(Guid id, int claimedVersion, Action<TJob> settle, Outcome outcome)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = await db.Set<TJob>().SingleOrDefaultAsync(j => j.Id == id && j.Version == claimedVersion, CancellationToken.None);
        if (job is null)
        {
            LogLeaseLost(id);
            return;
        }

        settle(job);
        await SaveOutcomeAsync(db, job, outcome);
    }

    private void Settle(TJob job, string error, bool permanent)
    {
        if (permanent || job.Attempts > _settings.RetryDelays.Count)
        {
            job.Fail(error, Now());
        }
        else
        {
            job.Retry(error, Now() + _settings.RetryDelays[job.Attempts - 1]);
        }
    }

    // Saved even while the host stops, so a finished attempt is not repeated after the restart.
    private async Task SaveOutcomeAsync(AppDbContext db, TJob job, Outcome outcome)
    {
        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            LogLeaseLost(job.Id);
            return;
        }

        if (outcome == Outcome.Succeeded)
        {
            logger.LogInformation("Job {JobType} {JobId} succeeded on attempt {Attempt}", _settings.Name, job.Id, job.Attempts);
        }
        else
        {
            logger.LogInformation(
                "Job {JobType} {JobId} attempt {Attempt} ended as {Outcome}; status now {Status}",
                _settings.Name,
                job.Id,
                job.Attempts,
                outcome,
                job.Status);
        }
    }

    // A job that throws before its attempt runs (a row that cannot be loaded, a claim that cannot be saved) is failed
    // directly in the table, past the entity, and loses its inputs as Finished() would drop them. If even that throws,
    // the row is skipped until the process restarts. If the marking fails only because the database is busy or briefly
    // unavailable, the job stays queued as it is and the round ends (false): the next wake-up or poll tries again.
    private async Task<bool> MarkUnrunnableAsync(Guid id, Exception ex)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = Now();
            var error = $"The job could not be run: {SafeError(ex)}";
            await db.Set<TJob>()
                .Where(j => j.Id == id && j.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(
                    s =>
                    {
                        s.SetProperty(j => j.Status, JobStatus.Failed)
                            .SetProperty(j => j.LastError, error)
                            .SetProperty(j => j.FinishedOn, now)
                            .SetProperty(j => j.ModifiedOn, now)
                            .SetProperty(j => j.ModifiedBy, ActingUser.System)
                            .SetProperty(j => j.Version, j => j.Version + 1);
                        queue.ClearInputs(s);
                    },
                    CancellationToken.None);
            logger.LogError("Job {JobType} {JobId} could not be run ({ExceptionType}); marked it failed", _settings.Name, id, ex.GetType().Name);
            return true;
        }
        catch (Exception markEx) when (DbExceptions.IsTransient(markEx))
        {
            logger.LogWarning("Marking job {JobType} {JobId} failed did not work ({ExceptionType}); it stays queued and is tried again after the next wake-up or poll", _settings.Name, id, markEx.GetBaseException().GetType().Name);
            return false;
        }
        catch (Exception markEx)
        {
            logger.LogError("Marking job {JobType} {JobId} failed did not work ({ExceptionType}); skipping it", _settings.Name, id, markEx.GetType().Name);
            _unrunnable.TryAdd(id, 0);
            return true;
        }
    }

    // Only text known to be safe reaches the job row (and the queue view): the message of a JobException, otherwise
    // the exception type.
    private static string SafeError(Exception ex) =>
        ex is JobException ? $"{ex.GetType().Name}: {ex.Message}" : ex.GetType().Name;

    private void LogLeaseLost(Guid id) =>
        logger.LogWarning("Job {JobType} {JobId} lost its claim to another worker; its outcome was dropped", _settings.Name, id);

    private DateTimeOffset Now() => OperationClock.TruncateToMicroseconds(time.GetUtcNow());
}
