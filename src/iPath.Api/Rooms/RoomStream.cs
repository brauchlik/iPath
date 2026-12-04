using System.Globalization;
using System.Text;
using System.Text.Json;
using iPath.Api.Http;
using iPath.Application.Rooms;
using iPath.Domain.Common;

namespace iPath.Api.Rooms;

// The room's stream (CR1 rule table R): server-sent events of ONE room, for a member of it. The first event is the member's
// snapshot, then a snapshot per change (the buffer holds one signal, so a chatty presenter is coalesced), a comment line as heartbeat.
// Membership is asked again before every write; a removed member or a closed room ends the stream ("left", "closed" events) and
// the client does not reconnect. Nothing here writes a token, a name or a comment.
public static class RoomStream
{
    private const int RetryMilliseconds = 5000;

    public static async Task<IResult> RunAsync(Guid id, HttpContext http, RoomCallers callers, RoomStore store, TimeProvider time, CancellationToken ct)
    {
        var caller = await callers.ResolveAsync(http, id, ct);
        if (caller.IsFailure)
        {
            return ResultHttpMapping.ToProblem(caller.Error);
        }

        var opened = store.Subscribe(id, caller.Value);
        if (opened.IsFailure)
        {
            return ResultHttpMapping.ToProblem(opened.Error);
        }

        using var subscription = opened.Value;

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        var heartbeat = store.Options.Heartbeat;
        try
        {
            await WriteAsync(response, $"retry: {RetryMilliseconds.ToString(CultureInfo.InvariantCulture)}\n\n", ct);
            Task<bool>? signal = null;
            Task? beat = null;
            while (!ct.IsCancellationRequested)
            {
                signal ??= subscription.Signals.WaitToReadAsync(ct).AsTask();
                beat ??= Task.Delay(heartbeat, time, ct);
                await Task.WhenAny(signal, beat);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if (signal.IsCompleted && !await signal)
                {
                    await WriteAsync(response, Ended(subscription.Reason), ct);
                    break;
                }

                var text = new StringBuilder();
                if (signal.IsCompleted)
                {
                    signal = null;
                    while (subscription.Signals.TryRead(out _))
                    {
                    }
                }

                if (beat.IsCompleted)
                {
                    beat = null;
                    text.Append(": ping\n\n");
                }

                var snapshot = store.Snapshot(id, caller.Value);
                if (snapshot is null)
                {
                    await WriteAsync(response, Ended(subscription.Reason ?? "removed"), ct);
                    break;
                }

                if (signal is null)
                {
                    text.Append("event: snapshot\ndata: ").Append(JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web)).Append("\n\n");
                }

                await WriteAsync(response, text.ToString(), ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException && ct.IsCancellationRequested)
        {
            // The client went away (also in the middle of a write).
        }

        return Results.Empty;
    }

    // "closed:expired": the room ended, for everyone. Anything else: this member's part in it ended (left, removed, gone, replaced).
    private static string Ended(string? reason) => reason is { } r && r.StartsWith("closed:", StringComparison.Ordinal)
        ? $"event: closed\ndata: {{\"reason\":\"{r["closed:".Length..]}\"}}\n\n"
        : $"event: left\ndata: {{\"reason\":\"{reason ?? "removed"}\"}}\n\n";

    private static async Task WriteAsync(HttpResponse response, string text, CancellationToken ct)
    {
        await response.WriteAsync(text, ct);
        await response.Body.FlushAsync(ct);
    }
}
