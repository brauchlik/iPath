using System.Diagnostics;
using System.Globalization;
using System.Net;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.LegacyImport;
using iPath.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Npgsql;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// One legacy database (persons, group members and content tables) and one host per provider; every test builds its own
// groups and users (ids from LegacyMySql.NextId). Batches of two, so every phase runs several batches; the volume
// fixtures keep the default batch sizes.
public abstract class LegacyContentImportFixture(LegacyMySql legacy, bool smallBatches = true) : IAsyncLifetime
{
    public int SelectedA { get; } = LegacyMySql.NextId();

    public int SelectedB { get; } = LegacyMySql.NextId();

    public ApiFactory Factory { get; private set; } = null!;

    public LegacyContent Content { get; private set; } = null!;

    public string? SkipReason { get; private set; }

    public async ValueTask InitializeAsync()
    {
        if (legacy.SkipReason is not null)
        {
            SkipReason = legacy.SkipReason;
            return;
        }

        Content = await LegacyContent.CreateAsync(legacy, CancellationToken.None);
        var settings = new Dictionary<string, string>
        {
            [$"ConnectionStrings:{LegacyImportSettings.ConnectionStringName}"] = Content.ConnectionString,
            ["LegacyImport:DefaultCommunityName"] = "Content default",
            ["LegacyImport:Structure:Groups:0"] = SelectedA.ToString(CultureInfo.InvariantCulture),
            ["LegacyImport:Structure:Groups:1"] = SelectedB.ToString(CultureInfo.InvariantCulture),
        };
        if (smallBatches)
        {
            settings["LegacyImport:BatchSize:Members"] = "2";
            settings["LegacyImport:BatchSize:Cases"] = "2";
            settings["LegacyImport:BatchSize:Images"] = "2";
        }

        Factory = Create(settings);
        await Factory.InitializeAsync();
        SkipReason = Factory.SkipReason;
        if (SkipReason is null)
        {
            _ = Factory.Services;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);
}

public sealed class SqliteLegacyContentImportFixture(LegacyMySql legacy) : LegacyContentImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) =>
        new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresLegacyContentImportFixture(LegacyMySql legacy) : LegacyContentImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory { ExtraSettings = settings };
}

public sealed class PostgresLegacyContentVolumeFixture(LegacyMySql legacy) : LegacyContentImportFixture(legacy, smallBatches: false)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory { ExtraSettings = settings, RealPasswordHashing = true };
}

// IMP1: the content mode (the Cases, Images and Comments phases of groups the structure import took, no visits), through the
// host's own services.
public abstract class LegacyContentImportTests
{
    private readonly LegacyContentImportFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly LegacyContent _content;

