using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Conventions;

// TOKEN1: an API token is default deny. Only endpoints marked AllowedForTokens(scope) are reachable with a token, the marked set and each
// endpoint's scope are a committed list, and the scope decides: a token without it never reaches the endpoint, a token with it gets past the guard.
public sealed partial class ApiTokenScopeTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public void MarkedEndpoints_AreExactlyTheCommittedList_AndOnlyUseKnownScopes()
    {
        var committed = Committed().Select(c => $"{c.Name} {c.Scope}").Order(StringComparer.Ordinal).ToList();

        var marked = Endpoints()
            .Where(e => e.Endpoint.Metadata.GetMetadata<ApiTokenScope>() is not null)
            .Select(e => $"{e.Name} {e.Endpoint.Metadata.GetMetadata<ApiTokenScope>()!.Scope}")
            .Order(StringComparer.Ordinal)
            .ToList();

        marked.Except(committed).Should().BeEmpty("these endpoints are marked AllowedForTokens but not in ApiTokenEndpoints.txt (or with another scope): an API token can reach them");
        committed.Except(marked).Should().BeEmpty("these lines of ApiTokenEndpoints.txt are no longer marked");
        committed.Select(c => c[(c.LastIndexOf(' ') + 1)..]).Should().OnlyContain(s => ApiScopes.IsKnown(s) && ApiScopes.Format().IsMatch(s));
    }

    // The guard's own answer for every other endpoint under /api, whatever the endpoint would say, with a token that holds every scope.
    // Then each line of the list: the token without its scope is refused by the scope guard, the token with it is past both guards.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Token_UnmarkedEndpointsAreRefusedByTheGuard_EveryListedEndpointNeedsItsScope()
    {
        var (_, account) = await _factory.SignedInClientAsync("tok-scope", Ct, Roles.Admin);
        var all = await _factory.SeedApiTokenAsync(account.Id, TestApiTokens.AllScopes, Ct);
        var listed = Committed().Select(c => c.Name).ToHashSet();
        var unmarked = Endpoints().Where(e => !listed.Contains(e.Name)).ToList();

        unmarked.Count.Should().BeGreaterThan(100, "the walk found the real endpoint table");
        foreach (var (name, endpoint) in unmarked)
        {
            var response = await SendAsync(all.Client, name, endpoint);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, name);
            (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("ApiToken.NotAllowed", name);
        }

        var byName = Endpoints().ToDictionary(e => e.Name);
        foreach (var scope in Committed().Select(c => c.Scope).Distinct())
        {
            var with = await _factory.SeedApiTokenAsync(account.Id, [scope], Ct);
            var without = await _factory.SeedApiTokenAsync(account.Id, TestApiTokens.AllScopes.Where(s => s != scope), Ct);
            foreach (var line in Committed().Where(c => c.Scope == scope))
            {
                var missing = await SendAsync(without.Client, line.Name, byName[line.Name].Endpoint);
                var allowed = await SendAsync(with.Client, line.Name, byName[line.Name].Endpoint);

                missing.StatusCode.Should().Be(HttpStatusCode.Forbidden, line.Name);
                (await missing.Content.ReadAsStringAsync(Ct)).Should().Contain("ApiToken.ScopeMissing", line.Name);
                (await allowed.Content.ReadAsStringAsync(Ct)).Should().NotContain("ApiToken.", $"{line.Name}: past both token guards");
                missing.Headers.Contains("Set-Cookie").Should().BeFalse(line.Name);
                allowed.Headers.Contains("Set-Cookie").Should().BeFalse(line.Name);
            }
        }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string name, RouteEndpoint endpoint)
    {
        var path = ParameterPattern().Replace(endpoint.RoutePattern.RawText!.TrimEnd('/'), m => m.Groups[2].Value switch
        {
            "guid" => Guid.NewGuid().ToString(),
            "int" => "1",
            _ => "x",
        });
        var method = name[..name.IndexOf(' ')];
        var request = new HttpRequestMessage(new HttpMethod(method), path);

        // An endpoint that accepts a file is matched by its content type, so the walk sends one; the others get an empty JSON body.
        if (endpoint.Metadata.GetMetadata<IAcceptsMetadata>() is { } accepts && accepts.ContentTypes.Contains("multipart/form-data"))
        {
            request.Content = TestQuestionnaires.Upload([1]);
        }
        else if (endpoint.Metadata.GetMetadata<IAcceptsMetadata>() is { } octet && octet.ContentTypes.Contains("application/octet-stream"))
        {
            request.Content = new ByteArrayContent([1]);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }
        else if (method != "GET" && method != "DELETE")
        {
            request.Content = JsonContent.Create(new { });
        }

        return client.SendAsync(request, Ct);
    }

    private static List<(string Name, string Scope)> Committed() =>
        [.. File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "test", "iPath.Api.Tests", "Conventions", "ApiTokenEndpoints.txt"))
            .Where(l => l.Length > 0)
            .Select(l => (Name: l[..l.LastIndexOf(' ')], Scope: l[(l.LastIndexOf(' ') + 1)..]))];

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
