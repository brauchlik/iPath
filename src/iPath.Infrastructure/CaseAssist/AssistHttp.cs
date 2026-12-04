using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;

namespace iPath.Infrastructure.CaseAssist;

// What both adapters share: one POST with a time budget, one retry for 429 and 503 while the budget allows, and the mapping of every failure to a
// ModelOutcome. The error body is read and discarded (a provider may echo the case text), exceptions never reach the caller, and nothing here logs.
internal static class AssistHttp
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    // The retry needs this much of the budget left after the delay.
    private static readonly TimeSpan RetryNeeds = TimeSpan.FromSeconds(3);

    public static async Task<(ModelOutcome Outcome, JsonNode? Body)> PostAsync(
        HttpClient http,
        string path,
        JsonObject body,
        (string Name, string Value)? header,
        TimeSpan timeout,
        TimeProvider time,
        CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(timeout);
        var payload = body.ToJsonString();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
                if (header is { } h)
                {
                    request.Headers.TryAddWithoutValidation(h.Name, h.Value);
                }

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    if (attempt == 0 && await RetryAllowedAsync(budget, timeout, time))
                    {
                        continue;
                    }

                    return (response.StatusCode == HttpStatusCode.TooManyRequests ? ModelOutcome.RateLimited : ModelOutcome.Unavailable, null);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return (ModelOutcome.Refused, null);
                }

                var text = await response.Content.ReadAsStringAsync(budget.Token);
                return (ModelOutcome.Ok, JsonNode.Parse(text));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (ModelOutcome.Timeout, null);
            }
            catch (JsonException)
            {
                return (ModelOutcome.Unusable, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                return (ModelOutcome.Unavailable, null);
            }
        }
    }

    private static async Task<bool> RetryAllowedAsync(CancellationTokenSource budget, TimeSpan timeout, TimeProvider time)
    {
        // The budget's own clock is the system's; the delay is short and fixed.
        if (timeout < RetryDelay + RetryNeeds)
        {
            return false;
        }

        try
        {
            await Task.Delay(RetryDelay, time, budget.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // The model's JSON answer: the text parsed, or the part between the first { and the last } (a model that wraps it in a code fence).
    public static JsonNode? ParseAnswer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            var from = text.IndexOf('{');
            var to = text.LastIndexOf('}');
            if (from < 0 || to <= from)
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(text[from..(to + 1)]);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    public static int Tokens(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var count) ? count : 0;
}
