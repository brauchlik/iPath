using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Application.Accounts;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace iPath.Api.Tests.Files;

// STORE1, the Google Drive adapter against the fake Drive (FakeDrive behind the real Google client library): the layout (root / community / group /
// "yyyy-MM-dd - case title" / original file name), safe names and collision suffixes, the Drive file id kept so a read survives a rename, renames that follow
// by a restart-safe pass, removal of a case's folder, rate limits and quota, a cut upload leaves nothing, a changed file is an error for that file only,
// duplicates in Drive, and the check profile's reasons. The real Google is not reached here; the report has the maintainer's manual list.
public abstract class DriveStorageTests(ApiFactory factory)
{
    private const string Key = """{"type":"service_account","client_email":"fake@fake-project.iam.gserviceaccount.com","private_key":"-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\n"}""";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeDrive Drive => _factory.Services.GetRequiredService<FakeDrive>();

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("driveadmin", Ct, Roles.Admin)).Client;

    // STORE3: the profiles of these tests keep no case.json (they count the files in Drive); CaseJsonTests covers it.
    private async Task<(string Id, string Root)> ProfileAsync(HttpClient admin, string? key = null)
    {
        var root = Drive.NewRoot();
        var id = $"drive-{Guid.NewGuid():N}"[..20];
        var version = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
        var saved = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new { version, type = "GoogleDrive", fields = new { userToActAs = "storage@example.org", rootFolderId = root, writeCaseJson = "false" }, secret = key ?? Key }, Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        return (id, root);
    }

    private sealed record Scene(string CommunityName, Guid CommunityId, string GroupName, Guid GroupId, HttpClient Client, Guid OwnerId, string Profile, string Root);

    private async Task<Scene> SceneAsync(HttpClient admin, string communityPrefix = "Drive")
    {
        var (profile, root) = await ProfileAsync(admin);
        var community = await _factory.CreateCommunityAsync(Ct, communityPrefix);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync($"drv{Guid.NewGuid():N}"[..14], Ct, Roles.Admin);
        var assigned = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{profile}/communities", new { communityIds = new[] { community.Id } }, Ct);
        assigned.StatusCode.Should().Be(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Ct));
        return new Scene(community.Name, community.Id, group.Name, group.Id, client, account.Id, profile, root);
    }

    private async Task<Case> CaseAsync(Scene scene, string? title, CaseState state = CaseState.Draft) =>
        await _factory.CreateCaseAsync(scene.GroupId, scene.OwnerId, state, Ct, title: title, enteredOn: new DateTimeOffset(2026, 3, 9, 14, 0, 0, TimeSpan.Zero));

    private static byte[] Png(int size = 16) => TestContent.ImageBytes(MagickFormat.Png, (uint)size, (uint)size);

    private static async Task<HttpResponseMessage> UploadRawAsync(HttpClient client, Guid caseId, byte[] bytes, string fileName)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", fileName);
        return await client.PostAsync($"/api/cases/{caseId}/images", form, Ct);
    }

    // STORE4: an upload returns when the file is in the local spool; the background upload to Drive runs here, by hand.
    private Task RunUploadsAsync() => _factory.Services.GetRequiredService<WriteBehindUploads>().RunOnceAsync(Ct);

    private async Task<CaseImage> UploadAsync(Scene scene, Guid caseId, string fileName, byte[]? bytes = null)
    {
        var response = await UploadRawAsync(scene.Client, caseId, bytes ?? Png(), fileName);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct) + string.Join(" | ", _factory.Logs.Events.Where(e => e.Exception is not null).TakeLast(2).Select(e => e.Exception!.ToString()[..Math.Min(700, e.Exception.ToString().Length)])));
        await RunUploadsAsync();
        return await _factory.WithDbContextAsync(db => db.CaseImages.Where(i => i.CaseId == caseId).OrderByDescending(i => i.Id).FirstAsync(Ct));
    }

    private IEnumerable<string> PathsOf(Scene scene) => Drive.Paths().Where(p => p.StartsWith(DriveNames.Safe(scene.CommunityName, "x"), StringComparison.Ordinal));

    private Task RunSyncAsync() => _factory.Services.GetRequiredService<DriveFolderSync>().RunOnceAsync(Ct);

    private void ForgetCache()
    {
        var cache = Path.Combine(_factory.FilesRoot, "cache");
        if (Directory.Exists(cache))
        {
            foreach (var file in Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories))
            {
                File.Delete(file);
            }
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Layout_FoldersPerLevel_SafeNames_CollisionsGetAShortIdSuffix_AndTheKeyAndHashAreKept()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Layout");
        var first = await CaseAsync(scene, "Skin: \"punch\" biopsy / left");
        var twin = await CaseAsync(scene, "Skin: \"punch\" biopsy / left");
        var untitled = await CaseAsync(scene, "Untitled soon");
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == untitled.Id).Edit("", null, null, null, _factory.Time.GetUtcNow()), Ct);

        var image = await UploadAsync(scene, first.Id, "scan.png");
        var second = await UploadAsync(scene, first.Id, "scan.png");
        await UploadAsync(scene, twin.Id, "scan.png");
        await UploadAsync(scene, untitled.Id, "../evil/name.png");

        var community = DriveNames.Safe(scene.CommunityName, "x");
        var caseFolder = $"{community}/{scene.GroupName}/2026-03-09 - Skin: \"punch\" biopsy _ left";
        PathsOf(scene).Should().Contain([community, $"{community}/{scene.GroupName}", caseFolder, $"{caseFolder}/scan.png"]);
        var secondName = $"{caseFolder}/scan [{DriveNames.ShortId(second.Id)}].png";
        PathsOf(scene).Should().Contain(secondName, "two files of one name in one case");
        PathsOf(scene).Should().Contain(p => p.StartsWith($"{community}/{scene.GroupName}/2026-03-09 - Skin: \"punch\" biopsy _ left [", StringComparison.Ordinal), "two cases of the same date and title");
        PathsOf(scene).Should().Contain($"{community}/{scene.GroupName}/2026-03-09 - {DriveNames.ShortId(untitled.Id)}/name.png", "no title: date and short id; a path in the file name is cut to its last part by the upload");
        community.Should().NotContain("/");
        Drive.Read($"{caseFolder}/scan.png").Should().Equal(await (await scene.Client.GetAsync($"/api/images/{image.Id}", Ct)).Content.ReadAsByteArrayAsync(Ct));
        image.StorageProfileId.Should().Be(scene.Profile);
        image.BlobKey.Should().Be(CaseImage.BlobKeyFor(first.Id, image.Id), "the key stays the application's key");
        (await _factory.WithDbContextAsync(db => db.Set<ExternalBlob>().SingleAsync(b => b.BlobKey == image.BlobKey, Ct))).Sha256.Should().Be(image.ContentHash);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_AfterFoldersWereRenamed_GoesByTheStoredId_AndRenamesFollowByTheSyncPass()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Before");
        var image = await UploadAsync(scene, @case.Id, "slide.png");
        await _factory.SaveAsync(db =>
        {
            db.Cases.Single(c => c.Id == @case.Id).Edit("After", null, null, null, _factory.Time.GetUtcNow());
            db.Groups.Single(g => g.Id == scene.GroupId).Rename("Renamed group", _factory.Time.GetUtcNow());
            db.Communities.Single(c => c.Id == scene.CommunityId).Edit(new(scene.CommunityName + " renamed", null, "renamed-slug-" + Guid.NewGuid().ToString("N")[..8], null, false), _factory.Time.GetUtcNow());
        }, Ct);

        var status = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == scene.Profile)!["sync"]!;
        status["pending"]!.GetValue<int>().Should().Be(3, "three renames wait");
        ForgetCache();
        var before = await scene.Client.GetAsync($"/api/images/{image.Id}", Ct);
        await RunSyncAsync();
        await RunSyncAsync();

        before.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse("a read goes by the Drive file id, never by names");
        var community = DriveNames.Safe(scene.CommunityName + " renamed", "x");
        Drive.Exists($"{community}/Renamed group/2026-03-09 - After/slide.png").Should().BeTrue(string.Join(" | ", Drive.Paths().Where(p => p.Contains("renamed", StringComparison.OrdinalIgnoreCase) || p.Contains("After", StringComparison.Ordinal))));
        Drive.Paths().Should().NotContain(p => p.StartsWith(DriveNames.Safe(scene.CommunityName, "x") + "/", StringComparison.Ordinal));
        ForgetCache();
        (await scene.Client.GetAsync($"/api/images/{image.Id}", Ct)).Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse("and after the rename too");
        (await StatusOfAsync(admin, scene.Profile))["pending"]!.GetValue<int>().Should().Be(0);
    }

    private static async Task<JsonNode> StatusOfAsync(HttpClient admin, string profile) =>
        JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == profile)!["sync"]!;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Rename_FailingInDrive_IsCountedRetriedWithAPause_AndShowsInTheProfileStatus()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Stable");
        await UploadAsync(scene, @case.Id, "slide.png");
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == @case.Id).Edit("Changed", null, null, null, _factory.Time.GetUtcNow()), Ct);
        Drive.Fail("update", HttpStatusCode.Forbidden, "forbidden", times: 100);

        await RunSyncAsync();
        var failed = await StatusOfAsync(admin, scene.Profile);
        await RunSyncAsync();
        var paused = Drive.Calls("update");
        Drive.ClearFaults();
        _factory.Time.Advance(TimeSpan.FromMinutes(3));
        await RunSyncAsync();

        failed["failed"]!.GetValue<int>().Should().Be(1);
        failed["lastError"]!.GetValue<string>().Should().Be("AccessDenied");
        paused.Should().BeLessThan(5, "the retry waits for its pause");
        Drive.Exists($"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Changed/slide.png").Should().BeTrue();
        (await StatusOfAsync(admin, scene.Profile))["failed"]!.GetValue<int>().Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_AFileIsRemovedForGood_AWholeCaseTakesItsFolderWithIt_AbsentIsNoError()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var keep = await CaseAsync(scene, "Keep");
        var gone = await CaseAsync(scene, "Gone");
        var kept = await UploadAsync(scene, keep.Id, "a.png");
        var removed = await UploadAsync(scene, keep.Id, "b.png");
        await UploadAsync(scene, gone.Id, "c.png");
        var folder = $"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}";

        (await scene.Client.DeleteAsync($"/api/cases/{keep.Id}/images/{removed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await scene.Client.DeleteAsync($"/api/cases/{gone.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await RunSyncAsync();

        Drive.Exists($"{folder}/2026-03-09 - Keep/a.png").Should().BeTrue();
        Drive.Exists($"{folder}/2026-03-09 - Keep/b.png").Should().BeFalse("files.delete, not the trash");
        Drive.Exists($"{folder}/2026-03-09 - Gone").Should().BeFalse("the case's folder goes with its files");
        var store = ((CachingBlobStore)_factory.Services.GetRequiredService<StorageProfileCatalog>().Current.Stores[scene.Profile]).Inner;
        await store.DeleteAsync(removed.BlobKey, Ct);
        await store.DeleteAsync(CaseImage.BlobKeyFor(Guid.NewGuid(), Guid.NewGuid()), Ct);
        kept.StorageProfileId.Should().Be(scene.Profile);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limits_RateLimitIsWaitedOut_ThenTheBackgroundUploadRetries_QuotaAndACutUploadLeaveNothing_AndTheRetryUploadsOnce()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Limits");
        var files = Drive.FileCount();

        // STORE4: every upload answers 201 from the spool; what Drive says is the background job's business (retried, counted, shown), never the user's.
        Drive.Fail("list", HttpStatusCode.Forbidden, "userRateLimitExceeded", times: 2);
        var worked = await UploadRawAsync(scene.Client, @case.Id, Png(), "limited.png");
        await RunUploadsAsync();
        Drive.ClearFaults();

        Drive.Fail("upload", HttpStatusCode.TooManyRequests, "rateLimitExceeded");
        var exhausted = await UploadRawAsync(scene.Client, @case.Id, Png(), "never.png");
        await RunUploadsAsync();
        Drive.ClearFaults();

        Drive.Fail("upload", HttpStatusCode.Forbidden, "storageQuotaExceeded");
        var quota = await UploadRawAsync(scene.Client, @case.Id, Png(), "full.png");
        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        await RunUploadsAsync();
        Drive.ClearFaults();
        (await _factory.WithDbContextAsync(db => db.PendingUploads.AsNoTracking().Select(p => p.LastError).ToListAsync(Ct))).Should().Contain("QuotaExceeded", "a stable code, no message");

        Drive.Fail("upload", HttpStatusCode.InternalServerError, "backendError");
        var cut = await UploadRawAsync(scene.Client, @case.Id, Png(), "cut.png");
        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        await RunUploadsAsync();
        Drive.ClearFaults();

        foreach (var response in new[] { worked, exhausted, quota, cut })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        }

        Drive.FileCount().Should().Be(files + 1, "only the file that worked is in Drive; the failed uploads left none");
        var pending = await _factory.WithDbContextAsync(db => db.PendingUploads.AsNoTracking().OrderBy(p => p.CreatedOn).ToListAsync(Ct));
        pending.Should().HaveCount(3);
        pending.Should().OnlyContain(p => p.LastError != null);
        pending.Should().OnlyContain(p => p.Attempts >= 1 && p.FailedOn == null);
        (await _factory.WithDbContextAsync(db => db.Set<ExternalBlob>().CountAsync(b => b.ProfileId == scene.Profile, Ct))).Should().Be(1);

        _factory.Time.Advance(TimeSpan.FromHours(1));
        await RunUploadsAsync();
        await RunUploadsAsync();

        Drive.FileCount().Should().Be(files + 4, "the retry uploaded each file once, the second pass nothing again");
        (await _factory.WithDbContextAsync(db => db.PendingUploads.CountAsync(Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Read_AFileChangedInDrive_IsAnErrorForThatFileOnly_LoggedOnce_AndAMissingFileIsAPlaceholder()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Tamper");
        var good = await UploadAsync(scene, @case.Id, "good.png");
        var changed = await UploadAsync(scene, @case.Id, "changed.png");
        var missing = await UploadAsync(scene, @case.Id, "missing.png");
        var folder = $"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Tamper";
        Drive.Tamper($"{folder}/changed.png", Png(32));
        Drive.Fail("media", HttpStatusCode.NotFound, "notFound", times: 0);
        ForgetCache();
        var logStart = _factory.Logs.Events.Count;

        var ok = await scene.Client.GetAsync($"/api/images/{good.Id}", Ct);
        var first = await scene.Client.GetAsync($"/api/images/{changed.Id}", Ct);
        var second = await scene.Client.GetAsync($"/api/images/{changed.Id}", Ct);
        await _factory.WithDbContextAsync(db => db.Set<ExternalBlob>().Where(b => b.BlobKey == missing.BlobKey).ExecuteDeleteAsync(Ct));
        var gone = await scene.Client.GetAsync($"/api/images/{missing.Id}", Ct);

        ok.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        first.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        second.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        gone.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        _factory.Logs.Events.Skip(logStart).Count(e => e.RenderMessage().Contains("HashMismatch", StringComparison.Ordinal)).Should().Be(1, "once a minute per profile and reason");
        _factory.Logs.Events.Skip(logStart).Select(e => e.RenderMessage()).Should().NotContain(m => m.Contains(changed.BlobKey, StringComparison.Ordinal) || m.Contains("changed.png", StringComparison.Ordinal));
        Drive.ClearFaults();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Store_RefusesAKeyOutsideTheShape_APlacementOfAnotherCase_AndAWriteWithoutPlacement()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Shape");
        var store = (GoogleDriveBlobStore)((CachingBlobStore)_factory.Services.GetRequiredService<StorageProfileCatalog>().Current.Stores[scene.Profile]).Inner;
        var placement = new BlobPlacement(scene.CommunityId, scene.CommunityName, scene.GroupId, scene.GroupName, @case.Id, "Shape", @case.EnteredOn, "x.bin");

        await FluentActions.Awaiting(() => store.OpenReadAsync("../etc/passwd", Ct)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => store.DeleteAsync("cases/UPPER/x", Ct)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => store.WriteAsync("../x", placement, new MemoryStream([1]), Ct)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => store.WriteAsync(CaseImage.BlobKeyFor(Guid.NewGuid(), Guid.NewGuid()), placement, new MemoryStream([1]), Ct)).Should().ThrowAsync<ArgumentException>("the key must be of the case in the placement");
        await FluentActions.Awaiting(() => store.WriteAsync(CaseImage.BlobKeyFor(@case.Id, Guid.NewGuid()), new MemoryStream([1]), Ct)).Should().ThrowAsync<InvalidOperationException>();
    }

    // Two folders of the community's name are already in Drive (an earlier attempt that crashed): the oldest is used, no third is made.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Folders_TwoOfTheSameNameInDrive_TheOldestIsUsed_NothingNewIsMadeForIt()
    {
        var admin = await AdminAsync();
        var (profile, root) = await ProfileAsync(admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Duplicate");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync($"drv{Guid.NewGuid():N}"[..14], Ct, Roles.Admin);
        (await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{profile}/communities", new { communityIds = new[] { community.Id } }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var oldest = Drive.Add(root, community.Name, folder: true);
        var newer = Drive.Add(root, community.Name, folder: true);
        var scene = new Scene(community.Name, community.Id, group.Name, group.Id, client, account.Id, profile, root);

        await UploadAsync(scene, (await CaseAsync(scene, "Dup")).Id, "x.png");

        Drive.ChildCount(root).Should().Be(2, "no third folder of that name");
        Drive.ChildCount(oldest).Should().Be(1, "the group folder went into the oldest");
        Drive.ChildCount(newer).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_NamesTheReason_RootNotFound_NotAFolder_NotWritable_ApiOff_Delegation_UnreadableKey_AndItWorksWhenAllIsRight()
    {
        var admin = await AdminAsync();
        Task<JsonNode> CheckAsync(string root, string? key = null) => CheckDraftAsync(admin, root, key);

        (await CheckAsync(FakeDrive.RootId))["ok"]!.GetValue<bool>().Should().BeTrue();
        var files = Drive.FileCount();
        (await CheckAsync(FakeDrive.RootId))["ok"]!.GetValue<bool>().Should().BeTrue();
        Drive.FileCount().Should().Be(files, "the test file is deleted again");
        (await CheckAsync("no-such-folder-id"))["reason"]!.GetValue<string>().Should().Be("FolderNotFound");
        var file = Drive.Add(FakeDrive.RootId, "plain file", folder: false);
        (await CheckAsync(file))["reason"]!.GetValue<string>().Should().Be("FolderNotFound");
        Drive.SetRootWritable(false);
        (await CheckAsync(FakeDrive.RootId))["reason"]!.GetValue<string>().Should().Be("FolderNotWritable");
        Drive.SetRootWritable(true);
        Drive.Fail("get", HttpStatusCode.Forbidden, "accessNotConfigured", times: 1);
        (await CheckAsync(FakeDrive.RootId))["reason"]!.GetValue<string>().Should().Be("ApiNotEnabled");
        Drive.Fail("get", HttpStatusCode.Forbidden, "forbidden", times: 1);
        (await CheckAsync(FakeDrive.RootId))["reason"]!.GetValue<string>().Should().Be("AccessDenied");
        (await CheckAsync(FakeDrive.RootId, Key.Replace("FAKE", "unreadable-key", StringComparison.Ordinal)))["reason"]!.GetValue<string>().Should().Be("KeyInvalid");
        var bad = await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "drive-x", type = "GoogleDrive", fields = new { userToActAs = "storage@example.org", rootFolderId = FakeDrive.RootId }, secret = "not json" }, Ct);
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "drive-x", type = "GoogleDrive", fields = new { userToActAs = "not-an-address", rootFolderId = FakeDrive.RootId }, secret = Key }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Drive.ClearFaults();
    }

    private async Task<JsonNode> CheckDraftAsync(HttpClient admin, string root, string? key)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "drive-check", type = "GoogleDrive", fields = new { userToActAs = "storage@example.org", rootFolderId = root, writeCaseJson = "false" }, secret = key ?? Key }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Drive_CannotBeTheServerDefault_AndAReadAfterANewHostStartIsServedFromTheStoredMapping()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin);
        var @case = await CaseAsync(scene, "Restart");
        var image = await UploadAsync(scene, @case.Id, "slide.png");
        var version = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();

        var asDefault = await admin.PutAsJsonAsync("/api/admin/storage/default", new { version, profileId = scene.Profile }, Ct);
        var profile = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == scene.Profile)!;

        asDefault.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        profile["canBeDefault"]!.GetValue<bool>().Should().BeFalse();
        profile["blobs"]!.GetValue<int>().Should().Be(1);

        // A "restart": the catalog and the stores are made again from the database; the mapping is in the database, so the file is read by its stored id.
        _factory.Services.GetRequiredService<StorageProfileCatalog>().Invalidate();
        ForgetCache();
        var read = await scene.Client.GetAsync($"/api/images/{image.Id}", Ct);
        read.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await read.Content.ReadAsByteArrayAsync(Ct)).Should().NotBeEmpty();
    }

    private UploadSpool Spool => _factory.Services.GetRequiredService<UploadSpool>();

    private Task<List<PendingUpload>> PendingAsync() => _factory.WithDbContextAsync(db => db.PendingUploads.AsNoTracking().OrderBy(p => p.CreatedOn).ToListAsync(Ct));

    private async Task<CaseImage> UploadPendingAsync(Scene scene, Guid caseId, string fileName, byte[]? bytes = null)
    {
        var response = await UploadRawAsync(scene.Client, caseId, bytes ?? Png(), fileName);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await _factory.WithDbContextAsync(db => db.CaseImages.Where(i => i.CaseId == caseId).OrderByDescending(i => i.Id).FirstAsync(Ct));
    }

    private async Task<JsonNode> UploadsStatusAsync(HttpClient admin, string profile) =>
        JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == profile)!["uploads"]!;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WriteBehind_UploadAnswersFromTheSpool_ThumbnailAndViewerNeedNoDrive_TheJobStoresTheIdAndClearsTheMarker_AndASecondRunDoesNothing()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Behind");
        var @case = await CaseAsync(scene, "Write behind");
        var bytes = Png(64);
        var calls = Drive.CallCount;

        var image = await UploadPendingAsync(scene, @case.Id, "slide.png", bytes);

        Drive.CallCount.Should().Be(calls, "the upload answered without touching Drive");
        Spool.Contains(scene.Profile, image.BlobKey).Should().BeTrue();
        var pending = (await PendingAsync()).Single(p => p.ImageId == image.Id);
        (pending.StorageProfileId, pending.BlobKey, pending.Sha256, pending.Attempts, pending.FailedOn).Should().Be((scene.Profile, image.BlobKey, image.ContentHash!, 0, null));
        (await _factory.WithDbContextAsync(db => db.Set<ExternalBlob>().CountAsync(b => b.BlobKey == image.BlobKey, Ct))).Should().Be(0);
        var status = await UploadsStatusAsync(admin, scene.Profile);
        (status["pending"]!.GetValue<int>(), status["failed"]!.GetValue<int>()).Should().Be((1, 0));
        status["oldestOn"].Should().NotBeNull();

        var thumbnail = await scene.Client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);
        var original = await scene.Client.GetAsync($"/api/images/{image.Id}", Ct);

        thumbnail.StatusCode.Should().Be(HttpStatusCode.OK);
        thumbnail.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await thumbnail.Content.ReadAsByteArrayAsync(Ct)).Should().NotBeEmpty();
        (await original.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes);
        Drive.CallCount.Should().Be(calls, "the thumbnail and the viewer were served from the local copy");

        await RunUploadsAsync();

        var path = $"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Write behind/slide.png";
        Drive.Read(path).Should().Equal(bytes);
        (await _factory.WithDbContextAsync(db => db.Set<ExternalBlob>().SingleAsync(b => b.BlobKey == image.BlobKey, Ct))).Sha256.Should().Be(image.ContentHash, "the Drive id is stored");
        (await PendingAsync()).Should().NotContain(p => p.ImageId == image.Id, "the marker is cleared");
        Spool.Contains(scene.Profile, image.BlobKey).Should().BeFalse("the spool copy moved into the cache");
        File.Exists(_factory.Services.GetRequiredService<BlobCache>().StoreFor(scene.Profile).PathOf(image.BlobKey)).Should().BeTrue("and stays there until the cache's own rules remove it");
        var uploads = Drive.Calls("upload");
        var files = Drive.FileCount();

        await RunUploadsAsync();
        var again = await scene.Client.GetAsync($"/api/images/{image.Id}", Ct);

        (Drive.Calls("upload"), Drive.FileCount()).Should().Be((uploads, files), "a second run uploads nothing");
        (await again.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes);
        (await UploadsStatusAsync(admin, scene.Profile))["pending"]!.GetValue<int>().Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WriteBehind_ARestartResumesThePendingRows_AndACrashAfterDriveConfirmedDoesNotUploadTwice()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Restart");
        var @case = await CaseAsync(scene, "Restart");
        var first = await UploadPendingAsync(scene, @case.Id, "a.png");
        var second = await UploadPendingAsync(scene, @case.Id, "b.png");

        // The job sent b, Drive confirmed (the index row is saved), and the process died before the row was cleared.
        var caching = (CachingBlobStore)_factory.Services.GetRequiredService<StorageProfileCatalog>().Current.Stores[scene.Profile];
        var placement = (await _factory.WithDbContextAsync(db => BlobPlacements.ForCaseAsync(db, @case.Id, "b.png", Ct)))!.Value.Placement;
        var before = Drive.Calls("upload");
        (await caching.UploadFromSpoolAsync(second.BlobKey, placement, second.ContentHash!, Ct)).Should().BeTrue();
        var oneFile = Drive.Calls("upload") - before;
        var afterB = Drive.Calls("upload");
        (await PendingAsync()).Select(p => p.ImageId).Should().Contain([first.Id, second.Id], "both rows survived the 'crash'");

        // "Restart": a new job object, nothing in memory.
        await ActivatorUtilities.CreateInstance<WriteBehindUploads>(_factory.Services).RunOnceAsync(Ct);

        (await PendingAsync()).Should().NotContain(p => p.ImageId == first.Id || p.ImageId == second.Id);
        (Drive.Calls("upload") - afterB).Should().Be(oneFile, "only a.png was sent; b.png was found in Drive by its stored id and hash");
        var folder = $"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Restart";
        Drive.Exists($"{folder}/a.png").Should().BeTrue();
        Drive.Exists($"{folder}/b.png").Should().BeTrue();
        PathsOf(scene).Count(p => p.EndsWith("b.png", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WriteBehind_AFailingUpload_RetriesWithGrowingPauses_IsFlaggedForTheAdmin_BlocksNoOther_AndHealsWhenDriveWorksAgain()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Failing");
        var @case = await CaseAsync(scene, "Failing");
        var bytes = Png(48);
        var stuck = await UploadPendingAsync(scene, @case.Id, "stuck.png", bytes);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var fine = await UploadPendingAsync(scene, @case.Id, "fine.png");

        // Exactly the tries of the first file (the adapter makes four) fail; the second file goes through in the same pass.
        Drive.Fail("upload", HttpStatusCode.InternalServerError, "backendError", times: 4);
        await RunUploadsAsync();
        Drive.ClearFaults();

        var row = (await PendingAsync()).Single(p => p.ImageId == stuck.Id);
        (row.Attempts, row.FailedOn).Should().Be((1, null));
        row.LastError.Should().NotBeNull();
        row.NextAttemptOn.Should().BeAfter(_factory.Time.GetUtcNow());
        (await PendingAsync()).Should().NotContain(p => p.ImageId == fine.Id, "one failure does not block the next file");
        Drive.Exists($"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Failing/fine.png").Should().BeTrue();
        var calls = Drive.CallCount;
        await RunUploadsAsync();
        Drive.CallCount.Should().Be(calls, "not due yet: the pause is respected");

        Drive.Fail("upload", HttpStatusCode.InternalServerError, "backendError");
        for (var attempt = 2; attempt <= PendingUpload.MaxTries; attempt++)
        {
            _factory.Time.Advance(TimeSpan.FromMinutes(31));
            await RunUploadsAsync();
        }

        row = (await PendingAsync()).Single(p => p.ImageId == stuck.Id);
        (row.Attempts, row.FailedOn).Should().Be((PendingUpload.MaxTries, _factory.Time.GetUtcNow()));
        var status = await UploadsStatusAsync(admin, scene.Profile);
        (status["pending"]!.GetValue<int>(), status["failed"]!.GetValue<int>()).Should().Be((1, 1), "flagged, not silent");
        Spool.Contains(scene.Profile, stuck.BlobKey).Should().BeTrue("the file stays in the spool");
        (await (await scene.Client.GetAsync($"/api/images/{stuck.Id}", Ct)).Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes, "and still shows");

        Drive.ClearFaults();
        _factory.Time.Advance(TimeSpan.FromHours(7));
        await RunUploadsAsync();

        (await PendingAsync()).Should().NotContain(p => p.ImageId == stuck.Id);
        (await UploadsStatusAsync(admin, scene.Profile))["failed"]!.GetValue<int>().Should().Be(0);
        Drive.Read($"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Failing/stuck.png").Should().Equal(bytes);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WriteBehind_ACleanShutdownFinishesTheRunningUpload()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Shutdown");
        var @case = await CaseAsync(scene, "Shutdown");
        var image = await UploadPendingAsync(scene, @case.Id, "last.png");
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Drive.UploadGate = async token =>
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var job = ActivatorUtilities.CreateInstance<WriteBehindUploads>(_factory.Services);
        try
        {
            await job.StartAsync(Ct);
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

            var stopping = job.StopAsync(Ct);
            await Task.Delay(300, Ct);
            stopping.IsCompleted.Should().BeFalse("the running upload is waited for");
            release.SetResult();
            await stopping.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }
        finally
        {
            Drive.UploadGate = null;
            release.TrySetResult();
        }

        (await PendingAsync()).Should().NotContain(p => p.ImageId == image.Id, "the upload finished before the job stopped");
        Drive.Exists($"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Shutdown/last.png").Should().BeTrue();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WriteBehind_AProfileWhoseStoreIsLocal_AndAFullSpool_KeepTheDirectPath()
    {
        var admin = await AdminAsync();
        var scene = await SceneAsync(admin, "Drive/Direct");

        // The server's local profile: written at once, no row, nothing in the spool.
        var localCommunity = await _factory.CreateCommunityAsync(Ct, "Local");
        var localGroup = await _factory.CreateGroupAsync(localCommunity.Id, GroupMembershipMode.Own, Ct);
        var localCase = await _factory.CreateCaseAsync(localGroup.Id, scene.OwnerId, CaseState.Draft, Ct, title: "Local");
        var local = await UploadPendingAsync(scene, localCase.Id, "local.png");
        local.StorageProfileId.Should().NotBe(scene.Profile);
        (await PendingAsync()).Should().NotContain(p => p.ImageId == local.Id);
        Spool.Contains(local.StorageProfileId, local.BlobKey).Should().BeFalse();

        // A Drive profile while the spool's disk has no room: the old way, the file is in Drive when the answer comes.
        var @case = await CaseAsync(scene, "Full spool");
        Spool.FreeBytesOverride = () => 0;
        try
        {
            var direct = await UploadPendingAsync(scene, @case.Id, "direct.png");

            (await PendingAsync()).Should().NotContain(p => p.ImageId == direct.Id);
            Drive.Exists($"{DriveNames.Safe(scene.CommunityName, "x")}/{scene.GroupName}/2026-03-09 - Full spool/direct.png").Should().BeTrue();
        }
        finally
        {
            Spool.FreeBytesOverride = null;
        }
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

// The names of folders and files: no separator or control character, at most 200 characters, a short id placed before the extension.
public sealed class DriveNamesTests
{
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a/b\\c", "a_b_c")]
    [InlineData("two\r\nlines\tand  gaps", "two lines and gaps")]
    [InlineData("  ...hidden...  ", "hidden")]
    [InlineData("   ", "fallback")]
    [InlineData(null, "fallback")]
    public void Safe_NoSeparatorControlOrBlank(string? text, string expected) => DriveNames.Safe(text, "fallback").Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Safe_TooLong_CutsAt200WithoutSplittingACharacter()
    {
        var name = DriveNames.Safe(new string('a', 199) + "\U0001F600\U0001F600", "x");

        name.Length.Should().BeLessThanOrEqualTo(DriveNames.MaxLength);
        char.IsHighSurrogate(name[^1]).Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void WithSuffix_FileKeepsItsExtension_FolderGetsTheIdAtTheEnd_AndStaysWithinTheLimit()
    {
        var id = Guid.Parse("00000000-0000-0000-0000-00001a2b3c4d");

        DriveNames.WithSuffix("scan.png", id, isFile: true).Should().Be("scan [1a2b3c4d].png");
        DriveNames.WithSuffix("2026-03-09 - Skin", id, isFile: false).Should().Be("2026-03-09 - Skin [1a2b3c4d]");
        DriveNames.WithSuffix(new string('x', 300) + ".tiff", id, isFile: true).Length.Should().BeLessThanOrEqualTo(DriveNames.MaxLength);
        DriveNames.Unique("Name", id, isFile: false, DriveNames.Set(["name"])).Should().Be("Name [1a2b3c4d]", "compared without regard to case");
    }
}

public sealed class SqliteDriveApiFactory : ApiFactory
{
    public SqliteDriveApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraServices = DriveFakes.Register;
}

public sealed class PostgresDriveApiFactory : ApiFactory
{
    public PostgresDriveApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        ExtraServices = DriveFakes.Register;
}

public static class DriveFakes
{
    public static void Register(IServiceCollection services)
    {
        var drive = new FakeDrive();
        services.AddSingleton(drive);
        services.RemoveAll<IDriveClientFactory>();
        services.AddSingleton<IDriveClientFactory>(new FakeDriveClients(drive));
        services.RemoveAll<DriveStoreOptions>();
        services.AddSingleton(new DriveStoreOptions(MaxTries: 4, ChunkSizeBytes: 256 * 1024, Delay: (_, _) => Task.CompletedTask));
    }
}

public sealed class SqliteDriveStorageTests(SqliteDriveApiFactory factory) : DriveStorageTests(factory), IClassFixture<SqliteDriveApiFactory>;

public sealed class PostgresDriveStorageTests(PostgresDriveApiFactory factory) : DriveStorageTests(factory), IClassFixture<PostgresDriveApiFactory>;
