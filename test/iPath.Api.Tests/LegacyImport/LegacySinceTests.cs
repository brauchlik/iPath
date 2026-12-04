using System.Globalization;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Audit;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// SINCE1: one legacy database and one host per provider. Every test builds its own groups and users (ids from
// LegacyMySql.NextId); nothing here is real data. No test but the extension class imports without --since, so the users and groups
// a test expects to be absent stay absent.
public abstract class LegacySinceFixture(LegacyMySql legacy) : IAsyncLifetime
{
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
        Factory = Create(new Dictionary<string, string>
        {
            [$"ConnectionStrings:{LegacyImportSettings.ConnectionStringName}"] = Content.ConnectionString,
            ["LegacyImport:DefaultCommunityName"] = "Since default",
            ["LegacyImport:BatchSize:Cases"] = "2",
        });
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

public sealed class SqliteLegacySinceFixture(LegacyMySql legacy) : LegacySinceFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresLegacySinceFixture(LegacyMySql legacy) : LegacySinceFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings };
}

public abstract class LegacySinceTestBase
{
    protected const string Old = "2024-06-01 10:00:00";
    protected const string Recent = "2025-06-01 10:00:00";
    protected static readonly DateTimeOffset Since = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    protected LegacySinceTestBase(LegacySinceFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        Factory = fixture.Factory;
        Content = fixture.Content;
    }

    protected ApiFactory Factory { get; }

    protected LegacyContent Content { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A group whose data is all old: two cases (one with a folder), an old comment by a second person.
    protected sealed record Scene(int Group, int Community, LegacyRow Owner, LegacyRow Commenter, int FirstCase, int SecondCase, int Folder);

    protected async Task<Scene> OldSceneAsync()
    {
        var (owner, commenter) = (LegacyAccounts.Row("sinceowner"), LegacyAccounts.Row("sincecommenter"));
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, owner, commenter);
        var (group, community) = (LegacyMySql.NextId(), LegacyMySql.NextId());
        await Content.AddCommunityAsync(community, $"Since community {community}", Ct);
        await Content.AddGroupAsync(group, $"Since {group}", Ct, community);
        var (first, second, folder) = (LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId());
        await Content.AddObjectAsync(first, "case", group, null, owner.Id, LegacyContent.CaseData($"Case {first}"), Ct, entered: Old);
        await Content.AddObjectAsync(second, "case", group, null, owner.Id, LegacyContent.CaseData($"Case {second}"), Ct, entered: Old);
        await Content.AddObjectAsync(folder, "folder", null, first, owner.Id, LegacyContent.FolderData("Folder"), Ct, topParent: first, entered: Old);
        await Content.AddAnnotationAsync(LegacyMySql.NextId(), first, commenter.Id, "Old comment", Ct, entered: Old);
        return new Scene(group, community, owner, commenter, first, second, folder);
    }

    protected async Task<LegacyStructureReport> StructureAsync(DateTimeOffset? since, params int[] groups)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LegacyStructureImport>()
            .RunAsync(new LegacyStructureRequest("test-operator", groups.Length == 0 ? null : groups, Since: since), Ct);
    }

    protected Task<LegacyContentReport> ContentAsync(DateTimeOffset? since, params int[] groups) =>
        LegacyContentImportTests.RunContentAsync(Factory, new LegacyContentRequest("test-operator", groups.Length == 0 ? null : groups, Since: since));

    protected Task<bool> GroupExistsAsync(int legacyGroup) => Factory.WithDbContextAsync(db => db.Groups.AnyAsync(g => g.LegacyId == legacyGroup, Ct));

    protected Task<bool> CommunityExistsAsync(int legacyCommunity) => Factory.WithDbContextAsync(db => db.Communities.AnyAsync(c => c.LegacyId == legacyCommunity, Ct));

    protected async Task<bool> UserExistsAsync(LegacyRow row) => await Factory.FindByLegacyIdAsync(row.Id, Ct) is not null;

    protected Task<int> CasesOfAsync(int legacyGroup) =>
        Factory.WithDbContextAsync(db => db.Cases.CountAsync(c => db.Groups.Any(g => g.Id == c.GroupId && g.LegacyId == legacyGroup), Ct));
}

