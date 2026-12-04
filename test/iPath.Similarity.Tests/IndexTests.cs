using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using System.Security.Cryptography;
using iPath.Similarity.Api;
using iPath.Similarity.Client;
using iPath.Similarity.Indexing;
using iPath.Similarity.Source;
using iPath.Similarity.Tests.Support;
using Microsoft.Data.Sqlite;

namespace iPath.Similarity.Tests;

public sealed class IndexTests : IAsyncLifetime
{
    private readonly SyntheticDatabase db = new();

    private SidecarHost host = null!;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqlCaseSource Source => new(new SourceSettings(SourceProvider.Sqlite, db.ConnectionString), pageSize: 3);

    private static IndexSettings Settings => new(BatchSize: 4, Parallelism: 2, DelayMilliseconds: 0);

    public async ValueTask InitializeAsync() => host = await SidecarHost.StartAsync(ct: Ct);

    public async ValueTask DisposeAsync()
    {
        await host.DisposeAsync();
        SidecarHost.DeleteTemp(host.Folder);
        db.Dispose();
    }

    private (Guid Group, List<Guid> Cases) Seed(int count)
    {
        var group = db.AddGroup(Guid.NewGuid());
        var cases = Enumerable.Range(0, count).Select(i => db.AddCase(group, $"Title {i}", $"synthetic description number {i} lung mass")).ToList();
        return (group, cases);
    }

    private async Task<List<CaseRecord>> ReadAllAsync()
    {
        var rows = new List<CaseRecord>();
        await foreach (var row in Source.ReadAsync(Ct))
        {
            rows.Add(row);
        }

        return rows;
    }

    [Fact(Timeout = 60_000)]
    public async Task Source_ReadsPublishedAndUnpublishedCasesAcrossPages()
    {
        var (_, cases) = Seed(8);

        var rows = await ReadAllAsync();

        rows.Select(r => r.CaseId).Should().BeEquivalentTo(cases);
    }

    [Fact(Timeout = 60_000)]
    public async Task Source_LeavesOutDraftsRemovedAndTrashedCases()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var kept = db.AddCase(group, "kept", "text", state: "Unpublished");
        db.AddCase(group, "draft", "text", state: "Draft");
        db.AddCase(group, "removed", "text", state: "Removed");
        db.AddCase(group, "trashed", "text", trashed: true);

        var rows = await ReadAllAsync();

