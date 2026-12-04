using iPath.Domain.Communities;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.EmailImport;

// The timer (every EmailImport:IntervalMinutes, first run when the application has started) and the "Fetch now" request. Both end in the one runner, which
// does one pass at a time. A separate type so that the tests, which drive the runner by hand, can leave it out.
public sealed class EmailImportHost(EmailImportRunner runner, EmailImportSettings settings, IHostApplicationLifetime lifetime, TimeProvider time, ILogger<EmailImportHost> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = new TaskCompletionSource();
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(settings.Interval, time);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await runner.RunOnceAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError("The mail import run failed with {ExceptionType}", e.GetType().Name);
            }

            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var tick = timer.WaitForNextTickAsync(wait.Token).AsTask();
            var request = runner.WaitForRequestAsync(wait.Token);
            try
            {
                await Task.WhenAny(tick, request);
                await wait.CancelAsync();
                await Task.WhenAll(tick, request).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

// The log keeps what the event log keeps, but never less than the longest look-back of a mailbox: a row is also the memory that a message was imported, and a
// message the mailbox still lists must not come in a second time.
internal sealed class EmailImportLogCleanup(TimeProvider time, ILogger<EmailImportLogCleanup> logger) : IDailyCleanup
{
    public string Name => "EmailImportLog";

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var days = Math.Max(row?.EventLogRetentionDays ?? SystemSettings.DefaultEventLogRetentionDays, (row?.GetMailboxes().Select(m => m.LookBackDays).DefaultIfEmpty(0).Max() ?? 0) + 1);
        var cutoff = time.GetUtcNow() - TimeSpan.FromDays(days);
        var deleted = await db.EmailImportLogs.Where(l => l.CreatedOn < cutoff && l.Status != Domain.EmailImport.EmailImportStatus.Retrying).ExecuteDeleteAsync(ct);
        logger.LogInformation("Mail import log retention deleted {Count} rows older than {Days} days", deleted, days);
    }
}