// The selection by each kind of activity, both steps agreeing, nothing else imported.
public abstract class LegacySinceTests(LegacySinceFixture fixture) : LegacySinceTestBase(fixture)
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("CaseEntered")]
    [InlineData("CaseModified")]
    [InlineData("ObjectEntered")]
    [InlineData("ObjectModified")]
    [InlineData("CommentEntered")]
    public async Task Run_ActivityKind_GroupSelectedWithAllCasesAndEveryAuthor(string kind)
    {
        var scene = await OldSceneAsync();
        var expectedCases = 2;
        switch (kind)
        {
            case "CaseEntered":
                await Content.AddObjectAsync(LegacyMySql.NextId(), "case", scene.Group, null, scene.Owner.Id, LegacyContent.CaseData("New case"), Ct, entered: Recent);
                expectedCases = 3;
                break;
            case "CaseModified":
                await Content.ExecuteAsync($"UPDATE objects SET modified = '{Recent}' WHERE id = {scene.SecondCase}", Ct);
                break;
            case "ObjectEntered":
                await Content.AddObjectAsync(LegacyMySql.NextId(), "folder", null, scene.FirstCase, scene.Owner.Id, LegacyContent.FolderData("New folder"), Ct, topParent: scene.FirstCase, entered: Recent);
                break;
            case "ObjectModified":
                await Content.ExecuteAsync($"UPDATE objects SET modified = '{Recent}' WHERE id = {scene.Folder}", Ct);
                break;
            case "CommentEntered":
                await Content.AddAnnotationAsync(LegacyMySql.NextId(), scene.SecondCase, scene.Commenter.Id, "New comment", Ct, entered: Recent);
                break;
        }

        var structure = await StructureAsync(Since, scene.Group);
        var content = await ContentAsync(Since, scene.Group);

        structure.GroupsSelected.Should().Be(1);
        (await GroupExistsAsync(scene.Group)).Should().BeTrue();
        (await UserExistsAsync(scene.Owner)).Should().BeTrue("the author of content in a selected group");
        (await UserExistsAsync(scene.Commenter)).Should().BeTrue("the author of a comment in a selected group, old content or not");
        content.Groups.Should().ContainSingle(g => g.LegacyGroupId == scene.Group && g.Outcome == "Done");
        (await CasesOfAsync(scene.Group)).Should().Be(expectedCases, "a selected group comes with all its cases");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GroupWithOnlyOldActivity_SkippedWithItsCommunityAndAuthors()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", active.Group, null, active.Owner.Id, LegacyContent.CaseData("New"), Ct, entered: Recent);

        var structure = await StructureAsync(Since, active.Group, old.Group);
        var content = await ContentAsync(Since, active.Group, old.Group);

        structure.GroupsSelected.Should().Be(1);
        structure.Since.Should().BeEquivalentTo(new { Date = "2025-01-01", GroupsSelected = 1, GroupsTotal = 2, CasesSelected = 3, CasesTotal = 5 });
        structure.Users.Skipped.Should().ContainKey(LegacySkipReasons.OutsideSince);
        (await GroupExistsAsync(active.Group)).Should().BeTrue();
        (await CommunityExistsAsync(active.Community)).Should().BeTrue();
        (await GroupExistsAsync(old.Group)).Should().BeFalse();
        (await CommunityExistsAsync(old.Community)).Should().BeFalse("communities follow the imported groups");
        (await UserExistsAsync(old.Owner)).Should().BeFalse();
        (await UserExistsAsync(old.Commenter)).Should().BeFalse();
        content.Groups.Select(g => g.LegacyGroupId).Should().Equal(active.Group);
        content.Since.Should().BeEquivalentTo(new { Date = "2025-01-01", GroupsSelected = 1, GroupsTotal = 2, CasesSelected = 3, CasesTotal = 5 });
        (await CasesOfAsync(old.Group)).Should().Be(0, "the content step takes no case of a group the structure step skipped");
    }

    // PROG2: the percentage counts the selected cases only (the selection read already has them): no counting line, and the
    // selected group alone brings it to its end although another group of the candidates stays out.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Progress_DenominatorIsTheSelectedCases()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", active.Group, null, active.Owner.Id, LegacyContent.CaseData("New"), Ct, entered: Recent);
        await StructureAsync(Since, active.Group, old.Group);
        var progress = new List<string>();

        await LegacyContentImportTests.RunContentAsync(Factory, new LegacyContentRequest("test-operator", [active.Group, old.Group], Since: Since), progress: progress, progressClock: new TickingClock());

        progress.Should().NotContain(LegacyProgress.CountingCases);
        progress.Should().Contain("Cases 99% (group 1, comments)", "the one selected group is all of the total");
        LegacyContentImportTests.AssertPercentLines(progress, maxGroup: 1, phases: true);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_Progress_FinalDenominatorIsTheSelectedCasesTheEstimateCounts()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", active.Group, null, active.Owner.Id, LegacyContent.CaseData("New"), Ct, entered: Recent);
        var progress = new List<string>();

        var report = await LegacyContentImportTests.RunContentAsync(Factory, new LegacyContentRequest("test-operator", [active.Group, old.Group], Estimate: true, Since: Since), progress: progress, progressClock: new TickingClock());

        report.Groups.Sum(g => g.Processed("Case")).Should().Be(report.Since!.CasesSelected);
        progress.Should().Contain("Cases 99% (group 1)");
        LegacyContentImportTests.AssertPercentLines(progress, maxGroup: 1, phases: false);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_VisitOnly_UserImportedButNotTheGroup()
    {
        var scene = await OldSceneAsync();
        var visitor = LegacyAccounts.Row("sincevisitor");
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, visitor);
        await Content.SetLastVisitAsync(visitor.Id, scene.FirstCase, Recent, Ct);

        var structure = await StructureAsync(Since, scene.Group);

        structure.GroupsSelected.Should().Be(0);
        (await GroupExistsAsync(scene.Group)).Should().BeFalse("a visit makes the user active, not the group");
        (await UserExistsAsync(visitor)).Should().BeTrue();
        (await UserExistsAsync(scene.Owner)).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_StaleChildUnderCaseOfSelectedGroup_BelongsToTheGroupItIsImportedWith()
    {
        var (scene, other) = (await OldSceneAsync(), await OldSceneAsync());
        var stranger = LegacyAccounts.Row("sincestranger");
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, stranger);
        var child = LegacyMySql.NextId();
        await Content.AddObjectAsync(child, "folder", other.Group, scene.FirstCase, stranger.Id, LegacyContent.FolderData("Stale"), Ct, topParent: other.FirstCase, entered: Old);
        await Content.ExecuteAsync($"UPDATE objects SET modified = '{Recent}' WHERE id = {child}", Ct);

        await StructureAsync(Since, scene.Group);

        (await GroupExistsAsync(scene.Group)).Should().BeTrue("the child is in the tree of the case it hangs under, whatever its stale group id");
        (await UserExistsAsync(stranger)).Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_UsersFigure_CountsOnlyUsersReallySelected()
    {
        var scene = await OldSceneAsync();
        var deleted = LegacyAccounts.Row("sincedeleted") with { Deleted = 1 };
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, deleted);
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", scene.Group, null, deleted.Id, LegacyContent.CaseData("By a deleted person"), Ct, entered: Recent);

        var structure = await StructureAsync(Since, scene.Group);

        structure.Users.Skipped.Should().ContainKey(LegacySkipReasons.Deleted);
        var selected = structure.Users.Imported + structure.Users.Updated + structure.Users.Unchanged + structure.Users.Kept;
        structure.ToText().Should().Contain($", {selected} of {selected + structure.Users.Skipped.GetValueOrDefault(LegacySkipReasons.OutsideSince)} users");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_OldVisitOnly_UserNotImported()
    {
        var scene = await OldSceneAsync();
        var visitor = LegacyAccounts.Row("sinceoldvisitor");
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, visitor);
        await Content.SetLastVisitAsync(visitor.Id, scene.FirstCase, Old, Ct);

        await StructureAsync(Since, scene.Group);

        (await UserExistsAsync(visitor)).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_PersonWhoEnteredACaseSince_ImportedWithoutTheirGroup()
    {
        var scene = await OldSceneAsync();
        var author = LegacyAccounts.Row("sinceauthor");
        await LegacyMySql.InsertAsync(Content.ConnectionString, Ct, author);
        var elsewhere = LegacyMySql.NextId();
        await Content.AddGroupAsync(elsewhere, $"Since elsewhere {elsewhere}", Ct);
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", elsewhere, null, author.Id, LegacyContent.CaseData("Elsewhere"), Ct, entered: Recent);

        var structure = await StructureAsync(Since, scene.Group);

        structure.GroupsSelected.Should().Be(0);
        (await UserExistsAsync(author)).Should().BeTrue("activity since makes the user, whether or not the group is taken");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_DefaultSelection_FiltersTheGroupsWithACaseBySince()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.ExecuteAsync($"UPDATE objects SET modified = '{Recent}' WHERE id = {active.FirstCase}", Ct);

        await StructureAsync(Since);
        var content = await ContentAsync(Since);

        (await GroupExistsAsync(active.Group)).Should().BeTrue();
        (await GroupExistsAsync(old.Group)).Should().BeFalse();
        content.Groups.Select(g => g.LegacyGroupId).Should().Contain(active.Group).And.NotContain(old.Group);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_WithoutSince_UnchangedAndAllGroupsTaken()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", active.Group, null, active.Owner.Id, LegacyContent.CaseData("New"), Ct, entered: Recent);

        var structure = await StructureAsync(null, active.Group, old.Group);

        structure.GroupsSelected.Should().Be(2);
        structure.Since.Should().BeNull();
        structure.Counts().Keys.Should().NotContain(k => k.StartsWith("Since.", StringComparison.Ordinal));
        structure.Users.Skipped.Should().NotContainKey(LegacySkipReasons.OutsideSince);
        (await GroupExistsAsync(old.Group)).Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_Since_RecordedInTheAuditAndNoContentInReportsOrLogs()
    {
        var scene = await OldSceneAsync();
        var marker = $"Marker{Guid.NewGuid():N}";
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", scene.Group, null, scene.Owner.Id, LegacyContent.CaseData($"Title {marker}", $"Text {marker}"), Ct, entered: Recent);
        await Content.AddAnnotationAsync(LegacyMySql.NextId(), scene.FirstCase, scene.Commenter.Id, $"Comment {marker}", Ct, entered: Recent);
        var logsBefore = Factory.Logs.Events.Count();

        var structure = await StructureAsync(Since, scene.Group);
        var content = await ContentAsync(Since, scene.Group);

        var texts = new[] { structure.ToText(), content.ToText() }
            .Concat(Factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText))
            .Concat(content.Groups.Select(LegacyContentReport.Line));
        texts.Should().NotContain(t => t.Contains(marker, StringComparison.Ordinal) || t.Contains(scene.Owner.UserName, StringComparison.Ordinal));
        structure.ToText().Should().Contain("since 2025-01-01").And.Contain("final import runs without --since");
        var audit = await Factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking()
            .Where(e => e.ObjectType == DomainEventMappings.LegacyStructureImportObjectType && e.Payload.Contains("2025-01-01"))
            .Select(e => new { e.Action, e.ObjectId })
            .ToListAsync(Ct));
        audit.Should().Contain(e => e.Action == "Run" && e.ObjectId == structure.RunId.ToString());
        audit.Should().Contain(e => e.Action == "RunSince" && e.ObjectId == content.RunId.ToString());
    }
}

