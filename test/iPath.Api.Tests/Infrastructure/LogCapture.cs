using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace iPath.Api.Tests.Infrastructure;

// Picked up by the host's Serilog pipeline (ReadFrom.Services), after all enrichers have run.
public sealed class LogCapture : ILogEventSink
{
    private readonly ConcurrentQueue<LogEvent> _events = new();

    public IReadOnlyList<LogEvent> Events => [.. _events];

    public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

    // Some events are written after the test's call has returned (request logging, background workers), so poll
    // until at least the expected number of matches is there, or the timeout passes.
    public async Task<IReadOnlyList<LogEvent>> WaitForAsync(int skip, Func<LogEvent, bool> predicate, CancellationToken ct, int expected = 1)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (true)
        {
            var matches = Events.Skip(skip).Where(predicate).ToList();
            if (matches.Count >= expected || TimeProvider.System.GetUtcNow() > deadline)
            {
                return matches;
            }

            await Task.Delay(50, ct);
        }
    }

    public static string FullText(LogEvent logEvent) =>
        string.Join(
            Environment.NewLine,
            [logEvent.RenderMessage(), .. logEvent.Properties.Values.Select(v => v.ToString()), logEvent.Exception?.ToString() ?? string.Empty]);
}
