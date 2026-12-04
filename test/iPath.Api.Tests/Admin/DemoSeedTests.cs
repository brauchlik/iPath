using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Infrastructure.Development;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// DEMO2 on both providers, a host per test: the admin password of every run, the slide cases of Demo:SlidesFolder and the fresh comments.
// The DEMO1 rules (guards, markers, access) stay in SeedServiceTests and SeedCommandTests.
public abstract class DemoSeedTests(Func<ApiFactory> create) : IAsyncLifetime
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = create();

    private readonly string _slides = Directory.CreateTempSubdirectory("ipath-demo-slides-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DemoSeedRequest Request { get; } = new(true, false, null);

    private DemoSeedRequest WithSlides => Request with { SlidesFolder = _slides };

    public async ValueTask InitializeAsync() => await _factory.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        Directory.Delete(_slides, recursive: true);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_TwoSeededDatabases_AdminPasswordsDiffer()
    {
        var first = await SeedAsync();
        await using var other = create();
        await other.InitializeAsync();
        var second = await SeedAsync(factory: other);

        first.AdminPassword.Should().NotBeNull();
        second.AdminPassword.Should().NotBeNull();
        first.AdminPassword!.Value.Should().NotBe(second.AdminPassword!.Value);
        first.AdminPassword.Value.Should().HaveLength(20);
    }

    // WSI1: the demo holds slides, so the seed switches Slide Scan upload on for the community it creates.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SwitchesSlideScanUploadOnForTheDemoCommunity()
    {
        await SeedAsync();

        (await _factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Name == DemoContent.CommunityName, Ct))).SlideScanUpload.Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SuppliedPassword_OpensViewerAndAuthorButNotAdmin()
    {
        var report = await SeedAsync(Request with { Password = TestAccounts.Password });

        report.Credentials.Should().BeEmpty();
        foreach (var userName in new[] { DemoContent.ViewerUserName, DemoContent.AuthorUserName })
        {
            await _factory.SignInAsync(Account(userName, TestAccounts.Password), Ct);
        }

        var refused = await _factory.CreateBrowser().LoginAsync(DemoContent.EmailOf(DemoContent.AdminUserName), TestAccounts.Password, Ct);
        refused.StatusCode.Should().NotBe(HttpStatusCode.NoContent);
        await _factory.SignInAsync(Account(DemoContent.AdminUserName, report.AdminPassword!.Value), Ct);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_AdminPassword_IsInNoLogEventNoReportTextAndNoAuditRow(bool supplied)
    {
        var report = await SeedAsync(supplied ? Request with { Password = TestAccounts.Password } : Request);
        var password = report.AdminPassword!.Value;
        await _factory.SignInAsync(Account(DemoContent.AdminUserName, password), Ct);

        _factory.Logs.Events.Select(LogCapture.FullText).Should().NotContain(t => t.Contains(password, StringComparison.Ordinal));
        report.ToString().Should().NotContain(password);
        report.Created.Concat(report.Skipped).Should().NotContain(t => t.Contains(password, StringComparison.Ordinal));
        report.Credentials.Select(c => c.UserName).Should().NotContain(DemoContent.AdminUserName);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().ToListAsync(Ct));
        audit.Select(a => System.Text.Json.JsonSerializer.Serialize(a)).Should().NotContain(t => t.Contains(password, StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SecondRun_HasNoAdminPasswordToHandOut()
    {
        await SeedAsync();

        var second = await SeedAsync();

        second.AdminPassword.Should().BeNull();
        second.Created.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SlidesFolder_SeedsOneStoredSlideCasePerZipByTheAuthorInTheOpenGroup()
    {
        WriteSlide("slide-b");
        WriteSlide("slide-a");
        File.WriteAllText(Path.Combine(_slides, "notes.txt"), "not a slide");
        File.WriteAllBytes(Path.Combine(_slides, "broken.dzi.zip"), [1, 2, 3, 4, 5, 6, 7, 8]);

        var report = await SeedAsync(WithSlides with { Password = TestAccounts.Password });

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Skipped.Should().ContainSingle().Which.Should().StartWith("broken.dzi.zip");
        var slideCases = await SlideCasesAsync();
        slideCases.Should().HaveCount(2);
        var author = DemoIds.Of($"user/{DemoContent.AuthorUserName}");
        slideCases.Should().OnlyContain(c => c.OwnerId == author && c.GroupId == DemoIds.Of("group/open") && c.State == CaseState.Published);
        var files = await _factory.WithDbContextAsync(async db =>
            await (from d in db.CaseDocuments join i in db.CaseImages on d.Id equals i.Id where d.Kind == CaseDocumentKind.Wsi select new { d.Id, d.CaseId, i.ContentType, i.OriginalFileName }).ToListAsync(Ct));
        files.Should().HaveCount(2).And.OnlyContain(f => f.ContentType == "application/zip");
        files.Select(f => f.OriginalFileName).Should().BeEquivalentTo("slide-a.dzi.zip", "slide-b.dzi.zip");
        BlobFiles().Should().HaveCount(await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(Ct)), "no blob for the refused zip");
        var counts = await _factory.WithDbContextAsync(async db => (await db.Notifications.CountAsync(Ct), await db.MailMessages.CountAsync(Ct)));
        counts.Should().Be((0, 0));

        var viewer = await _factory.SignInAsync(Account(DemoContent.ViewerUserName, TestAccounts.Password), Ct);
        var descriptor = await viewer.GetAsync($"/api/files/{files[0].Id}/dzi", Ct);
        descriptor.StatusCode.Should().Be(HttpStatusCode.OK);
        (await descriptor.Content.ReadAsStringAsync(Ct)).Should().Contain("<Image");
        (await viewer.GetAsync($"/api/files/{files[0].Id}/dzi_files/10/0_0.jpeg", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The only place the seed ingests files from disk: a bad zip is skipped with one line, stores nothing, and the good slide is still seeded.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("not a zip")]
    [InlineData("entry outside the folder")]
    [InlineData("unpacks beyond the limit")]
    public async Task Run_InvalidSlideZip_IsSkippedWithOneLineStoresNothingAndTheOthersAreSeeded(string kind)
    {
        WriteSlide("slide-good");
        var bad = kind switch
        {
            "not a zip" => [1, 2, 3, 4, 5, 6, 7, 8],
            "entry outside the folder" => WsiContent.DziZip(new WsiContent.DziOptions(Name: "slide-bad", EvilEntry: "../evil.dzi")),
            _ => WsiContent.DziZip(new WsiContent.DziOptions(Name: "slide-bad", BombEntries: 6)),
        };
        File.WriteAllBytes(Path.Combine(_slides, "slide-bad.dzi.zip"), bad);

        var report = await SeedAsync(WithSlides);

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Skipped.Should().ContainSingle().Which.Should().StartWith("slide-bad.dzi.zip");
        (await SlideCasesAsync()).Should().ContainSingle().Which.Title.Should().Contain("slide-good");
        (await _factory.WithDbContextAsync(db => db.CaseImages.AnyAsync(i => i.OriginalFileName == "slide-bad.dzi.zip", Ct))).Should().BeFalse();
        BlobFiles().Should().HaveCount(await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(Ct)));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SlidesFolderTwice_SecondRunChangesNothing()
    {
        WriteSlide("slide-a");
        await SeedAsync(WithSlides);
        var before = await StampsAsync();
        var blobs = BlobFiles().Count();

        var second = await SeedAsync(WithSlides);

        second.Succeeded.Should().BeTrue(second.Failure);
        second.Created.Should().BeEmpty();
        (await StampsAsync()).Should().BeEquivalentTo(before);
        BlobFiles().Should().HaveCount(blobs);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SlideAddedAfterTheFirstRun_AddsOnlyThatSlideCase()
    {
        WriteSlide("slide-a");
        await SeedAsync(WithSlides);
        var before = await StampsAsync();
        WriteSlide("slide-b");

        var second = await SeedAsync(WithSlides);

        second.Succeeded.Should().BeTrue(second.Failure);
        second.Created.Should().ContainSingle().Which.Should().Contain("1 slide cases");
        second.AdminPassword.Should().BeNull();
        (await SlideCasesAsync()).Should().HaveCount(2);
        var after = await StampsAsync();
        foreach (var (key, stamp) in before.Where(s => s.Key != "images" && s.Key != "audit"))
        {
            after[key].Should().Be(stamp, key);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("unset")]
    [InlineData("other files only")]
    public async Task Run_NoSlidesToRead_SkipsSilentlyAndSeedsTheRest(string folder)
    {
        var request = folder switch
        {
            "missing" => Request with { SlidesFolder = Path.Combine(_slides, "nope") },
            "unset" => Request,
            _ => WithSlides,
        };
        if (folder == "other files only")
        {
            File.WriteAllText(Path.Combine(_slides, "readme.txt"), "x");
        }

        var report = await SeedAsync(request);

        report.Succeeded.Should().BeTrue(report.Failure);
        report.Skipped.Should().BeEmpty();
        (await SlideCasesAsync()).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(Ct))).Should().Be(DemoContent.Cases.Length);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_FreshComments_ViewerSeesTheCaseNewWithTwoNewComments(bool withSlide)
    {
        if (withSlide)
        {
            WriteSlide("slide-a");
        }

        var now = OperationClock.TruncateToMicroseconds(_factory.Time.GetUtcNow());
        var report = await SeedAsync((withSlide ? WithSlides : Request) with { Password = TestAccounts.Password });

        report.Succeeded.Should().BeTrue(report.Failure);
        var caseId = withSlide ? (await SlideCasesAsync()).Single().Id : DemoIds.Of($"case/{DemoContent.FreshCommentsCaseNumber}");
        var admin = DemoIds.Of($"user/{DemoContent.AdminUserName}");
        var comments = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().Where(c => c.CaseId == caseId && c.PostedOn > now.AddDays(-1)).OrderBy(c => c.PostedOn).ToListAsync(Ct));
        comments.Select(c => c.PostedOn).Should().Equal(now.AddHours(-3), now.AddHours(-1));
        comments.Should().OnlyContain(c => c.AuthorId == admin);
        var viewer = await _factory.SignInAsync(Account(DemoContent.ViewerUserName, TestAccounts.Password), Ct);
        var row = await RowAsync(viewer, caseId);
        row.IsNew.Should().BeTrue();
        row.NewComments.Should().Be(2);
        row.State.Should().Be(CaseState.Published);
    }

    // Found for the brief: the seeded originals carry the system as their creator, so no demo account's stored-bytes quota counts them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SeededFiles_AreNotCountedForAnyDemoAccountsQuota()
    {
        WriteSlide("slide-a");
        await SeedAsync(WithSlides);

        var total = await _factory.WithDbContextAsync(db => db.CaseImages.SumAsync(i => i.Size, Ct));
        total.Should().BeGreaterThan(0);
        foreach (var userName in new[] { DemoContent.AdminUserName, DemoContent.AuthorUserName, DemoContent.ViewerUserName })
        {
            var id = DemoIds.Of($"user/{userName}").ToString();
            (await _factory.WithDbContextAsync(db => StoredBytes.OfUserAsync(db, id, Ct))).Should().Be(0, userName);
        }

        TestContext.Current.SendDiagnosticMessage($"DEMO2: seeded originals {total} bytes in all (generated images and one test slide), counted for nobody");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_FinalSaveFailed_NoSlideBlobLeft()
    {
        WriteSlide("slide-a");
        _factory.Faults.Arm(DemoContent.CommunityName, Fault.CollidingInsert);

        var failed = await SeedAsync(WithSlides);

        failed.Succeeded.Should().BeFalse();
        BlobFiles().Should().BeEmpty();
        (await SlideCasesAsync()).Should().BeEmpty();
    }

    private static TestAccount Account(string userName, string password) => new(Guid.Empty, DemoContent.EmailOf(userName), userName, password);

    private void WriteSlide(string name) =>
        File.WriteAllBytes(Path.Combine(_slides, $"{name}.dzi.zip"), WsiContent.DziZip(new WsiContent.DziOptions(Name: name)));

    private Task<List<Case>> SlideCasesAsync() =>
        _factory.WithDbContextAsync(async db =>
        {
            var wsiCases = db.CaseDocuments.Where(d => d.Kind == CaseDocumentKind.Wsi).Select(d => d.CaseId);
            return await db.Cases.AsNoTracking().Where(c => wsiCases.Contains(c.Id)).OrderBy(c => c.Title).ToListAsync(Ct);
        });

    private async Task<CaseListItemDto> RowAsync(HttpClient client, Guid caseId)
    {
        foreach (var group in (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!)
        {
            var page = (await client.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group.Id}/cases?pageSize=100", JsonOptions, Ct))!;
            if (page.Items.SingleOrDefault(c => c.Id == caseId) is { } row)
            {
                return row;
            }
        }

        throw new InvalidOperationException("The viewer does not see the case.");
    }

    private Task<Dictionary<string, string>> StampsAsync() =>
        _factory.WithDbContextAsync(async db =>
        {
            var result = new Dictionary<string, string>();
            foreach (var c in await db.Cases.AsNoTracking().ToListAsync(Ct))
            {
                result[$"case/{c.Id}"] = $"{c.Title}|{c.State}|{c.ModifiedOn:O}|{c.Version}";
            }

            foreach (var c in await db.Comments.AsNoTracking().ToListAsync(Ct))
            {
                result[$"comment/{c.Id}"] = $"{c.Text}|{c.PostedOn:O}|{c.ModifiedOn:O}";
            }

            foreach (var u in await db.Users.AsNoTracking().ToListAsync(Ct))
            {
                result[$"user/{u.Id}"] = $"{u.PasswordHash}|{u.SecurityStamp}";
            }

            result["images"] = (await db.CaseImages.CountAsync(Ct)).ToString();
            result["audit"] = (await db.AuditLog.CountAsync(Ct)).ToString();
            return result;
        });

    private IEnumerable<string> BlobFiles() => Directory.Exists(_factory.FilesRoot)
        ? Directory.GetFiles(_factory.FilesRoot, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".tmp", StringComparison.Ordinal))
        : [];

    private async Task<DemoSeedReport> SeedAsync(DemoSeedRequest? request = null, ApiFactory? factory = null)
    {
        var host = factory ?? _factory;
        host.SkipIfUnavailable();
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemoSeed>().RunAsync(request ?? Request, Ct);
    }
}

public sealed class SqliteDemoSeedTests() : DemoSeedTests(() => new SqliteApiFactory());

public sealed class PostgresDemoSeedTests() : DemoSeedTests(() => new PostgresApiFactory());