// A later run extends the import; a different date deletes nothing. Its own host, since it imports without --since.
public abstract class LegacySinceExtensionTests(LegacySinceFixture fixture) : LegacySinceTestBase(fixture)
{
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_LaterRunWithoutSince_ExtendsAndAnotherDateDeletesNothing()
    {
        var (active, old) = (await OldSceneAsync(), await OldSceneAsync());
        await Content.AddObjectAsync(LegacyMySql.NextId(), "case", active.Group, null, active.Owner.Id, LegacyContent.CaseData("New"), Ct, entered: Recent);
        await StructureAsync(Since, active.Group, old.Group);
        await ContentAsync(Since, active.Group, old.Group);
        (await GroupExistsAsync(old.Group)).Should().BeFalse();
        var activeCases = await CasesOfAsync(active.Group);
        activeCases.Should().Be(3);

        var structure = await StructureAsync(null, active.Group, old.Group);
        var content = await ContentAsync(null, active.Group, old.Group);

        structure.GroupsSelected.Should().Be(2);
        (await GroupExistsAsync(old.Group)).Should().BeTrue();
        (await UserExistsAsync(old.Owner)).Should().BeTrue();
        (await CasesOfAsync(old.Group)).Should().Be(2);
        content.Groups.Single(g => g.LegacyGroupId == active.Group).Counts
            .Where(c => c.Kind == "Case" && c.Outcome == iPath.Domain.LegacyImport.LegacyRowOutcome.Unchanged).Sum(c => c.Count).Should().Be(activeCases, "what the partial run took is not written again");

        var counts = await Factory.WithDbContextAsync(async db => (await db.Groups.CountAsync(Ct), await db.Users.CountAsync(Ct), await db.Cases.CountAsync(Ct)));
        var later = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await StructureAsync(later, active.Group, old.Group);
        await ContentAsync(later, active.Group, old.Group);

        (await Factory.WithDbContextAsync(async db => (await db.Groups.CountAsync(Ct), await db.Users.CountAsync(Ct), await db.Cases.CountAsync(Ct)))).Should().Be(counts);
    }
}

