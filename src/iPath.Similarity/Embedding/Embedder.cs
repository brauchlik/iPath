using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace iPath.Similarity.Embedding;

public interface IEmbedder
{
    string Model { get; }

    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
}

// HMAC-SHA256 with a key that lives outside the vector file: a stolen file alone does not let anyone test a guessed text against the
// stored hashes.
public sealed class TextHasher(byte[] key)
{
    public string Of(string text) => Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)));

    // Stored next to the model: another key means every stored hash is meaningless, so the index is rebuilt.
    public string Fingerprint() => Of("ipath-similarity-key-check");
}

// OpenAI-compatible /v1/embeddings (the LiteLLM in front of the DGX). Parallelism bounds the calls in flight; the request goes
// through the HttpClient's resilience pipeline (retry, timeout, circuit breaker). Case text leaves the process only here.
public sealed class OpenAiEmbedder : IEmbedder, IDisposable
{
    public const string ClientName = "embedding";

    private readonly HttpClient http;
    private readonly SemaphoreSlim parallelism;

    public OpenAiEmbedder(HttpClient http, EmbeddingSettings settings)
    {
        this.http = http;
        Model = settings.Model;
        parallelism = new SemaphoreSlim(settings.Parallelism, settings.Parallelism);
    }

    public string Model { get; }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        await parallelism.WaitAsync(ct);
        try
        {
            using var response = await http.PostAsJsonAsync("v1/embeddings", new EmbeddingRequest(Model, texts), ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new EmbeddingException((int)response.StatusCode);
            }

            var body = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(ct);
            if (body?.Data is not { } data || data.Count != texts.Count)
            {
                throw new EmbeddingException(null);
            }

            return data.OrderBy(d => d.Index).Select(d => d.Embedding).ToList();
        }
        finally
        {
            parallelism.Release();
        }
    }

    public void Dispose() => parallelism.Dispose();

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

    private sealed record EmbeddingResponse([property: JsonPropertyName("data")] List<EmbeddingItem>? Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[] Embedding);
}

// Only the status code is kept: a response body may echo the input text.
public sealed class EmbeddingException(int? statusCode)
    : Exception(statusCode is { } code ? $"The embedding endpoint answered {code}." : "The embedding endpoint's answer was not usable.");

public static class EmbeddingClientSetup
{
    public static IServiceCollection AddEmbedding(this IServiceCollection services, EmbeddingSettings settings)
    {
        services.AddSingleton(settings);
        services.AddHttpClient(OpenAiEmbedder.ClientName, client =>
            {
                client.BaseAddress = new Uri(settings.BaseUrl + "/");
                client.Timeout = Timeout.InfiniteTimeSpan;
                if (!string.IsNullOrEmpty(settings.ApiKey))
                {
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
                }
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddStandardResilienceHandler(options =>
            {
                var attempt = TimeSpan.FromSeconds(settings.TimeoutSeconds);
                options.AttemptTimeout.Timeout = attempt;
                options.TotalRequestTimeout.Timeout = attempt * 3;
                options.CircuitBreaker.SamplingDuration = attempt * 2;
            });
        services.AddSingleton<IEmbedder>(p => new OpenAiEmbedder(p.GetRequiredService<IHttpClientFactory>().CreateClient(OpenAiEmbedder.ClientName), p.GetRequiredService<EmbeddingSettings>()));
        return services;
    }
}
