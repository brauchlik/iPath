using System.Net;
using System.Net.Http.Json;
using iPath.Domain.Communities;

namespace iPath.Api.Tests.Communities;

// Fix 4: adding a member (by email: an existence check) is limited per signed-in caller. Fix 9: the anonymous entry page
// is limited per client address. A host of its own with small limits; the other hosts' limits are out of reach.
public sealed class CommunityRateLimitTests(CommunityRateLimitTests.LimitedApiFactory factory) : IClassFixture<CommunityRateLimitTests.LimitedApiFactory>
{
    private const int Permits = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AddMember_MoreThanTheLimitByOneCaller_429ForThatCallerOnly()
    {
        factory.SkipIfUnavailable();
        var community = await factory.CreateCommunityAsync(Ct, "Limited");
        var first = await CommunityAdminAsync(community.Id, "limitfirst");
        var second = await CommunityAdminAsync(community.Id, "limitsecond");

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await first.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = Mailpit.Recipient("probe") }, Ct)).StatusCode);
        }

        var byId = await first.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { userId = Guid.CreateVersion7() }, Ct);
        var other = await second.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = Mailpit.Recipient("probe") }, Ct);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.NotFound, Permits), HttpStatusCode.TooManyRequests]);
        byId.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the limit is per caller, whichever way the user is named");
        other.StatusCode.Should().Be(HttpStatusCode.NotFound, "another caller has a budget of its own");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EntryPage_MoreThanTheLimitFromOneClient_429ForThatClientOnly()
    {
        factory.SkipIfUnavailable();
        var community = await factory.CreateCommunityAsync(Ct, "Popular");

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await GetEntryAsync(community.Slug, "203.0.113.10")).StatusCode);
        }

        var otherClient = await GetEntryAsync(community.Slug, "203.0.113.11");

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.OK, Permits), HttpStatusCode.TooManyRequests]);
        otherClient.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<HttpResponseMessage> GetEntryAsync(string slug, string peer)
    {
        using var browser = factory.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/c/{slug}");
        request.Headers.Add(TestPeerStartupFilter.Header, peer);
        return await browser.SendAsync(request, Ct);
    }

    private async Task<HttpClient> CommunityAdminAsync(Guid communityId, string prefix)
    {
        var (client, account) = await factory.SignedInClientAsync(prefix, Ct);
        await factory.AddMembershipAsync(communityId, account.Id, CommunityRole.Admin, Ct);
        return client;
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            MemberLookupPermits = Permits;
            EntryPagePermits = Permits;
        }
    }
}
