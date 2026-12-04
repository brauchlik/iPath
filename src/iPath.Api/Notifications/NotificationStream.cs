using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using iPath.Api.Http;
using iPath.Api.Security;
using iPath.Application.Notifications;
using iPath.Domain.Common;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Notifications;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Wolverine;

namespace iPath.Api.Notifications;

// MaxStreams: open streams across all accounts (N1b fix round, S4); beyond it 503 and the bell polls.
public sealed record NotificationStreamSettings(TimeSpan Heartbeat, int MaxStreams = NotificationStreamSettings.DefaultMaxStreams)
{
    public const int DefaultMaxStreams = 500;
    public static readonly TimeSpan DefaultHeartbeat = TimeSpan.FromSeconds(20);

    public static NotificationStreamSettings FromConfiguration(IConfiguration configuration)
    {
        var heartbeat = configuration.GetValue("Notifications:StreamHeartbeat", DefaultHeartbeat);
        if (heartbeat < TimeSpan.FromSeconds(5) || heartbeat > TimeSpan.FromSeconds(60))
        {
            throw new InvalidOperationException("'Notifications:StreamHeartbeat' must be between 5 and 60 seconds.");
        }

        var maxStreams = configuration.GetValue("Notifications:MaxStreams", DefaultMaxStreams);
        if (maxStreams < 1)
        {
            throw new InvalidOperationException("'Notifications:MaxStreams' must be at least 1.");
        }

        return new NotificationStreamSettings(heartbeat, maxStreams);
    }
}

// The live bell (N1b rule table S): server-sent events for the signed-in caller's own notifications. The first event is the
// caller's unread counts; then, per new row of the caller, "notification" (id and kind only) followed by the counts, and a
// comment line as heartbeat; LIVE1: "case-posted", "comment-posted", "case-visited" and "counts-reset", ids only (the client refetches); "replaced" when a newer stream of the account took this one's place (the client does not reconnect).
// Before every write the account and the session are checked again from the database (CheckNotificationStream), so a ban, lock or ended session closes the stream within one heartbeat; sign-out closes it at once.
// Behind nginx the location needs "proxy_buffering off" (X-Accel-Buffering: no does it per response) and a read timeout above
// the heartbeat.
public static class NotificationStream
{
    private const int RetryMilliseconds = 5000;

    public static async Task<IResult> RunAsync(
        HttpContext context,
        IMessageBus bus,
        NotificationBroadcaster broadcaster,
        NotificationStreamSettings settings,
        TimeProvider time,
        IOptions<IdentityOptions> identity,
        CancellationToken ct)
    {
        var stamp = context.User.FindFirstValue(identity.Value.ClaimsIdentity.SecurityStampClaimType);
        var check = new CheckNotificationStream(stamp);
        var first = await bus.InvokeAsync<Result<UnreadCountDto, Error>>(check, ct);
        if (first.IsFailure || !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var ownerId))
        {
            return first.ToHttpResult(TypedResults.Ok);
        }

        var deviceId = Guid.TryParse(context.User.FindFirstValue(DeviceClaims.DeviceId), out var device) ? device : (Guid?)null;
        using var subscription = broadcaster.Subscribe(ownerId, settings.MaxStreams, deviceId);
        if (subscription is null)
        {
            return ResultHttpMapping.ToProblem(NotificationErrors.StreamsFull);
        }

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        var counts = first.Value;
        try
        {
            await WriteAsync(response, $"retry: {RetryMilliseconds.ToString(CultureInfo.InvariantCulture)}\n\n" + CountEvent(counts), ct);
            Task<bool>? signal = null;
            Task<bool>? live = null;
            Task? beat = null;
            while (!ct.IsCancellationRequested)
            {
                signal ??= subscription.Signals.WaitToReadAsync(ct).AsTask();
                live ??= subscription.Live.WaitToReadAsync(ct).AsTask();
                beat ??= Task.Delay(settings.Heartbeat, time, ct);
                await Task.WhenAny(signal, live, beat);
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                if ((signal.IsCompleted && !await signal) || (live.IsCompleted && !await live))
                {
                    if (subscription.Replaced)
                    {
                        await WriteAsync(response, "event: replaced\ndata: {}\n\n", ct);
                    }

                    break;
                }

                var now = await bus.InvokeAsync<Result<UnreadCountDto, Error>>(check, ct);
                if (now.IsFailure)
                {
                    break;
                }

                var text = new StringBuilder();
                if (signal.IsCompleted)
                {
                    signal = null;
                    while (subscription.Signals.TryRead(out var row))
                    {
                        text.Append("event: notification\ndata: ")
                            .Append(JsonSerializer.Serialize(new { id = row.Id, kind = row.Kind.ToString() }, JsonSerializerOptions.Web))
                            .Append("\n\n");
                    }
                }

                if (beat.IsCompleted)
                {
                    beat = null;
                    text.Append(": ping\n\n");
                }

                if (text.Length > 0 || now.Value != counts)
                {
                    counts = now.Value;
                    text.Append(CountEvent(counts));
                }

                text.Append(LiveEvents(subscription, ref live));

                await WriteAsync(response, text.ToString(), ct);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException && ct.IsCancellationRequested)
        {
            // The client went away (also in the middle of a write).
        }

        return Results.Empty;
    }

    // LIVE1: the content-free events (ids and kind only, see LiveSignal). A full buffer dropped some: the client then refetches all.
    private static string LiveEvents(NotificationSubscription subscription, ref Task<bool>? live)
    {
        var text = new StringBuilder();
        if (live is { IsCompleted: true })
        {
            live = null;
        }

        while (subscription.Live.TryRead(out var signal))
        {
            Append(text, signal);
        }

        if (subscription.TakeOverflow())
        {
            Append(text, new LiveSignal(LiveSignal.CountsReset, null, null));
        }

        return text.ToString();
    }

    private static void Append(StringBuilder text, LiveSignal signal) =>
        text.Append("event: ").Append(signal.Name).Append("\ndata: ")
            .Append(JsonSerializer.Serialize(signal.Payload(), JsonSerializerOptions.Web))
            .Append("\n\n");

    private static string CountEvent(UnreadCountDto counts) =>
        $"event: count\ndata: {JsonSerializer.Serialize(counts, JsonSerializerOptions.Web)}\n\n";

    private static async Task WriteAsync(HttpResponse response, string text, CancellationToken ct)
    {
        await response.WriteAsync(text, ct);
        await response.Body.FlushAsync(ct);
    }
}