    protected LegacyContentImportTests(LegacyContentImportFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        _fixture = fixture;
        _factory = fixture.Factory;
        _content = fixture.Content;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_StructureImportedGroup_ImportsCasesFoldersImagesAndCommentsAndNoVisits()
    {
        var g = await GroupAsync(cases: 3);
        await _content.SetLastVisitAsync(g.OwnerId, g.Cases[0], "2020-01-02 10:00:00", Ct);
        await _content.SetLastVisitAsync(g.OwnerId, g.Images[0], "2020-01-03 10:00:00", Ct);
        await StructureAsync(g.Group);
        var members = await MemberRowsAsync(g.Group);

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        report.ExitCode.Should().Be(0);
        var result = report.Groups.Should().ContainSingle().Subject;
        result.Outcome.Should().Be("Done");
        result.Counts.Should().Contain(
        [
            new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 3),
            new LegacyImportCount("Folder", LegacyRowOutcome.Imported, null, 1),
            new LegacyImportCount("ExternalSlide", LegacyRowOutcome.Imported, null, 1),
            new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 3),
            new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 3),
        ]);
        (await _factory.WithDbContextAsync(db => db.CaseVisits.CountAsync(Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.CaseDocumentVisits.CountAsync(Ct))).Should().Be(0);
        (await MemberRowsAsync(g.Group)).Should().Be(members, "the content run never touches members");
        var run = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.LegacyGroupId == g.Group && r.Phase == LegacyImportPhase.Done && r.StartedBy == Guid.Empty && r.CountsJson.Contains("Case|Imported"), Ct));
        run.FinishedOn.Should().NotBeNull();
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.LegacyId != null && g.Cases.Contains(c.LegacyId.Value), Ct))).Should().Be(3);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GroupFlag_OnlyThatGroupRuns()
    {
        var (a, b) = (await GroupAsync(cases: 1), await GroupAsync(cases: 1));
        await StructureAsync(a.Group, b.Group);

        var report = await RunAsync(new LegacyContentRequest("test-operator", [b.Group], RequireImported: true));

        report.Groups.Select(x => (x.LegacyGroupId, x.Outcome)).Should().Equal((b.Group, "Done"));
        (await CasesOfAsync(b.Group)).Should().Be(1);
        (await CasesOfAsync(a.Group)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NoList_TakesTheConfiguredGroupsAndSkipsOneTheStructureImportDidNotTake()
    {
        var (a, b) = (await GroupAsync(cases: 1, id: _fixture.SelectedA), await GroupAsync(cases: 1, id: _fixture.SelectedB));
        await StructureAsync(a.Group);

        var report = await RunAsync(new LegacyContentRequest("test-operator"));

        report.Groups.Select(x => (x.LegacyGroupId, x.Outcome)).Should().Equal((a.Group, "Done"), (b.Group, "Skipped:NotImported"));
        report.ExitCode.Should().Be(0);
        (await CasesOfAsync(a.Group)).Should().Be(1);
        (await CasesOfAsync(b.Group)).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.Groups.AnyAsync(x => x.LegacyId == b.Group, Ct))).Should().BeFalse("the content run never imports a group");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GroupFlagForAGroupNotImported_PreconditionFailsAndNothingIsWritten()
    {
        var g = await GroupAsync(cases: 1);
        var before = await RowCountsAsync();

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group], RequireImported: true));

        report.ExitCode.Should().Be(1);
        report.Precondition.Should().Be(LegacyContentPreconditions.GroupNotImported);
        report.Groups.Should().BeEmpty();
        (await RowCountsAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_LockHeld_RefusesWithExit2AndWritesNothing_ThenRunsOnceReleased()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        var before = await RowCountsAsync();
        LegacyContentReport refused;
        await using (await HoldTheLockAsync())
        {
            refused = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        }

        refused.ExitCode.Should().Be(2);
        refused.Precondition.Should().Be(LegacyContentPreconditions.LockHeld);
        (await RowCountsAsync()).Should().Be(before);
        (await RunAsync(new LegacyContentRequest("test-operator", [g.Group]))).Groups.Should().ContainSingle().Which.Outcome.Should().Be("Done");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportLock_SecondAcquisitionFailsWhileHeld_AndSucceedsAfterRelease()
    {
        var settings = _factory.Services.GetRequiredService<DatabaseSettings>();

        await using (var first = await ImportLock.TryAcquireAsync(settings, Ct))
        {
            first.Should().NotBeNull();
            (await ImportLock.TryAcquireAsync(settings, Ct)).Should().BeNull();
        }

        await using var again = await ImportLock.TryAcquireAsync(settings, Ct);
        again.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportLock_AnotherSpellingOfTheSameDatabase_Conflicts()
    {
        var settings = _factory.Services.GetRequiredService<DatabaseSettings>();
        var other = settings.Provider == DatabaseProvider.Postgres
            ? settings with { ConnectionString = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Host = SwappedLoopback(new NpgsqlConnectionStringBuilder(settings.ConnectionString).Host) }.ConnectionString }
            : settings with { ConnectionString = new SqliteConnectionStringBuilder(settings.ConnectionString) { DataSource = Path.Combine(Path.GetDirectoryName(new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource)!, ".", Path.GetFileName(new SqliteConnectionStringBuilder(settings.ConnectionString).DataSource)) }.ConnectionString };

        await using var first = await ImportLock.TryAcquireAsync(settings, Ct);

        first.Should().NotBeNull();
        (await ImportLock.TryAcquireAsync(other, Ct)).Should().BeNull();
    }

    private static string SwappedLoopback(string? host) => host == "127.0.0.1" ? "localhost" : "127.0.0.1";

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_StructureRunAbandoned_ContentRefusesWithStructureIncompleteUntilTheStructureIsRunAgain()
    {
        var g = await GroupAsync(cases: 2);
        await StructureAsync(g.Group);
        var structureRun = LegacyImportRun.Start(Guid.CreateVersion7(), g.Group, Guid.Empty, DateTimeOffset.UtcNow);
        await _factory.SaveAsync(db => db.LegacyImportRuns.Add(structureRun), Ct);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<LegacyRunAbandon>().AbandonAsync(g.Group, "test-operator", Ct);
        }

        var refused = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        refused.Groups.Should().ContainSingle().Which.Outcome.Should().Contain(LegacyContentReasons.StructureIncomplete);
        (await CasesOfAsync(g.Group)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_InterruptedInsideTheCasesPhase_NextInvocationResumesWithoutDuplicates()
    {
        var g = await GroupAsync(cases: 5);
        await StructureAsync(g.Group);
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var batches = 0;
        hooks.AfterBatch = (phase, _) => phase == LegacyImportPhase.Cases && Interlocked.Increment(ref batches) == 3
            ? throw new InvalidOperationException("Synthetic failure after the second case chunk (the first batch plans).")
            : Task.CompletedTask;
        LegacyContentReport first;
        try
        {
            first = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        first.ExitCode.Should().Be(2);
        first.Groups.Should().ContainSingle().Which.Outcome.Should().Be($"Failed:{nameof(InvalidOperationException)}");
        first.Groups[0].Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 4));
        second.ExitCode.Should().Be(0);
        var resumed = second.Groups.Should().ContainSingle().Subject;
        (resumed.Outcome, resumed.Resumed).Should().Be(("Done", true));
        resumed.Counts.Should().Contain(
        [
            new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 5),
            new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 5),
            new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 5),
        ]);
        (await CasesOfAsync(g.Group)).Should().Be(5);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.LegacyId != null && g.Images.Contains(d.LegacyId.Value), Ct))).Should().Be(5);
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(c => c.LegacyId != null && g.Comments.Contains(c.LegacyId.Value), Ct))).Should().Be(5);
        (await _factory.WithDbContextAsync(db => db.LegacyImportRuns.CountAsync(r => r.LegacyGroupId == g.Group && r.StartedBy == Guid.Empty && r.CountsJson.Contains("Case|"), Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_InterruptedThenAbandoned_NextInvocationStartsAFreshRunAndDoesNotResume()
    {
        var g = await GroupAsync(cases: 5);
        await StructureAsync(g.Group);
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var batches = 0;
        hooks.AfterBatch = (phase, _) => phase == LegacyImportPhase.Cases && Interlocked.Increment(ref batches) == 3
            ? throw new InvalidOperationException("Synthetic failure after the second case chunk (the first batch plans).")
            : Task.CompletedTask;
        try
        {
            await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        int abandoned;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            abandoned = await scope.ServiceProvider.GetRequiredService<LegacyRunAbandon>().AbandonAsync(g.Group, "test-operator", Ct);
        }

        var next = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        abandoned.Should().Be(1);
        var result = next.Groups.Should().ContainSingle().Subject;
        (result.Outcome, result.Resumed).Should().Be(("Done", false));
        var runs = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().Where(r => r.LegacyGroupId == g.Group && r.StartedBy == Guid.Empty && r.CountsJson.Contains("Case|")).ToListAsync(Ct));
        runs.Should().HaveCount(2);
        runs.Should().ContainSingle(r => r.Phase != LegacyImportPhase.Done).Which.FinishedOn.Should().NotBeNull();
        (await CasesOfAsync(g.Group)).Should().Be(5);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_OneGroupFailing_OthersAreDoneAndExitIs2()
    {
        var (broken, fine) = (await GroupAsync(cases: 2), await GroupAsync(cases: 2));
        await StructureAsync(broken.Group, fine.Group);
        await _content.ExecuteAsync($"DELETE FROM `groups` WHERE id = {broken.Group}", Ct);

        var report = await RunAsync(new LegacyContentRequest("test-operator", [broken.Group, fine.Group]));

        report.ExitCode.Should().Be(2);
        report.Groups.Select(x => x.LegacyGroupId).Should().Equal(broken.Group, fine.Group);
        report.Groups[0].Failed.Should().BeTrue();
        report.Groups[1].Outcome.Should().Be("Done");
        (await CasesOfAsync(fine.Group)).Should().Be(2);
        (await CasesOfAsync(broken.Group)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Twice_SecondRunReportsEverythingUnchanged()
    {
        var g = await GroupAsync(cases: 3);
        await StructureAsync(g.Group);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        var result = second.Groups.Should().ContainSingle().Subject;
        result.Outcome.Should().Be("Done");
        result.Rows.Should().Be(0);
        result.Counts.Where(c => LegacyContentGroupResult.Kinds.Contains(c.Kind)).Should().OnlyContain(c => c.Outcome == LegacyRowOutcome.Unchanged);
        result.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Unchanged, null, 3));
        (await _factory.WithDbContextAsync(db => db.LegacyImportRuns.CountAsync(r => r.LegacyGroupId == g.Group && r.StartedBy == Guid.Empty && r.CountsJson.Contains("Case|"), Ct))).Should().Be(2);
    }

    // NEW1: a legacy case without an entry date gets the run's time on creation; a later run must keep it (it would be new again).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Twice_CaseWithoutLegacyEntryDate_KeepsItsDatesAndIsUnchanged()
    {
        var g = await GroupAsync(cases: 2);
        await _content.ExecuteAsync($"UPDATE objects SET entered = NULL WHERE id = {g.Cases[0]}", Ct);
        await StructureAsync(g.Group);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        var before = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.LegacyId == g.Cases[0]).Select(c => new { c.EnteredOn, c.PublishedOn }).SingleAsync(Ct));
        _factory.Time.Advance(TimeSpan.FromDays(40));

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups.Should().ContainSingle().Subject.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Unchanged, null, 2));
        var after = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.LegacyId == g.Cases[0]).Select(c => new { c.EnteredOn, c.PublishedOn }).SingleAsync(Ct));
        after.Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GroupWithAnActiveDevJob_IsSkippedAsImportRunning()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        await _factory.SaveAsync(
            db =>
            {
                var now = _factory.Time.GetUtcNow();
                var run = LegacyImportRun.Start(Guid.CreateVersion7(now), g.Group, Guid.NewGuid(), now);
                run.ImportedGroup(db.Groups.Single(x => x.LegacyId == g.Group).Id);
                run.Advance(LegacyImportPhase.Cases);
                db.LegacyImportRuns.Add(run);
                // Due a year from now on the fake clock, so the host's own job worker never picks it up.
                db.LegacyGroupImportJobs.Add(LegacyGroupImportJob.For(Guid.CreateVersion7(now), run, now.AddYears(1)));
            },
            Ct);

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        report.Groups.Should().ContainSingle().Which.Outcome.Should().Be("Skipped:ImportRunning");
        report.ExitCode.Should().Be(0);
        (await CasesOfAsync(g.Group)).Should().Be(0);
        await _factory.SaveAsync(db => db.LegacyGroupImportJobs.RemoveRange(db.LegacyGroupImportJobs.Where(j => db.LegacyImportRuns.Any(r => r.Id == j.RunId && r.LegacyGroupId == g.Group))), Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ReportProgressConsoleAndLogs_ContainNoNamesTitlesTextsOrFileNames()
    {
        var markers = new List<string>();
        var g = await GroupAsync(cases: 2, markers: markers);
        await StructureAsync(g.Group);
        var progress = new List<string>();

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]), progress: progress);
        await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {g.Comments[0]}", Ct);
        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]), progress: progress);

        var runLogs = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
        var everything = string.Join('\n', progress.Concat(OurLogs()).Concat(runLogs).Append(report.ToText()).Append(second.ToText()));
        markers.Should().NotBeEmpty();
        OurLogs().Should().Contain(l => l.Contains("Legacy content import", StringComparison.Ordinal), "the log was captured");
        report.Groups[0].Outcome.Should().Be("Done");
        foreach (var marker in markers)
        {
            everything.Should().NotContain(marker);
        }

        progress.Should().Contain(l => l.StartsWith($"legacy group {g.Group}: Done", StringComparison.Ordinal));
    }

    // IMP2A: the progress line and the report name the new kinds with counts only; no caption, comment or magnification text.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_ImageCaptionCommentAndMagnification_ProgressAndReportCountThemWithoutTheirText()
    {
        var marker = $"ZQX{Guid.NewGuid():N}";
        var g = await GroupAsync(cases: 2);
        await _content.SetObjectDataAsync(g.Images[0], LegacyContent.ImageData("a.jpg", "image/jpeg", $"Caption {marker}", $"Comment {marker}", $"Mag {marker}"), Ct);
        await StructureAsync(g.Group);
        var progress = new List<string>();

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]), progress: progress);

        var result = report.Groups.Should().ContainSingle().Subject;
        result.Counts.Should().Contain(
        [
            new LegacyImportCount("ImageComment", LegacyRowOutcome.Imported, null, 1),
            new LegacyImportCount("Caption", LegacyRowOutcome.Imported, "Title", 1),
            new LegacyImportCount("Magnification", LegacyRowOutcome.Imported, null, 1),
        ]);
        var line = progress.Single(l => l.StartsWith($"legacy group {g.Group}: Done", StringComparison.Ordinal));
        line.Should().Contain("ImageComment.Imported=1").And.Contain("Caption.Imported.Title=1").And.Contain("Magnification.Imported=1");
        var runLogs = await _factory.WithDbContextAsync(db => db.LegacyImportLogLines.AsNoTracking().Select(l => l.Text).ToListAsync(Ct));
        var everything = string.Join('\n', progress.Concat(OurLogs()).Concat(runLogs).Append(report.ToText()));
        everything.Should().NotContain(marker);
    }

    // SUB1: a case imported the old way (subtitle as the description's first paragraph) is updated once by the next run: the
    // subtitle field is set, the paragraph is gone, and the run after that leaves it unchanged. Synthetic data in the test's own legacy database.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CaseImportedWithSubtitleInTheDescription_IsUpdatedOnceAndThenUnchanged()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        var id = g.Cases[0];
        await _content.ExecuteAsync($"UPDATE objects SET data = '{LegacyContent.CaseData("Subtitle case", "Colon biopsy 2024\n\nFindings")}' WHERE id = {id}", Ct);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _content.ExecuteAsync($"UPDATE objects SET data = '{LegacyContent.CaseData("Subtitle case", "Findings", "Colon biopsy 2024")}' WHERE id = {id}", Ct);

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        var third = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups[0].Counts.Where(c => c.Kind == "Case").Should().ContainSingle().Which.Should().Match<LegacyImportCount>(c => c.Outcome == LegacyRowOutcome.Updated && c.Count == 1);
        third.Groups[0].Counts.Where(c => c.Kind == "Case").Should().ContainSingle().Which.Should().Match<LegacyImportCount>(c => c.Outcome == LegacyRowOutcome.Unchanged && c.Count == 1);
        var row = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == id, Ct));
        (row.Subtitle, row.Description).Should().Be(("Colon biopsy 2024", "Findings"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CaseImportedWithSubtitleAsFirstHtmlParagraph_IsUpdatedOnceAndThenUnchanged()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        var id = g.Cases[0];
        await _content.ExecuteAsync($"UPDATE objects SET data = '{LegacyContent.CaseData("Html case", "<p>Colon biopsy 2024</p><p>Findings</p>")}' WHERE id = {id}", Ct);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _content.ExecuteAsync($"UPDATE objects SET data = '{LegacyContent.CaseData("Html case", "<p>Findings</p>", "Colon biopsy 2024")}' WHERE id = {id}", Ct);

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        var third = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups[0].Counts.Where(c => c.Kind == "Case").Should().ContainSingle().Which.Should().Match<LegacyImportCount>(c => c.Outcome == LegacyRowOutcome.Updated && c.Count == 1);
        third.Groups[0].Counts.Where(c => c.Kind == "Case").Should().ContainSingle().Which.Should().Match<LegacyImportCount>(c => c.Outcome == LegacyRowOutcome.Unchanged && c.Count == 1);
        var row = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == id, Ct));
        (row.Subtitle, row.Description, row.DescriptionFormat).Should().Be(("Colon biopsy 2024", "<p>Findings</p>", DescriptionFormat.LegacyHtml));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CaseChangedHere_IsOverwrittenByLegacy()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == g.Cases[0]).Unpublish(_factory.Time.GetUtcNow()), Ct);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Case ', 'Changed ') WHERE id = {g.Cases[0]}", Ct);

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups[0].Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        var row = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == g.Cases[0], Ct));
        (row.State, row.Title).Should().Be((CaseState.Published, row.Title.Replace("Case ", "Changed ", StringComparison.Ordinal)));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CommentDeletedHere_IsRestoredFromLegacy()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        var (client, _) = await _factory.SignedInClientAsync("contentkeep", Ct, Roles.Developer, Roles.Admin);
        var imported = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == g.Comments[0], Ct));
        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        (await client.DeleteAsync($"/api/cases/{imported.CaseId}/comments/{imported.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _content.ExecuteAsync($"UPDATE annotation SET status = 1 WHERE id = {g.Comments[0]}", Ct);

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups[0].Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == g.Comments[0], Ct));
        (row.IsRemoved, row.Text, row.Id).Should().Be((false, imported.Text, imported.Id));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CommentDeletedInLegacy_BecomesATombstone()
    {
        var g = await GroupAsync(cases: 1);
        await StructureAsync(g.Group);
        await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));
        await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {g.Comments[0]}", Ct);

        var second = await RunAsync(new LegacyContentRequest("test-operator", [g.Group]));

        second.Groups[0].Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == g.Comments[0], Ct))).IsRemoved.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Stats_AppearPerGroupAndInTheTotalFromTheClock()
    {
        var (a, b) = (await GroupAsync(cases: 2), await GroupAsync(cases: 1));
        await StructureAsync(a.Group, b.Group);
        var notImported = LegacyMySql.NextId();
        var progress = new List<string>();

        var report = await RunAsync(new LegacyContentRequest("test-operator", [a.Group, b.Group, notImported]), new StepClock(TimeSpan.FromSeconds(2)), progress);

        var (first, second) = (report.Groups[0], report.Groups[1]);
        first.Duration.Should().Be(TimeSpan.FromSeconds(2));
        first.Rows.Should().Be(2 + 1 + 1 + 2 + 2);
        first.RowsPerSecond.Should().Be(4);
        second.Rows.Should().Be(1 + 1 + 1 + 1 + 1);
        report.Duration.Should().Be(TimeSpan.FromSeconds(14));
        report.Rows.Should().Be(first.Rows + second.Rows);
        var groupLines = progress.Where(l => l.StartsWith("legacy group", StringComparison.Ordinal)).ToList();
        groupLines.Should().HaveCount(3);
        groupLines[0].Should().StartWith($"legacy group {a.Group}: Done; 2.0 s; 4.0 rows/s");
        groupLines[2].Should().Be($"legacy group {notImported}: Skipped:NotImported; 2.0 s; 0.0 rows/s");
        var text = report.ToText();
        text.Should().Contain("Total time: 14.0 s");
        text.Should().Contain("Slowest 10 groups");
        text.Should().Contain($"1. legacy group {a.Group}: 2.0 s, 2 cases, 2 comments, 2 images, 1 folders, 4.0 rows/s");
        text.Should().Contain($"2. legacy group {b.Group}: 2.0 s, 1 cases, 1 comments, 1 images, 1 folders, 2.5 rows/s");
        text.Should().NotContain($"legacy group {notImported}: 2.0 s", "a skipped group is not in the slowest list");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_CountsPerGroupAndWritesNothingAndTakesNoLock()
    {
        var g = await GroupAsync(cases: 3);
        var before = await RowCountsAsync();
        LegacyContentReport report;
        await using (await HoldTheLockAsync())
        {
            report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group], Estimate: true));
        }

        report.ExitCode.Should().Be(0);
        var result = report.Groups.Should().ContainSingle().Subject;
        result.Outcome.Should().Be("Estimated");
        result.Estimated.Should().BeEquivalentTo(new Dictionary<string, int> { ["Case"] = 3, ["Folder"] = 1, ["ExternalSlide"] = 1, ["Image"] = 3, ["File"] = 0, ["Comment"] = 3 });
        report.ToText().Should().Contain("estimate only").And.Contain("Case: 3");
        (await RowCountsAsync()).Should().Be(before);
    }

    // PROG2: the estimate prints percentages only, in order, ending at 100%; the PROG1 per-10-groups line is gone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_Progress_ReadingLinesFirstThenPercentLinesInOrderEndingAtHundred()
    {
        var groups = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            groups.Add((await GroupAsync(cases: 2)).Group);
        }

        var progress = new List<string>();

        var report = await RunAsync(new LegacyContentRequest("test-operator", groups, Estimate: true), progressClock: new TickingClock(), progress: progress);

        report.ExitCode.Should().Be(0);
        progress[0].Should().Be(LegacyProgress.Reading);
        progress[1].Should().Be(LegacyProgress.CountingCases);
        progress.Should().NotContain(l => l.Contains(" groups read", StringComparison.Ordinal));
        AssertPercentLines(progress, maxGroup: 3, phases: false);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_WithoutProgressSink_Works()
    {
        var g = await GroupAsync(cases: 1);

        var report = await RunAsync(new LegacyContentRequest("test-operator", [g.Group], Estimate: true));

        report.Groups.Should().ContainSingle().Which.Outcome.Should().Be("Estimated");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Progress_PercentLinesWithGroupAndPhaseInOrderEndingAtHundred()
    {
        var (a, b) = (await GroupAsync(cases: 3), await GroupAsync(cases: 3));
        await StructureAsync(a.Group, b.Group);
        var progress = new List<string>();

        await RunAsync(new LegacyContentRequest("test-operator", [a.Group, b.Group]), progressClock: new TickingClock(), progress: progress);

        progress[0].Should().Be(LegacyProgress.Reading);
        progress[1].Should().Be(LegacyProgress.CountingCases);
        progress.Should().NotContain(l => l.Contains(" groups imported", StringComparison.Ordinal));
        AssertPercentLines(progress, maxGroup: 2, phases: true);
        progress.Where(l => l.Contains("images)", StringComparison.Ordinal)).Should().NotBeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CancelledAfterTheFirstPercentLine_PrintsNoHundredPercentLine()
    {
        var (a, b) = (await GroupAsync(cases: 3), await GroupAsync(cases: 3));
        await StructureAsync(a.Group, b.Group);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var lines = new List<string>();
        await using var scope = _factory.Services.CreateAsyncScope();
        var import = ActivatorUtilities.CreateInstance<LegacyContentImport>(scope.ServiceProvider, (LegacyProgress.IClock)new TickingClock());

        var report = await import.RunAsync(
            new LegacyContentRequest("test-operator", [a.Group, b.Group]),
            line =>
            {
                lines.Add(line);
                if (line.StartsWith("Cases ", StringComparison.Ordinal))
                {
                    cts.Cancel();
                }
            },
            cts.Token);

        report.Cancelled.Should().BeTrue();
        lines.Should().Contain(l => l.StartsWith("Cases ", StringComparison.Ordinal)).And.NotContain("Cases 100%");
    }

    // PROG2: the denominator counts the top-level cases that are not deleted, which is what the import iterates; a case below
    // another case is nested (not imported as a case), so the group's own case count (ReadGroupAsync) is one higher here.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadCaseCounts_DeletedEmptyAndNestedCases_MatchTheCasesTheImportIterates()
    {
        var (a, empty) = (await GroupAsync(cases: 3), await GroupAsync(cases: 0));
        await _content.AddObjectAsync(LegacyMySql.NextId(), "case", a.Group, null, a.OwnerId, LegacyContent.CaseData("Deleted"), Ct, status: 2);
        await _content.AddObjectAsync(LegacyMySql.NextId(), "case", a.Group, a.Cases[0], a.OwnerId, LegacyContent.CaseData("Nested"), Ct, topParent: a.Cases[0]);
        var source = _factory.Services.GetRequiredService<LegacyContentSource>();

        var counts = await source.ReadCaseCountsAsync([a.Group, empty.Group], Ct);
        var estimate = await RunAsync(new LegacyContentRequest("test-operator", [a.Group, empty.Group], Estimate: true));

        counts.Should().Equal(new Dictionary<int, int> { [a.Group] = 3 });
        estimate.Groups.Select(g => g.Processed("Case")).Should().Equal(3, 0);
        (await source.ReadGroupAsync(a.Group, Ct))!.Blind.Total.Should().Be(4);
        (await source.ReadGroupAsync(empty.Group, Ct))!.Blind.Total.Should().Be(0);
    }

    internal static void AssertPercentLines(List<string> progress, int maxGroup, bool phases)
    {
        var lines = progress.Where(l => l.StartsWith("Cases ", StringComparison.Ordinal)).ToList();
        lines[^1].Should().Be("Cases 100%");
        var pattern = new System.Text.RegularExpressions.Regex(phases
            ? @"^Cases (\d+(\.\d)?)% \(group \d+(, (cases|images|comments))?\)$"
            : @"^Cases (\d+(\.\d)?)% \(group \d+\)$");
        var percents = new List<double>();
        foreach (var line in lines.Take(lines.Count - 1))
        {
            var match = pattern.Match(line);
            match.Success.Should().BeTrue(line);
            percents.Add(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
            int.Parse(line[(line.IndexOf("group ", StringComparison.Ordinal) + 6)..].Split([',', ')'])[0], CultureInfo.InvariantCulture).Should().BeInRange(1, maxGroup);
        }

        percents.Should().BeInAscendingOrder().And.OnlyContain(p => p < 100);
        lines.Should().OnlyHaveUniqueItems();
    }

    private async Task<IAsyncDisposable> HoldTheLockAsync() =>
        await ImportLock.TryAcquireAsync(_factory.Services.GetRequiredService<DatabaseSettings>(), Ct) ?? throw new InvalidOperationException("The lock is already held.");

    // Everything the iPath namespaces logged in this host, properties and exceptions included.
    private IEnumerable<string> OurLogs() => _factory.Logs.Events
        .Where(e => e.Properties.TryGetValue("SourceContext", out var source) && source.ToString().Contains("iPath.", StringComparison.Ordinal))
        .Select(LogCapture.FullText);

    private Task<LegacyContentReport> RunAsync(LegacyContentRequest request, TimeProvider? clock = null, List<string>? progress = null, LegacyProgress.IClock? progressClock = null) =>
        RunContentAsync(_factory, request, clock, progress, progressClock);

    internal static async Task<LegacyContentReport> RunContentAsync(ApiFactory factory, LegacyContentRequest request, TimeProvider? clock = null, List<string>? progress = null, LegacyProgress.IClock? progressClock = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        object[] own = [.. new object?[] { clock, progressClock }.OfType<object>()];
        var import = own.Length == 0
            ? scope.ServiceProvider.GetRequiredService<LegacyContentImport>()
            : ActivatorUtilities.CreateInstance<LegacyContentImport>(scope.ServiceProvider, own);
        return await import.RunAsync(request, progress is null ? null : progress.Add, TestContext.Current.CancellationToken);
    }

    private async Task StructureAsync(params int[] groups)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", groups), Ct);
        report.Complete.Should().BeTrue();
    }

    private Task<Scene> GroupAsync(int cases, int? id = null, List<string>? markers = null) => SceneAsync(_content, cases, id, markers);

    // A group with one owner, a folder and an external slide in the first case, and per case one image and one comment.
    // imageTexts false: the images carry no caption or comment (a test that counts those as playbook examples).
    internal static async Task<Scene> SceneAsync(LegacyContent content, int cases, int? id = null, List<string>? markers = null, bool imageTexts = true)
    {
        var ct = TestContext.Current.CancellationToken;
        var tag = markers is null ? string.Empty : $"ZQX{Guid.NewGuid().ToString("N")[..8]}";
        markers?.Add(tag);
        var values = new List<string>();

        // IMPORT-PRIVACY1: the tag at the start, in the middle and at the end of every free-text value, so a leaked prefix, fragment or
        // suffix still carries it; the whole values are kept (Scene.Values) for the tests that assert them absent.
        string Marked(string text)
        {
            if (markers is null)
            {
                return text;
            }

            var half = text.Length / 2;
            var value = $"{tag} {text[..half]}{tag}{text[half..]} {tag}";
            values.Add(value);
            return value;
        }

        var owner = LegacyAccounts.Row("contentowner") with
        {
            FirstName = Marked("Vorname"),
            FamilyName = Marked("Familie"),
            Institute = Marked("Institut"),
            Phone = Marked("Telefon"),
            Street = Marked("Strasse"),
            Zip = markers is null ? null : $"{tag}Z",
            City = Marked("Stadt"),
            Country = Marked("Land"),
            Specialisation = Marked("Fach"),
            Title = Marked("Titel"),
            Subspecialisation = Marked("Spezialgebiet"),
            Qualification = Marked("Abschluss"),
            Position = Marked("Stelle"),
        };
        await LegacyMySql.InsertAsync(content.ConnectionString, ct, owner);
        var group = id ?? LegacyMySql.NextId();
        var community = LegacyMySql.NextId();
        await content.AddCommunityAsync(community, Marked($"Community {community}"), ct, markers is null ? null : Marked("Community description"));
        await content.AddGroupAsync(group, Marked($"Group {group}"), ct, community);
        if (markers is not null)
        {
            await content.ExecuteAsync($"UPDATE `groups` SET info = '<info><purpose><![CDATA[{Marked("Group purpose")}]]></purpose></info>' WHERE id = {group}", ct);
        }

        await content.AddMemberAsync(group, owner.Id, 0, ct);
        var scene = new Scene(group, owner.Id, [], [], []) { Values = values };
        for (var i = 0; i < cases; i++)
        {
            var @case = LegacyMySql.NextId();
            await content.AddObjectAsync(@case, "case", group, null, owner.Id, LegacyContent.CaseData(Marked($"Case {@case}"), Marked("Description"), markers is null ? null : Marked("Subtitle")), ct);
            var image = LegacyMySql.NextId();
            var imageData = LegacyContent.ImageData(
                Marked($"file{image}") + ".jpg",
                "image/jpeg",
                imageTexts && markers is not null ? Marked("Image caption") : null,
                imageTexts && markers is not null ? Marked("Image comment") : null);
            await content.AddObjectAsync(image, "image", null, @case, owner.Id, imageData, ct, topParent: @case);
            var comment = LegacyMySql.NextId();
            await content.AddAnnotationAsync(comment, @case, owner.Id, Marked("Comment text"), ct);
            scene.Cases.Add(@case);
            scene.Images.Add(image);
            scene.Comments.Add(comment);
            if (i == 0)
            {
                await content.AddObjectAsync(LegacyMySql.NextId(), "folder", group, @case, owner.Id, LegacyContent.FolderData(Marked("Folder title")), ct, sortNr: 1);
                await content.AddObjectAsync(LegacyMySql.NextId(), "dotslide", 0, @case, owner.Id, LegacyContent.SlideData(Marked("Slide title"), "https://slides.example.org/viewer?id=1"), ct, sortNr: 2);
            }
        }

        return scene;
    }

    private Task<int> CasesOfAsync(int legacyGroup) =>
        _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => db.Groups.Any(g => g.Id == c.GroupId && g.LegacyId == legacyGroup), Ct));

    private Task<int> MemberRowsAsync(int legacyGroup) =>
        _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => db.Groups.Any(g => g.Id == m.GroupId && g.LegacyId == legacyGroup), Ct));

    private Task<(int Users, int Communities, int Groups, int Members, int Cases, int Documents, int Comments, int Runs, int LogLines, int Visits, int DocumentVisits)> RowCountsAsync() =>
        _factory.WithDbContextAsync(async db => (
            await db.Users.CountAsync(Ct),
            await db.Communities.CountAsync(Ct),
            await db.Groups.CountAsync(Ct),
            await db.GroupMembers.CountAsync(Ct),
            await db.Cases.CountAsync(Ct),
            await db.CaseDocuments.CountAsync(Ct),
            await db.Comments.CountAsync(Ct),
            await db.LegacyImportRuns.CountAsync(Ct),
            await db.LegacyImportLogLines.CountAsync(Ct),
            await db.CaseVisits.CountAsync(Ct),
            await db.CaseDocumentVisits.CountAsync(Ct)));

    internal sealed record Scene(int Group, int OwnerId, List<int> Cases, List<int> Images, List<int> Comments)
    {
        // The whole marked free-text values of the scene (empty when the scene was built without markers).
        public List<string> Values { get; init; } = [];
    }

    private sealed class StepClock(TimeSpan step) : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref _ticks, step.Ticks);
    }
}

