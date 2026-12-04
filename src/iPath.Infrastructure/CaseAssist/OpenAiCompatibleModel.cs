using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;

namespace iPath.Infrastructure.CaseAssist;

// Any OpenAI-compatible chat endpoint (LiteLLM, Ollama, llama.cpp, vLLM, a vendor with that API): POST {BaseUrl}/chat/completions, the key as a Bearer
// header when one is set. StructuredOutput asks the endpoint to enforce the schema (json_schema); without it the schema goes into the instructions
// and the validator does the rest. ExtraBody is merged into every request (for example a template switch that turns a model's thinking off).
public sealed class OpenAiCompatibleModel(AssistProviderOptions options, HttpClient http, TimeProvider time) : ICaseAssistModel
{
    public string Provider => options.Name;

    public string Model => options.Model;

    public bool External => options.External;

    public bool AcceptsImages => options.Vision;

    public TimeSpan? Timeout => options.Timeout;

    public async Task<ModelAnswer> AskAsync(ModelAsk ask, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var (outcome, body) = await AssistHttp.PostAsync(http, "chat/completions", Request(ask), Header(), ask.Timeout, time, ct);
        var elapsed = time.GetElapsedTime(started);
        if (outcome != ModelOutcome.Ok)
        {
            return ModelAnswer.Failed(outcome, elapsed);
        }

        var choice = (body?["choices"] as JsonArray)?.FirstOrDefault() as JsonObject;
        var content = (choice?["message"] as JsonObject)?["content"] as JsonValue;
        var usage = body?["usage"] as JsonObject;
        var answered = content is not null && content.TryGetValue<string>(out var text) ? AssistHttp.ParseAnswer(text) : null;
        var truncated = choice?["finish_reason"] is JsonValue reason && reason.TryGetValue<string>(out var why) && why == "length";
        var version = body?["model"] is JsonValue m && m.TryGetValue<string>(out var model) ? model : null;
        return new ModelAnswer(
            answered is null || truncated ? ModelOutcome.Unusable : ModelOutcome.Ok,
            truncated ? null : answered,
            AssistHttp.Tokens(usage?["prompt_tokens"]),
            AssistHttp.Tokens(usage?["completion_tokens"]),
            version,
            elapsed);
    }

    private (string, string)? Header() => string.IsNullOrEmpty(options.ApiKey) ? null : ("Authorization", "Bearer " + options.ApiKey);

    internal JsonObject Request(ModelAsk ask)
    {
        var instructions = ask.Instructions;
        JsonObject format;
        if (options.StructuredOutput)
        {
            format = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "answer", ["strict"] = true, ["schema"] = ask.Schema.DeepClone() },
            };
        }
        else
        {
            format = new JsonObject { ["type"] = "json_object" };
            instructions += "\n\nReply with only one JSON object that matches this JSON schema, no other text:\n" + ask.Schema.ToJsonString();
        }

        JsonNode user = ask.Jpegs.Count == 0 || !options.Vision
            ? ask.Prompt
            : new JsonArray(
                [new JsonObject { ["type"] = "text", ["text"] = ask.Prompt }, .. ask.Jpegs.Select(j => (JsonNode)new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(j.Span) },
                })]);
        var request = new JsonObject
        {
            ["model"] = options.Model,
            ["temperature"] = 0,
            ["max_tokens"] = ask.MaxOutputTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = instructions },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["response_format"] = format,
        };
        if (options.ExtraBody is { } extra && JsonNode.Parse(extra) is JsonObject merge)
        {
            foreach (var (key, value) in merge.ToList())
            {
                request[key] = value?.DeepClone();
            }
        }

        return request;
    }
}
