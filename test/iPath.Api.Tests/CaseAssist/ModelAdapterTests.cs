using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;
using iPath.Infrastructure.CaseAssist;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.CaseAssist;

// A handler that records what was sent and answers from a script: the adapters are tested against it (no network).
internal sealed class StubHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] script) : HttpMessageHandler
{
    private int next;

    public List<(Uri? Uri, Dictionary<string, string> Headers, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        Requests.Add((request.RequestUri, headers, request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));
        return script[Math.Min(next++, script.Length - 1)](request);
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

public sealed class ModelAdapterTests
{
    private static readonly JsonObject Schema = JsonNode.Parse("""{"type":"object","additionalProperties":false,"required":["a"],"properties":{"a":{"type":["string","null"]}}}""")!.AsObject();

    private static ModelAsk Ask(int images = 0) =>
        new("Be exact.", "Case text here", [.. Enumerable.Range(0, images).Select(_ => (ReadOnlyMemory<byte>)new byte[] { 1, 2, 3 })], Schema, 256, TimeSpan.FromSeconds(10));

    private static AssistProviderOptions OpenAi(string? key = "secret-key", bool structured = true, bool vision = true, string? extra = null) =>
        new("qwen", ProviderKind.OpenAi, new Uri("https://llm.example.org/v1/"), key, "qwen-test", structured, vision, extra, External: false);

    private static OpenAiCompatibleModel OpenAiModel(StubHandler handler, AssistProviderOptions options) =>
        new(options, new HttpClient(handler) { BaseAddress = options.BaseUrl }, new FakeTimeProvider());

    private const string OpenAiOk = """{"model":"qwen-test-2","choices":[{"finish_reason":"stop","message":{"content":"{\"a\":\"x\"}"}}],"usage":{"prompt_tokens":123,"completion_tokens":7}}""";

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAi_Request_HasKeyHeader_SchemaAsJsonSchema_ImageAsDataUrl_AndExtraBodyMerged()
    {
        var handler = new StubHandler(_ => StubHandler.Json(OpenAiOk));
        var model = OpenAiModel(handler, OpenAi(extra: """{"chat_template_kwargs":{"enable_thinking":false}}"""));

        var answer = await model.AskAsync(Ask(images: 1), CancellationToken.None);

        var (uri, headers, bodyText) = handler.Requests.Single();
        uri!.ToString().Should().Be("https://llm.example.org/v1/chat/completions");
        headers["Authorization"].Should().Be("Bearer secret-key");
        var body = JsonNode.Parse(bodyText)!;
        body["model"]!.GetValue<string>().Should().Be("qwen-test");
        body["temperature"]!.GetValue<int>().Should().Be(0);
        body["max_tokens"]!.GetValue<int>().Should().Be(256);
        body["response_format"]!["type"]!.GetValue<string>().Should().Be("json_schema");
        body["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>().Should().BeTrue();
        body["response_format"]!["json_schema"]!["schema"]!.ToJsonString().Should().Be(Schema.ToJsonString());
        body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>().Should().BeFalse();
        body["messages"]![0]!["content"]!.GetValue<string>().Should().Be("Be exact.");
        var user = body["messages"]![1]!["content"]!.AsArray();
        user[0]!["text"]!.GetValue<string>().Should().Be("Case text here");
        user[1]!["image_url"]!["url"]!.GetValue<string>().Should().Be("data:image/jpeg;base64," + Convert.ToBase64String([1, 2, 3]));
        (answer.Outcome, answer.InputTokens, answer.OutputTokens, answer.ModelVersion).Should().Be((ModelOutcome.Ok, 123, 7, "qwen-test-2"));
        answer.Json!["a"]!.GetValue<string>().Should().Be("x");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAi_WithoutStructuredOutput_SchemaGoesIntoTheInstructions_AndNoKeyMeansNoHeader()
    {
        var handler = new StubHandler(_ => StubHandler.Json(OpenAiOk.Replace("{\\\"a\\\":\\\"x\\\"}", "```json\\n{\\\"a\\\":\\\"x\\\"}\\n```")));
        var model = OpenAiModel(handler, OpenAi(key: null, structured: false));

        var answer = await model.AskAsync(Ask(), CancellationToken.None);

        var (_, headers, bodyText) = handler.Requests.Single();
        headers.Should().NotContainKey("Authorization");
        var body = JsonNode.Parse(bodyText)!;
        body["response_format"]!["type"]!.GetValue<string>().Should().Be("json_object");
        body["messages"]![0]!["content"]!.GetValue<string>().Should().Contain("Be exact.").And.Contain(Schema.ToJsonString());
        body["messages"]![1]!["content"]!.GetValue<string>().Should().Be("Case text here", "no image: a plain text message");
        answer.Json!["a"]!.GetValue<string>().Should().Be("x", "a code fence around the JSON is tolerated");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAi_NoVision_ImagesAreNotSent()
    {
        var handler = new StubHandler(_ => StubHandler.Json(OpenAiOk));
        var model = OpenAiModel(handler, OpenAi(vision: false));

        model.AcceptsImages.Should().BeFalse();
        await model.AskAsync(Ask(images: 1), CancellationToken.None);

        handler.Requests.Single().Body.Should().NotContain("image_url");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(HttpStatusCode.TooManyRequests, ModelOutcome.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ModelOutcome.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, ModelOutcome.Refused)]
    [InlineData(HttpStatusCode.InternalServerError, ModelOutcome.Refused)]
    public async Task OpenAi_ErrorStatus_MapsToAnOutcome_AndTheErrorBodyIsNotKept(HttpStatusCode status, ModelOutcome outcome)
    {
        var handler = new StubHandler(_ => StubHandler.Json("""{"error":{"message":"echo: Case text here"}}""", status));
        var model = OpenAiModel(handler, OpenAi());

        var answer = await model.AskAsync(Ask() with { Timeout = TimeSpan.FromSeconds(2) }, CancellationToken.None);

        answer.Outcome.Should().Be(outcome);
        answer.Json.Should().BeNull();
        answer.ToString().Should().NotContain("Case text here");
        handler.Requests.Should().HaveCount(1, "a budget of two seconds leaves no room for the retry");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAi_503ThenOk_RetriesOnce_WhileTheBudgetAllows()
    {
        var handler = new StubHandler(_ => StubHandler.Json("{}", HttpStatusCode.ServiceUnavailable), _ => StubHandler.Json(OpenAiOk));
        var time = new FakeTimeProvider();
        var model = new OpenAiCompatibleModel(OpenAi(), new HttpClient(handler) { BaseAddress = new Uri("https://llm.example.org/v1/") }, time);

        var asked = model.AskAsync(Ask(), CancellationToken.None);
        while (!asked.IsCompleted)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        (await asked).Outcome.Should().Be(ModelOutcome.Ok);
        handler.Requests.Should().HaveCount(2);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("""{"choices":[{"finish_reason":"length","message":{"content":"{\"a\":"}}],"usage":{"prompt_tokens":5,"completion_tokens":256}}""")]
    [InlineData("""{"choices":[{"finish_reason":"stop","message":{"content":"I cannot do that"}}]}""")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("not json at all")]
    public async Task OpenAi_TruncatedOrUnparsableAnswer_IsUnusable(string body)
    {
        var handler = new StubHandler(_ => StubHandler.Json(body));
        var model = OpenAiModel(handler, OpenAi());

        var answer = await model.AskAsync(Ask(), CancellationToken.None);

        answer.Outcome.Should().Be(ModelOutcome.Unusable);
        answer.Json.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OpenAi_ExceptionsNeverEscape_AndTheCallersCancellationStillDoes()
    {
        var broken = new StubHandler(_ => throw new HttpRequestException("connection refused: Case text here"));
        var answer = await OpenAiModel(broken, OpenAi()).AskAsync(Ask(), CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var cancel = () => OpenAiModel(new StubHandler(_ => StubHandler.Json(OpenAiOk)), OpenAi()).AskAsync(Ask(), cancelled.Token);

        answer.Outcome.Should().Be(ModelOutcome.Unavailable);
        await cancel.Should().ThrowAsync<OperationCanceledException>();
    }

    // ---- Gemini

    private static AssistProviderOptions GeminiOptions(string? thinking = null) =>
        new("gemini", ProviderKind.Gemini, new Uri("https://gemini.example.org/v1beta/"), "gem-key", "gemini-test", true, true, null, External: true, thinking);

    private const string GeminiOk = """{"candidates":[{"finishReason":"STOP","content":{"parts":[{"thought":true,"text":"hmm"},{"text":"{\"a\":\"y\"}"}]}}],"usageMetadata":{"promptTokenCount":200,"candidatesTokenCount":9,"thoughtsTokenCount":3},"modelVersion":"gemini-test-001"}""";

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Gemini_Request_KeyInHeaderNotInTheAddress_SchemaImageAndThinking()
    {
        var handler = new StubHandler(_ => StubHandler.Json(GeminiOk));
        var options = GeminiOptions("minimal");
        var model = new GeminiModel(options, new HttpClient(handler) { BaseAddress = options.BaseUrl }, new FakeTimeProvider());

        var answer = await model.AskAsync(Ask(images: 1), CancellationToken.None);

        var (uri, headers, bodyText) = handler.Requests.Single();
        uri!.ToString().Should().Be("https://gemini.example.org/v1beta/models/gemini-test:generateContent").And.NotContain("gem-key");
        headers["x-goog-api-key"].Should().Be("gem-key");
        var body = JsonNode.Parse(bodyText)!;
        body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>().Should().Be("Be exact.");
        var parts = body["contents"]![0]!["parts"]!.AsArray();
        parts[0]!["text"]!.GetValue<string>().Should().Be("Case text here");
        parts[1]!["inlineData"]!["mimeType"]!.GetValue<string>().Should().Be("image/jpeg");
        parts[1]!["inlineData"]!["data"]!.GetValue<string>().Should().Be(Convert.ToBase64String([1, 2, 3]));
        var config = body["generationConfig"]!;
        config["responseMimeType"]!.GetValue<string>().Should().Be("application/json");
        config["responseJsonSchema"]!.ToJsonString().Should().Be(Schema.ToJsonString());
        config["maxOutputTokens"]!.GetValue<int>().Should().Be(256);
        config["mediaResolution"]!.GetValue<string>().Should().Be("MEDIA_RESOLUTION_LOW");
        config["thinkingConfig"]!["thinkingLevel"]!.GetValue<string>().Should().Be("minimal");
        (answer.Outcome, answer.InputTokens, answer.OutputTokens, answer.ModelVersion).Should().Be((ModelOutcome.Ok, 200, 12, "gemini-test-001"));
        answer.Json!["a"]!.GetValue<string>().Should().Be("y", "the thought part is not the answer");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Gemini_WithoutImagesOrThinking_NeitherFieldIsSent_AndIsAlwaysExternal()
    {
        var handler = new StubHandler(_ => StubHandler.Json(GeminiOk));
        var options = GeminiOptions();
        var model = new GeminiModel(options, new HttpClient(handler) { BaseAddress = options.BaseUrl }, new FakeTimeProvider());

        await model.AskAsync(Ask(), CancellationToken.None);

        handler.Requests.Single().Body.Should().NotContain("thinkingConfig").And.NotContain("mediaResolution").And.NotContain("inlineData");
        model.External.Should().BeTrue();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(HttpStatusCode.TooManyRequests, ModelOutcome.RateLimited)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ModelOutcome.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, ModelOutcome.Refused)]
    public async Task Gemini_ErrorStatus_MapsToAnOutcome(HttpStatusCode status, ModelOutcome outcome)
    {
        var handler = new StubHandler(_ => StubHandler.Json("""{"error":{"message":"Case text here"}}""", status));
        var options = GeminiOptions();
        var model = new GeminiModel(options, new HttpClient(handler) { BaseAddress = options.BaseUrl }, new FakeTimeProvider());

        var answer = await model.AskAsync(Ask() with { Timeout = TimeSpan.FromSeconds(2) }, CancellationToken.None);

        answer.Outcome.Should().Be(outcome);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("""{"candidates":[{"finishReason":"MAX_TOKENS","content":{"parts":[{"text":"{\"a\":"}]}}]}""")]
    [InlineData("""{"candidates":[{"finishReason":"SAFETY"}]}""")]
    public async Task Gemini_TruncatedOrEmptyAnswer_IsUnusable(string body)
    {
        var handler = new StubHandler(_ => StubHandler.Json(body));
        var options = GeminiOptions();
        var model = new GeminiModel(options, new HttpClient(handler) { BaseAddress = options.BaseUrl }, new FakeTimeProvider());

        (await model.AskAsync(Ask(), CancellationToken.None)).Outcome.Should().Be(ModelOutcome.Unusable);
    }
}