public sealed class SqliteLegacyContentImportTests(SqliteLegacyContentImportFixture fixture)
    : LegacyContentImportTests(fixture), IClassFixture<SqliteLegacyContentImportFixture>;

public sealed class PostgresLegacyContentImportTests(PostgresLegacyContentImportFixture fixture)
    : LegacyContentImportTests(fixture), IClassFixture<PostgresLegacyContentImportFixture>;

// The report's layout, without a database: the slowest groups by duration, ids and counts only.
public sealed class LegacyContentReportTests
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Slowest_TwelveGroups_TheTenSlowestInOrderWithIdsAndCountsOnly()
    {
        var groups = Enumerable.Range(1, 12)
            .Select(i => new LegacyContentGroupResult(
                1000 + i,
                "Done",
                false,
                [new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, i * 10), new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, i)],
                TimeSpan.FromSeconds(i % 6 + 1)))
            .Append(new LegacyContentGroupResult(2000, "Skipped:NotImported", false, [], TimeSpan.FromSeconds(99)))
            .ToList();
        var report = new LegacyContentReport(Guid.NewGuid(), "operator", false, TimeSpan.FromMinutes(5), null, groups);

        var slowest = report.Slowest();

        slowest.Should().HaveCount(10);
        slowest.Select(g => g.Duration).Should().BeInDescendingOrder();
        slowest.Select(g => g.LegacyGroupId).Should().StartWith([1005, 1011]);
        slowest.Select(g => g.LegacyGroupId).Should().NotContain(2000);
        var text = report.ToText();
        text.Should().Contain("Slowest 10 groups").And.Contain("1. legacy group 1005: 6.0 s, 50 cases, 5 comments, 0 images, 0 folders, 9.2 rows/s");
        text.Should().Contain("Total: 13 selected, 12 done, 1 skipped, 0 failed");
        report.ExitCode.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void ExitCode_PreconditionFailedGroupFailedOrCancelled_1Or2()
    {
        var failed = new LegacyContentGroupResult(1, "Failed:IOException", false, [], TimeSpan.Zero);
        new LegacyContentReport(Guid.NewGuid(), "o", false, TimeSpan.Zero, "x", []).ExitCode.Should().Be(1);
        new LegacyContentReport(Guid.NewGuid(), "o", false, TimeSpan.Zero, null, [failed]).ExitCode.Should().Be(2);
        new LegacyContentReport(Guid.NewGuid(), "o", false, TimeSpan.Zero, null, [], Cancelled: true).ExitCode.Should().Be(2);
    }
}

