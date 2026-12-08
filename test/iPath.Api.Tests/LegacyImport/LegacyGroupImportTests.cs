using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Api.Tests.Files;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Jobs;
using iPath.Application.LegacyImport;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Jobs;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.LegacyImport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace iPath.Api.Tests.LegacyImport;

// One legacy database and one host per provider. Every test builds its own synthetic group (ids from LegacyMySql.NextId),
// so tests never see each other's rows. Batches of two, so every phase runs several batches.
public abstract class LegacyGroupImportFixture(LegacyMySql legacy) : IAsyncLifetime
{
    public const string DefaultCommunityName = "Legacy default";

    public int MappedGroup { get; } = LegacyMySql.NextId();

    public int MappedHome { get; } = LegacyMySql.NextId();

    // Over the thumbnail limit (the Oversized test) and still small enough to write quickly.
    public const long MaxOriginalBytes = MagickSetup.MaxOriginalBytes + (1024 * 1024);

    public static readonly TimeSpan OriginalTimeout = TimeSpan.FromSeconds(5);

    public FakeLegacyImages Images { get; } = new();

    public FaultyBlobStorage.Switch BlobFaults { get; } = new();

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
        Factory = Create(
            new Dictionary<string, string>
            {
                [$"ConnectionStrings:{LegacyImportSettings.ConnectionStringName}"] = Content.ConnectionString,
                ["LegacyImport:BatchSize:Members"] = "2",
                ["LegacyImport:BatchSize:Cases"] = "2",
                ["LegacyImport:BatchSize:Images"] = "2",
                ["LegacyImport:DefaultCommunityName"] = DefaultCommunityName,
                [$"LegacyImport:HomeCommunityByGroup:{MappedGroup}"] = MappedHome.ToString(CultureInfo.InvariantCulture),
                ["LegacyImport:Originals:MaxBytes"] = MaxOriginalBytes.ToString(CultureInfo.InvariantCulture),
                ["LegacyImport:Originals:Timeout"] = OriginalTimeout.ToString("c", CultureInfo.InvariantCulture),
                ["Jobs:LegacyImport:Workers"] = "2",
                // A test moves the fake clock 301 s inside a running batch (the sync overlap); with the default 5-minute lease that
                // expires it. FakeTimeProvider runs the heartbeat's tick on the advancing thread, which is inside the batch's open write
                // transaction, so the renewal waits for a lock its own thread holds until the busy timeout (60 s) ends (SQLITELOCK1).
                ["Jobs:LegacyImport:Lease"] = "01:00:00",
                ["Jobs:LegacyImport:RetryDelays:0"] = "00:01:00",
                ["Jobs:LegacyImport:RetryDelays:1"] = "00:01:00",
                ["Jobs:LegacyImport:RetryDelays:2"] = "00:01:00",
            },
            services =>
            {
                DriveFakes.Register(services);
                services.RemoveAll<ILegacyImageSource>();
                services.AddSingleton<ILegacyImageSource>(Images);
                services.RemoveAll<IBlobStorage>();
                services.AddSingleton<BlobStorage>();
                services.AddSingleton<IBlobStorage>(sp => new FaultyBlobStorage(sp.GetRequiredService<BlobStorage>(), BlobFaults));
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

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings, Action<IServiceCollection> services);
}

public sealed class SqliteLegacyGroupImportFixture(LegacyMySql legacy) : LegacyGroupImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings, Action<IServiceCollection> services) =>
        new SqliteApiFactory { ExtraSettings = settings, ExtraServices = services };
}

public sealed class PostgresLegacyGroupImportFixture(LegacyMySql legacy) : LegacyGroupImportFixture(legacy)
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings, Action<IServiceCollection> services) =>
        new PostgresApiFactory { ExtraSettings = settings, ExtraServices = services };
}

