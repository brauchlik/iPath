using iPath.Similarity.Api;
using iPath.Similarity.Client;
using iPath.Similarity.Source;
using Microsoft.Extensions.Configuration;

namespace iPath.Similarity.Indexing;

public sealed record IndexSettings(int BatchSize, int Parallelism, int DelayMilliseconds, int MaxTextChars = TextLimit.DefaultMaxChars)
{
    public static IndexSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("Index");
        var settings = new IndexSettings(section.GetValue("BatchSize", 16), section.GetValue("Parallelism", 2), section.GetValue("DelayMilliseconds", 0), section.GetValue("MaxTextChars", TextLimit.DefaultMaxChars));
        if (settings.BatchSize < 1 || settings.Parallelism < 1 || settings.DelayMilliseconds < 0 || settings.MaxTextChars < 1)
        {
            throw new InvalidOperationException("'Index': batch size and parallelism must be positive, the delay not negative.");
        }

        return settings;
    }
}

public sealed record IndexSummary(int Cases, int Sent, int Stored, int Unchanged, bool Stopped, int Deleted = 0, int Clipped = 0);

// Reads the cases and sends them to the sidecar in batches. Nothing is remembered here: the sidecar skips an item whose text hash
// and model are unchanged, so a stopped run is resumed, and a repeated run is cheap, by just running it again.
public sealed class IndexRunner(ICaseSource source, ISidecar sidecar, IndexSettings settings, Action<string> progress)
{
    private const int ProgressEvery = 500;

    public async Task<IndexSummary> RunAsync(CancellationToken ct)
    {
        int cases = 0, sent = 0, stored = 0, unchanged = 0, deleted = 0, clipped = 0;
        var expected = new HashSet<(Guid, SimilarityKind)>();
        var stopped = false;
        var batch = new List<UpsertItem>();
        var inFlight = new List<Task<UpsertResponse>>();
        var nextReport = ProgressEvery;

        async Task DrainAsync(int keep)
        {
            while (inFlight.Count > keep)
            {
                var done = await Task.WhenAny(inFlight);
                inFlight.Remove(done);
                var result = await done;
                stored += result.Stored;
                unchanged += result.Unchanged;
            }
        }

        async Task FlushAsync()
        {
            if (batch.Count == 0)
            {
                return;
            }

            await DrainAsync(settings.Parallelism - 1);
            var items = batch.ToArray();
            batch.Clear();
            sent += items.Length;
            inFlight.Add(sidecar.UpsertAsync(items, ct));
            if (settings.DelayMilliseconds > 0)
            {
                await Task.Delay(settings.DelayMilliseconds, ct);
            }
        }

        try
        {
            await foreach (var row in source.ReadAsync(ct))
            {
                cases++;
                Add(row.CaseId, SimilarityKind.Description, row.Description);
                Add(row.CaseId, SimilarityKind.Assessment, row.Assessment);
                if (batch.Count >= settings.BatchSize)
                {
                    await FlushAsync();
                }

                if (cases >= nextReport)
                {
                    progress($"{cases} cases read, {sent} texts sent, {stored} stored, {unchanged} unchanged");
                    nextReport += ProgressEvery;
                }
            }

            await FlushAsync();
            await DrainAsync(0);
            if (cases > 0)
            {
                deleted = await SweepAsync(expected, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            stopped = true;
            await Task.WhenAll(inFlight.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
            foreach (var done in inFlight.Where(t => t.IsCompletedSuccessfully))
            {
                stored += done.Result.Stored;
                unchanged += done.Result.Unchanged;
            }
        }

        return new IndexSummary(cases, sent, stored, unchanged, stopped, deleted, clipped);

        void Add(Guid caseId, SimilarityKind kind, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                expected.Add((caseId, kind));
                var clip = TextLimit.Clip(text, settings.MaxTextChars);
                clipped += clip.Length < text.Trim().Length ? 1 : 0;
                batch.Add(new UpsertItem(caseId, kind.ToString().ToLowerInvariant(), clip));
            }
        }
    }

    // After a complete read: whatever the sidecar holds that the source no longer yields (case removed, trashed or back to a draft, text blank,
    // final assessment removed) is deleted, then the file is compacted so the vectors do not linger. A source that yielded nothing is never
    // taken as "delete everything".
    private async Task<int> SweepAsync(HashSet<(Guid, SimilarityKind)> expected, CancellationToken ct)
    {
        var stale = new List<(Guid, SimilarityKind)>();
        var after = 0L;
        while (true)
        {
            var page = await sidecar.ListAsync(after, ct);
            foreach (var item in page.Items)
            {
                var kind = Enum.Parse<SimilarityKind>(item.Kind, ignoreCase: true);
                if (!expected.Contains((item.CaseId, kind)))
                {
                    stale.Add((item.CaseId, kind));
                }
            }

            if (page.Next is not { } next)
            {
                break;
            }

            after = next;
        }

        foreach (var (caseId, kind) in stale)
        {
            await sidecar.DeleteAsync(caseId, kind, ct);
        }

        if (stale.Count > 0)
        {
            await sidecar.CompactAsync(ct);
        }

        return stale.Count;
    }
}