public sealed class LegacySinceParseTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("2025-01-01", true)]
    [InlineData(" 2025-01-01 ", true)]
    [InlineData("2026-11-20", true)]
    [InlineData("2026-11-21", false)]
    [InlineData("2999-01-01", false)]
    [InlineData("01.01.2025", false)]
    [InlineData("2025-13-01", false)]
    [InlineData("2025-01-01T00:00:00Z", false)]
    [InlineData("yesterday", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_Date_AcceptedOnlyAsAPastOrCurrentIsoDay(string? text, bool accepted)
    {
        var now = new DateTimeOffset(2026, 11, 20, 15, 30, 0, TimeSpan.Zero);

        var ok = LegacySince.TryParse(text, now, out var since, out var error);

        ok.Should().Be(accepted);
        (error is null).Should().Be(accepted);
        if (accepted)
        {
            since.Should().Be(new DateTimeOffset(DateOnly.ParseExact(text!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        }
    }
}

public sealed class SqliteLegacySinceTests(SqliteLegacySinceFixture fixture)
    : LegacySinceTests(fixture), IClassFixture<SqliteLegacySinceFixture>;

public sealed class PostgresLegacySinceTests(PostgresLegacySinceFixture fixture)
    : LegacySinceTests(fixture), IClassFixture<PostgresLegacySinceFixture>;

public sealed class SqliteLegacySinceExtensionTests(SqliteLegacySinceFixture fixture)
    : LegacySinceExtensionTests(fixture), IClassFixture<SqliteLegacySinceFixture>;

public sealed class PostgresLegacySinceExtensionTests(PostgresLegacySinceFixture fixture)
    : LegacySinceExtensionTests(fixture), IClassFixture<PostgresLegacySinceFixture>;
