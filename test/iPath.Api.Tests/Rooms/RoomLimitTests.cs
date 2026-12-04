using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;
using iPath.Application.Rooms;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Rooms;

// CR1 limits through the host (rule tables C6, C7, J6, J7, R7, R8, S4): a host of its own with small limits, so a hostile client opening
// rooms, joins, streams or syncs is refused with ProblemDetails and nothing grows without bound.
public sealed class RoomLimitTests(RoomLimitTests.LimitedFactory factory) : IClassFixture<RoomLimitTests.LimitedFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ApiFactory _factory = Initialize(factory);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Join_BeyondTheAddressLimit_429_EvenWithAWrongToken()
    {
        var owner = await OwnerAsync();
        var room = (await (await owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = owner.CaseId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("roomId").GetGuid();
        using var anonymous = _factory.CreateBrowser();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < LimitedFactory.JoinPermits + 2; i++)
        {
            statuses.Add((await anonymous.PostAsJsonAsync($"/api/rooms/{room}/join", new { token = $"wrong-{i}" }, Ct)).StatusCode);
        }

        statuses.Take(LimitedFactory.JoinPermits).Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        statuses.Skip(LimitedFactory.JoinPermits).Should().OnlyContain(s => s == HttpStatusCode.TooManyRequests);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sync_BeyondThePerSecondRate_429_AndTheClockRefillsIt()
    {
        var owner = await OwnerAsync();
        var room = (await (await owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = owner.CaseId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("roomId").GetGuid();
        Task<HttpResponseMessage> Move(int i) => owner.Client.PostAsJsonAsync($"/api/rooms/{room}/sync", new { viewport = new { x = i, y = 0, zoom = 1 } }, Ct);

        var burst = new List<HttpStatusCode>();
        for (var i = 0; i < LimitedFactory.SyncBurst + 1; i++)
        {
            burst.Add((await Move(i)).StatusCode);
        }

        var refused = await Move(99);
        _factory.Time.Advance(TimeSpan.FromSeconds(2));
        var later = await Move(100);

        burst.Take(LimitedFactory.SyncBurst).Should().OnlyContain(s => s == HttpStatusCode.NoContent);
        burst.Last().Should().Be(HttpStatusCode.TooManyRequests);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Room.RateLimited");
        later.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Streams_BeyondTheServersCeiling_429_AndAThirdOfOneMemberReplacesTheOldest()
    {
        var first = await OwnerAsync();
        var second = await OwnerAsync();
        var roomA = await StartAsync(first);
        var roomB = await StartAsync(second);
        var store = _factory.Services.GetRequiredService<RoomStore>();
        await using var a1 = await RoomEventStream.OpenAsync(first.Client, _factory, roomA);
        await using var a2 = await RoomEventStream.OpenAsync(first.Client, _factory, roomA);
        await using var b1 = await RoomEventStream.OpenAsync(second.Client, _factory, roomB);
        await a1.NextSnapshotAsync();
        await a2.NextSnapshotAsync();
        await b1.NextSnapshotAsync();

        var refused = await second.Client.GetAsync($"/api/rooms/{roomB}/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        await using var a3 = await RoomEventStream.OpenAsync(first.Client, _factory, roomA);
        var replaced = await a1.ReadToEndAsync();

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Room.StreamsFull");
        replaced.Should().Contain(e => e.Event == "left" && e.Data.Contains("replaced"));
        store.StreamCount.Should().BeLessThanOrEqualTo(LimitedFactory.MaxStreams);
    }

    // S4: starting rooms is limited per user, also when the user owns no live room any more.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_BeyondTheUsersRate_429_EvenAfterLeaving()
    {
        var owner = await OwnerAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < LimitedFactory.CreatePermits + 1; i++)
        {
            var response = await owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = owner.CaseId }, Ct);
            statuses.Add(response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                var room = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("roomId").GetGuid();
                (await owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            }
        }

        statuses.Take(LimitedFactory.CreatePermits).Should().OnlyContain(s => s == HttpStatusCode.Created);
        statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);
    }

    // S3: every other room route is limited per user or address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MemberRoutes_BeyondThePerUserRate_429()
    {
        var owner = await OwnerAsync();
        var room = await StartAsync(owner);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < LimitedFactory.MemberPermits + 2; i++)
        {
            statuses.Add((await owner.Client.GetAsync($"/api/rooms/{room}", Ct)).StatusCode);
        }

        statuses.Take(LimitedFactory.MemberPermits).Should().OnlyContain(s => s == HttpStatusCode.OK);
        statuses.Skip(LimitedFactory.MemberPermits).Should().OnlyContain(s => s == HttpStatusCode.TooManyRequests);
        (await owner.Client.PostAsync($"/api/rooms/{room}/leave", null, Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    private async Task<Guid> StartAsync(Owner owner) =>
        (await (await owner.Client.PostAsJsonAsync("/api/rooms", new { caseId = owner.CaseId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("roomId").GetGuid();

    private sealed record Owner(HttpClient Client, Guid CaseId);

    private async Task<Owner> OwnerAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "CR1 limits");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("room-limit", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        await _factory.AddImageAsync(@case.Id, 1, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        return new Owner(client, @case.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    public sealed class LimitedFactory : ApiFactory
    {
        public const int MaxStreams = 3;
        public const int JoinPermits = 4;
        public const int SyncBurst = 3;
        public const int CreatePermits = 2;
        public const int MemberPermits = 4;

        public LimitedFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ExtraSettings = new Dictionary<string, string>
            {
                ["Rooms:MaxStreamsPerMember"] = "2",
                ["RateLimiting:RoomCreate:PermitLimit"] = CreatePermits.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RateLimiting:RoomMember:PermitLimit"] = MemberPermits.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Rooms:MaxStreams"] = MaxStreams.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Rooms:MaxRoomsPerUser"] = "5",
                ["Rooms:SyncPerSecond"] = "1",
                ["Rooms:SyncBurst"] = SyncBurst.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["RateLimiting:RoomJoin:PermitLimit"] = JoinPermits.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
        }
    }
}

// C6: the server holds a fixed number of rooms (a host of its own, so no other test's rooms count).
public sealed class RoomCountLimitTests(RoomCountLimitTests.CountFactory factory) : IClassFixture<RoomCountLimitTests.CountFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rooms_BeyondTheServersLimit_503_AndTheCountDoesNotGrow()
    {
        factory.SkipIfUnavailable();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < CountFactory.MaxRooms + 2; i++)
        {
            var community = await factory.CreateCommunityAsync(Ct, "CR1 count");
            var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
            var (client, account) = await factory.SignedInClientAsync("room-count", Ct);
            await factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
            var @case = await factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
            statuses.Add((await client.PostAsJsonAsync("/api/rooms", new { caseId = @case.Id }, Ct)).StatusCode);
        }

        statuses.Take(CountFactory.MaxRooms).Should().OnlyContain(s => s == HttpStatusCode.Created);
        statuses.Skip(CountFactory.MaxRooms).Should().OnlyContain(s => s == HttpStatusCode.ServiceUnavailable);
        factory.Services.GetRequiredService<RoomStore>().RoomCount.Should().Be(CountFactory.MaxRooms);
    }

    public sealed class CountFactory : ApiFactory
    {
        public const int MaxRooms = 2;

        public CountFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ExtraSettings = new Dictionary<string, string> { ["Rooms:MaxRooms"] = MaxRooms.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        }
    }
}
