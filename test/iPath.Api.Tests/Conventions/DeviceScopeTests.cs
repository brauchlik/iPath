using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Api.Security;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Conventions;

// MOB1 (the architect's token scope): a device token is default deny. Only endpoints marked AllowedForDevices are reachable with a bearer token, and
// the marked set is a committed list, so a new endpoint is never reachable by a device by accident.
public sealed partial class DeviceScopeTests(SqliteApiFactory factory) : IClassFixture<SqliteApiFactory>
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public void MarkedEndpoints_AreExactlyTheCommittedList()
    {
        var committed = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "test", "iPath.Api.Tests", "Conventions", "DeviceAllowedEndpoints.txt"))
            .Where(l => l.Length > 0).Order(StringComparer.Ordinal).ToList();

        var marked = Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<DeviceAllowed>() is not null).Select(e => e.Name).Order(StringComparer.Ordinal).ToList();

        marked.Except(committed).Should().BeEmpty("these endpoints are marked AllowedForDevices but not in DeviceAllowedEndpoints.txt: a paired device can reach them");
        committed.Except(marked).Should().BeEmpty("these endpoints are in DeviceAllowedEndpoints.txt but no longer marked");
    }

    // The guard's own answer (Device.NotAllowed), for every other endpoint under /api, whatever the endpoint would say: a 403 from the
    // authorizer or a 401 must not be able to stand in for it. A valid token, so only the guard can be what refuses.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_EveryUnmarkedEndpoint_IsRefusedByTheGuard()
    {
        var (browser, _) = await _factory.SignedInClientAsync("scope-all", Ct);
        var device = await _factory.PairAsync(browser, "Scope", Ct);
        var unmarked = Endpoints().Where(e => e.Endpoint.Metadata.GetMetadata<DeviceAllowed>() is null).ToList();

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
                var response = await device.Client.SendAsync(request, Ct);

                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, name);
                (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Device.NotAllowed", name);
            }
        }
    }

    // Anonymous endpoints too: a device token never reaches the sign-out (which ends the account's browser streams), the registration or the
    // pairing call.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/api/account/logout")]
    [InlineData("/api/account/register")]
    [InlineData("/api/devices/pair")]
    [InlineData("/api/devices/pairing-codes")]
    public async Task Bearer_AnonymousAndAccountEndpoints_Refused(string path)
    {
        var (browser, _) = await _factory.SignedInClientAsync("scope-anon", Ct);
        var device = await _factory.PairAsync(browser, "Scope", Ct);

        var response = await device.Client.PostAsJsonAsync(path, new { }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Device.NotAllowed");
    }

    // The guard looks at the header, not at the token: a wrong token gets the same answer, so it says nothing about tokens.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_UnmarkedEndpoint_WrongTokenGetsTheSameAnswerAsARightOne()
    {
        var (browser, _) = await _factory.SignedInClientAsync("scope-same", Ct);
        var device = await _factory.PairAsync(browser, "Scope", Ct);
        using var wrong = _factory.CreateAppClient("ipd_wrong");

        var right = await device.Client.GetAsync("/api/admin/settings", Ct);
        var other = await wrong.GetAsync("/api/admin/settings", Ct);

        await AccountTests.AssertSameAnswerAsync(other, right);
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

// The second check, from the principal after authentication. A middleware at the very start gives the request an identity with the device claim
// and no Authorization header and no cookie, so the guard that reads the header never fires: only the principal check can refuse it.
public sealed class DevicePrincipalGuardTests(DevicePrincipalGuardTests.PrincipalApiFactory factory) : IClassFixture<DevicePrincipalGuardTests.PrincipalApiFactory>
{
    private const string Header = "X-Test-Device-Principal";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DevicePrincipal_OnAnUnmarkedEndpoint_RefusedByThePrincipalGuard_MarkedOnesPassIt()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateAppClient();
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Add(Header, "1");

        var unmarked = await client.GetAsync("/api/admin/settings", Ct);
        var anonymousEndpoint = await client.GetAsync("/api/password-rules", Ct);
        var marked = await client.GetAsync("/api/cases/counts", Ct);

        await AccountTests.AssertProblemAsync(unmarked, HttpStatusCode.Forbidden, "Device.NotAllowed");
        await AccountTests.AssertProblemAsync(anonymousEndpoint, HttpStatusCode.Forbidden, "Device.NotAllowed");
        (await marked.Content.ReadAsStringAsync(Ct)).Should().NotContain("Device.NotAllowed", "a marked endpoint is past the principal guard (the account does not exist, so the authorizer answers)");
    }

    public sealed class PrincipalApiFactory : ApiFactory
    {
        public PrincipalApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            ExtraServices = services => services.AddSingleton<IStartupFilter, DevicePrincipalFilter>();
        }
    }

    private sealed class DevicePrincipalFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.ContainsKey(Header))
                {
                    context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                        [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new System.Security.Claims.Claim(DeviceClaims.DeviceId, Guid.NewGuid().ToString())],
                        "Test"));
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
