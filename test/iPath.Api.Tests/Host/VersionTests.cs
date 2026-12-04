using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Devices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace iPath.Api.Tests.Host;

// VERSION1: the server version lives in Directory.Build.props; GET /api/version and the anonymous GET /health show it, as X.Y.Z only.
public abstract class VersionTests(ApiFactory factory)
{
    private const string CheckName = "probe-of-the-private-database";
    private const string FailureText = "connection refused by a-private-machine";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string AssemblyVersion { get; } =
        typeof(GetApiVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    [Fact(Timeout = TestTimeouts.Flow)]
    public void AssemblyVersion_IsThePlainVersionOfTheBuild()
    {
        AssemblyVersion.Should().MatchRegex(@"^\d+\.\d+\.\d+$", "no commit hash or other suffix after the version");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Version_Anonymous_ApiVersionIsTheAssemblyVersionAndMinimumAppVersionIsUnchanged()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/version", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = (await response.Content.ReadFromJsonAsync<Dictionary<string, string?>>(Ct))!;
        json.Keys.Should().BeEquivalentTo("apiVersion", "minimumAppVersion", "commit", "builtOn");
        json["apiVersion"].Should().Be(AssemblyVersion);
        json["minimumAppVersion"].Should().Be("0");
        json["commit"].Should().Be("unknown", "no build arguments in a test host");
        json["builtOn"].Should().BeNull();
    }

    // VERSION2: the commit and the build time of the image (environment IPATH_BUILD_COMMIT and IPATH_BUILD_TIME) are on the anonymous version call and the system status.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Version_BuildEnvironmentSet_CarriesCommitAndBuiltOnOnVersionAndStatus_InvalidTimeIsDropped()
    {
        using var host = _factory.WithWebHostBuilder(b => b.UseSetting("IPATH_BUILD_COMMIT", "e74e608e").UseSetting("IPATH_BUILD_TIME", "2026-12-04T12:30:00Z"));
        using var client = host.CreateClient();
        using var badTime = _factory.WithWebHostBuilder(b => b.UseSetting("IPATH_BUILD_COMMIT", "zzzz").UseSetting("IPATH_BUILD_TIME", "soon"));
        using var badClient = badTime.CreateClient();

        var version = await client.GetFromJsonAsync<JsonElement>("/api/version", Ct);
        var status = await client.GetFromJsonAsync<JsonElement>("/api/system/status", Ct);
        var bad = await badClient.GetFromJsonAsync<JsonElement>("/api/version", Ct);

        version.GetProperty("commit").GetString().Should().Be("e74e608e");
        DateTimeOffset.Parse(version.GetProperty("builtOn").GetString()!, System.Globalization.CultureInfo.InvariantCulture).Should().Be(new DateTimeOffset(2026, 12, 4, 12, 30, 0, TimeSpan.Zero));
        status.GetProperty("commit").GetString().Should().Be("e74e608e");
        status.GetProperty("version").GetString().Should().Be(AssemblyVersion);
        status.GetProperty("builtOn").GetString().Should().StartWith("2026-12-04T12:30:00");
        bad.GetProperty("commit").GetString().Should().Be("unknown");
        bad.GetProperty("builtOn").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Health_Anonymous_AnswersStatusAndVersionOnly()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/health", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var properties = await ReadPropertiesAsync(response);
        properties.Keys.Should().BeEquivalentTo("status", "version");
        properties["status"].Should().Be("Healthy");
        properties["version"].Should().Be(AssemblyVersion);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(HealthStatus.Healthy, HttpStatusCode.OK)]
    [InlineData(HealthStatus.Degraded, HttpStatusCode.OK)]
    [InlineData(HealthStatus.Unhealthy, HttpStatusCode.ServiceUnavailable)]
    public async Task Health_CheckReportsAStatus_SameHttpStatusAsBeforeAndNoCheckNameOrFailureText(HealthStatus status, HttpStatusCode expected)
    {
        using var host = _factory.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddHealthChecks()
            .AddCheck(CheckName, () => new HealthCheckResult(status, FailureText, new InvalidOperationException(FailureText), new Dictionary<string, object> { ["host"] = "a-private-machine" }))));
        using var client = host.CreateClient();

        var response = await client.GetAsync("/health", Ct);

        response.StatusCode.Should().Be(expected);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain(CheckName).And.NotContain(FailureText).And.NotContain("a-private-machine");
        var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(body)!;
        properties.Keys.Should().BeEquivalentTo("status", "version");
        properties["status"].Should().Be(status.ToString());
        properties["version"].Should().Be(AssemblyVersion);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Health_CheckThrows_UnhealthyAnd503AndNoExceptionTextAnywhereInTheBody()
    {
        const string marker = "marker-exception-text-4711";
        using var host = _factory.WithWebHostBuilder(b => b.ConfigureServices(services => services.AddHealthChecks()
            .AddCheck(CheckName, new Func<HealthCheckResult>(() => throw new InvalidOperationException(marker)))));
        using var client = host.CreateClient();

        var response = await client.GetAsync("/health", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain(marker).And.NotContain(CheckName).And.NotContain("InvalidOperationException");
        var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(body)!;
        properties.Keys.Should().BeEquivalentTo("status", "version");
        properties["status"].Should().Be("Unhealthy");
    }

    private static async Task<Dictionary<string, string>> ReadPropertiesAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(Ct))!;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteVersionTests(SqliteApiFactory factory) : VersionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresVersionTests(PostgresApiFactory factory) : VersionTests(factory), IClassFixture<PostgresApiFactory>;