public abstract partial class LegacyGroupImportTests
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly LegacyGroupImportFixture _fixture;
    private readonly ApiFactory _factory;
    private readonly LegacyContent _content;

    protected LegacyGroupImportTests(LegacyGroupImportFixture fixture)
    {
        Assert.SkipWhen(fixture.SkipReason is not null, fixture.SkipReason ?? string.Empty);
        _fixture = fixture;
        _factory = fixture.Factory;
        _content = fixture.Content;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The synthetic group of most tests (P1b brief, Tests): double-encoded text, a hidden, a deleted and an orphaned case,
    // a case in a root folder, a case inside a case, folders inside a case, a deleted annotation, a member without an
    // imported user, a case whose owner is not imported, a textslide, and an image row without a group id.
    private sealed record Scenario(
        int Group,
        int Community,
        int Owner,
        int Moderator,
        int MissingUser,
        int Case,
        int HiddenCase,
        int DeletedCase,
        int NestedCase,
        int RootFolder,
        int CaseInRootFolder,
        int OrphanCase,
        int OwnerlessCase,
        int Folder,
        int Subfolder,
        int RootImage,
        int FolderImage,
        int SubfolderImage,
        int Comment,
        int ImageComment,
        int DeletedComment,
        string Title,
        string FolderTitle,
        string RootFolderTitle,
        string CommentText);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_SyntheticGroup_EveryRuleApplied()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, s.Group);

        details.Run.State.Should().Be(LegacyImportRunState.Succeeded);
        var group = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == s.Group, Ct));
        var community = await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == group.CommunityId, Ct));
        group.Should().BeEquivalentTo(new { MembershipMode = GroupMembershipMode.Own, FoldersAllowed = (bool?)true, Name = "Gruppe Müller-Lüdenscheidt " + s.Group });
        community.LegacyId.Should().Be(s.Community);
        community.Name.Should().Be($"Gemeinschaft Zürich {s.Community}");

        var cases = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.GroupId == group.Id).ToListAsync(Ct));
        cases.Select(c => (c.LegacyId, c.State)).Should().BeEquivalentTo([((int?)s.Case, CaseState.Published), (s.HiddenCase, CaseState.Unpublished)]);
        cases.Single(c => c.LegacyId == s.Case).Title.Should().Be(s.Title);

        var view = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{cases.Single(c => c.LegacyId == s.Case).Id}", JsonOptions, Ct))!;
        view.Documents.Select(d => d.Kind).Should().Equal(CaseDocumentKind.Image, CaseDocumentKind.Folder);
        view.Documents[1].Title.Should().Be(s.FolderTitle);
        view.Documents[1].Children.Select(c => c.Kind).Should().Equal(CaseDocumentKind.Image, CaseDocumentKind.Folder);
        view.Documents[1].Children[1].Children.Single().Kind.Should().Be(CaseDocumentKind.Image);
        view.Images.Should().HaveCount(3);
        view.CoverImageId.Should().Be(view.Documents[0].Id);
        view.Comments.Select(c => c.Text).Should().BeEquivalentTo([s.CommentText, "Image comment " + s.ImageComment]);

        var original = await client.GetAsync(new Uri(view.Images[0].Original).PathAndQuery, Ct);
        original.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await original.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(RootImageBytes);
        foreach (var missing in view.Images.Skip(1))
        {
            var response = await client.GetAsync(new Uri(missing.Original).PathAndQuery, Ct);
            response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        }

        var members = await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == group.Id, Ct));
        var moderators = await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == group.Id && m.Role == GroupRole.Moderator, Ct));
        (members, moderators).Should().Be((2, 1));

        details.Counts.Should().Contain(
        [
            new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 2),
            new LegacyImportCount("Case", LegacyRowOutcome.Skipped, "OwnerNotImported", 1),
            new LegacyImportCount("Folder", LegacyRowOutcome.Imported, null, 2),
            new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 3),
            new LegacyImportCount("Original", LegacyRowOutcome.Imported, null, 1),
            new LegacyImportCount("Original", LegacyRowOutcome.Skipped, "Missing", 1),
            new LegacyImportCount("Original", LegacyRowOutcome.Skipped, "Unreadable", 1),
            new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 2),
            new LegacyImportCount("Comment", LegacyRowOutcome.Skipped, "Deleted", 1),
            new LegacyImportCount("Member", LegacyRowOutcome.Imported, null, 2),
            new LegacyImportCount("Member", LegacyRowOutcome.Skipped, "UserNotImported", 1),
            new LegacyImportCount("Moderator", LegacyRowOutcome.Imported, null, 1),
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.Deleted, 1),
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.InsideDeleted, 1),
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.Orphan, 1),
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.Class("textslide"), 1),
        ]);
        details.Review.Should().BeEquivalentTo(
        [
            new LegacyImportReviewItemDto(LegacyReviewKind.GroupRootFolder, s.RootFolder, null, s.RootFolderTitle, 1, 1),
            new LegacyImportReviewItemDto(LegacyReviewKind.NestedCase, s.NestedCase, s.Case, null, 0, 1),
        ]);
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectType == DomainEventMappings.LegacyGroupImportObjectType && e.ObjectId == details.Run.Id.ToString(), Ct)))
            .Should().Be(1);
    }

    // No title, name or text of the legacy data reaches the run's log or the log sink.
    // Decision 2026-11-01: the admin group (1) is not imported; its members become admins through the user import.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Group1_AdminGroup_NotListedAndNotImportable()
    {
        await _content.ExecuteAsync("INSERT IGNORE INTO `groups` (id, name, type, status) VALUES (1, 'admin', 0, 0)", Ct);
        var client = await DeveloperAdminAsync();
        try
        {
            var list = await client.GetFromJsonAsync<PagedResult<LegacyGroupDto>>("/api/dev/legacy-import/groups?pageSize=100", JsonOptions, Ct);
            var start = await client.PostAsync("/api/dev/legacy-import/groups/1/import", null, Ct);

            list!.Items.Should().NotContain(g => g.LegacyId == 1);
            start.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await _factory.WithDbContextAsync(db => db.Groups.CountAsync(g => g.LegacyId == 1, Ct))).Should().Be(0);
        }
        finally
        {
            client.Dispose();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_Logs_NoTitlesNamesOrTexts()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        var skip = _factory.Logs.Events.Count;

        var details = await ImportAsync(client, s.Group);

        var secrets = new[] { s.Title, s.FolderTitle, s.RootFolderTitle, s.CommentText, "Müller", "Zürich" };
        details.Log.Should().NotBeEmpty();
        foreach (var line in details.Log)
        {
            secrets.Should().NotContain(secret => line.Text.Contains(secret, StringComparison.Ordinal), line.Text);
        }

        foreach (var logEvent in _factory.Logs.Events.Skip(skip))
        {
            var text = LogCapture.FullText(logEvent);
            secrets.Should().NotContain(secret => text.Contains(secret, StringComparison.Ordinal), text);
        }

        details.Log.Should().Contain(l => l.Text.Contains($"Case {s.OwnerlessCase} skipped", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_SecondRun_ChangesNothing()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var before = await RowCountsAsync();

        var second = await ImportAsync(client, s.Group);

        (await RowCountsAsync()).Should().Be(before);
        second.Counts.Where(c => c.Kind is "Case" or "Folder" or "Image" or "Comment" or "Member" or "Moderator" or "Group" or "Community")
            .Should().OnlyContain(c => c.Outcome == LegacyRowOutcome.Unchanged || c.Outcome == LegacyRowOutcome.Skipped);
        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Unchanged, null, 2));
    }

    // The real shape (P1c): children carry group id 0 or a negative one and no top parent; only parent_id links them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ChildrenWithoutGroupOrTopParent_FoundThroughTheirParents()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        int Next() => LegacyMySql.NextId();
        var (folder, rootImage, folderImage, comment) = (Next(), Next(), Next(), Next());
        await _content.AddObjectAsync(rootImage, "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(folder, "folder", -1, @case, owner, LegacyContent.FolderData("Folder"), Ct, sortNr: 1);
        await _content.AddObjectAsync(folderImage, "image", 0, folder, owner, LegacyContent.ImageData("f.jpg", "image/jpeg"), Ct);
        await _content.AddAnnotationAsync(comment, folderImage, owner, "On the folder image", Ct);

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Folder", LegacyRowOutcome.Imported, null, 1))
            .And.Contain(new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 2))
            .And.Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 1));
    }

    // The cases migrated from iPath 0.4/0.7 have parent_id -1 (P1c).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseWithParentMinusOne_ImportedAsARootCase()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var migrated = LegacyMySql.NextId();
        await _content.AddObjectAsync(migrated, "case", group, -1, owner, LegacyContent.CaseData("Migrated"), Ct);

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 2));
        details.Counts.Should().NotContain(c => c.Reason == LegacySkipReason.Orphan);
    }

    // A real database holds documents made in iPath (seed-dev, uploads): no legacy id (P1c).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RootImageWhileDocumentsWithoutLegacyIdExist_Imported()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var local = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var userId = (await _factory.CreateAccountAsync("localowner", Ct, password: null)).Id;
        var localCase = await _factory.CreateCaseAsync(local.Id, userId, CaseState.Published, Ct);
        await _factory.AddFolderAsync(localCase.Id, 0, "Made in iPath", Ct);
        var (group, @case, owner) = await SmallGroupAsync();
        await _content.AddObjectAsync(LegacyMySql.NextId(), "image", 0, @case, owner, LegacyContent.ImageData("r.jpg", "image/jpeg"), Ct);

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Imported, null, 1));
    }

    // The iPath 0.4 migration stored the comment's year as its status (P1c): 2002 has bit 2, 2004 bit 4.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(2002)]
    [InlineData(2004)]
    public async Task Import_AnnotationStatusIsTheYearOfItsDate_ImportedNotDeleted(int year)
    {
        var (group, @case, owner) = await SmallGroupAsync();
        await _content.AddAnnotationAsync(LegacyMySql.NextId(), @case, owner, "Migrated comment", Ct, status: year, entered: $"{year}-03-04 10:00:00");

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Imported, null, 1));
    }

    // NOTIF2: importing and re-importing cases publishes nothing through the notification path: no bell row, no new-case mail, nothing about cases that
    // were published before the go-live (there is no backfill job that reads old cases). The imported people take over their accounts between the runs,
    // so they could be told if anything wanted to.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_FirstAndSecondRun_CreateNoNotificationAndNoNewCaseMail()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        var before = await NotificationAndMailCountsAsync();

        await ImportAsync(client, s.Group);
        await _factory.SaveAsync(
            db =>
            {
                foreach (var user in db.Users.Where(u => u.ImportedOn != null && u.TakenOverOn == null))
                {
                    user.TakeOver("test", _factory.Time.GetUtcNow());
                }
            },
            Ct);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Befund', 'Revidiert') WHERE id = {s.Case}", Ct);
        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, null, 1));
        (await NotificationAndMailCountsAsync()).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LegacyTitleChanged_AppliedOnTheNextRun()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Befund', 'Revidiert') WHERE id = {s.Case}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, null, 1));
        (await CaseAsync(s.Case)).Title.Should().Be(s.Title.Replace("Befund", "Revidiert", StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseChangedInIPath_OverwrittenAndListedByIdOnly()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == s.Case).Unpublish(_factory.Time.GetUtcNow()), Ct);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Befund', 'Revidiert') WHERE id = {s.Case}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, LegacyImportReasons.ChangedHere, 1));
        second.Log.Should().Contain(l => l.Text == $"Case {s.Case} overwritten: changed in iPath since the last import.");
        var overwritten = await CaseAsync(s.Case);
        (overwritten.Title, overwritten.State).Should().Be((s.Title.Replace("Befund", "Revidiert", StringComparison.Ordinal), CaseState.Published));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_OriginalAvailableOnTheNextRun_FilledInOnce()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var bytes = TestContent.ImageBytes(MagickFormat.Jpeg);
        _fixture.Images.Add(s.FolderImage, bytes);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Updated, null, 1));
        var image = await ImageOfAsync(s.FolderImage);
        image.Should().BeEquivalentTo(new { HasOriginal = true, Size = (long)bytes.Length, StorageProfileId = FileSettings.LocalProfile });
        var original = await client.GetAsync($"/api/images/{image.Id}", Ct);
        (await original.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("image/jp2", "slide.jp2", "UnsupportedType")]
    [InlineData("application/pdf", "report.pdf", "UnsupportedType")]
    public async Task Import_ImageOfATypeIPathDoesNotServe_SkippedAndCounted(string mimeType, string fileName, string reason)
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData(fileName, mimeType), Ct);
        _fixture.Images.Add(image, [1, 2, 3]);

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Skipped, reason, 1));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == image, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_OriginalLargerThanTheThumbnailLimit_CopiedCountedThumbnailIsThePlaceholder()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData("big.png", "image/png"), Ct);
        _fixture.Images.Add(image, () => new ZeroStream(MagickSetup.MaxOriginalBytes + 1));
        var client = await DeveloperAdminAsync();

        var details = await ImportAsync(client, group);

        details.Counts.Should().Contain(new LegacyImportCount("Original", LegacyRowOutcome.Imported, "Oversized", 1));
        var stored = await ImageOfAsync(image);
        stored.Size.Should().Be(MagickSetup.MaxOriginalBytes + 1);
        var thumbnail = await client.GetAsync($"/api/images/{stored.Id}/thumbnails/small", Ct);
        thumbnail.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_GroupWithoutCommunityAndNoDefault_CreatesTheDefaultCommunityAndSetsIt()
    {
        await _factory.SaveAsync(db => db.SystemSettings.SingleOrDefault()?.SetDefaultCommunity(null, _factory.Time.GetUtcNow()), Ct);
        await RenameCommunitiesNamedLikeTheDefaultAsync();
        var (group, _, _) = await SmallGroupAsync(communities: []);

        await ImportAsync(await DeveloperAdminAsync(), group);

        var settings = await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct));
        var home = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.LegacyId == group).Select(g => g.CommunityId).SingleAsync(Ct));
        home.Should().Be(settings.DefaultCommunityId!.Value);
        (await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == home, Ct))).Name
            .Should().Be(LegacyGroupImportFixture.DefaultCommunityName);
        (await _factory.WithDbContextAsync(db => db.AuditLog.AnyAsync(e => e.ObjectType == DomainEventMappings.SettingsObjectType && e.Payload.Contains(home.ToString()), Ct)))
            .Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_GroupWithoutCommunity_GoesToTheExistingDefault()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        await _factory.SaveAsync(
            db =>
            {
                var settings = db.SystemSettings.SingleOrDefault();
                if (settings is null)
                {
                    settings = Domain.Communities.SystemSettings.CreateDefaults();
                    db.SystemSettings.Add(settings);
                }

                settings.SetDefaultCommunity(community.Id, _factory.Time.GetUtcNow());
            },
            Ct);
        var (group, _, _) = await SmallGroupAsync(communities: []);

        await ImportAsync(await DeveloperAdminAsync(), group);

        (await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.LegacyId == group).Select(g => g.CommunityId).SingleAsync(Ct)))
            .Should().Be(community.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_TwoLinksWithAMappingEntry_HomeFromTheMappingTheOtherASecondaryLink()
    {
        var other = LegacyMySql.NextId();
        await _content.AddCommunityAsync(_fixture.MappedHome, $"Mapped home {_fixture.MappedHome}", Ct);
        await _content.AddCommunityAsync(other, $"Other link {other}", Ct);
        await SmallGroupAsync(id: _fixture.MappedGroup, communities: [other, _fixture.MappedHome]);

        await ImportAsync(await DeveloperAdminAsync(), _fixture.MappedGroup);

        var group = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == _fixture.MappedGroup, Ct));
        var homeLegacyId = await _factory.WithDbContextAsync(db => db.Communities.Where(c => c.Id == group.CommunityId).Select(c => c.LegacyId).SingleAsync(Ct));
        homeLegacyId.Should().Be(_fixture.MappedHome);
        var links = await _factory.WithDbContextAsync(db => db.GroupCommunityLinks.Where(l => l.GroupId == group.Id)
            .Join(db.Communities, l => l.CommunityId, c => c.Id, (l, c) => c.LegacyId).ToListAsync(Ct));
        links.Should().Equal(other);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_TwoLinksWithoutAMappingEntry_409HomeCommunityNotDecidedAndTheListSaysSo()
    {
        var (first, second) = (LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddCommunityAsync(first, $"First {first}", Ct);
        await _content.AddCommunityAsync(second, $"Second {second}", Ct);
        var (group, _, _) = await SmallGroupAsync(communities: [first, second]);
        var client = await DeveloperAdminAsync();

        var response = await client.PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);
        var list = await client.GetFromJsonAsync<PagedResult<LegacyGroupDto>>($"/api/dev/legacy-import/groups?search=Small%20{group}", JsonOptions, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.HomeCommunityNotDecided");
        list!.Items.Single().Should().BeEquivalentTo(new { LegacyId = group, HomeCommunityDecided = false, CaseCount = 1, MemberCount = 1 });
        list.Items.Single().Communities.Select(c => c.LegacyId).Should().Equal(first, second);
    }

    // A failed attempt keeps its committed batches; the retry resumes at the saved phase and cursor, with no duplicates.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_AttemptFailsAfterTheFirstCaseBatch_RetryResumesWithoutDuplicates()
    {
        var s = await ScenarioAsync();
        var extra = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var id = LegacyMySql.NextId();
            extra.Add(id);
            await _content.AddObjectAsync(id, "case", s.Group, null, s.Owner, LegacyContent.CaseData($"Extra {id}"), Ct);
        }

        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        // The first batch of the phase is the plan; the second is the first batch of cases.
        var caseBatches = 0;
        hooks.AfterBatch = (phase, _) => phase == LegacyImportPhase.Cases && Interlocked.Increment(ref caseBatches) == 2
            ? throw new JobException("Synthetic failure after a batch.")
            : Task.CompletedTask;
        var client = await DeveloperAdminAsync();
        try
        {
            var run = await StartAsync(client, s.Group);
            var job = await WaitForJobAsync(run, j => j.Status == JobStatus.Queued && j.Attempts == 1);
            job!.LastError.Should().Contain("Synthetic failure");
            var partial = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == run, Ct));
            partial.Phase.Should().Be(LegacyImportPhase.Cases);
            partial.Cursor.Should().BeGreaterThan(0);

            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            var details = await WaitForRunAsync(client, run);

            details.Run.Should().BeEquivalentTo(new { State = LegacyImportRunState.Succeeded, Attempts = 2 });

            // A restart would read the first batch again: Unchanged, and the ownerless case skipped twice.
            details.Counts.Where(c => c.Kind == "Case").Should().BeEquivalentTo(
            [
                new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 6),
                new LegacyImportCount("Case", LegacyRowOutcome.Skipped, "OwnerNotImported", 1),
            ]);
            var ids = new int?[] { s.Case, s.HiddenCase }.Concat(extra.Select(e => (int?)e)).ToList();
            (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => ids.Contains(c.LegacyId), Ct))).Should().Be(6);
        }
        finally
        {
            hooks.AfterBatch = null;
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ImportedOwnGroup_NonMemberSeesNothingMemberSeesPublishedOnly()
    {
        var s = await ScenarioAsync();
        await ImportAsync(await DeveloperAdminAsync(), s.Group);
        var group = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.LegacyId == s.Group, Ct));
        var published = await CaseAsync(s.Case);
        var hidden = await CaseAsync(s.HiddenCase);
        var (outsider, _) = await _factory.SignedInClientAsync("outsider", Ct);
        var (member, account) = await _factory.SignedInClientAsync("importmember", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);

        (await outsider.GetAsync($"/api/groups/{group.Id}/cases", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsider.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var page = await member.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group.Id}/cases", JsonOptions, Ct);
        page!.Items.Select(i => i.Id).Should().Equal(published.Id);
        (await member.GetAsync($"/api/cases/{hidden.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("developer")]
    [InlineData("admin")]
    public async Task Start_DeveloperOrAdminAlone_403(string role)
    {
        var (group, _, _) = await SmallGroupAsync();
        var (client, _) = await _factory.SignedInClientAsync(role, Ct, role == "developer" ? Roles.Developer : Roles.Admin);

        var response = await client.PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AnyAsync(r => r.LegacyGroupId == group, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ListGroups_SearchByPartOfTheDecodedName_CountsCommunitiesAndImportedGroup()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);

        var list = await client.GetFromJsonAsync<PagedResult<LegacyGroupDto>>($"/api/dev/legacy-import/groups?search=Lüdenscheidt {s.Group}", JsonOptions, Ct);

        var item = list!.Items.Single();
        var imported = await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == s.Group).Select(g => g.Id).SingleAsync(Ct));
        item.Should().BeEquivalentTo(new
        {
            LegacyId = s.Group,
            Name = $"Gruppe Müller-Lüdenscheidt {s.Group}",
            CaseCount = 6,
            MemberCount = 3,
            ImportedGroupId = (Guid?)imported,
            HomeCommunityDecided = true,
        });
        item.Communities.Should().Equal(new LegacyCommunityRef(s.Community, $"Gemeinschaft Zürich {s.Community}"));
        item.LastActivity.Should().NotBeNull();
    }

    // P1b fix 1 kept a removal in iPath; I1 item 3 replaces it for members: the old system wins, the member comes back.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_MemberRemovedInIPath_ComesBackFromLegacy()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var groupId = await GroupIdAsync(group);
        var account = await _factory.FindByLegacyIdAsync(owner, Ct);
        (await _factory.SaveGroupRowAsync(client, groupId, account!.Id, "None", Ct)).IsSuccessStatusCode.Should().BeTrue();

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Member", LegacyRowOutcome.Imported, null, 1));
        (await _factory.WithDbContextAsync(db => db.GroupMembers.AnyAsync(m => m.GroupId == groupId && m.UserId == account.Id, Ct))).Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentRemovedInIPath_ComesBackFromLegacy()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.Comments.Remove(db.Comments.Single(c => c.LegacyId == s.Comment)), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        (await _factory.WithDbContextAsync(db => db.Comments.AnyAsync(c => c.LegacyId == s.Comment && c.RemovedOn == null, Ct))).Should().BeTrue();
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == s.Comment, Ct))).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageRemovedInIPath_ComesBackAsAPlaceholderUnderTheSameLegacyId()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _factory.SaveAsync(db => db.CaseDocuments.Remove(db.CaseDocuments.Single(d => d.LegacyId == s.RootImage)), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        var image = await ImageOfAsync(s.RootImage);
        (image.ImportStatus, image.HasOriginal).Should().Be((LegacyImageStatus.NotChecked, false));
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Document && r.LegacyId == s.RootImage, Ct))).Should().BeFalse();
    }

    // Fix 2: deletions in legacy after the first import arrive.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseDeletedInLegacyLater_GoesToRemoved()
    {
        var (group, @case, _) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {@case}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        second.Log.Should().Contain(l => l.Text == $"Case {@case} removed: deleted in the old iPath.");
        var removed = await CaseAsync(@case);
        (removed.State, removed.RemovalReason).Should().Be((CaseState.Removed, Case.DeletedInLegacyReason));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CaseDeletedInLegacyButChangedInIPath_RemovedHereToo()
    {
        var (group, @case, _) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == @case).Unpublish(_factory.Time.GetUtcNow()), Ct);
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {@case}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        second.Log.Should().Contain(l => l.Text == $"Case {@case} removed: deleted in the old iPath.");
        var removed = await CaseAsync(@case);
        (removed.State, removed.RemovalReason).Should().Be((CaseState.Removed, Case.DeletedInLegacyReason));
    }

    // K1a (the import owner's conditions): a new imported comment gets the default type by the one shared rule, Comment, or Note on a document.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_NewComments_GetTheDefaultTypeByTheSharedRule()
    {
        var s = await ScenarioAsync();

        await ImportAsync(await DeveloperAdminAsync(), s.Group);

        var rows = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().Where(c => c.LegacyId == s.Comment || c.LegacyId == s.ImageComment).ToListAsync(Ct));
        rows.Single(c => c.LegacyId == s.Comment).Should().BeEquivalentTo(new { Type = CommentType.Comment, DocumentId = (Guid?)null });
        rows.Single(c => c.LegacyId == s.ImageComment).Type.Should().Be(CommentType.Note);
        rows.Should().OnlyContain(c => c.Type == Comment.DefaultType(c.DocumentId));
    }

    // K1a condition 1: Comment.Type is iPath-owned. The type is set in iPath (straight in SQL, so the row does not count as changed here since
    // the import and the re-import really runs on it); a content re-import that updates the comment leaves the type alone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_TypeSetInIPath_IsUnchangedByAContentReimportThatUpdatesTheComment()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _factory.WithDbContextAsync(async db => await db.Comments.Where(c => c.LegacyId == s.Comment).ExecuteUpdateAsync(u => u.SetProperty(c => c.Type, CommentType.FinalAssessment), Ct));
        await _content.ExecuteAsync($"UPDATE annotation SET status = 1 WHERE id = {s.Comment}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, null, 1));
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        (row.Type, row.LegacyStatus).Should().Be((CommentType.FinalAssessment, 1));
    }

    // K1b (the import owner's condition 1): Comment.MorphologyCode is iPath-owned. Imported comments have none; a code set in iPath (straight in SQL, so
    // the row is unchanged since the import and the re-import really runs Reimport on it) survives a content re-import that updates the comment.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_MorphologyCodeSetInIPath_IsUnchangedByAContentReimportThatUpdatesTheComment()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().Where(c => c.LegacyId != null).ToListAsync(Ct))).Should().OnlyContain(c => c.MorphologyCode == null);
        await _factory.WithDbContextAsync(async db => await db.Comments.Where(c => c.LegacyId == s.Comment).ExecuteUpdateAsync(u => u.SetProperty(c => c.MorphologyCode, "8140/3"), Ct));
        await _content.ExecuteAsync($"UPDATE annotation SET status = 1 WHERE id = {s.Comment}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, null, 1));
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        (row.MorphologyCode, row.LegacyStatus).Should().Be(("8140/3", 1));
        // An imported comment cannot get a response later either: an edit cannot add a form to a comment (409), so none exists to be touched.
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(r => r.CommentId == row.Id, Ct))).Should().Be(0, "the content import writes no comment-form response (K1b condition 2)");
    }

    // K1a (the import owner's condition): a deleted imported comment (the real delete path) stays a tombstone through a re-import and is counted
    // restored from legacy (Restored.RemovedHere), whether the delete counts as "changed since the import" (the clock moved on: the production
    // shape) or not (the same instant). The legacy side changes too; the removal row is deleted so a later delete is recorded again.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Import_ImportedCommentDeletedInIPath_IsRestoredAndCountedRestored(bool clockMovedOn)
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var imported = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        if (clockMovedOn)
        {
            _factory.Time.Advance(TimeSpan.FromMinutes(5));
        }

        (await client.DeleteAsync($"/api/cases/{imported.CaseId}/comments/{imported.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _content.ExecuteAsync($"UPDATE annotation SET status = 1 WHERE id = {s.Comment}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        (row.IsRemoved, row.Text, row.Id, row.LegacyStatus).Should().Be((false, s.CommentText, imported.Id, 1));
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == s.Comment, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommentDeletedInLegacyLater_Removed()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {s.Comment}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        (row.IsRemoved, row.RemovedBy, row.Text, row.MorphologyCode).Should().Be((true, CommentRemover.Import, string.Empty, null));
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == s.Comment, Ct)))
            .Should().BeFalse("a deletion in legacy is not a removal in iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImageDeletedInLegacyLater_RemovedWithItsComment()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE objects SET status = status | {LegacyContentMapping.ObjectDeleted} WHERE id = {s.RootImage}", Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(
        [
            new LegacyImportCount("Image", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1),
            new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1),
        ]);
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == s.RootImage, Ct))).Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.Comments.SingleAsync(c => c.LegacyId == s.ImageComment, Ct))).IsRemoved.Should().BeTrue();
    }

    // K1b (the import owner): an imported comment deleted in legacy becomes a tombstone (removed by the import, thread place kept), so the
    // cascade no longer drops its response row; a re-import finishes, counts it once, and a second run changes nothing. No read shows the answers.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ImportedCommentWithAResponseDeletedInLegacy_BecomesATombstone_TheResponseRowStays()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        var form = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("k1bimp"), Ct);
        var comment = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        var version = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().SingleAsync(v => v.QuestionnaireId == form, Ct));
        const string answers = """{"resourceType":"QuestionnaireResponse","item":[{"linkId":"g0.q","answer":[{"valueString":"IMPORT-ANSWER"}]}]}""";
        await _factory.SaveAsync(db => db.CommentResponses.Add(CommentResponse.Create(Guid.CreateVersion7(), comment.Id, form, version.Id, answers)), Ct);
        await _content.ExecuteAsync($"UPDATE annotation SET status = {LegacyContentMapping.AnnotationDeleted} WHERE id = {s.Comment}", Ct);

        var second = await ImportAsync(client, s.Group);
        var third = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Comment", LegacyRowOutcome.Updated, LegacyImportReasons.DeletedInLegacy, 1));
        third.Counts.Should().NotContain(c => c.Kind == "Comment" && c.Outcome == LegacyRowOutcome.Updated);
        var row = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.LegacyId == s.Comment, Ct));
        (row.IsRemoved, row.RemovedBy, row.Text, row.CaseId, row.PostedOn).Should().Be((true, CommentRemover.Import, string.Empty, comment.CaseId, comment.PostedOn));
        (await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(r => r.CommentId == comment.Id, Ct))).Json.Should().Be(answers);
        var read = await client.GetStringAsync($"/api/cases/{comment.CaseId}", Ct);
        read.Should().NotContain("IMPORT-ANSWER").And.Contain("\"removedBy\":\"Import\"");
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AnyAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == s.Comment, Ct))).Should().BeFalse();
    }

    // Fix 3: hidden objects inside a case are not imported; a hidden folder takes its contents with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_HiddenImageAndFolderInACase_SkippedWithTheirContents()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var (visible, hiddenImage, hiddenFolder, inside) = (LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddObjectAsync(visible, "image", group, @case, owner, LegacyContent.ImageData("v.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(hiddenImage, "image", group, @case, owner, LegacyContent.ImageData("h.jpg", "image/jpeg"), Ct, status: LegacyContentMapping.ObjectHidden);
        await _content.AddObjectAsync(hiddenFolder, "folder", group, @case, owner, LegacyContent.FolderData("Hidden folder"), Ct, status: LegacyContentMapping.ObjectHidden);
        await _content.AddObjectAsync(inside, "image", group, hiddenFolder, owner, LegacyContent.ImageData("i.jpg", "image/jpeg"), Ct);

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        var caseId = (await CaseAsync(@case)).Id;
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.Where(d => d.CaseId == caseId).Select(d => d.LegacyId).ToListAsync(Ct)))
            .Should().Equal(visible);
        details.Counts.Should().Contain(
        [
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.Hidden, 2),
            new LegacyImportCount("Object", LegacyRowOutcome.Skipped, LegacySkipReason.InsideHidden, 1),
        ]);
    }

    // Fix 4: a cap and a time limit per original; a local write failure fails the attempt.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_OriginalOverTheCap_PlaceholderAndCountedTooLarge()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData("huge.png", "image/png"), Ct);
        _fixture.Images.Add(image, () => new ZeroStream(LegacyGroupImportFixture.MaxOriginalBytes + 1));

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Original", LegacyRowOutcome.Skipped, LegacyImportReasons.TooLarge, 1));
        (await ImageOfAsync(image)).HasOriginal.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_OriginalNotReadInTime_PlaceholderAndCountedTimeout()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData("slow.png", "image/png"), Ct);
        _fixture.Images.Add(image, () => new HangingStream());

        var details = await ImportAsync(await DeveloperAdminAsync(), group);

        details.Counts.Should().Contain(new LegacyImportCount("Original", LegacyRowOutcome.Skipped, LegacyImportReasons.Timeout, 1));
        (await ImageOfAsync(image)).HasOriginal.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LocalWriteFails_AttemptFailsInsteadOfAPlaceholder()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData("ok.png", "image/png"), Ct);
        var bytes = TestContent.ImageBytes(MagickFormat.Png);
        _fixture.Images.Add(image, bytes);
        var client = await DeveloperAdminAsync();
        Guid run;
        _fixture.BlobFaults.FailWrites = true;
        try
        {
            run = await StartAsync(client, group);
            var job = await WaitForJobAsync(run, j => j.Status == JobStatus.Queued && j.Attempts == 1);
            job!.LastError.Should().Be(nameof(IOException));
            (await _factory.WithDbContextAsync(db => db.CaseDocuments.AnyAsync(d => d.LegacyId == image, Ct))).Should().BeFalse();
        }
        finally
        {
            _fixture.BlobFaults.FailWrites = false;
        }

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var details = await WaitForRunAsync(client, run);

        details.Run.State.Should().Be(LegacyImportRunState.Succeeded);
        details.Counts.Where(c => c.Kind == "Original").Should().Equal(new LegacyImportCount("Original", LegacyRowOutcome.Imported, null, 1));
        (await ImageOfAsync(image)).Size.Should().Be(bytes.Length);
    }

    // Fix 5: the start check and the job read the same links; a link to a missing community is ignored by both.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Import_DanglingCommunityLink_IgnoredAsAtTheStart(bool withValidLink)
    {
        var fallback = await _factory.CreateCommunityAsync(Ct);
        await _factory.SetDefaultCommunityAsync(fallback.Id, Ct);
        var (valid, dangling) = (LegacyMySql.NextId(), LegacyMySql.NextId());
        await _content.AddCommunityAsync(valid, $"Valid link {valid}", Ct);
        var (group, _, _) = await SmallGroupAsync(communities: withValidLink ? [valid, dangling] : [dangling]);

        await ImportAsync(await DeveloperAdminAsync(), group);

        var home = await _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == group)
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { c.Id, c.LegacyId }).SingleAsync(Ct));
        if (withValidLink)
        {
            home.LegacyId.Should().Be(valid);
        }
        else
        {
            home.Id.Should().Be(fallback.Id);
        }
    }

    // Fix 6: a user's change during the batch that reads the same case is neither lost nor hidden from the next run.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_UserRemovesTheCaseDuringItsBatch_TheRemovalSurvivesTheNextRun()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE objects SET data = REPLACE(data, 'Befund', 'Revidiert') WHERE id = {s.Case}", Ct);
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        Task? removal = null;

        // The first batch of the phase is the plan; the second holds s.Case.
        var caseSaves = 0;
        hooks.BeforeSave = async (phase, ct) =>
        {
            if (phase != LegacyImportPhase.Cases || Interlocked.Increment(ref caseSaves) != 2)
            {
                return;
            }

            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            // On its own thread: Sqlite's busy wait blocks the calling thread, and this one runs the import.
            removal = Task.Run(() => _factory.SaveAsync(db => db.Cases.Single(c => c.LegacyId == s.Case).Remove("Removed in iPath", _factory.Time.GetUtcNow()), Ct), Ct);
            await Task.WhenAny(removal, Task.Delay(TimeSpan.FromSeconds(1), ct));
        };
        // A later clock than the first run, so this run's own write of the case changes its timestamps.
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        try
        {
            await ImportAsync(client, s.Group);
        }
        finally
        {
            hooks.BeforeSave = null;
        }

        await removal!;
        (await CaseAsync(s.Case)).State.Should().Be(CaseState.Removed, "the batch waited for the removal and did not overwrite it");
        var third = await ImportAsync(client, s.Group);

        third.Counts.Should().Contain(new LegacyImportCount("Case", LegacyRowOutcome.Restored, LegacyImportReasons.RemovedHere, 1));
        (await CaseAsync(s.Case)).State.Should().Be(CaseState.Published, "old wins applies on the next run, never mid-batch");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_WhileARunOfTheGroupIsActive_409AlreadyRunning()
    {
        var (group, _, _) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hooks.AfterBatch = async (phase, ct) =>
        {
            if (phase == LegacyImportPhase.Communities)
            {
                await release.Task.WaitAsync(ct);
            }
        };
        Guid run;
        try
        {
            run = await StartAsync(client, group);
            await WaitForJobAsync(run, j => j.Status == JobStatus.Processing);

            var second = await client.PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);

            second.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await second.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.AlreadyRunning");
        }
        finally
        {
            release.TrySetResult();
            hooks.AfterBatch = null;
        }

        (await WaitForRunAsync(client, run)).Run.State.Should().Be(LegacyImportRunState.Succeeded);
    }

    // FX1: a content run of the command line has no job and no starting user; while it is unfinished the /dev import of the group is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_WhileACommandLineRunOfTheGroupIsUnfinished_409CommandLineRunUnfinished_AndAfterItFinishedItStarts()
    {
        var (group, _, _) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        var cliRun = LegacyImportRun.Start(Guid.CreateVersion7(), group, Guid.Empty, DateTimeOffset.UtcNow);
        await _factory.SaveAsync(db => db.LegacyImportRuns.Add(cliRun), Ct);

        var refused = await client.PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.CommandLineRunUnfinished");

        await _factory.SaveAsync(db => db.LegacyImportRuns.Single(r => r.Id == cliRun.Id).Finish(DateTimeOffset.UtcNow), Ct);
        var run = await StartAsync(client, group);

        (await WaitForRunAsync(client, run)).Run.State.Should().Be(LegacyImportRunState.Succeeded);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_AfterTheUnfinishedCommandLineRunIsAbandoned_Starts_AndOnlyThatGroupsRunsAreEnded()
    {
        var (group, _, _) = await SmallGroupAsync();
        var (other, _, _) = await SmallGroupAsync();
        var client = await DeveloperAdminAsync();
        var cliRun = LegacyImportRun.Start(Guid.CreateVersion7(), group, Guid.Empty, DateTimeOffset.UtcNow);
        var othersRun = LegacyImportRun.Start(Guid.CreateVersion7(), other, Guid.Empty, DateTimeOffset.UtcNow);
        await _factory.SaveAsync(db => db.LegacyImportRuns.AddRange(cliRun, othersRun), Ct);

        int abandoned;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            abandoned = await scope.ServiceProvider.GetRequiredService<LegacyRunAbandon>().AbandonAsync(group, "test-operator", Ct);
        }

        abandoned.Should().Be(1);
        var run = await StartAsync(client, group);
        (await WaitForRunAsync(client, run)).Run.State.Should().Be(LegacyImportRunState.Succeeded);
        var runs = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().Where(r => r.Id == cliRun.Id || r.Id == othersRun.Id).ToListAsync(Ct));
        runs.Single(r => r.Id == cliRun.Id).FinishedOn.Should().NotBeNull();
        runs.Single(r => r.Id == cliRun.Id).Phase.Should().NotBe(LegacyImportPhase.Done, "an abandoned run is not a finished one");
        runs.Single(r => r.Id == othersRun.Id).FinishedOn.Should().BeNull();
        runs.Single(r => r.Id == cliRun.Id).Version.Should().BeGreaterThan(0, "a run of another process still working on it must fail its next batch");
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectType == DomainEventMappings.LegacyStructureImportObjectType && e.Action == "Abandon" && e.Payload.Contains(cliRun.Id.ToString()), Ct))).Should().Be(1);
        var refused = await client.PostAsync($"/api/dev/legacy-import/groups/{other}/import", null, Ct);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.CommandLineRunUnfinished");
    }

    // Fix 7: a failure inside a batch, before it is saved, leaves the cursor where the last saved batch put it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_AttemptFailsInsideABatchBeforeSaving_CursorStaysAndTheRetryResumes()
    {
        var s = await ScenarioAsync();
        var extra = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            var id = LegacyMySql.NextId();
            extra.Add(id);
            await _content.AddObjectAsync(id, "case", s.Group, null, s.Owner, LegacyContent.CaseData($"Extra {id}"), Ct);
        }

        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();

        // Cases batches: the plan, [Case, HiddenCase], [OwnerlessCase, extra 0] (fails), …
        var caseSaves = 0;
        hooks.BeforeSave = (phase, _) => phase == LegacyImportPhase.Cases && Interlocked.Increment(ref caseSaves) == 3
            ? throw new JobException("Synthetic failure inside a batch.")
            : Task.CompletedTask;
        var client = await DeveloperAdminAsync();
        Guid run;
        try
        {
            run = await StartAsync(client, s.Group);
            var job = await WaitForJobAsync(run, j => j.Status == JobStatus.Queued && j.Attempts == 1);
            job!.LastError.Should().Contain("Synthetic failure inside a batch");
        }
        finally
        {
            hooks.BeforeSave = null;
        }

        var partial = await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == run, Ct));
        (partial.Phase, partial.Cursor).Should().Be((LegacyImportPhase.Cases, s.HiddenCase));
        (await _factory.WithDbContextAsync(db => db.Cases.AnyAsync(c => c.LegacyId == extra[0], Ct))).Should().BeFalse();

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var details = await WaitForRunAsync(client, run);

        details.Run.State.Should().Be(LegacyImportRunState.Succeeded);
        details.Counts.Where(c => c.Kind == "Case").Should().BeEquivalentTo(
        [
            new LegacyImportCount("Case", LegacyRowOutcome.Imported, null, 6),
            new LegacyImportCount("Case", LegacyRowOutcome.Skipped, "OwnerNotImported", 1),
        ]);
    }

    // Fix 8: one bad row never blocks the group.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_TitleCutInsideASurrogatePair_CutBeforeThePair()
    {
        var (group, _, owner) = await SmallGroupAsync();
        var @case = LegacyMySql.NextId();
        var kept = new string('a', Case.TitleMaxLength - 1);
        await _content.AddObjectAsync(@case, "case", group, null, owner, LegacyContent.CaseData(kept + "\U0001F52C tail"), Ct);

        await ImportAsync(await DeveloperAdminAsync(), group);

        (await CaseAsync(@case)).Title.Should().Be(kept);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_NewImageInAFolderMovedToAnotherCase_SkippedAsInvalidTheRestImported()
    {
        var s = await ScenarioAsync();
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, s.Group);
        await _content.ExecuteAsync($"UPDATE objects SET parent_id = {s.HiddenCase} WHERE id = {s.Folder}", Ct);
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", s.Group, s.Folder, s.Owner, LegacyContent.ImageData("moved.jpg", "image/jpeg"), Ct);

        var second = await ImportAsync(client, s.Group);

        second.Counts.Should().Contain(new LegacyImportCount("Image", LegacyRowOutcome.Skipped, LegacyImportReasons.Invalid, 1));
        second.Log.Should().Contain(l => l.Text == $"Image {image} skipped: invalid ({CaseErrors.ParentNotAFolderOfTheCase.Code}).");
    }

    // Fix 9: an attempt that finds the run changed by another one fails instead of writing over it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_RunChangedByAnotherAttempt_AttemptFailsAndTheRetryFinishes()
    {
        var (group, _, _) = await SmallGroupAsync();
        var hooks = _factory.Services.GetRequiredService<LegacyImportHooks>();
        var overlapped = 0;
        hooks.AfterBatch = async (phase, ct) =>
        {
            if (phase == LegacyImportPhase.Group && Interlocked.Increment(ref overlapped) == 1)
            {
                await _factory.SaveAsync(db => db.LegacyImportRuns.Single(r => r.LegacyGroupId == group).NextVersion(), ct);
            }
        };
        var client = await DeveloperAdminAsync();
        Guid run;
        try
        {
            run = await StartAsync(client, group);
            var job = await WaitForJobAsync(run, j => j.Status == JobStatus.Queued && j.Attempts == 1);
            job!.LastError.Should().Contain("changed by another attempt");
        }
        finally
        {
            hooks.AfterBatch = null;
        }

        (await _factory.WithDbContextAsync(db => db.LegacyImportRuns.AsNoTracking().SingleAsync(r => r.Id == run, Ct))).Phase
            .Should().Be(LegacyImportPhase.Members, "the failed attempt saved nothing after the other one's change");
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        (await WaitForRunAsync(client, run)).Run.State.Should().Be(LegacyImportRunState.Succeeded);
    }

    // Fix 10: communities.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_LegacyCommunityRenamed_NameUpdated()
    {
        var community = LegacyMySql.NextId();
        await _content.AddCommunityAsync(community, $"Before {community}", Ct);
        var (group, _, _) = await SmallGroupAsync(communities: [community]);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        await _content.ExecuteAsync($"UPDATE community SET name = 'After {community}' WHERE id = {community}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Community", LegacyRowOutcome.Updated, null, 1));
        (await CommunityAsync(community)).Name.Should().Be($"After {community}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_CommunityRenamedInIPath_Kept()
    {
        var community = LegacyMySql.NextId();
        await _content.AddCommunityAsync(community, $"Before {community}", Ct);
        var (group, _, _) = await SmallGroupAsync(communities: [community]);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await _factory.SaveAsync(db => Rename(db.Communities.Single(c => c.LegacyId == community), $"Local {community}"), Ct);
        await _content.ExecuteAsync($"UPDATE community SET name = 'After {community}' WHERE id = {community}", Ct);

        var second = await ImportAsync(client, group);

        second.Counts.Should().Contain(new LegacyImportCount("Community", LegacyRowOutcome.Kept, null, 1));
        (await CommunityAsync(community)).Name.Should().Be($"Local {community}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_NoDefaultAndACommunityWithTheDefaultsName_409NotAdopted()
    {
        await _factory.SetDefaultCommunityAsync(null, Ct);
        var normalized = Community.Normalize(LegacyGroupImportFixture.DefaultCommunityName);
        if (!await _factory.WithDbContextAsync(db => db.Communities.AnyAsync(c => c.NormalizedName == normalized, Ct)))
        {
            var named = Community.Create(Guid.CreateVersion7(), TestCommunities.Values(LegacyGroupImportFixture.DefaultCommunityName), _factory.Time.GetUtcNow()).Value;
            await _factory.SaveAsync(db => db.Communities.Add(named), Ct);
        }

        var (group, _, _) = await SmallGroupAsync(communities: []);

        var response = await (await DeveloperAdminAsync()).PostAsync($"/api/dev/legacy-import/groups/{group}/import", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("LegacyImport.DefaultCommunityNameTaken");
    }

    private static readonly byte[] RootImageBytes = TestContent.ImageBytes(MagickFormat.Png, 64, 48);

    private async Task<Scenario> ScenarioAsync()
    {
        var owner = LegacyAccounts.Row("legacyowner");
        var moderator = LegacyAccounts.Row("legacymod");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, owner, moderator);
        (await _factory.ImportLegacyAsync(_content.ConnectionString, Ct)).Outcome.Should().Be(LegacyImportOutcome.Imported);

        int Next() => LegacyMySql.NextId();
        var s = new Scenario(
            Group: Next(), Community: Next(), Owner: owner.Id, Moderator: moderator.Id, MissingUser: Next(),
            Case: Next(), HiddenCase: Next(), DeletedCase: Next(), NestedCase: Next(), RootFolder: Next(), CaseInRootFolder: Next(),
            OrphanCase: Next(), OwnerlessCase: Next(), Folder: Next(), Subfolder: Next(), RootImage: Next(), FolderImage: Next(),
            SubfolderImage: Next(), Comment: Next(), ImageComment: Next(), DeletedComment: Next(),
            Title: $"Befund Ärztin Zürich {Guid.NewGuid():N}", FolderTitle: $"Schnitte Ölimmersion {Guid.NewGuid():N}",
            RootFolderTitle: $"Ordner Geheim {Guid.NewGuid():N}", CommentText: $"Antwort Grüße {Guid.NewGuid():N}");
        await _content.AddCommunityAsync(s.Community, $"Gemeinschaft Zürich {s.Community}", Ct);
        await _content.AddGroupAsync(s.Group, $"Gruppe Müller-Lüdenscheidt {s.Group}", Ct, s.Community);
        await _content.AddMemberAsync(s.Group, s.Owner, 0, Ct);
        await _content.AddMemberAsync(s.Group, s.Moderator, LegacyContentMapping.GroupModerator, Ct);
        await _content.AddMemberAsync(s.Group, s.MissingUser, 0, Ct);

        await _content.AddObjectAsync(s.Case, "case", s.Group, null, s.Owner, LegacyContent.CaseData(s.Title, "<p>Befund <b>fett</b></p>", "Untertitel"), Ct);
        await _content.AddObjectAsync(s.RootImage, "image", null, s.Case, s.Owner, LegacyContent.ImageData("root.png", "image/png"), Ct, topParent: s.Case);
        await _content.AddObjectAsync(s.Folder, "folder", s.Group, s.Case, s.Owner, LegacyContent.FolderData(s.FolderTitle), Ct, sortNr: 1);
        await _content.AddObjectAsync(s.FolderImage, "image", s.Group, s.Folder, s.Owner, LegacyContent.ImageData("a.jpg", "image/jpeg"), Ct, sortNr: 0);
        await _content.AddObjectAsync(s.Subfolder, "folder", s.Group, s.Folder, s.Owner, LegacyContent.FolderData("Sub"), Ct, sortNr: 1);
        await _content.AddObjectAsync(s.SubfolderImage, "image", s.Group, s.Subfolder, s.Owner, LegacyContent.ImageData("b.tif", "image/tiff"), Ct);
        await _content.AddObjectAsync(Next(), "textslide", s.Group, s.Case, s.Owner, "<data><title>Report</title></data>", Ct);
        await _content.AddObjectAsync(s.NestedCase, "case", s.Group, s.Case, s.Owner, LegacyContent.CaseData("Nested"), Ct);
        await _content.AddObjectAsync(Next(), "image", s.Group, s.NestedCase, s.Owner, LegacyContent.ImageData("n.jpg", "image/jpeg"), Ct);
        await _content.AddAnnotationAsync(s.Comment, s.Case, s.Owner, s.CommentText, Ct, type: "final");
        await _content.AddAnnotationAsync(s.ImageComment, s.RootImage, s.Moderator, "Image comment " + s.ImageComment, Ct);
        await _content.AddAnnotationAsync(s.DeletedComment, s.Case, s.Owner, "Deleted comment", Ct, status: LegacyContentMapping.AnnotationDeleted);

        await _content.AddObjectAsync(s.HiddenCase, "case", s.Group, null, s.Owner, LegacyContent.CaseData("Hidden"), Ct, status: LegacyContentMapping.ObjectHidden | 1);
        await _content.AddObjectAsync(s.DeletedCase, "case", s.Group, null, s.Owner, LegacyContent.CaseData("Deleted"), Ct, status: LegacyContentMapping.ObjectDeleted);
        await _content.AddObjectAsync(Next(), "image", s.Group, s.DeletedCase, s.Owner, LegacyContent.ImageData("d.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(s.RootFolder, "folder", s.Group, null, s.Owner, LegacyContent.FolderData(s.RootFolderTitle), Ct);
        await _content.AddObjectAsync(s.CaseInRootFolder, "case", s.Group, s.RootFolder, s.Owner, LegacyContent.CaseData("In folder"), Ct);
        await _content.AddObjectAsync(Next(), "image", s.Group, s.CaseInRootFolder, s.Owner, LegacyContent.ImageData("f.jpg", "image/jpeg"), Ct);
        await _content.AddObjectAsync(s.OrphanCase, "case", s.Group, Next(), s.Owner, LegacyContent.CaseData("Orphan"), Ct);
        await _content.AddObjectAsync(s.OwnerlessCase, "case", s.Group, null, s.MissingUser, LegacyContent.CaseData("Ownerless"), Ct);

        _fixture.Images.Add(s.RootImage, RootImageBytes);
        _fixture.Images.Unreadable(s.SubfolderImage);
        return s;
    }

    // A group with one member and one case (no images).
    private async Task<(int Group, int Case, int Owner)> SmallGroupAsync(int? id = null, int[]? communities = null)
    {
        var owner = LegacyAccounts.Row("smallowner");
        await LegacyMySql.InsertAsync(_content.ConnectionString, Ct, owner);
        await _factory.ImportLegacyAsync(_content.ConnectionString, Ct);
        var group = id ?? LegacyMySql.NextId();
        if (communities is null)
        {
            var community = LegacyMySql.NextId();
            await _content.AddCommunityAsync(community, $"Small community {community}", Ct);
            communities = [community];
        }

        await _content.AddGroupAsync(group, $"Small {group}", Ct, communities);
        await _content.AddMemberAsync(group, owner.Id, 0, Ct);
        var @case = LegacyMySql.NextId();
        await _content.AddObjectAsync(@case, "case", group, null, owner.Id, LegacyContent.CaseData($"Small case {@case}"), Ct);
        return (group, @case, owner.Id);
    }

    private async Task<HttpClient> DeveloperAdminAsync() =>
        (await _factory.SignedInClientAsync("importer", Ct, Roles.Developer, Roles.Admin)).Client;

    private async Task<LegacyImportRunDetailsDto> ImportAsync(HttpClient client, int legacyGroupId)
    {
        var run = await StartAsync(client, legacyGroupId);
        var details = await WaitForRunAsync(client, run);
        details.Run.State.Should().Be(LegacyImportRunState.Succeeded, details.Run.LastError);
        return details;
    }

    private static async Task<Guid> StartAsync(HttpClient client, int legacyGroupId)
    {
        var response = await client.PostAsync($"/api/dev/legacy-import/groups/{legacyGroupId}/import", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<LegacyImportRunDto>(JsonOptions, Ct))!.Id;
    }

    private static async Task<LegacyImportRunDetailsDto> WaitForRunAsync(HttpClient client, Guid runId)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var details = (await client.GetFromJsonAsync<LegacyImportRunDetailsDto>($"/api/dev/legacy-import/runs/{runId}", JsonOptions, Ct))!;
            if (details.Run.State is LegacyImportRunState.Succeeded or LegacyImportRunState.Failed || TimeProvider.System.GetUtcNow() > deadline)
            {
                return details;
            }

            await Task.Delay(100, Ct);
        }
    }

    private async Task<LegacyGroupImportJob?> WaitForJobAsync(Guid runId, Func<LegacyGroupImportJob, bool> condition)
    {
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var job = await _factory.WithDbContextAsync(db => db.LegacyGroupImportJobs.AsNoTracking().SingleOrDefaultAsync(j => j.RunId == runId, Ct));
            if ((job is not null && condition(job)) || TimeProvider.System.GetUtcNow() > deadline)
            {
                return job;
            }

            await Task.Delay(100, Ct);
        }
    }

    private Task<(int Notifications, int NewCaseMails)> NotificationAndMailCountsAsync() =>
        _factory.WithDbContextAsync(async db => (
            await db.Notifications.CountAsync(Ct),
            await db.MailMessages.CountAsync(m => m.TemplateName == "NewCase", Ct)));

    private Task<(int Cases, int Documents, int Images, int Comments, int Members, int Moderators, int Groups, int Communities)> RowCountsAsync() =>
        _factory.WithDbContextAsync(async db => (
            await db.Cases.CountAsync(Ct),
            await db.CaseDocuments.CountAsync(Ct),
            await db.CaseImages.CountAsync(Ct),
            await db.Comments.CountAsync(Ct),
            await db.GroupMembers.CountAsync(Ct),
            await db.GroupMembers.CountAsync(m => m.Role == GroupRole.Moderator, Ct),
            await db.Groups.CountAsync(Ct),
            await db.Communities.CountAsync(Ct)));

    private Task<Guid> GroupIdAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.Groups.Where(g => g.LegacyId == legacyId).Select(g => g.Id).SingleAsync(Ct));

    private Task<Community> CommunityAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.LegacyId == legacyId, Ct));

    // A community that only has the default's name makes the import refuse (fix 10); a test that needs the default
    // created renames any such community another test left.
    private Task RenameCommunitiesNamedLikeTheDefaultAsync()
    {
        var normalized = Community.Normalize(LegacyGroupImportFixture.DefaultCommunityName);
        return _factory.SaveAsync(
            db =>
            {
                foreach (var row in db.Communities.Where(c => c.NormalizedName == normalized).ToList())
                {
                    Rename(row, TestCommunities.NewName("Renamed"));
                }
            },
            Ct);
    }

    private void Rename(Community community, string name) =>
        community.Edit(
            Community.Validate(new CommunityValues(name, community.Description, community.Slug, community.PortalText, community.AcceptsRegistrations)).Value,
            _factory.Time.GetUtcNow());

    private Task<Case> CaseAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == legacyId, Ct));

    private Task<CaseImage> ImageOfAsync(int legacyId) =>
        _factory.WithDbContextAsync(db => db.CaseDocuments.Where(d => d.LegacyId == legacyId)
            .Join(db.CaseImages, d => d.Id, i => i.Id, (d, i) => i)
            .AsNoTracking()
            .SingleAsync(Ct));
}

public sealed class SqliteLegacyGroupImportTests(SqliteLegacyGroupImportFixture fixture)
    : LegacyGroupImportTests(fixture), IClassFixture<SqliteLegacyGroupImportFixture>;

public sealed class PostgresLegacyGroupImportTests(PostgresLegacyGroupImportFixture fixture)
    : LegacyGroupImportTests(fixture), IClassFixture<PostgresLegacyGroupImportFixture>;
