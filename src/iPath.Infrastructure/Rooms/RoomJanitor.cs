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
            Audio = AudioFromConfiguration(section.GetSection("Audio"), defaults.Audio),
        };
        if (options.Timeout < TimeSpan.FromMinutes(1) || options.Heartbeat < TimeSpan.FromSeconds(1) || options.Heartbeat > TimeSpan.FromSeconds(60)
            || options.MemberGrace < options.Heartbeat || options.MaxRooms < 1 || options.MaxRoomsPerUser < 1 || options.MaxMembers < 2
            || options.MaxGuests < 0 || options.MaxInvites < 1 || options.MaxStreamsPerMember < 1 || options.MaxStreams < 1 || options.SyncPerSecond < 1 || options.SyncBurst < 1)
        {
            throw new InvalidOperationException("The 'Rooms' settings are out of range (InactivityMinutes at least 1, Heartbeat 1 to 60 seconds, MemberGrace at least the heartbeat, the limits positive).");
        }

        return options;
    }

    // AUDIO1: Rooms:Audio:IceServers, a list; each entry has Urls (a list, or one comma-separated value for an environment variable) and, for an own
    // coturn, the shared Secret; plus CredentialMinutes and MaxMembers. No entries = no audio. A malformed entry stops the host rather than giving no audio silently.
    private static RoomAudioOptions AudioFromConfiguration(IConfigurationSection section, RoomAudioOptions defaults)
    {
        var servers = new List<RoomIceServer>();
        foreach (var child in section.GetSection("IceServers").GetChildren())
        {
            var urls = (child["Urls"] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            urls.AddRange(child.GetSection("Urls").GetChildren().Select(c => c.Value?.Trim()).Where(v => !string.IsNullOrEmpty(v))!);
            var secret = child["Secret"];

            // A compose file that passes the variables through gives an entry with empty values when nothing is set: that entry is no entry.
            if (urls.Count == 0 && string.IsNullOrWhiteSpace(secret))
            {
                continue;
            }

            servers.Add(new RoomIceServer(urls, string.IsNullOrWhiteSpace(secret) ? null : secret));
        }

        var audio = new RoomAudioOptions
        {
            IceServers = servers,
            CredentialMinutes = section.GetValue("CredentialMinutes", defaults.CredentialMinutes),
            MaxMembers = section.GetValue("MaxMembers", defaults.MaxMembers),
        };
        if (audio.CredentialMinutes is < 1 or > 24 * 60 || audio.MaxMembers is < 2 or > 12 || servers.Any(e => !ValidEntry(e)))
        {
            throw new InvalidOperationException("The 'Rooms:Audio' settings are out of range (every IceServers entry needs Urls that are stun:, stuns:, turn: or turns: addresses; turn addresses need a Secret of at least 16 characters, stun-only entries none; CredentialMinutes 1 to 1440, MaxMembers 2 to 12).");
        }

        return audio;
    }

    private static bool ValidEntry(RoomIceServer entry) =>
        entry.Urls.Count > 0
        && entry.Urls.All(u => RoomIceServer.IsStun(u) || RoomIceServer.IsTurn(u))
        && (entry.Urls.Any(RoomIceServer.IsTurn) ? entry.Secret is { Length: >= 16 } : entry.Secret is null);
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
