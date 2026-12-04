using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;

namespace iPath.Infrastructure.CaseAssist;

// Google's generateContent: POST {BaseUrl}/models/{model}:generateContent, the key in the x-goog-api-key header (never in the address), the schema
// as responseJsonSchema, low image resolution, and a thinking level only when the provider names one (models of older families reject the field).
public sealed class GeminiModel(AssistProviderOptions options, HttpClient http, TimeProvider time) : ICaseAssistModel
{
    public string Provider => options.Name;

    public string Model => options.Model;

    public bool External => true;

    public bool AcceptsImages => options.Vision;

    public TimeSpan? Timeout => options.Timeout;

    public async Task<ModelAnswer> AskAsync(ModelAsk ask, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var path = $"models/{Uri.EscapeDataString(options.Model)}:generateContent";
        var (outcome, body) = await AssistHttp.PostAsync(http, path, Request(ask), ("x-goog-api-key", options.ApiKey ?? string.Empty), ask.Timeout, time, ct);
        var elapsed = time.GetElapsedTime(started);
        if (outcome != ModelOutcome.Ok)
        {
            return ModelAnswer.Failed(outcome, elapsed);
        }

        var candidate = (body?["candidates"] as JsonArray)?.FirstOrDefault() as JsonObject;
        var parts = ((candidate?["content"] as JsonObject)?["parts"] as JsonArray) ?? [];
        var text = string.Concat(parts.OfType<JsonObject>().Where(p => p["thought"] is not JsonValue t || !t.TryGetValue<bool>(out var thought) || !thought)
            .Select(p => p["text"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty));
        var usage = body?["usageMetadata"] as JsonObject;
        var truncated = candidate?["finishReason"] is JsonValue reason && reason.TryGetValue<string>(out var why) && why == "MAX_TOKENS";
        var answered = AssistHttp.ParseAnswer(text);
        var version = body?["modelVersion"] is JsonValue m && m.TryGetValue<string>(out var model) ? model : null;
        return new ModelAnswer(
            answered is null || truncated ? ModelOutcome.Unusable : ModelOutcome.Ok,
            truncated ? null : answered,
            AssistHttp.Tokens(usage?["promptTokenCount"]),
            AssistHttp.Tokens(usage?["candidatesTokenCount"]) + AssistHttp.Tokens(usage?["thoughtsTokenCount"]),
            version,
            elapsed);
    }

    internal JsonObject Request(ModelAsk ask)
    {
        var parts = new JsonArray(new JsonObject { ["text"] = ask.Prompt });
        var withImages = ask.Jpegs.Count > 0 && options.Vision;
        if (withImages)
        {
            foreach (var jpeg in ask.Jpegs)
            {
                parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = "image/jpeg", ["data"] = Convert.ToBase64String(jpeg.Span) } });
            }
        }

        var config = new JsonObject
        {
            ["temperature"] = 0,
            ["maxOutputTokens"] = ask.MaxOutputTokens,
            ["responseMimeType"] = "application/json",
            ["responseJsonSchema"] = ask.Schema.DeepClone(),
        };
        if (withImages)
        {
            config["mediaResolution"] = "MEDIA_RESOLUTION_LOW";
        }

        if (options.ThinkingLevel is { } level)
        {
            config["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = level };
        }

        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = ask.Instructions }) },
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = config,
        };
    }
}