        rows.Select(r => r.CaseId).Should().Equal(kept);
    }

    [Fact(Timeout = 60_000)]
    public async Task Source_DescriptionIsTitleAndDescriptionAndAssessmentIsTheFinalAssessmentOfTheCase()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var id = db.AddCase(group, "Lung nodule", "Peripheral mass", bodySite: "c34.1");
        db.AddComment(id, "FinalAssessment", "Adenocarcinoma", postedOn: 1);
        db.AddComment(id, "FinalAssessment", "Confirmed by IHC", postedOn: 2);
        db.AddComment(id, "FinalAssessment", "Withdrawn", removed: true, postedOn: 3);
        db.AddComment(id, "Comment", "Just a remark");
        db.AddComment(id, "FinalAssessment", "On an image", documentId: Guid.NewGuid());

        var row = (await ReadAllAsync()).Single();

        row.Description.Should().Be("Lung nodule\n\nPeripheral mass");
        row.Assessment.Should().Be("Adenocarcinoma\n\nConfirmed by IHC");
        row.Topography.Should().Be("C34");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("Lung nodule", "  Right upper lobe  ", "Peripheral mass", "Lung nodule\n\nRight upper lobe\n\nPeripheral mass")]
    [InlineData("Lung nodule", "Right upper lobe", null, "Lung nodule\n\nRight upper lobe")]
    [InlineData("", "<b>only</b> a subtitle", null, "<b>only</b> a subtitle")]
    public async Task Source_Description_IsTitleSubtitleAndDescriptionWithTheSubtitleAsPlainText(string title, string subtitle, string? description, string expected)
    {
        var group = db.AddGroup(Guid.NewGuid());
        db.AddCase(group, title, description, subtitle: subtitle);

        var row = (await ReadAllAsync()).Single();

        row.Description.Should().Be(expected);
    }

    [Fact(Timeout = 60_000)]
    public async Task Source_CaseWithoutAssessmentHasNone_AndLegacyHtmlIsReducedToText()
    {
        var group = db.AddGroup(Guid.NewGuid());
        db.AddCase(group, "Old case", "<p>Mass &amp; <b>edema</b></p><script>alert(1)</script><p>second</p>", format: "LegacyHtml");

        var row = (await ReadAllAsync()).Single();

        row.Assessment.Should().BeNull();
        row.Description.Should().Be("Old case\n\nMass & edema\nsecond");
    }

    [Theory(Timeout = 60_000)]
    [InlineData("<p>a</p><p>b</p>", "a\nb")]
    [InlineData("a<br/>b", "a\nb")]
    [InlineData("  a   b  ", "a b")]
    [InlineData("&lt;tag&gt; &quot;x&quot;", "<tag> \"x\"")]
    [InlineData("<style>p{}</style>text", "text")]
    public void CaseText_Clean_HtmlToPlain(string html, string expected) =>
        CaseText.Clean(html, isHtml: true).Should().Be(expected);

    [Fact(Timeout = 60_000)]
    public void CaseText_Clean_BlankIsNull() => CaseText.Clean("  \n ", isHtml: false).Should().BeNull();

    [Fact(Timeout = 60_000)]
    public async Task ReadOnlyConnection_RefusesWrites()
    {
        Seed(1);
        await using var connection = await ReadOnlyConnection.OpenAsync(new SourceSettings(SourceProvider.Sqlite, db.ConnectionString), Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM \"Cases\"";

        var write = async () => await command.ExecuteNonQueryAsync(Ct);

        await write.Should().ThrowAsync<SqliteException>();
    }

    [Fact(Timeout = 60_000)]
    public async Task ReadOnlyConnection_DoesNotCreateAMissingDatabase()
    {
        var missing = Path.Combine(db.Folder, "nothing.db");

        var open = async () => await ReadOnlyConnection.OpenAsync(new SourceSettings(SourceProvider.Sqlite, $"Data Source={missing}"), Ct);

        await open.Should().ThrowAsync<InvalidOperationException>();
        File.Exists(missing).Should().BeFalse();
    }

    [Fact(Timeout = 60_000)]
    public async Task Source_WithoutExplicitSettings_IsRefused()
    {
        var empty = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Postgres"] = "Host=x" }).Build();

        var read = () => SourceSettings.FromConfiguration(empty);

        read.Should().Throw<InvalidOperationException>();
        await Task.CompletedTask;
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_LeavesTheDatabaseByteForByteUnchanged()
    {
        Seed(5);
        var before = SHA256.HashData(await File.ReadAllBytesAsync(db.DatabaseFile, Ct));

        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        SHA256.HashData(await File.ReadAllBytesAsync(db.DatabaseFile, Ct)).Should().Equal(before);
        Directory.GetFiles(db.Folder).Should().ContainSingle();
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_SendsDescriptionAndAssessmentOfEveryCase()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var a = db.AddCase(group, "A", "lung mass");
        db.AddComment(a, "FinalAssessment", "adenocarcinoma");
        db.AddCase(group, "B", "skin lesion");

        var summary = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        summary.Should().Be(new IndexSummary(2, 3, 3, 0, false));
        (await host.Http.GetFromJsonAsync<StatusResponse>("v1/status", Ct))!.Entries.Should().Be(3);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_RunTwice_SecondRunSkipsEverythingAndEmbedsNothing()
    {
        Seed(7);
        var first = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        var embedded = host.Embedder.TextsEmbedded;

        var second = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        first.Stored.Should().Be(7);
        second.Should().Be(new IndexSummary(7, 7, 0, 7, false));
        host.Embedder.TextsEmbedded.Should().Be(embedded);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_ChangedCase_IsTheOnlyOneSentToTheEmbedder()
    {
        var (group, _) = Seed(4);
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        db.AddCase(group, "New", "brand new synthetic text");

        var again = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        again.Stored.Should().Be(1);
        again.Unchanged.Should().Be(4);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_StoppedByCancellation_IsResumedByTheNextRun()
    {
        Seed(12);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var stopAfterTwoBatches = new StoppingSidecar(host.Client, cts, after: 2);

        var first = await new IndexRunner(Source, stopAfterTwoBatches, Settings, _ => { }).RunAsync(cts.Token);
        var second = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        first.Stopped.Should().BeTrue();
        first.Stored.Should().BeLessThan(12);
        second.Stopped.Should().BeFalse();
        (first.Stored + second.Stored).Should().Be(12);
        second.Unchanged.Should().Be(first.Stored);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_AlreadyCancelled_StopsCleanlyWithoutThrowing()
    {
        Seed(3);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var summary = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(cts.Token);

        summary.Stopped.Should().BeTrue();
        summary.Stored.Should().Be(0);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_AfterAModelChange_RebuildsEverything()
    {
        Seed(5);
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        var folder = host.Folder;
        await host.DisposeAsync();

        host = await SidecarHost.StartAsync(folder, model: "other-model", ct: Ct);
        var summary = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        summary.Stored.Should().Be(5);
        summary.Unchanged.Should().Be(0);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_Progress_ReportsCountsOnly()
    {
        var group = db.AddGroup(Guid.NewGuid());
        for (var i = 0; i < 6; i++)
        {
            db.AddCase(group, $"SECRETTITLE{i}", $"SECRETTEXT{i}");
        }

        var lines = new List<string>();
        var summary = await new IndexRunner(Source, host.Client, Settings, lines.Add).RunAsync(Ct);

        lines.Concat([summary.ToString()]).Should().OnlyContain(l => !l.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_ClipsLongTextsBeforeSending_AndCountsThem()
    {
        var group = db.AddGroup(Guid.NewGuid());
        db.AddCase(group, "T", new string('a', 50) + " tail");
        db.AddCase(group, "short", "short text");

        var summary = await new IndexRunner(Source, host.Client, Settings with { MaxTextChars = 20 }, _ => { }).RunAsync(Ct);

        summary.Clipped.Should().Be(1);
        summary.Stored.Should().Be(2);
    }

    [Fact(Timeout = 60_000)]
    public void TextLimit_Clip_NeverSplitsASurrogatePair()
    {
        var text = "ab" + char.ConvertFromUtf32(0x1F600) + "cd";

        var clipped = TextLimit.Clip(text, 3);

        clipped.Should().Be("ab");
        TextLimit.Clip("  abc  ", 10).Should().Be("abc");
    }

    [Fact(Timeout = 60_000)]
    public void CaseText_Clean_PathologicalHtml_EndsWithinTheRegexTimeoutInsteadOfStalling()
    {
        var html = string.Concat(Enumerable.Repeat("<script>", 30_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var clean = () => CaseText.Clean(html, isHtml: true);

        clean.Should().NotThrow();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
    }

    private async Task<string> AllFileTextAsync(string folder)
    {
        var parts = new List<string>();
        foreach (var f in Directory.GetFiles(folder))
        {
            await using var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, Ct);
            parts.Add(System.Text.Encoding.Latin1.GetString(memory.ToArray()));
        }

        return string.Concat(parts);
    }

    private async Task<int> EntriesAsync() => (await host.Http.GetFromJsonAsync<StatusResponse>("v1/status", Ct))!.Entries;

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_SweepsVectorsOfCasesThatLeftTheSource()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var removed = db.AddCase(group, "removed", "text removed");
        var trashed = db.AddCase(group, "trashed", "text trashed");
        var blank = db.AddCase(group, "blank", "text blank");
        var assessed = db.AddCase(group, "assessed", "text assessed");
        db.AddComment(assessed, "FinalAssessment", "assessment text");
        var draft = db.AddCase(group, "draft", "text draft");
        var kept = db.AddCase(group, "kept", "text kept");
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        (await EntriesAsync()).Should().Be(7);
        db.Execute("UPDATE \"Cases\" SET \"State\" = 'Removed' WHERE \"Id\" = $id", ("$id", removed));
        db.Execute("UPDATE \"Cases\" SET \"TrashedOn\" = 1 WHERE \"Id\" = $id", ("$id", trashed));
        db.Execute("UPDATE \"Cases\" SET \"Title\" = '', \"Content\" = '{\"Description\":null,\"DescriptionFormat\":\"Plain\"}' WHERE \"Id\" = $id", ("$id", blank));
        db.Execute("UPDATE \"Comments\" SET \"RemovedOn\" = 1 WHERE \"CaseId\" = $id", ("$id", assessed));
        db.Execute("UPDATE \"Cases\" SET \"State\" = 'Draft' WHERE \"Id\" = $id", ("$id", draft));

        var summary = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        summary.Deleted.Should().Be(5);
        (await EntriesAsync()).Should().Be(2);
        (await host.Client.SearchByIdAsync(kept, SimilarityKind.Description, SimilarityKind.Description, 5, Ct)).Should().NotBeNull();
        (await host.Client.SearchByIdAsync(removed, SimilarityKind.Description, SimilarityKind.Description, 5, Ct)).Should().BeNull();
        (await host.Client.SearchByIdAsync(assessed, SimilarityKind.Assessment, SimilarityKind.Assessment, 5, Ct)).Should().BeNull();
        (await host.Client.SearchByIdAsync(assessed, SimilarityKind.Description, SimilarityKind.Description, 5, Ct)).Should().NotBeNull();
    }

    // CGRACE1: a final assessment still in its grace time (a draft, only its author's) is not read by the index.
    [Fact(Timeout = 60_000)]
    public async Task IndexAll_AssessmentThatIsStillADraft_IsNotRead()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var published = db.AddCase(group, "published", "text published");
        db.AddComment(published, "FinalAssessment", "published assessment");
        var drafted = db.AddCase(group, "drafted", "text drafted");
        db.AddComment(drafted, "FinalAssessment", "draft assessment", draft: true);

        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        (await host.Client.SearchByIdAsync(published, SimilarityKind.Assessment, SimilarityKind.Assessment, 5, Ct)).Should().NotBeNull();
        (await host.Client.SearchByIdAsync(drafted, SimilarityKind.Assessment, SimilarityKind.Assessment, 5, Ct)).Should().BeNull();
        (await host.Client.SearchByIdAsync(drafted, SimilarityKind.Description, SimilarityKind.Description, 5, Ct)).Should().NotBeNull();
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_SweepLeavesNoTraceOfTheDeletedIdInTheFile()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var gone = db.AddCase(group, "gone", "text gone");
        db.AddCase(group, "kept", "text kept");
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        (await AllFileTextAsync(host.Folder)).Should().Contain(gone.ToString("D"));
        db.Execute("UPDATE \"Cases\" SET \"State\" = 'Removed' WHERE \"Id\" = $id", ("$id", gone));

        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        (await AllFileTextAsync(host.Folder)).Should().NotContain(gone.ToString("D"));
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_ModelChangeWipe_LeavesNoTraceOfTheOldIdsInTheFile()
    {
        var group = db.AddGroup(Guid.NewGuid());
        var id = db.AddCase(group, "one", "text one");
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        var folder = host.Folder;
        await host.DisposeAsync();

        host = await SidecarHost.StartAsync(folder, model: "other-model", ct: Ct);

        (await AllFileTextAsync(folder)).Should().NotContain(id.ToString("D"));
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_StoppedRun_DoesNotSweep()
    {
        var (_, cases) = Seed(10);
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        db.Execute("UPDATE \"Cases\" SET \"State\" = 'Removed' WHERE \"Id\" = $id", ("$id", cases[9]));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var stopping = new StoppingSidecar(host.Client, cts, after: 1);

        var summary = await new IndexRunner(Source, stopping, Settings, _ => { }).RunAsync(cts.Token);

        summary.Stopped.Should().BeTrue();
        summary.Deleted.Should().Be(0);
        (await EntriesAsync()).Should().Be(10);
    }

    [Fact(Timeout = 60_000)]
    public async Task IndexAll_SourceThatYieldsNothing_DeletesNothing()
    {
        Seed(3);
        await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);
        db.Execute("UPDATE \"Cases\" SET \"State\" = 'Draft'");

        var summary = await new IndexRunner(Source, host.Client, Settings, _ => { }).RunAsync(Ct);

        summary.Deleted.Should().Be(0);
        (await EntriesAsync()).Should().Be(3);
    }

    private sealed class StoppingSidecar(ISidecar inner, CancellationTokenSource cts, int after) : ISidecar
    {
        private int calls;

        public async Task<UpsertResponse> UpsertAsync(IReadOnlyList<UpsertItem> items, CancellationToken ct)
        {
            var result = await inner.UpsertAsync(items, ct);
            if (Interlocked.Increment(ref calls) >= after)
            {
                await cts.CancelAsync();
            }

            return result;
        }

        public Task<IReadOnlyList<SearchHitDto>?> SearchByIdAsync(Guid caseId, SimilarityKind kind, SimilarityKind target, int k, CancellationToken ct) =>
            inner.SearchByIdAsync(caseId, kind, target, k, ct);

        public Task<EntriesResponse> ListAsync(long after, CancellationToken ct) => inner.ListAsync(after, ct);

        public Task DeleteAsync(Guid caseId, SimilarityKind kind, CancellationToken ct) => inner.DeleteAsync(caseId, kind, ct);

        public Task CompactAsync(CancellationToken ct) => inner.CompactAsync(ct);
    }
}
