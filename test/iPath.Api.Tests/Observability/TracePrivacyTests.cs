using System.Diagnostics;
using System.Net;
using iPath.Api.Observability;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace iPath.Api.Tests.Observability;

public sealed class TracePrivacyTests
{
    private const string Secret = "one-time-code-123";

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Scrub_ActivityWithQueryAndDeviceTags_RemovesThem()
    {
        using var source = new ActivitySource("test.scrub");
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        using var activity = source.StartActivity("GET")!;
        activity.SetTag("url.query", $"code={Secret}");
        activity.SetTag("url.full", $"https://example.test/cb?code={Secret}#frag");
        activity.SetTag("user_agent.original", "Mozilla/5.0");
        activity.SetTag("client.address", "203.0.113.7");
        activity.SetTag("url.path", "/cb");

        TraceRedaction.Scrub(activity);

        activity.GetTagItem("url.query").Should().BeNull();
        activity.GetTagItem("url.full").Should().Be("https://example.test/cb");
        activity.GetTagItem("user_agent.original").Should().BeNull();
        activity.GetTagItem("client.address").Should().BeNull();
        activity.GetTagItem("url.path").Should().Be("/cb");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("https://example.test/a?x=1", "https://example.test/a")]
    [InlineData("https://example.test/a#f", "https://example.test/a")]
    [InlineData("https://example.test/a", "https://example.test/a")]
    public void WithoutQuery_Url_DropsQueryAndFragment(string url, string expected) =>
        TraceRedaction.WithoutQuery(url).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task HttpClientSpan_RequestWithQuery_HasNoQueryInUrlFull()
    {
        var spans = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddHttpClientInstrumentation(TraceRedaction.Configure)
            .AddInMemoryExporter(spans)
            .Build();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        var send = () => client.GetAsync($"http://127.0.0.1:1/callback?code={Secret}", TestContext.Current.CancellationToken);

        await send.Should().ThrowAsync<HttpRequestException>();
        // Other tests' hosts in this process (their own exporters) produce client spans too.
        var callback = spans.ToArray().Where(s => (s.GetTagItem("url.full") as string)?.Contains("/callback") == true).ToList();
        callback.Should().NotBeEmpty();
        callback.Should().OnlyContain(s => (s.GetTagItem("url.full") as string) == "http://127.0.0.1:1/callback");
        callback.SelectMany(s => s.TagObjects).Select(t => t.Value?.ToString()).Should().NotContain(v => v!.Contains(Secret));
    }
}

public sealed class OpenTelemetryApiFactory : ApiFactory
{
    public const string DeadEndpoint = "http://127.0.0.1:1";

    public OpenTelemetryApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
    {
        ExtraSettings = new Dictionary<string, string>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:Logs:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = DeadEndpoint,
            ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "grpc",
        };
        ExtraServices = services => services.ConfigureOpenTelemetryTracerProvider(b => b.AddInMemoryExporter(Spans));
    }

    public List<Activity> Spans { get; } = [];
}

// Enabled with a collector nobody listens on: the app must start and answer; the exporters fail on their own thread.
public sealed class OpenTelemetryHostTests : IClassFixture<OpenTelemetryApiFactory>
{
    private const string Secret = "search-text-patient-name";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // xUnit builds a new instance per test and runs the tests of a class one after the other, so this starts every test with an empty list.
    // The exporter also receives the server spans of every other host in the process (the ASP.NET Core source is process-wide), hence the
    // tests match on a path no other test uses.
    private readonly OpenTelemetryApiFactory factory;

    public OpenTelemetryHostTests(OpenTelemetryApiFactory factory)
    {
        this.factory = factory;
        lock (factory.Spans)
        {
            factory.Spans.Clear();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Request_CollectorUnreachable_AnswersBeforeAndAfterAFailedFlush()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateClient();

        var before = await client.GetAsync("/health", Ct);
        var flush = () => factory.Services.GetRequiredService<TracerProvider>().ForceFlush(3000);
        flush.Should().NotThrow();
        var after = await client.GetAsync("/health", Ct);

        before.StatusCode.Should().Be(HttpStatusCode.OK);
        after.StatusCode.Should().Be(HttpStatusCode.OK);
    }
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ServerSpan_RequestWithQueryString_HasNoQueryAndNoClientIdentity()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PrivacyTest/1.0");

        await client.GetAsync($"/health?q={Secret}&code=abc", Ct);
        var span = await WaitForServerSpanAsync(s => s.GetTagItem("url.path") as string == "/health");

        span.GetTagItem("url.query").Should().BeNull();
        span.GetTagItem("user_agent.original").Should().BeNull();
        span.GetTagItem("client.address").Should().BeNull();
        span.GetTagItem("network.peer.address").Should().BeNull();
        span.TagObjects.Select(t => t.Value?.ToString()).Should().NotContain(v => v!.Contains(Secret) || v.Contains("PrivacyTest"));
        span.TagObjects.Select(t => t.Key).Should().NotContain(k => k.StartsWith("http.request.header") || k.StartsWith("http.response.header"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ServerSpan_ApiRouteWithQueryString_TemplateNamedAndQueryAbsent()
    {
        factory.SkipIfUnavailable();
        using var client = factory.CreateClient();

        // A request of another test (here: another route under the same prefix) must not be taken for this test's span.
        await client.GetAsync("/api/value-sets/foreign/titles", Ct);
        await WaitForServerSpanAsync(s => (s.GetTagItem("url.path") as string) == "/api/value-sets/foreign/titles");
        var path = $"/api/value-sets/{Secret}/codes";

        await client.GetAsync($"{path}?q={Secret}", Ct);
        var span = await WaitForServerSpanAsync(s => s.GetTagItem("url.path") as string == path);

        span.GetTagItem("http.route").Should().Be("/api/value-sets/{id}/codes");
        span.DisplayName.Should().Be("GET /api/value-sets/{id}/codes");
        span.GetTagItem("url.query").Should().BeNull();
        span.TagObjects.Select(t => t.Value?.ToString()).Should().NotContain(v => v!.Contains($"q={Secret}"));
    }

    private async Task<Activity> WaitForServerSpanAsync(Func<Activity, bool> match)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(10);
        while (true)
        {
            Activity[] snapshot;
            lock (factory.Spans)
            {
                snapshot = [.. factory.Spans];
            }

            var found = snapshot.FirstOrDefault(s => s.Kind == ActivityKind.Server && match(s));
            if (found is not null)
            {
                TestContext.Current.SendDiagnosticMessage("tags: " + string.Join(", ", found.TagObjects.Select(t => $"{t.Key}={t.Value}")));
                return found;
            }

            if (TimeProvider.System.GetUtcNow() > deadline)
            {
                throw new TimeoutException("No server span for the request was exported.");
            }

            await Task.Delay(50, Ct);
        }
    }
}
