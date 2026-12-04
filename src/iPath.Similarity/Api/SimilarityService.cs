using iPath.Similarity.Embedding;
using iPath.Similarity.Storage;

namespace iPath.Similarity.Api;

public sealed record InvalidRequest(string Detail);

public sealed class SimilarityService(VectorStore store, IEmbedder embedder, SidecarSettings settings, TextHasher hasher)
{
    public const int MaxK = 100;
    public const int MaxList = 1000;

    public async Task<(UpsertResponse? Result, InvalidRequest? Error)> UpsertAsync(UpsertRequest request, CancellationToken ct)
    {
        if (request.Items is not { Count: > 0 } items || items.Count > settings.MaxBatch)
        {
            return (null, new InvalidRequest($"A batch holds 1 to {settings.MaxBatch} items."));
        }

        var pending = new List<(UpsertItem Item, SimilarityKind Kind, string Text, string Hash)>();
        var unchanged = 0;
        foreach (var item in items)
        {
            if (!TryKind(item.Kind, out var kind) || item.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(item.Text))
            {
                return (null, new InvalidRequest("Every item needs a case id, a kind (description or assessment) and a text."));
            }

            var text = Clip(item.Text);
            var hash = hasher.Of(text);
            if (await store.GetAsync(item.CaseId, kind, ct) is { } existing && existing.TextHash == hash && existing.Model == embedder.Model)
            {
                unchanged++;
                continue;
            }

            pending.Add((item, kind, text, hash));
        }

        if (pending.Count > 0)
        {
            var vectors = await embedder.EmbedAsync(pending.Select(p => p.Text).ToList(), ct);
            for (var i = 0; i < pending.Count; i++)
            {
                var (item, kind, _, hash) = pending[i];
                await store.UpsertAsync(item.CaseId, kind, embedder.Model, hash, Normalise(vectors[i]), ct);
            }
        }

        return (new UpsertResponse(pending.Count, unchanged), null);
    }

    public async Task<(int Removed, InvalidRequest? Error)> DeleteAsync(Guid caseId, string? kind, CancellationToken ct)
    {
        SimilarityKind? parsed = null;
        if (kind is not null)
        {
            if (!TryKind(kind, out var one))
            {
                return (0, new InvalidRequest("Unknown kind."));
            }

            parsed = one;
        }

        return (await store.DeleteAsync(caseId, parsed, ct), null);
    }

    // Null result: the query case is not indexed.
    public async Task<(SearchResponse? Result, InvalidRequest? Error, bool NotFound)> SearchAsync(SearchRequest request, CancellationToken ct)
    {
        if (request.K is < 1 or > MaxK)
        {
            return (null, new InvalidRequest($"k is 1 to {MaxK}."), false);
        }

        IReadOnlyList<SearchHit>? hits;
        if (request.CaseId is { } caseId)
        {
            if (request.Text is not null || !TryKind(request.Kind, out var kind) || !TryTarget(request.Target, kind, out var target))
            {
                return (null, new InvalidRequest("Search by case id needs a kind and no text."), false);
            }

            hits = await store.SearchByIdAsync(caseId, kind, target, request.K, ct);
            if (hits is null)
            {
                return (null, null, true);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Text) || !TryTarget(request.Target, SimilarityKind.Description, out var target))
            {
                return (null, new InvalidRequest("Search needs a text or a case id with a kind."), false);
            }

            var vector = Normalise((await embedder.EmbedAsync([Clip(request.Text)], ct))[0]);
            hits = await store.SearchAsync(vector, target, request.K, ct);
        }

        return (new SearchResponse(hits.Select(h => new SearchHitDto(h.CaseId, h.Kind.ToString().ToLowerInvariant(), h.Score)).ToList()), null, false);
    }

    public async Task<EntriesResponse> EntriesAsync(long after, int limit, CancellationToken ct)
    {
        var (items, next) = await store.ListAsync(after, Math.Clamp(limit, 1, MaxList), ct);
        return new EntriesResponse(items.Select(i => new EntryDto(i.CaseId, i.Kind.ToString().ToLowerInvariant())).ToList(), next);
    }

    public Task CompactAsync(CancellationToken ct) => store.CompactAsync(ct);

    public async Task<StatusResponse> StatusAsync(CancellationToken ct) =>
        new(await store.CountAsync(ct), embedder.Model, store.Dimension);

    public static bool TryKind(string? value, out SimilarityKind kind) =>
        Enum.TryParse(value, ignoreCase: true, out kind) && Enum.IsDefined(kind);

    private static bool TryTarget(string? value, SimilarityKind fallback, out SimilarityKind target)
    {
        target = fallback;
        return value is null || TryKind(value, out target);
    }

    private string Clip(string text) => TextLimit.Clip(text, settings.MaxTextChars);

    private static float[] Normalise(float[] vector)
    {
        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        return norm == 0 ? vector : vector.Select(x => x / norm).ToArray();
    }
}
