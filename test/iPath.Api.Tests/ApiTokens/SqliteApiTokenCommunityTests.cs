using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.ApiTokens;

// TOKEN1, the community scopes: the new value-set endpoints with the cookie and with a token (version check, "" back to the default, the audit
// entries, the token in the entry of a change made with it), and the creator's rights as the ceiling: a community admin's token never exists, and
// what a token cannot reach of the community stays unreachable.
public sealed class SqliteApiTokenCommunityTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ValueSets_GetAndPut_WithTheCookieAndWithAToken_VersionChecked_AuditedWithTheToken()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Token value sets");
        var (admin, _) = await _factory.SignedInClientAsync("tok-sets", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct);
        var url = $"/api/communities/{community.Id}/value-sets";

        var initial = (await admin.GetFromJsonAsync<CommunityValueSetsDto>(url, Ct))!;
        var set = await admin.PutAsJsonAsync(url, new { version = initial.Version, morphology = ValueSetFixture.MorphologyFive }, Ct);
        var stale = await admin.PutAsJsonAsync(url, new { version = initial.Version, morphology = ValueSetFixture.Morphology }, Ct);
        var afterCookie = (await token.Client.GetFromJsonAsync<CommunityValueSetsDto>(url, Ct))!;
        var byToken = await token.Client.PutAsJsonAsync(url, new { version = afterCookie.Version, morphology = string.Empty, topography = ValueSetFixture.TopographyBones }, Ct);

        initial.Should().BeEquivalentTo(new { Morphology = (string?)null, Topography = (string?)null, EffectiveMorphology = ValueSetFixture.Morphology, EffectiveTopography = ValueSetFixture.Topography });
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await set.Content.ReadFromJsonAsync<CommunityValueSetsDto>(Ct))!.Should().BeEquivalentTo(new { Version = initial.Version + 1, Morphology = ValueSetFixture.MorphologyFive, Topography = (string?)null });
        await AccountTests.AssertProblemAsync(stale, HttpStatusCode.Conflict, "Conflict.Concurrency");
        afterCookie.Morphology.Should().Be(ValueSetFixture.MorphologyFive);
        byToken.StatusCode.Should().Be(HttpStatusCode.OK);
        (await byToken.Content.ReadFromJsonAsync<CommunityValueSetsDto>(Ct))!.Should().BeEquivalentTo(
            new { Morphology = (string?)null, Topography = ValueSetFixture.TopographyBones, EffectiveMorphology = ValueSetFixture.Morphology });
        (await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == community.Id, Ct))).Name.Should().Be(community.Name, "only the value sets are touched");

        var changed = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Community" && e.ObjectId == community.Id.ToString() && e.Action == "ValueSetChanged").ToListAsync(Ct));
        changed.Should().HaveCount(3);
        changed.Where(e => e.Payload.Contains(token.Id.ToString())).Should().HaveCount(2, "the token's two changes carry it, the cookie's does not");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityScopes_TheLinksAndTheGeneralForm_AreReachable_TheRestOfTheCommunityIsNot_ACommunityAdminCannotHoldAToken()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Token links");
        var (admin, _) = await _factory.SignedInClientAsync("tok-links", Ct, Roles.Admin);
        var (communityAdmin, communityAdminAccount) = await _factory.SignedInClientAsync("tok-links-ca", Ct);
        await _factory.AddMembershipAsync(community.Id, communityAdminAccount.Id, CommunityRole.Admin, Ct);
        var token = await _factory.CreateApiTokenAsync(admin, Ct);

        var links = await token.Client.GetAsync($"/api/communities/{community.Id}/questionnaire-links", Ct);
        var form = await token.Client.GetAsync($"/api/communities/{community.Id}/general-form", Ct);
        var edit = await token.Client.PutAsJsonAsync($"/api/communities/{community.Id}", new { }, Ct);
        var membersOfTheCommunity = await token.Client.GetAsync($"/api/communities/{community.Id}/members", Ct);
        var communityAdminToken = await communityAdmin.PostAsJsonAsync("/api/admin/api-tokens", new { name = "Not allowed", scopes = new[] { "community-value-sets:read" } }, Ct);

        links.StatusCode.Should().Be(HttpStatusCode.OK);
        form.StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(edit, HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(membersOfTheCommunity, HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        communityAdminToken.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}
