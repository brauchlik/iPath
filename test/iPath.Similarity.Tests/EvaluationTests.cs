using System.Text.RegularExpressions;
using iPath.Similarity.Evaluation;
using iPath.Similarity.Indexing;
using iPath.Similarity.Source;
using iPath.Similarity.Tests.Support;

namespace iPath.Similarity.Tests;

public sealed partial class EvaluationTests : IAsyncLifetime
{
    private const string Marker = "SECRETMARKER";

    private readonly SyntheticDatabase db = new();

    private SidecarHost host = null!;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqlCaseSource Source => new(new SourceSettings(SourceProvider.Sqlite, db.ConnectionString));

    public async ValueTask InitializeAsync() => host = await SidecarHost.StartAsync(ct: Ct);

    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync();
        SidecarHost.DeleteTemp(host.Folder);
        db.Dispose();
    }

    // Two groups in two communities with their own vocabulary; every case has an assessment that shares words with its description.
    private void SeedClusters()
    {
        var lungGroup = db.AddGroup(Guid.NewGuid());
        var skinGroup = db.AddGroup(Guid.NewGuid());
        for (var i = 0; i < 14; i++)
        {
            var lung = db.AddCase(lungGroup, $"{Marker} lung {i}", $"peripheral lung mass bronchus alveolar variant{i}x", bodySite: "C34.1");
            db.AddComment(lung, "FinalAssessment", $"lung adenocarcinoma bronchus variant{i}x");
            var skin = db.AddCase(skinGroup, $"{Marker} skin {i}", $"pigmented skin lesion epidermis nevus variant{i}y", bodySite: "C44.3");
            db.AddComment(skin, "FinalAssessment", $"melanocytic skin nevus epidermis variant{i}y");
        }
    }

    private async Task<EvaluationResult> EvaluateAsync(EvaluateSettings? settings = null)
    {
        await new IndexRunner(Source, host.Client, new IndexSettings(8, 2, 0), _ => { }).RunAsync(Ct);
        return await new Evaluator(Source, host.Client, settings ?? new EvaluateSettings(100, 0.97, 3, null)).RunAsync(Ct);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_OwnAssessmentIsFoundFirst_WhenAssessmentSharesTheDescriptionsWords()
    {
        SeedClusters();

        var report = (await EvaluateAsync()).Report;

        report.RankCases.Should().Be(28);
        report.RankTop1.Should().BeGreaterThanOrEqualTo(20);
        report.RankTop10.Should().Be(28);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_NeighboursComeFromTheSameGroupCommunityAndSite_MoreOftenThanByChance()
    {
        SeedClusters();

        var report = (await EvaluateAsync()).Report;

        report.NeighbourPairs.Should().Be(28 * 10);
        report.SameGroupPairs.Should().BeGreaterThanOrEqualTo(28 * 7);
        report.SameCommunityPairs.Should().Be(report.SameGroupPairs);
        report.CodedPairs.Should().Be(report.NeighbourPairs);
        report.SameTopographyPairs.Should().Be(report.SameGroupPairs);
        report.ChanceSameGroup.Should().BeApproximately(0.5, 0.0001);
        ((double)report.SameGroupPairs / report.NeighbourPairs).Should().BeGreaterThan(report.ChanceSameGroup);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_CountsNearDuplicatePairsOnce()
    {
        var group = db.AddGroup(Guid.NewGuid());
        db.AddCase(group, "same title", "identical synthetic description words");
        db.AddCase(group, "same title", "identical synthetic description words");
        db.AddCase(group, "other", "completely different vocabulary here");

        var report = (await EvaluateAsync()).Report;

        report.NearDuplicatePairs.Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_CasesNotInTheIndex_AreCountedAsNotIndexed()
    {
        SeedClusters();
        var result = await EvaluateAsync();
        db.AddCase(db.AddGroup(Guid.NewGuid()), "late", "added after indexing");

        var later = (await new Evaluator(Source, host.Client, new EvaluateSettings(100, 0.97, 0, null)).RunAsync(Ct)).Report;

        result.Report.NotIndexed.Should().Be(0);
        later.NotIndexed.Should().Be(1);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_MaxCases_LimitsTheSample()
    {
        SeedClusters();

        var report = (await EvaluateAsync(new EvaluateSettings(5, 0.97, 0, null))).Report;

        report.CasesRead.Should().Be(28);
        report.CasesSampled.Should().Be(5);
    }

    [Fact(Timeout = 60_000)]
    public async Task Evaluate_Output_IsNumbersOnly()
    {
        SeedClusters();

        var lines = (await EvaluateAsync()).Report.ToLines();

        lines.Should().NotBeEmpty().And.OnlyContain(l => NumberLine().IsMatch(l));
        string.Join('\n', lines).Should().NotContain(Marker).And.NotContainAny("lung", "skin", "variant");
    }

    [Fact(Timeout = 60_000)]
    public async Task SpotCheck_InsideARepo_IsRefused()
    {
        SeedClusters();
        var result = await EvaluateAsync(new EvaluateSettings(100, 0.97, 3, "x"));
        var repo = SidecarHost.NewTempFolder();
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        try
        {
            var write = async () => await SpotCheckPage.WriteAsync(Path.Combine(repo, "spot.html"), null, Source, result.Samples, Ct);

            await write.Should().ThrowAsync<InvalidOperationException>();
            File.Exists(Path.Combine(repo, "spot.html")).Should().BeFalse();
        }
        finally
        {
            SidecarHost.DeleteTemp(Path.Combine(repo, "x"));
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task SpotCheck_OutsideTheRepo_HoldsEncodedTextOfQueryAndNeighbours()
    {
        var group = db.AddGroup(Guid.NewGuid());
        db.AddCase(group, "q", "lung <b>mass</b> synthetic alpha");
        db.AddCase(group, "n", "lung mass synthetic beta");
        var result = await EvaluateAsync(new EvaluateSettings(100, 0.97, 3, "x"));
        var page = Path.Combine(SidecarHost.NewTempFolder(), "out", "spot.html");
        try
        {
            await SpotCheckPage.WriteAsync(page, null, Source, result.Samples, Ct);

            var html = await File.ReadAllTextAsync(page, Ct);
            html.Should().Contain("synthetic alpha").And.Contain("synthetic beta").And.Contain("&lt;b&gt;mass&lt;/b&gt;");
            html.Should().NotContain("<b>mass</b>");
        }
        finally
        {
            SidecarHost.DeleteTemp(Path.Combine(Path.GetDirectoryName(page)!, "x"));
        }
    }

    [GeneratedRegex(@"^[a-z0-9_]+: -?\d+(\.\d+)?$")]
    private static partial Regex NumberLine();
}