// One synthetic group of about 2,000 cases, 10,000 images and 5,000 comments through the content run in the default batch
// sizes: it finishes within a generous bound and no batch writes more rows than its size allows. Postgres only and
// explicit: a plain test run skips it, and it builds its fixture inside the test so that skipping costs nothing; the recipe is in
// docs/testing.md.
[Collection(nameof(VolumeCollection))]
public sealed class PostgresLegacyContentVolumeTests(LegacyMySql legacy)
{
    private const int Cases = 2_000;
    private const int ImagesPerCase = 5;
    private const int Comments = 5_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Volume, Explicit = true)]
    public async Task Run_OneBigGroup_FinishesInBatchesWithNoBigTransaction()
    {
        await using var fixture = new PostgresLegacyContentVolumeFixture(legacy);
        await fixture.InitializeAsync();
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        var factory = fixture.Factory;
        var content = fixture.Content;
        var scene = await LegacyContentImportTests.SceneAsync(content, cases: 0);
        await SeedAsync(content, scene);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>().RunAsync(new LegacyStructureRequest("test-operator", [scene.Group]), Ct)).Complete.Should().BeTrue();
        }

        var sizes = LegacyImportBatchSizes.Default;
        var (cases, documents, comments) = (0, 0, 0);
        var largest = (Cases: 0, Documents: 0, Comments: 0);
        var hooks = factory.Services.GetRequiredService<LegacyImportHooks>();
        hooks.AfterBatch = async (_, token) =>
        {
            var now = await factory.WithDbContextAsync(async db => (await db.Cases.CountAsync(token), await db.CaseDocuments.CountAsync(token), await db.Comments.CountAsync(token)));
            largest = (Math.Max(largest.Cases, now.Item1 - cases), Math.Max(largest.Documents, now.Item2 - documents), Math.Max(largest.Comments, now.Item3 - comments));
            (cases, documents, comments) = now;
        };
        var watch = Stopwatch.StartNew();
        LegacyContentReport report;
        try
        {
            report = await LegacyContentImportTests.RunContentAsync(factory, new LegacyContentRequest("test-operator", [scene.Group]));
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        var elapsed = watch.Elapsed;
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{factory.Backend.Database.Provider}: {Cases} cases, {Cases * ImagesPerCase} images, {Comments} comments in {elapsed.TotalSeconds:F1} s ({report.Rows / elapsed.TotalSeconds:F0} rows/s); largest batch: {largest}");
        report.ExitCode.Should().Be(0);
        report.Groups.Should().ContainSingle().Which.Counts.Should().Contain(
        [
            new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, Cases),
            new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, Cases * ImagesPerCase),
            new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, Comments),
        ]);
        elapsed.Should().BeLessThan(TimeSpan.FromMinutes(8));
        largest.Cases.Should().BeLessThanOrEqualTo(sizes.Cases);
        largest.Documents.Should().BeLessThanOrEqualTo(sizes.Images);
        largest.Comments.Should().BeLessThanOrEqualTo(sizes.Cases * 3);
    }

    private static async Task SeedAsync(LegacyContent content, LegacyContentImportTests.Scene scene)
    {
        const string Entered = "'2016-05-04 14:30:00'";
        var objects = new List<string>();
        var annotations = new List<string>();
        for (var i = 0; i < Cases; i++)
        {
            var @case = LegacyMySql.NextId();
            objects.Add($"({@case},0,{scene.OwnerId},{scene.Group},NULL,0,'{LegacyContent.CaseData($"Volume {@case}")}',{Entered},0,'case',NULL)");
            for (var k = 0; k < ImagesPerCase; k++)
            {
                var image = LegacyMySql.NextId();
                objects.Add($"({image},0,{scene.OwnerId},{scene.Group},{@case},0,'{LegacyContent.ImageData($"v{image}.jpg", "image/jpeg")}',{Entered},{k},'image',{@case})");
            }

            for (var k = 0; k < (i < Cases / 2 ? 3 : 2); k++)
            {
                annotations.Add($"({LegacyMySql.NextId()},{@case},{scene.OwnerId},0,'<data><text><![CDATA[Volume comment]]></text></data>',{Entered})");
            }
        }

        foreach (var chunk in objects.Chunk(500))
        {
            await content.ExecuteAsync($"INSERT INTO objects (id, type_id, sender_id, group_id, parent_id, status, data, entered, sort_nr, class, topparent_id) VALUES {string.Join(',', chunk)}", Ct);
        }

        foreach (var chunk in annotations.Chunk(500))
        {
            await content.ExecuteAsync($"INSERT INTO annotation (id, object_id, sender_id, status, data, entered) VALUES {string.Join(',', chunk)}", Ct);
        }
    }
}
