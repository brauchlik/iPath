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
// the client does not reconnect. Nothing here logs a token, a name, a comment or a chat text. ROOMCHAT1: chat messages go out as their own
// "chat" events, to members of the room only (the store answers none for anyone else).
public static class RoomStream
{
    // What the browser gets as "event: signal": who sent it, what kind, and the opaque text (the stream never looks into it).
    private sealed record SignalEvent(Guid From, string Kind, string Data);

    // ROOMCHAT1: what the browser gets as "event: chat". Replay: the message was in the room before this stream opened (its history), so a page
    // does not count it as unread on its first stream.
    private sealed record ChatEvent(Guid Id, Guid MemberId, string? Name, int? GuestNo, string Text, DateTimeOffset SentAt, bool Replay)
    {
        public override string ToString() => nameof(ChatEvent);
    }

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
            Task<bool>? incoming = null;
            Task? beat = null;
            while (!ct.IsCancellationRequested)
            {
                signal ??= subscription.Signals.WaitToReadAsync(ct).AsTask();
                incoming ??= subscription.Incoming.WaitToReadAsync(ct).AsTask();
                beat ??= Task.Delay(heartbeat, time, ct);
                await Task.WhenAny(signal, incoming, beat);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if ((signal.IsCompleted && !await signal) || (incoming.IsCompleted && !await incoming))
                {
                    await WriteAsync(response, Ended(subscription.Reason), ct);
                    break;
                }

                var text = new StringBuilder();

                // AUDIO1: signalling messages first, each as its own event, in the order they were queued (never merged, never part of a snapshot).
                if (incoming.IsCompleted)
                {
                    incoming = null;
                    while (subscription.Incoming.TryRead(out _))
                    {
                    }

                    foreach (var message in subscription.TakeSignals())
                    {
                        text.Append("event: signal\ndata: ").Append(JsonSerializer.Serialize(new SignalEvent(message.From, message.Kind, message.Data), JsonSerializerOptions.Web)).Append("\n\n");
                    }
                }

                var changed = signal.IsCompleted;
                if (changed)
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

                if (changed || beat is null)
                {
                    var snapshot = store.Snapshot(id, caller.Value);
                    if (snapshot is null)
                    {
                        await WriteAsync(response, Ended(subscription.Reason ?? "removed"), ct);
                        break;
                    }

                    if (changed)
                    {
                        text.Append("event: snapshot\ndata: ").Append(JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web)).Append("\n\n");
                    }
                }

                // ROOMCHAT1: chat messages after the snapshot (a new stream's first write carries the snapshot, then the chat so far).
                foreach (var (message, replay) in subscription.TakeChat())
                {
                    var chat = new ChatEvent(message.Id, message.MemberId, message.Name, message.GuestNo, message.Text, message.SentAt, replay);
                    text.Append("event: chat\ndata: ").Append(JsonSerializer.Serialize(chat, JsonSerializerOptions.Web)).Append("\n\n");
                }

                if (text.Length > 0)
                {
                    await WriteAsync(response, text.ToString(), ct);
                }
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
