using iPath.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace iPath.Infrastructure.ErrorLog;

// ERRLOG1: the one background writer of the web host's error log. It reads the queue in short batches and hands them to the recorder.
// A failing write is reported on the console only and its batch is dropped: no retry, no ILogger (a log call here would reach the
// sink again), so a database that is down costs the error log, never a request. Registered by AddErrorLog, in the web host only.
public sealed class ErrorLogWriter(ErrorLogQueue queue, ErrorLogRecorder recorder, IServiceScopeFactory scopes) : BackgroundService
{
    private const int BatchSize = 200;
    private static readonly TimeSpan Coalesce = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await queue.Reader.WaitToReadAsync(stoppingToken))
            {
                // A short pause lets a burst arrive as one batch.
                await Task.Delay(Coalesce, stoppingToken);
                await FlushAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping: what is still queued gets a last, short try.
            using var grace = new CancellationTokenSource(StopGrace);
            while (queue.Reader.Count > 0 && !grace.IsCancellationRequested)
            {
                await FlushAsync(grace.Token);
            }
        }
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        List<ErrorLogItem> batch = [];
        while (batch.Count < BatchSize && queue.Reader.TryRead(out var item))
        {
            batch.Add(item);
        }

        var refused = queue.TakeDropped();
        if (batch.Count == 0 && refused == 0)
        {
            return;
        }

        using var suppressed = ErrorLogSuppression.Begin();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await recorder.RecordAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), batch, refused, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Console only, and the type only: the message of a database error can hold a value.
            await Console.Error.WriteLineAsync($"The error log could not be written ({e.GetType().Name}); {batch.Count} entries were dropped.");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            queue.Done(batch.Count);
        }
    }
}
