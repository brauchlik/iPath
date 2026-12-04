using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Api.Security;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Application.UploadLinks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Conventions;

// UPLINK1: an upload link is default deny, like a device token and an API token. Only endpoints marked AllowedForUploadLinks are reachable with a "Bearer ipu_..." value, and the marked set is a
// committed list (UploadLinkAllowedEndpoints.txt), so a new endpoint is never reachable by a link by accident.
public sealed partial class UploadLinkScopeTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public void MarkedEndpoints_AreExactlyTheCommittedList_AndOnlyTheTwoUploadStartsAreCaseBound()
    {
        var committed = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "test", "iPath.Api.Tests", "Conventions", "UploadLinkAllowedEndpoints.txt"))
            .Where(l => l.Length > 0).Order(StringComparer.Ordinal).ToList();

        var marked = Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<UploadLinkAllowed>() is not null).Select(e => e.Name).Order(StringComparer.Ordinal).ToList();

        marked.Except(committed).Should().BeEmpty("these endpoints are marked AllowedForUploadLinks but not in UploadLinkAllowedEndpoints.txt: an upload link can reach them");
        committed.Except(marked).Should().BeEmpty("these endpoints are in UploadLinkAllowedEndpoints.txt but no longer marked");
        Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<UploadLinkAllowed>() is { CaseBound: true }).Select(e => e.Name).Order(StringComparer.Ordinal).Should().Equal("POST /api/cases/{id:guid}/images", "POST /api/cases/{id:guid}/uploads");

        // Nothing that makes, lists or revokes links, creates or deletes a case (the only DELETE is the abort of an upload), or touches an account or an admin function is on the list.
        committed.Should().NotContain(c => c.Contains("upload-links") || c.Contains("/admin/") || c.Contains("/account/") || c.StartsWith("DELETE /api/cases", StringComparison.Ordinal));
    }

    // The guard's own answer (UploadLink.NotAllowed) for every other endpoint under /api, whatever the endpoint would say: a 403 from the authorizer or a 401 must not be able to stand in for it.
    // A valid ticket, so only the guard can be what refuses.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_EveryUnmarkedEndpoint_IsRefusedByTheGuard_Anonymous_Ones_Included()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "linkscope");
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync("link-scope", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var created = (await (await owner.PostAsync($"/api/cases/{@case.Id}/upload-links", null, Ct)).Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        using var link = _factory.CreateTokenClient(created.Ticket);
        var unmarked = Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<UploadLinkAllowed>() is null).ToList();

        unmarked.Count.Should().BeGreaterThan(100, "the walk found the real endpoint table");
        foreach (var (name, endpoint) in unmarked)
        {
            var path = ParameterPattern().Replace(endpoint.RoutePattern.RawText!, m => m.Groups[2].Value switch
            {
                "guid" => Guid.NewGuid().ToString(),
                "int" => "1",
                _ => "x",
            });
            foreach (var method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
                var response = await link.SendAsync(request, Ct);

                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, name);
                (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("UploadLink.NotAllowed", name);
            }
        }

        // The marked ones are past the guard: the identity answers, the limits answer, and the upload of another case is the wrong-case answer.
        (await link.GetAsync("/api/upload-link/self", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await link.GetAsync("/api/upload-limits", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var elsewhere = new HttpRequestMessage(HttpMethod.Post, $"/api/cases/{Guid.NewGuid()}/images") { Content = TestQuestionnaires.Upload([1]) };
        await AccountTests.AssertProblemAsync(await link.SendAsync(elsewhere, Ct), HttpStatusCode.Forbidden, "UploadLink.WrongCase");
    }

    // The guard looks at the header, not at the ticket: a wrong ticket gets the same answer as a right one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_UnmarkedEndpoint_WrongTicketGetsTheSameAnswerAsARightOne()
    {
        var (owner, account) = await _factory.SignedInClientAsync("link-scope-same", Ct);
        var community = await _factory.CreateCommunityAsync(Ct, "linkscopesame");
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var created = (await (await owner.PostAsync($"/api/cases/{@case.Id}/upload-links", null, Ct)).Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        using var right = _factory.CreateTokenClient(created.Ticket);
        using var wrong = _factory.CreateTokenClient("ipu_wrong");

        await AccountTests.AssertSameAnswerAsync(await wrong.GetAsync("/api/admin/settings", Ct), await right.GetAsync("/api/admin/settings", Ct));
    }

    private IEnumerable<(string Name, RouteEndpoint Endpoint)> Endpoints() =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/", StringComparison.Ordinal) && e.Metadata.GetMetadata<HttpMethodMetadata>() is not null)
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Select(m => ($"{m} {e.RoutePattern.RawText!.TrimEnd('/')}", e)))
            .DistinctBy(e => e.Item1);

    [GeneratedRegex(@"\{(\w+)(?::(\w+))?\}")]
    private static partial Regex ParameterPattern();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

// The second check, from the principal after authentication. A middleware at the very start gives the request an identity with the link claim and no Authorization header and no cookie, so the guard
// that reads the header never fires: only the principal check can refuse it, and the case check is the principal's own claim.
public sealed class UploadLinkPrincipalGuardTests(UploadLinkPrincipalGuardTests.PrincipalApiFactory factory) : IClassFixture<UploadLinkPrincipalGuardTests.PrincipalApiFactory>
{
    private const string Header = "X-Test-Link-Principal";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LinkPrincipal_OnAnUnmarkedEndpoint_RefusedByThePrincipalGuard_MarkedOnesPassItAndTheCaseIsChecked()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateTokenClient();
        client.DefaultRequestHeaders.Add(Header, "1");

        var unmarked = await client.GetAsync("/api/admin/settings", Ct);
        var anonymousEndpoint = await client.GetAsync("/api/password-rules", Ct);
        var marked = await client.GetAsync("/api/upload-limits", Ct);
        using var wrongCase = new HttpRequestMessage(HttpMethod.Post, $"/api/cases/{Guid.NewGuid()}/images") { Content = TestQuestionnaires.Upload([1]) };
        var upload = await client.SendAsync(wrongCase, Ct);

        await AccountTests.AssertProblemAsync(unmarked, HttpStatusCode.Forbidden, "UploadLink.NotAllowed");
        await AccountTests.AssertProblemAsync(anonymousEndpoint, HttpStatusCode.Forbidden, "UploadLink.NotAllowed");
        (await marked.Content.ReadAsStringAsync(Ct)).Should().NotContain("UploadLink.NotAllowed", "a marked endpoint is past the principal guard (the account does not exist, so the authorizer answers)");
        await AccountTests.AssertProblemAsync(upload, HttpStatusCode.Forbidden, "UploadLink.WrongCase");
    }

    public sealed class PrincipalApiFactory : ApiFactory
    {
        public PrincipalApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ExtraServices = services => services.AddSingleton<IStartupFilter, LinkPrincipalFilter>();
        }
    }

    private sealed class LinkPrincipalFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.ContainsKey(Header))
                {
                    context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                        [
                            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
                            new System.Security.Claims.Claim(UploadLinkClaims.LinkId, Guid.NewGuid().ToString()),
                            new System.Security.Claims.Claim(UploadLinkClaims.CaseId, Guid.NewGuid().ToString()),
                        ],
                        "Test"));
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
