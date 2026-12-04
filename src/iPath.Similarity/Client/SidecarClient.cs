using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using iPath.Similarity.Api;

namespace iPath.Similarity.Client;

public interface ISidecar
{
    Task<UpsertResponse> UpsertAsync(IReadOnlyList<UpsertItem> items, CancellationToken ct);

    // Null: the case is not indexed under that kind.
    Task<IReadOnlyList<SearchHitDto>?> SearchByIdAsync(Guid caseId, SimilarityKind kind, SimilarityKind target, int k, CancellationToken ct);

    Task<EntriesResponse> ListAsync(long after, CancellationToken ct);

    Task DeleteAsync(Guid caseId, SimilarityKind kind, CancellationToken ct);

    Task CompactAsync(CancellationToken ct);
}

// The index and evaluate commands talk to the sidecar over loopback with the shared token. The address is never configurable
// beyond the port, so the token and the case text cannot be pointed at another host.
public sealed class SidecarClient(HttpClient http) : ISidecar
{
    public const string ClientName = "sidecar";

    public static void Configure(HttpClient client, SidecarSettingsForClient settings)
    {
        client.BaseAddress = new Uri($"http://127.0.0.1:{settings.Port}/");
        client.Timeout = TimeSpan.FromMinutes(5);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.Token);
    }

    public async Task<UpsertResponse> UpsertAsync(IReadOnlyList<UpsertItem> items, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("v1/vectors", new UpsertRequest(items.ToList()), ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UpsertResponse>(ct))!;
    }

    public async Task<IReadOnlyList<SearchHitDto>?> SearchByIdAsync(Guid caseId, SimilarityKind kind, SimilarityKind target, int k, CancellationToken ct)
    {
        var request = new SearchRequest(null, caseId, kind.ToString().ToLowerInvariant(), target.ToString().ToLowerInvariant(), k);
        using var response = await http.PostAsJsonAsync("v1/search", request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SearchResponse>(ct))!.Hits;
    }

    public async Task<EntriesResponse> ListAsync(long after, CancellationToken ct) =>
        (await http.GetFromJsonAsync<EntriesResponse>($"v1/entries?after={after}", ct))!;

    public async Task DeleteAsync(Guid caseId, SimilarityKind kind, CancellationToken ct)
    {
        using var response = await http.DeleteAsync($"v1/vectors/{caseId}?kind={kind.ToString().ToLowerInvariant()}", ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task CompactAsync(CancellationToken ct)
    {
        using var response = await http.PostAsync("v1/maintenance/compact", null, ct);
        response.EnsureSuccessStatusCode();
    }
}

public sealed record SidecarSettingsForClient(int Port, string Token)
{
    public static SidecarSettingsForClient FromConfiguration(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var section = configuration.GetSection(SidecarSettings.SectionName);
        var token = section["Token"];
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException($"'{SidecarSettings.SectionName}:Token' is required (user secrets or the environment).");
        }

        return new SidecarSettingsForClient(section.GetValue("Port", SidecarSettings.DefaultPort), token);
    }
}
