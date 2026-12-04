using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Text;
using System.Text.Json;
using iPath.Similarity.Embedding;
using iPath.Similarity.Storage;
using Microsoft.Extensions.Configuration;

namespace iPath.Similarity.Tests;

public sealed class EmbeddingClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OpenAiEmbedder Embedder(HttpMessageHandler handler, int parallelism = 2) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://embedding.invalid/") }, new EmbeddingSettings("http://embedding.invalid", "key", "model-x", parallelism, 30));

    [Fact(Timeout = 60_000)]
    public async Task Embed_PostsModelAndInputsToTheEmbeddingsPath_AndReturnsVectorsInInputOrder()
    {
        var handler = new StubHandler(async request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/embeddings");
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(Ct)).RootElement;
            body.GetProperty("model").GetString().Should().Be("model-x");
            body.GetProperty("input").EnumerateArray().Select(e => e.GetString()).Should().Equal("one", "two");
            return Json("""{"data":[{"index":1,"embedding":[0,1]},{"index":0,"embedding":[1,0]}]}""");
        });

        var vectors = await Embedder(handler).EmbedAsync(["one", "two"], Ct);

        vectors[0].Should().Equal(1f, 0f);
        vectors[1].Should().Equal(0f, 1f);
    }

    [Fact(Timeout = 60_000)]
    public async Task Embed_ErrorAnswer_ThrowsWithTheStatusOnlyNotTheBody()
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("echo: SECRETCLINICALTEXT") }));

        var embed = async () => await Embedder(handler).EmbedAsync(["SECRETCLINICALTEXT"], Ct);

        var thrown = (await embed.Should().ThrowAsync<EmbeddingException>()).Which;
        thrown.Message.Should().Contain("400").And.NotContain("SECRETCLINICALTEXT");
    }

    [Fact(Timeout = 60_000)]
    public async Task Embed_WrongNumberOfVectors_IsRefused()
    {
        var handler = new StubHandler(_ => Task.FromResult(Json("""{"data":[{"index":0,"embedding":[1]}]}""")));

        var embed = async () => await Embedder(handler).EmbedAsync(["a", "b"], Ct);

        await embed.Should().ThrowAsync<EmbeddingException>();
    }

    [Fact(Timeout = 60_000)]
    public async Task Embed_NeverRunsMoreCallsAtOnceThanTheConfiguredParallelism()
    {
        var running = 0;
        var peak = 0;
        var handler = new StubHandler(async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref peak, now);
            await Task.Delay(50, Ct);
            Interlocked.Decrement(ref running);
            return Json("""{"data":[{"index":0,"embedding":[1]}]}""");
        });
        var embedder = Embedder(handler, parallelism: 2);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => embedder.EmbedAsync(["x"], Ct)));

        peak.Should().BeLessThanOrEqualTo(2);
    }

    [Fact(Timeout = 60_000)]
    public void Settings_ReadUrlKeyModelAndParallelismFromConfiguration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Embedding:BaseUrl"] = "https://litellm.local:4000/",
            ["Embedding:ApiKey"] = "k",
            ["Embedding:Model"] = "bge-m3",
            ["Embedding:Parallelism"] = "3",
        }).Build();

        var settings = EmbeddingSettings.FromConfiguration(config);

        settings.Should().Be(new EmbeddingSettings("https://litellm.local:4000", "k", "bge-m3", 3, 120));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("", "m")]
    [InlineData("not a url", "m")]
    [InlineData("https://x", "")]
    public void Settings_WithoutAUrlOrModel_AreRefused(string url, string model)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Embedding:BaseUrl"] = url, ["Embedding:Model"] = model }).Build();

        var read = () => EmbeddingSettings.FromConfiguration(config);

        read.Should().Throw<InvalidOperationException>();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("http://litellm.local:4000", "true")]
    [InlineData("http://litellm.local:4000", "false")]
    [InlineData("http://127.0.0.1:4000", "false")]
    [InlineData("http://127.0.0.1:4000", null)]
    [InlineData("ftp://127.0.0.1", "true")]
    public void Settings_PlainHttp_IsRefusedUnlessOptedInAndLoopback(string url, string? allow)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Embedding:BaseUrl"] = url, ["Embedding:Model"] = "m", ["Embedding:AllowInsecureHttp"] = allow }).Build();

        var read = () => EmbeddingSettings.FromConfiguration(config);

        read.Should().Throw<InvalidOperationException>().WithMessage("*https*");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("http://127.0.0.1:4000")]
    [InlineData("http://localhost:4000")]
    public void Settings_PlainHttpToLoopback_IsAcceptedWhenOptedIn(string url)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Embedding:BaseUrl"] = url, ["Embedding:Model"] = "m", ["Embedding:AllowInsecureHttp"] = "true" }).Build();

        var read = () => EmbeddingSettings.FromConfiguration(config);

        read.Should().NotThrow();
    }

    [Fact(Timeout = 60_000)]
    public async Task Embed_RedirectAnswer_IsNotFollowed()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        var followed = false;
        server.MapPost("/v1/embeddings", () => Results.Redirect("/elsewhere", permanent: false, preserveMethod: true));
        server.MapPost("/elsewhere", () =>
        {
            followed = true;
            return Results.Text("""{"data":[{"index":0,"embedding":[1]}]}""", "application/json");
        });
        await server.StartAsync(Ct);
        var address = server.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        var host = Host.CreateEmptyApplicationBuilder(null);
        host.Services.AddEmbedding(new EmbeddingSettings(address, "key", "m", 1, 30, AllowInsecureHttp: true));
        using var app = host.Build();

        var embed = async () => await app.Services.GetRequiredService<IEmbedder>().EmbedAsync(["x"], Ct);

        await embed.Should().ThrowAsync<EmbeddingException>().WithMessage("*30*");
        followed.Should().BeFalse();
        await server.StopAsync(Ct);
    }

    [Fact(Timeout = 60_000)]
    public void TextHasher_IsStableKeyedAndDiffersForDifferentText()
    {
        var a = new TextHasher(Encoding.UTF8.GetBytes("key-a-0123456789abcdef0123456789abcdef"));
        var b = new TextHasher(Encoding.UTF8.GetBytes("key-b-0123456789abcdef0123456789abcdef"));

        a.Of("abc").Should().Be(a.Of("abc")).And.NotBe(a.Of("abd")).And.NotBe(b.Of("abc"));
        a.Of("abc").Should().HaveLength(64).And.NotBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("abc"u8)));
        a.Fingerprint().Should().NotBe(b.Fingerprint());
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref target);
        }
        while (value > seen && Interlocked.CompareExchange(ref target, value, seen) != seen);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}

public sealed class DataFolderGuardTests
{
    [Fact(Timeout = 60_000)]
    public void Check_OrdinaryFolder_IsAccepted()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ipath-sim-tests", "plain");

        var check = () => DataFolderGuard.Check(folder, null);

        check.Should().NotThrow();
    }

    [Theory(Timeout = 60_000)]
    [InlineData("/data", true)]
    [InlineData("/data/sub/deeper", true)]
    [InlineData("/dataset", false)]
    [InlineData("/other", false)]
    public void IsSameOrInside_ComparesWholePathSegments(string path, bool inside)
    {
        var root = Path.Combine(Path.GetTempPath(), "guard-root");

        DataFolderGuard.IsSameOrInside(Path.Combine(root, path.TrimStart('/')), Path.Combine(root, "data")).Should().Be(inside);
    }
}
