using iPath.Similarity.Embedding;

namespace iPath.Similarity.Tests.Support;

// Deterministic: each lower-cased word adds to one of 256 buckets (FNV-1a), the vector is unit length. Texts that share words are
// close; texts that share none are not. Nothing leaves the process.
public sealed class FakeEmbedder(string model = "fake-model") : IEmbedder
{
    public const int Dimension = 256;

    private int texts;

    public string Model { get; } = model;

    public int TextsEmbedded => Volatile.Read(ref texts);

    public bool Fail { get; set; }

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> input, CancellationToken ct)
    {
        if (Fail)
        {
            throw new EmbeddingException(500);
        }

        Interlocked.Add(ref texts, input.Count);
        return Task.FromResult<IReadOnlyList<float[]>>(input.Select(Embed).ToList());
    }

    public static float[] Embed(string text)
    {
        var vector = new float[Dimension];
        foreach (var word in text.ToLowerInvariant().Split([' ', '\n', '\t', '.', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = 2166136261u;
            foreach (var ch in word)
            {
                hash = (hash ^ ch) * 16777619u;
            }

            vector[hash % Dimension] += 1f;
        }

        var norm = MathF.Sqrt(vector.Sum(x => x * x));
        return norm == 0 ? vector : vector.Select(x => x / norm).ToArray();
    }
}
