using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Files;

// STORE3, case.json: the backup written next to the files of every case of a Google Drive profile (fake Drive behind the real client library). Its content
// (everything about the case, hidden comments flagged, no e-mail address or hash, a stable order), the rewrite after a change and the collapse of a burst of
// changes, a restart (a pass built anew sees the same queue), a failure that is retried and shown in the profile status, the switch per profile, a profile
// that keeps none, and the erasure of a case (Drive folder, case.json, mapping rows, the local copy).
public abstract class CaseJsonTests(ApiFactory factory)
{
    private const string Key = """{"type":"service_account","client_email":"fake@fake-project.iam.gserviceaccount.com","private_key":"-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\n"}""";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeDrive Drive => _factory.Services.GetRequiredService<FakeDrive>();

    private sealed record Scene(string CommunityName, Guid CommunityId, string GroupName, Guid GroupId, HttpClient Client, TestAccount Owner, string Profile, HttpClient Admin);

    private async Task<Scene> SceneAsync(bool caseJson = true, string? switchValue = null)
    {
        var admin = (await _factory.SignedInClientAsync("cjadmin", Ct, Roles.Admin)).Client;
        var id = $"drive-{Guid.NewGuid():N}"[..20];
        var version = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
        object fields = switchValue is not null || !caseJson
            ? new { userToActAs = "storage@example.org", rootFolderId = Drive.NewRoot(), writeCaseJson = switchValue ?? "false" }
            : new { userToActAs = "storage@example.org", rootFolderId = Drive.NewRoot() };
        var saved = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new { version, type = "GoogleDrive", fields, secret = Key }, Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        var community = await _factory.CreateCommunityAsync(Ct, "CaseJson");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, owner) = await _factory.SignedInClientAsync($"cj{Guid.NewGuid():N}"[..12], Ct, Roles.Admin);
        var assigned = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { community.Id } }, Ct);
        assigned.StatusCode.Should().Be(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Ct));
        return new Scene(community.Name, community.Id, group.Name, group.Id, client, owner, id, admin);
    }

    private Task<Case> CaseAsync(Scene scene, string title, CaseState state = CaseState.Published) =>
        _factory.CreateCaseAsync(scene.GroupId, scene.Owner.Id, state, Ct, title: title, description: "Findings of the case", subtitle: "Subtitle", enteredOn: new DateTimeOffset(2026, 3, 9, 14, 0, 0, TimeSpan.Zero));

    private static string FolderOf(Scene scene, string title) => $"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - {title}";

    private Task SyncAsync() => _factory.Services.GetRequiredService<DriveFolderSync>().RunOnceAsync(Ct);

    // Past the pause that collapses a burst of changes, then one pass.
    private async Task SettleAsync()
    {
        // STORE4: the files are in Drive first (the case.json lists their Drive names), then the clock passes the pause.
        await _factory.Services.GetRequiredService<WriteBehindUploads>().RunOnceAsync(Ct);
        _factory.Time.Advance(DriveFolderSync.CaseJsonDelay + TimeSpan.FromSeconds(5));
        await SyncAsync();
    }

    private JsonNode Json(string path) => JsonNode.Parse(Encoding.UTF8.GetString(Drive.Read(path) ?? throw new InvalidOperationException($"No file at {path}")))!;

    private static readonly string[] TopLevelOrder = ["schemaVersion", "caseId", "community", "group", "owner", "case", "files", "comments", "forms", "tasks", "history"];

    // STORE4: the backup never says a file is in Drive before its upload is done; the job that uploads it queues the rewrite (the queue and the writer are STORE3's).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pending_AFileWaitingInTheSpoolHasNoDriveName_UntilTheUploadIsDone_AndTheUploadQueuesTheRewrite()
    {
        var scene = await SceneAsync();
        var title = $"Pending {Guid.NewGuid():N}"[..24];
        var @case = await CaseAsync(scene, title);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "scan.png" } };
        (await scene.Client.PostAsync($"/api/cases/{@case.Id}/images", form, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        var builder = _factory.Services.GetRequiredService<CaseJsonBuilder>();
        async Task<CaseJsonFile> FileAsync() =>
            (await _factory.WithDbContextAsync(db => builder.BuildAsync(db, @case.Id, scene.Profile, Ct)))!.Files.Single();
        var queued = () => _factory.WithDbContextAsync(db => db.Set<CaseJsonChange>().CountAsync(c => c.CaseId == @case.Id, Ct));

        var early = await FileAsync();
        var before = await queued();

        early.FileName.Should().Be("scan.png");
        early.DriveName.Should().BeNull("the upload to Drive is not done, so the backup does not claim the file is there");
        Drive.Exists($"{FolderOf(scene, title)}/scan.png").Should().BeFalse();

        await _factory.Services.GetRequiredService<WriteBehindUploads>().RunOnceAsync(Ct);

        (await FileAsync()).DriveName.Should().Be("scan.png");
        (await queued()).Should().Be(before + 1, "the finished upload queued a rewrite of the case.json");

        // Leaves nothing queued: the next test's pass would write this case's case.json and disturb its counts.
        await SettleAsync();
        Json($"{FolderOf(scene, title)}/case.json")["files"]!.AsArray().Single()!["driveName"]!.GetValue<string>().Should().Be("scan.png", "the rewrite lists the file by its Drive name");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Content_EverythingAboutTheCase_HiddenCommentsFlagged_NoEmailNoHash_StableOrder()
    {
        var scene = await SceneAsync();
        var title = $"Skin biopsy {Guid.NewGuid():N}"[..24];
        var @case = await CaseAsync(scene, title);
        var other = await _factory.CreateAccountAsync($"other{Guid.NewGuid():N}"[..12], Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var posted = _factory.Time.GetUtcNow();
        await _factory.AddCommentAsync(@case.Id, scene.Owner.Id, "Opinion of the sender", posted, Ct);
        await _factory.AddCommentAsync(@case.Id, other.Id, "Locked opinion of another", posted, Ct);
        await _factory.AddCommentAsync(@case.Id, other.Id, "Not yet locked opinion of another", posted, Ct, grace: TimeSpan.FromDays(1));
        using var form = new MultipartFormDataContent { { new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "scan.png" } };
        (await scene.Client.PostAsync($"/api/cases/{@case.Id}/images", form, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        await SettleAsync();

        var folder = FolderOf(scene, title);
        var json = Json($"{folder}/case.json");
        json.AsObject().Select(p => p.Key).Should().Equal(TopLevelOrder, "one stable key order");
        json["schemaVersion"]!.GetValue<int>().Should().Be(1);
        json["caseId"]!.GetValue<string>().Should().Be(@case.Id.ToString());
        (json["community"]!["name"]!.GetValue<string>(), json["group"]!["name"]!.GetValue<string>()).Should().Be((scene.CommunityName, scene.GroupName));
        json["owner"]!["userName"]!.GetValue<string>().Should().Be(scene.Owner.UserName);
        var caseNode = json["case"]!;
        (caseNode["title"]!.GetValue<string>(), caseNode["state"]!.GetValue<string>(), caseNode["description"]!.GetValue<string>(), caseNode["subtitle"]!.GetValue<string>(), caseNode["bodySite"]!["code"]!.GetValue<string>())
            .Should().Be((title, "Published", "Findings of the case", "Subtitle", "C44.6"));
        caseNode["enteredOn"]!.GetValue<string>().Should().Be("2026-03-09T14:00:00.000Z", "ISO-8601 UTC");

        var comments = json["comments"]!.AsArray().Select(c => c!).ToList();
        // CGRACE1: a draft (here the one still in its day-long grace time) is in nobody's reading of the case, the backup's included: it is written when it is published.
        comments.Select(c => c["text"]!.GetValue<string>()).Should().BeEquivalentTo("Opinion of the sender", "Locked opinion of another");
        comments.Single(c => c["text"]!.GetValue<string>().StartsWith("Locked opinion", StringComparison.Ordinal))["hiddenReason"]!.GetValue<string>().Should().Be("BlindOpinionUntilReaderLocks");
        var file = json["files"]!.AsArray().Single()!;
        file["fileName"]!.GetValue<string>().Should().Be("scan.png");
        file["driveName"]!.GetValue<string>().Should().Be("scan.png");
        file["sha256"]!.GetValue<string>().Should().HaveLength(64);
        file["storageProfile"]!.GetValue<string>().Should().Be(scene.Profile);
        json["history"]!.AsArray().Select(h => h!["action"]!.GetValue<string>()).Should().Contain(["Created", "ImageAdded"]);

        var text = Encoding.UTF8.GetString(Drive.Read($"{folder}/case.json")!);
        text.Should().NotContain(scene.Owner.Email).And.NotContain(other.Email).And.NotContain("@", "no e-mail address anywhere");
        text.ToLowerInvariant().Should().NotContain("passwordhash").And.NotContain("securitystamp").And.NotContain("twofactor");
        text.Should().StartWith("{\n  \"schemaVersion\"", "indented, plain UTF-8, \\n");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rewrite_ChangesWithinAMinuteCollapseIntoOneWrite_AndAnUnchangedCaseIsNotWrittenAgain()
    {
        var scene = await SceneAsync();
        var title = $"Burst {Guid.NewGuid():N}"[..20];
        var @case = await CaseAsync(scene, title);
        var before = Drive.Calls("upload");
        await SettleAsync();
        var folder = FolderOf(scene, title);
        Json($"{folder}/case.json")["comments"]!.AsArray().Should().BeEmpty();
        var uploads = Drive.Calls("upload");
        var perWrite = uploads - before;
        perWrite.Should().BeGreaterThan(0);

        await _factory.AddCommentAsync(@case.Id, scene.Owner.Id, "First", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(@case.Id, scene.Owner.Id, "Second", _factory.Time.GetUtcNow(), Ct);
        await _factory.AddCommentAsync(@case.Id, scene.Owner.Id, "Third", _factory.Time.GetUtcNow(), Ct);
        await SyncAsync();
        Drive.Calls("upload").Should().Be(uploads, "inside the pause nothing is written yet");
        (await _factory.WithDbContextAsync(db => db.Set<CaseJsonChange>().CountAsync(c => c.CaseId == @case.Id, Ct))).Should().Be(3);

        await SettleAsync();

        Drive.Calls("upload").Should().Be(uploads + perWrite, "three changes, one write");
        Json($"{folder}/case.json")["comments"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()).Should().Equal("First", "Second", "Third");
        (await _factory.WithDbContextAsync(db => db.Set<CaseJsonChange>().CountAsync(c => c.CaseId == @case.Id, Ct))).Should().Be(0);

        await SettleAsync();
        Drive.Calls("upload").Should().Be(uploads + perWrite, "nothing changed: nothing is written");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Restart_APassBuiltAnew_SeesTheQueueOfTheDatabase_AndAFailureIsRetriedAndShown()
    {
        var scene = await SceneAsync();
        var title = $"Restart {Guid.NewGuid():N}"[..20];
        var @case = await CaseAsync(scene, title);
        await SettleAsync();
        var folder = FolderOf(scene, title);
        await _factory.AddCommentAsync(@case.Id, scene.Owner.Id, "After the restart", _factory.Time.GetUtcNow(), Ct);
        Drive.Fail("upload", HttpStatusCode.ServiceUnavailable, "backendError");
        _factory.Time.Advance(DriveFolderSync.CaseJsonDelay + TimeSpan.FromSeconds(5));

        // A new worker object (a restarted process) over the same database: the queued change is still there.
        var restarted = ActivatorUtilities.CreateInstance<DriveFolderSync>(_factory.Services);
        await restarted.RunOnceAsync(Ct);

        var sync = JsonNode.Parse(await scene.Admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == scene.Profile)!["sync"]!;
        (sync["failed"]!.GetValue<int>() >= 1).Should().BeTrue();
        sync["pending"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(1);
        sync["lastError"]!.GetValue<string>().Should().NotBeNullOrEmpty();
        Json($"{folder}/case.json")["comments"]!.AsArray().Should().BeEmpty("the failed write left the old file");

        Drive.ClearFaults();
        _factory.Time.Advance(TimeSpan.FromHours(2));
        await restarted.RunOnceAsync(Ct);

        Json($"{folder}/case.json")["comments"]!.AsArray().Single()!["text"]!.GetValue<string>().Should().Be("After the restart");
        var after = JsonNode.Parse(await scene.Admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == scene.Profile)!["sync"]!;
        (after["pending"]!.GetValue<int>(), after["failed"]!.GetValue<int>()).Should().Be((0, 0));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Switch_OffForAProfile_NothingIsWritten_AndNoQueueIsKeptForACaseOnAFolderStore()
    {
        var off = await SceneAsync(caseJson: false);
        var title = $"Off {Guid.NewGuid():N}"[..20];
        await CaseAsync(off, title);
        var community = await _factory.CreateCommunityAsync(Ct, "PlainFolder");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var local = await _factory.CreateCaseAsync(group.Id, off.Owner.Id, CaseState.Published, Ct);

        await SettleAsync();

        Drive.Paths().Where(p => p.StartsWith(DriveNames.Safe(off.CommunityName, "x"), StringComparison.Ordinal)).Should().NotContain(p => p.EndsWith("case.json", StringComparison.Ordinal), "the switch is off");
        (await _factory.WithDbContextAsync(db => db.Set<CaseJsonChange>().CountAsync(c => c.CaseId == local.Id, Ct))).Should().Be(0, "a case on a store without a readable layout keeps no queue (the database is its backup context)");
        var profiles = JsonNode.Parse(await off.Admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray();
        profiles.Single(p => p!["id"]!.GetValue<string>() == off.Profile)!["fields"]!["writeCaseJson"]!.GetValue<string>().Should().Be("false");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Backlog_ACaseThatWasNeverWritten_IsFoundFromTheDatabase_AlsoAfterTheSwitchIsTurnedOn()
    {
        var scene = await SceneAsync(caseJson: false);
        var title = $"Late {Guid.NewGuid():N}"[..20];
        await CaseAsync(scene, title);
        await SettleAsync();
        Drive.Exists($"{FolderOf(scene, title)}/case.json").Should().BeFalse();

        var version = JsonNode.Parse(await scene.Admin.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
        var root = (await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).GetStorageProfiles().Single(p => p.Id == scene.Profile).Fields["rootFolderId"];
        var on = await scene.Admin.PutAsJsonAsync($"/api/admin/storage/profiles/{scene.Profile}", new { version, type = "GoogleDrive", fields = new { userToActAs = "storage@example.org", rootFolderId = root, writeCaseJson = "true" }, secret = (string?)null }, Ct);
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        await SyncAsync();

        Json($"{FolderOf(scene, title)}/case.json")["case"]!["title"]!.GetValue<string>().Should().Be(title);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Erasure_ADiscardedCase_TakesItsFolderCaseJsonMappingRowsAndTheLocalCopy()
    {
        var scene = await SceneAsync();
        var title = $"Erase {Guid.NewGuid():N}"[..20];
        var @case = await CaseAsync(scene, title, CaseState.Draft);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "scan.png" } };
        (await scene.Client.PostAsync($"/api/cases/{@case.Id}/images", form, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await SettleAsync();
        var folder = FolderOf(scene, title);
        Drive.Exists($"{folder}/case.json").Should().BeTrue();
        var cached = Directory.Exists(Path.Combine(_factory.FilesRoot, "cache")) ? Directory.EnumerateFiles(Path.Combine(_factory.FilesRoot, "cache"), "*", SearchOption.AllDirectories).Where(f => f.Contains(@case.Id.ToString("N"), StringComparison.Ordinal)).ToList() : [];
        cached.Should().NotBeEmpty("the case.json and the image have a copy in the local cache");

        var discarded = await scene.Client.DeleteAsync($"/api/cases/{@case.Id}", Ct);
        discarded.StatusCode.Should().BeOneOf(HttpStatusCode.NoContent, HttpStatusCode.OK);
        await SyncAsync();

        Drive.Paths().Should().NotContain(p => p.StartsWith(folder, StringComparison.Ordinal), "the folder with its files is gone for good");
        (await _factory.WithDbContextAsync(async db => (
            await db.Set<ExternalFolder>().CountAsync(f => f.Kind == ExternalFolder.CaseKind && f.EntityId == @case.Id, Ct),
            await db.Set<ExternalBlob>().CountAsync(b => b.BlobKey.StartsWith($"cases/{@case.Id:N}/"), Ct),
            await db.Set<ExternalCaseJson>().CountAsync(x => x.CaseId == @case.Id, Ct),
            await db.Set<CaseJsonChange>().CountAsync(x => x.CaseId == @case.Id, Ct)))).Should().Be((0, 0, 0, 0), "no row keeps the title");
        Directory.EnumerateFiles(Path.Combine(_factory.FilesRoot, "cache"), "*", SearchOption.AllDirectories).Where(f => f.Contains(@case.Id.ToString("N"), StringComparison.Ordinal)).Should().BeEmpty("the local copies are gone too");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Names_VeryLongTitlesAndNames_AreCutBeforeTheInsert_NeverAFailedInsert_AndNoRenameLoop()
    {
        var scene = await SceneAsync();
        var title = string.Concat(Enumerable.Repeat("\U0001F52C", 100));
        title.Length.Should().Be(Case.TitleMaxLength);
        var @case = await CaseAsync(scene, title);
        await SettleAsync();
        await SyncAsync();
        var pending = JsonNode.Parse(await scene.Admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == scene.Profile)!["sync"]!["pending"]!.GetValue<int>();
        pending.Should().Be(0, "a 200-character title is not renamed again and again");

        // Straight through the store with names far over the limits of the domain (a bad import row, a later rule): the mapping rows must still be written.
        var blobs = _factory.Services.GetRequiredService<iPath.Application.Files.IBlobStorage>();
        var huge = new string('x', 1000) + "\U0001F52C";
        var placement = new iPath.Application.Files.BlobPlacement(scene.CommunityId, huge, scene.GroupId, huge, @case.Id, huge, new DateTimeOffset(2026, 3, 9, 14, 0, 0, TimeSpan.Zero), huge + ".png");
        var id = Guid.CreateVersion7();
        await blobs.WriteAsync(scene.Profile, CaseImage.BlobKeyFor(@case.Id, id), placement, new MemoryStream([1, 2, 3]), Ct);

        var rows = await _factory.WithDbContextAsync(db => db.Set<ExternalFolder>().AsNoTracking().Where(f => f.ProfileId == scene.Profile).ToListAsync(Ct));
        rows.Should().OnlyContain(f => f.SourceName.Length <= DriveNames.ColumnLength && f.Name.Length <= DriveNames.MaxLength);
        Drive.Paths().Where(p => p.StartsWith(DriveNames.Safe(scene.CommunityName, "x"), StringComparison.Ordinal)).Should().OnlyContain(p => p.Split('/').All(part => part.Length <= DriveNames.MaxLength));
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseJsonTests(SqliteDriveApiFactory factory) : CaseJsonTests(factory), IClassFixture<SqliteDriveApiFactory>;

public sealed class PostgresCaseJsonTests(PostgresDriveApiFactory factory) : CaseJsonTests(factory), IClassFixture<PostgresDriveApiFactory>;
