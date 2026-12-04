using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using iPath.Similarity.Client;
using iPath.Similarity.Source;
using Microsoft.Extensions.Configuration;

namespace iPath.Similarity.Evaluation;

public sealed record EvaluateSettings(int MaxCases, double DuplicateThreshold, int SpotCheckCount, string? SpotCheckFile)
{
    public static EvaluateSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection("Evaluate");
        var settings = new EvaluateSettings(section.GetValue("MaxCases", 2000), section.GetValue("DuplicateThreshold", 0.97), section.GetValue("SpotCheckCount", 20), section["SpotCheckFile"]);
        if (settings.MaxCases < 1 || settings.DuplicateThreshold is <= 0 or > 1 || settings.SpotCheckCount < 0)
        {
            throw new InvalidOperationException("'Evaluate': MaxCases must be positive, DuplicateThreshold in (0, 1], SpotCheckCount not negative.");
        }

        return settings;
    }
}

// Numbers only. Shares are count / denominator; a denominator of 0 gives a share of 0.
public sealed record EvaluationReport(
    int CasesRead,
    int CasesSampled,
    int RankCases,
    int RankTop1,
    int RankTop10,
    int NotIndexed,
    int NeighbourPairs,
    int SameGroupPairs,
    int SameCommunityPairs,
    int CodedPairs,
    int SameTopographyPairs,
    double ChanceSameGroup,
    double ChanceSameCommunity,
    double ChanceSameTopography,
    int NearDuplicatePairs,
    double DuplicateThreshold)
{
    public IReadOnlyList<string> ToLines() =>
    [
        Line("cases_read", CasesRead),
        Line("cases_sampled", CasesSampled),
        Line("not_indexed", NotIndexed),
        Line("rank_cases", RankCases),
        Line("rank_top1_share", Share(RankTop1, RankCases)),
        Line("rank_top10_share", Share(RankTop10, RankCases)),
        Line("neighbour_pairs", NeighbourPairs),
        Line("same_group_share", Share(SameGroupPairs, NeighbourPairs)),
        Line("same_group_chance", ChanceSameGroup),
        Line("same_community_share", Share(SameCommunityPairs, NeighbourPairs)),
        Line("same_community_chance", ChanceSameCommunity),
        Line("coded_pairs", CodedPairs),
        Line("same_topography_share", Share(SameTopographyPairs, CodedPairs)),
        Line("same_topography_chance", ChanceSameTopography),
        Line("duplicate_threshold", DuplicateThreshold),
        Line("near_duplicate_pairs", NearDuplicatePairs),
    ];

    private static double Share(int count, int of) => of == 0 ? 0 : (double)count / of;

    private static string Line(string name, int value) => $"{name}: {value.ToString(CultureInfo.InvariantCulture)}";

    private static string Line(string name, double value) => $"{name}: {value.ToString("0.0000", CultureInfo.InvariantCulture)}";
}

public sealed record SpotCheckSample(Guid QueryId, IReadOnlyList<Guid> NeighbourIds);

public sealed record EvaluationResult(EvaluationReport Report, IReadOnlyList<SpotCheckSample> Samples);

public sealed class Evaluator(ICaseSource source, ISidecar sidecar, EvaluateSettings settings)
{
    private const int Neighbours = 10;

    public async Task<EvaluationResult> RunAsync(CancellationToken ct)
    {
        var meta = new Dictionary<Guid, Meta>();
        await foreach (var row in source.ReadAsync(ct))
        {
            meta[row.CaseId] = new Meta(row.GroupId, row.CommunityId, row.Topography, row.Description is not null, row.Assessment is not null);
        }

        var sample = meta.Where(m => m.Value.HasDescription).Select(m => m.Key).OrderBy(Order).Take(settings.MaxCases).ToList();
        int rankCases = 0, top1 = 0, top10 = 0, notIndexed = 0;
        int pairs = 0, sameGroup = 0, sameCommunity = 0, coded = 0, sameTopo = 0;
        var duplicates = new HashSet<(Guid, Guid)>();
        var spot = new List<SpotCheckSample>();

        foreach (var id in sample)
        {
            ct.ThrowIfCancellationRequested();
            var near = await sidecar.SearchByIdAsync(id, SimilarityKind.Description, SimilarityKind.Description, Neighbours, ct);
            if (near is null)
            {
                notIndexed++;
                continue;
            }

            var from = meta[id];
            foreach (var hit in near)
            {
                if (!meta.TryGetValue(hit.CaseId, out var other))
                {
                    continue;
                }

                pairs++;
                sameGroup += from.GroupId == other.GroupId ? 1 : 0;
                sameCommunity += from.CommunityId == other.CommunityId ? 1 : 0;
                if (from.Topography is not null && other.Topography is not null)
                {
                    coded++;
                    sameTopo += from.Topography == other.Topography ? 1 : 0;
                }

                if (hit.Score >= settings.DuplicateThreshold)
                {
                    duplicates.Add(id.CompareTo(hit.CaseId) < 0 ? (id, hit.CaseId) : (hit.CaseId, id));
                }
            }

            if (spot.Count < settings.SpotCheckCount && settings.SpotCheckFile is not null)
            {
                spot.Add(new SpotCheckSample(id, near.Take(5).Select(h => h.CaseId).ToList()));
            }

            if (from.HasAssessment)
            {
                var own = await sidecar.SearchByIdAsync(id, SimilarityKind.Description, SimilarityKind.Assessment, Neighbours, ct);
                if (own is null)
                {
                    continue;
                }

                var rank = own.ToList().FindIndex(h => h.CaseId == id) + 1;
                rankCases++;
                top1 += rank == 1 ? 1 : 0;
                top10 += rank >= 1 ? 1 : 0;
            }
        }

        var report = new EvaluationReport(
            meta.Count, sample.Count, rankCases, top1, top10, notIndexed, pairs, sameGroup, sameCommunity, coded, sameTopo,
            Chance(meta.Values.Select(m => (string?)m.GroupId.ToString())),
            Chance(meta.Values.Select(m => (string?)m.CommunityId.ToString())),
            Chance(meta.Values.Select(m => m.Topography)),
            duplicates.Count,
            settings.DuplicateThreshold);
        return new EvaluationResult(report, spot);
    }

    // The share of random pairs that would agree: the sum of squared group shares among the coded cases.
    private static double Chance(IEnumerable<string?> values)
    {
        var counts = values.Where(v => v is not null).GroupBy(v => v!).Select(g => g.Count()).ToList();
        var total = counts.Sum();
        return total == 0 ? 0 : counts.Sum(c => Math.Pow((double)c / total, 2));
    }

    // A fixed order that does not follow the id order: the same sample every run, not the first ids.
    private static string Order(Guid id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString("N"))));

    private sealed record Meta(Guid GroupId, Guid CommunityId, string? Topography, bool HasDescription, bool HasAssessment);
}
