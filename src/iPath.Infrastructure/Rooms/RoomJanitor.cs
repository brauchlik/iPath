using iPath.Application.Rooms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wolverine;
using iPath.Domain.Common;

namespace iPath.Infrastructure.Rooms;

public static class RoomSettings
{
    public static RoomOptions FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("Rooms");
        var defaults = new RoomOptions();
        var options = new RoomOptions
        {
            Timeout = TimeSpan.FromMinutes(section.GetValue("InactivityMinutes", (int)defaults.Timeout.TotalMinutes)),
            Heartbeat = section.GetValue("Heartbeat", defaults.Heartbeat),
            MemberGrace = section.GetValue("MemberGrace", defaults.MemberGrace),
            MaxRooms = section.GetValue("MaxRooms", defaults.MaxRooms),
            MaxRoomsPerUser = section.GetValue("MaxRoomsPerUser", defaults.MaxRoomsPerUser),
            MaxMembers = section.GetValue("MaxMembers", defaults.MaxMembers),
            MaxGuests = section.GetValue("MaxGuests", defaults.MaxGuests),
            MaxInvites = section.GetValue("MaxInvites", defaults.MaxInvites),
            MaxStreamsPerMember = section.GetValue("MaxStreamsPerMember", defaults.MaxStreamsPerMember),
            MaxStreams = section.GetValue("MaxStreams", defaults.MaxStreams),
            SyncPerSecond = section.GetValue("SyncPerSecond", defaults.SyncPerSecond),
            SyncBurst = section.GetValue("SyncBurst", defaults.SyncBurst),
        };
        if (options.Timeout < TimeSpan.FromMinutes(1) || options.Heartbeat < TimeSpan.FromSeconds(1) || options.Heartbeat > TimeSpan.FromSeconds(60)
            || options.MemberGrace < options.Heartbeat || options.MaxRooms < 1 || options.MaxRoomsPerUser < 1 || options.MaxMembers < 2
            || options.MaxGuests < 0 || options.MaxInvites < 1 || options.MaxStreamsPerMember < 1 || options.MaxStreams < 1 || options.SyncPerSecond < 1 || options.SyncBurst < 1)
        {
            throw new InvalidOperationException("The 'Rooms' settings are out of range (InactivityMinutes at least 1, Heartbeat 1 to 60 seconds, MemberGrace at least the heartbeat, the limits positive).");
        }

        return options;
    }
}

// The rooms' heartbeat (CR1 rules E and T): timeouts and absent members through the store, then the database checks (accounts that can
// no longer act, an owner who lost the presented case). Ends access within one heartbeat. Ids and counts are logged, nothing else.
public sealed class RoomJanitor(RoomStore store, IServiceScopeFactory scopes, TimeProvider time, ILogger<RoomJanitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(store.Options.Heartbeat, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await TickAsync(stoppingToken);
        }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        // No rooms, nothing to time out or check: no sweep, no scope, no query (a fake clock advanced by days fires thousands of ticks).
        if (store.RoomCount == 0)
        {
            return;
        }

        try
        {
            var sweep = store.Sweep();
            foreach (var closed in sweep.Closed)
            {
                logger.LogInformation("Room {RoomId} closed ({Reason}), {Members} members left", closed.RoomId, closed.Reason, closed.Members);
            }

            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result<Unit, Error>>(new CheckRooms(sweep.Live), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "The room heartbeat failed");
        }
    }
}
