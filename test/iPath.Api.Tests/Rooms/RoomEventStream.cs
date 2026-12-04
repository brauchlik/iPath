using System.Net;
using System.Text;
using System.Text.Json;
using iPath.Application.Rooms;

namespace iPath.Api.Tests.Rooms;

// A reader of one room stream: events as (name, data), comments as ("comment", line). The fake clock moves on in steps where a test
// waits for a heartbeat or a timeout.
public sealed class RoomEventStream(HttpResponseMessage response, StreamReader reader, ApiFactory clock) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly StringBuilder _raw = new();

    public HttpResponseMessage Response => response;

    public string Raw => _raw.ToString();

    public static async Task<RoomEventStream> OpenAsync(HttpClient client, ApiFactory clock, Guid roomId)
    {
        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/rooms/{roomId}/stream"), HttpCompletionOption.ResponseHeadersRead, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return new RoomEventStream(response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)), clock);
    }

    public async Task<(string Event, string Data)?> NextAsync(TimeSpan? timeout = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        return await ReadEventAsync(cts.Token);
    }

    public async Task<RoomSnapshot> NextSnapshotAsync(TimeSpan? timeout = null)
    {
        var next = await NextAsync(timeout);
        next.Should().NotBeNull("the stream ended before a snapshot");
        next!.Value.Event.Should().Be("snapshot");
        return JsonSerializer.Deserialize<RoomSnapshot>(next.Value.Data, JsonSerializerOptions.Web)!;
    }

    // Reads until a snapshot satisfies the condition (other events, comments and earlier snapshots are skipped).
    public async Task<RoomSnapshot> SnapshotWhereAsync(Func<RoomSnapshot, bool> condition)
    {
        while (true)
        {
            var next = await NextAsync();
            next.Should().NotBeNull("the stream ended before the expected snapshot");
            if (next!.Value.Event == "snapshot" && JsonSerializer.Deserialize<RoomSnapshot>(next.Value.Data, JsonSerializerOptions.Web)! is { } snapshot && condition(snapshot))
            {
                return snapshot;
            }
        }
    }

    // The fake clock moves on in steps until the next event arrives (the server may not have armed its heartbeat yet).
    public async Task<(string Event, string Data)?> NextAdvancingAsync(TimeSpan step)
    {
        var pending = NextAsync(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 100 && !pending.IsCompleted; i++)
        {
            clock.Time.Advance(step);
            await Task.WhenAny(pending, Task.Delay(100, Ct));
        }

        return await pending;
    }

    // Reads until the server ends the response (null from the stream), or throws at 30 seconds without an end.
    public async Task<List<(string Event, string Data)>> ReadToEndAsync()
    {
        var events = new List<(string Event, string Data)>();
        while (true)
        {
            var next = await NextAsync(TimeSpan.FromSeconds(30));
            if (next is null)
            {
                return events;
            }

            events.Add(next.Value);
        }
    }

    public ValueTask DisposeAsync()
    {
        reader.Dispose();
        response.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<(string Event, string Data)?> ReadEventAsync(CancellationToken ct)
    {
        string? name = null;
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                return null;
            }

            _raw.AppendLine(line);
            if (line.StartsWith(':'))
            {
                return ("comment", line);
            }

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                name = line["event: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                data.Append(line["data: ".Length..]);
            }
            else if (line.Length == 0 && name is not null)
            {
                return (name, data.ToString());
            }
        }
    }
}
