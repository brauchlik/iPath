using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Api.Tests.Cases;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Files;

// STORE1 (the STORE1 report (project archive)): the storage profiles in the admin area, with two fake types (StorageFakes) next to the real FileSystem type. The rules:
// secret write-only and never in a response, audit entry, log or the server page; ids, types, versions; a profile in use cannot be removed or relocated;
// the default; communities share a profile and the assignment writes their own setting; a change takes effect without a restart and reads never
// depend on the default. Who may call what is the matrix rows storage.*; the verified session is the route theory of AdminTwoFactorTests. Break checks
// (report): return the stored secret in the DTO (the secret test turns red); let BlobStorage keep its first profile set (the runtime test turns red).
public abstract class StorageSettingsTests(ApiFactory factory) : IDisposable
{
    private const string Secret = "Fake-Service-Key-3Kd9Zq!";

    private readonly ApiFactory _factory = Initialize(factory);
    private readonly List<string> _folders = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeStorage Fake => _factory.Services.GetRequiredService<FakeStorage>();

    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..24];

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("storageadmin", Ct, Roles.Admin)).Client;

    private static async Task<JsonNode> ReadAsync(HttpClient admin) => JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!;

    private static JsonNode? Profile(JsonNode settings, string id) => settings["profiles"]!.AsArray().FirstOrDefault(p => p!["id"]!.GetValue<string>() == id);

    private static async Task<JsonNode> BodyAsync(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;

    private async Task<HttpResponseMessage> SaveAsync(HttpClient admin, string id, string type, string fieldValue, string? secret = null, bool clearSecret = false, string? version = null)
    {
        version ??= (await ReadAsync(admin))["version"]!.GetValue<string>();
        var fields = type == "FileSystem" ? new Dictionary<string, string> { ["root"] = fieldValue } : new Dictionary<string, string> { ["bucket"] = fieldValue };
        return await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new { version, type, fields, secret, clearSecret }, Ct);
    }

    private async Task<JsonNode> SaveOkAsync(HttpClient admin, string id, string type, string fieldValue, string? secret = null)
    {
        var response = await SaveAsync(admin, id, type, fieldValue, secret);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await BodyAsync(response);
    }

    private string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"ipath-storage-{Guid.NewGuid():N}");
        _folders.Add(folder);
        return folder;
    }

    private async Task<(Guid CommunityId, Guid GroupId, HttpClient Client, Guid CaseId)> SceneAsync(string name)
    {
        var community = await _factory.CreateCommunityAsync(Ct, name);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync($"store{Guid.NewGuid():N}"[..14], Ct, Roles.Admin);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return (community.Id, group.Id, client, @case.Id);
    }

    private static async Task<CaseImage> UploadAsync(HttpClient client, ApiFactory factory, Guid caseId, string fileName = "slide.png")
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", fileName);
        var response = await client.PostAsync($"/api/cases/{caseId}/images", form, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await factory.WithDbContextAsync(db => db.CaseImages.OrderByDescending(i => i.Id).FirstAsync(i => i.CaseId == caseId, Ct));
    }

    private Task AssignAsync(Guid communityId, string? profile) =>
        _factory.SaveAsync(db => db.Communities.Single(c => c.Id == communityId).SetStorageProfile(profile, _factory.Time.GetUtcNow()), Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_Fresh_ShowsTheConfigurationProfileTheTypesAndTheDefault()
    {
        var admin = await AdminAsync();

        var settings = await ReadAsync(admin);

        var local = Profile(settings, "local")!;
        local["source"]!.GetValue<string>().Should().Be("configuration");
        local["type"]!.GetValue<string>().Should().Be("FileSystem");
        local["status"]!.GetValue<string>().Should().Be("ready");
        settings["types"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).Should().Contain(["FileSystem", "Fake", "FakeLayout"]);
        settings["defaultProfile"]!.GetValue<string>().Should().Be("local");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Secret_SavedCheckedFailedAndRead_NeverInAResponseAuditEntryLogColumnOrServerPage_StoredEncrypted()
    {
        var admin = await AdminAsync();
        var developer = (await _factory.SignedInClientAsync("storagedev", Ct, Roles.Developer)).Client;
        var id = NewId("secret");
        var logStart = _factory.Logs.Events.Count;
        var bodies = new List<string>();

        var saved = await SaveAsync(admin, id, "Fake", "bucket-a", Secret);
        bodies.Add(await saved.Content.ReadAsStringAsync(Ct));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);
        bodies.Add(await (await SaveAsync(admin, id, "Fake", "bucket-a", Secret, version: "0")).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SaveAsync(admin, id, "Fake", "", Secret)).Content.ReadAsStringAsync(Ct));
        bodies.Add(await (await SaveAsync(admin, id, "Fake", "bucket-a", Secret, clearSecret: true)).Content.ReadAsStringAsync(Ct));
        var check = await admin.PostAsync($"/api/admin/storage/profiles/{id}/check", null, Ct);
        bodies.Add(await check.Content.ReadAsStringAsync(Ct));
        var draft = await admin.PostAsJsonAsync("/api/admin/storage/check", new { id, type = "Fake", fields = new { bucket = "bucket-a" }, secret = "bad-key " + Secret }, Ct);
        bodies.Add(await draft.Content.ReadAsStringAsync(Ct));
        bodies.Add(await admin.GetStringAsync("/api/admin/storage", Ct));
        bodies.Add(await developer.GetStringAsync("/api/admin/server", Ct));
        bodies.Add(await admin.GetStringAsync("/api/admin/settings", Ct));

        var profile = Profile(await ReadAsync(admin), id)!;
        profile["secretSet"]!.GetValue<bool>().Should().BeTrue();
        profile["secretUnreadable"]!.GetValue<bool>().Should().BeFalse();
        (await BodyAsync(check))["ok"]!.GetValue<bool>().Should().BeTrue();
        var failed = await BodyAsync(draft);
        failed["ok"]!.GetValue<bool>().Should().BeFalse();
        failed["reason"]!.GetValue<string>().Should().Be("KeyInvalid");
        bodies.Should().NotContain(b => b.Contains(Secret, StringComparison.Ordinal), "no response carries the secret");
        bodies.Should().NotContain(b => b.Contains("Protected", StringComparison.OrdinalIgnoreCase), "nor the stored value");

        var stored = await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct));
        stored.GetStorageProfiles().Single(p => p.Id == id).SecretProtected.Should().NotBeNullOrEmpty().And.NotContain(Secret);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "StorageProfileChanged").Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().Contain(p => p.Contains(id, StringComparison.Ordinal) && p.Contains("\"SecretChanged\":true", StringComparison.Ordinal));
        var everyAudit = await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct));
        everyAudit.Should().NotContain(p => p.Contains(Secret, StringComparison.Ordinal) || p.Contains("bucket-a", StringComparison.Ordinal), "the audit entry names fields, never values");
        _factory.Logs.Events.Skip(logStart).Select(e => e.RenderMessage()).Should().NotContain(m => m.Contains(Secret, StringComparison.Ordinal));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_Rules_IdTypeConfigurationProfileReservedVersionSecret()
    {
        var admin = await AdminAsync();
        var id = NewId("rules");

        (await SaveAsync(admin, "Bad_Id", "Fake", "b", Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SaveAsync(admin, "legacy-images", "Fake", "b", Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SaveAsync(admin, id, "Nonsense", "b", Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SaveAsync(admin, id, "Fake", "b")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "this type needs its key");
        (await SaveAsync(admin, id, "Fake", " ", Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the bucket is required");
        (await SaveAsync(admin, id, "FileSystem", "relative/folder")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a folder is a full path");
        (await SaveAsync(admin, id, "FileSystem", _factory.FilesRoot)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "not the server's own file area");
        var config = await SaveAsync(admin, "local", "FileSystem", NewFolder());
        config.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BodyAsync(config))["code"]!.GetValue<string>().Should().Be("Storage.ExistsInConfiguration");
        (await admin.DeleteAsync($"/api/admin/storage/profiles/local?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        await SaveOkAsync(admin, id, "Fake", "b1", Secret);
        (await SaveAsync(admin, id, "FakeLayout", "b1", Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the type of a profile cannot change");
        var stale = await SaveAsync(admin, id, "Fake", "b1", version: "1");
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BodyAsync(stale))["code"]!.GetValue<string>().Should().Be("Conflict.Concurrency");
        (await SaveAsync(admin, id, "Fake", "b1", Secret, version: " ")).StatusCode.Should().Be(HttpStatusCode.BadRequest, "the version is required");
        var withoutNew = await SaveOkAsync(admin, id, "Fake", "b1");
        Profile(withoutNew, id)!["secretSet"]!.GetValue<bool>().Should().BeTrue("no secret sent keeps the stored one");
        (await SaveAsync(admin, id, "Fake", "b1", Secret, clearSecret: true)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SaveAsync(admin, id, "Fake", "b1", clearSecret: true)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "this type cannot do without its key");
        var plain = NewId("plain");
        (await SaveOkAsync(admin, plain, "FileSystem", NewFolder()))["profiles"]!.AsArray().Should().Contain(p => p!["id"]!.GetValue<string>() == plain);
        (await SaveAsync(admin, NewId("clash"), "FileSystem", Profile(await ReadAsync(admin), plain)!["fields"]!["root"]!.GetValue<string>())).StatusCode.Should().Be(HttpStatusCode.BadRequest, "one folder, one profile");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Remove_AndRelocate_RefusedWhileBlobsOrCommunitiesUseTheProfile_CountsNamed_DefaultCannotBeRemoved()
    {
        var admin = await AdminAsync();
        var id = NewId("inuse");
        await SaveOkAsync(admin, id, "Fake", "bucket-1", Secret);
        var scene = await SceneAsync("Storage in use");
        await AssignAsync(scene.CommunityId, id);
        var image = await UploadAsync(scene.Client, _factory, scene.CaseId);
        await AssignAsync(scene.CommunityId, null);

        var removeWithBlobs = await admin.DeleteAsync($"/api/admin/storage/profiles/{id}?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct);
        var relocate = await SaveAsync(admin, id, "Fake", "bucket-2");
        var renamed = await SaveAsync(admin, id, "Fake", "bucket-1", "A-New-Key");

        image.StorageProfileId.Should().Be(id);
        removeWithBlobs.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await BodyAsync(removeWithBlobs);
        problem["code"]!.GetValue<string>().Should().Be("Storage.InUse");
        problem["blobs"]!.GetValue<int>().Should().Be(1);
        problem["communities"]!.GetValue<int>().Should().Be(0);
        relocate.StatusCode.Should().Be(HttpStatusCode.Conflict, "the bucket is where the files are");
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, "a new key for the same place is fine");

        // Only communities: no blobs, still refused.
        var empty = NewId("empty");
        await SaveOkAsync(admin, empty, "Fake", "bucket-3", Secret);
        await AssignAsync(scene.CommunityId, empty);
        var removeAssigned = await admin.DeleteAsync($"/api/admin/storage/profiles/{empty}?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct);
        removeAssigned.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BodyAsync(removeAssigned))["communities"]!.GetValue<int>().Should().Be(1);

        // Free of both: gone.
        await AssignAsync(scene.CommunityId, null);
        var removed = await admin.DeleteAsync($"/api/admin/storage/profiles/{empty}?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct);
        removed.StatusCode.Should().Be(HttpStatusCode.OK);
        Profile(await BodyAsync(removed), empty).Should().BeNull();
        (await admin.DeleteAsync($"/api/admin/storage/profiles/{empty}?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The default cannot be removed.
        var folder = NewFolder();
        var fallback = NewId("default");
        await SaveOkAsync(admin, fallback, "FileSystem", folder);
        await SetDefaultAsync(admin, fallback);
        try
        {
            var removeDefault = await admin.DeleteAsync($"/api/admin/storage/profiles/{fallback}?version={(await ReadAsync(admin))["version"]!.GetValue<string>()}", Ct);
            removeDefault.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await BodyAsync(removeDefault))["code"]!.GetValue<string>().Should().Be("Storage.IsDefault");
        }
        finally
        {
            await SetDefaultAsync(admin, null);
        }
    }

    private async Task<HttpResponseMessage> SetDefaultAsync(HttpClient admin, string? profileId) =>
        await admin.PutAsJsonAsync("/api/admin/storage/default", new { version = (await ReadAsync(admin))["version"]!.GetValue<string>(), profileId }, Ct);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Default_OnlyAProfileThatExistsAndTakesAnyFile_ChangesWithoutARestart_AndOldFilesStayReadable()
    {
        var admin = await AdminAsync();
        var folder = NewFolder();
        var local = NewId("newdefault");
        var layout = NewId("layout");
        await SaveOkAsync(admin, local, "FileSystem", folder);
        await SaveOkAsync(admin, layout, "FakeLayout", "bucket-l", Secret);
        var scene = await SceneAsync("Storage default");
        var before = await UploadAsync(scene.Client, _factory, scene.CaseId, "before.png");

        (await SetDefaultAsync(admin, "nothing-here")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var needsPlacement = await SetDefaultAsync(admin, layout);
        needsPlacement.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BodyAsync(needsPlacement))["errors"]!["profileId"].Should().NotBeNull();
        Profile(await ReadAsync(admin), layout)!["canBeDefault"]!.GetValue<bool>().Should().BeFalse();
        try
        {
            var changed = await SetDefaultAsync(admin, local);
            changed.StatusCode.Should().Be(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Ct));
            (await BodyAsync(changed))["defaultProfile"]!.GetValue<string>().Should().Be(local);

            // No restart: the very next upload goes to the new default; the file stored before is still read from its own profile.
            var after = await UploadAsync(scene.Client, _factory, scene.CaseId, "after.png");

            before.StorageProfileId.Should().Be("local");
            after.StorageProfileId.Should().Be(local);
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Should().ContainSingle();
            (await scene.Client.GetAsync($"/api/images/{before.Id}", Ct)).Headers.Contains("X-iPath-Placeholder").Should().BeFalse();
            (await scene.Client.GetAsync($"/api/images/{after.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            (await SetDefaultAsync(admin, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await UploadAsync(scene.Client, _factory, scene.CaseId, "back.png")).StorageProfileId.Should().Be("local", "back to the default of the configuration");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assignment_TwoCommunitiesShareOneProfile_WritesTheirOwnSetting_NewFilesGoThere_PlacementArrives_OldFilesStay()
    {
        var admin = await AdminAsync();
        var id = NewId("shared");
        await SaveOkAsync(admin, id, "FakeLayout", "bucket-s", Secret);
        var one = await SceneAsync("Shared one");
        var two = await SceneAsync("Shared two");
        var third = await SceneAsync("Not shared");
        var old = await UploadAsync(one.Client, _factory, one.CaseId, "old.png");

        var assigned = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { one.CommunityId, two.CommunityId } }, Ct);

        assigned.StatusCode.Should().Be(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Ct));
        Profile(await BodyAsync(assigned), id)!["communities"]!.AsArray().Select(c => c!["id"]!.GetValue<Guid>()).Should().BeEquivalentTo([one.CommunityId, two.CommunityId]);
        var communityOne = await admin.GetFromJsonAsync<JsonNode>($"/api/communities/{one.CommunityId}", Ct);
        communityOne!["storageProfile"]!.GetValue<string>().Should().Be(id, "the community's own page shows the same truth");

        var first = await UploadAsync(one.Client, _factory, one.CaseId, "one.png");
        var second = await UploadAsync(two.Client, _factory, two.CaseId, "two.png");
        var other = await UploadAsync(third.Client, _factory, third.CaseId, "three.png");

        first.StorageProfileId.Should().Be(id);
        second.StorageProfileId.Should().Be(id);
        other.StorageProfileId.Should().Be("local");
        old.StorageProfileId.Should().Be("local", "files stored before stay where they are");
        first.BlobKey.Should().NotBe(second.BlobKey, "keys are made from case and file ids, so a shared profile never collides");
        Fake.KeysOf(id).Should().BeEquivalentTo([first.BlobKey, second.BlobKey]);
        Fake.Placements.Where(p => p.Profile == id).Select(p => p.Placement).Should().Contain(p => p.CommunityId == one.CommunityId && p.GroupId == one.GroupId && p.CaseId == one.CaseId && p.FileName == "one.png");
        (await one.Client.GetAsync($"/api/images/{first.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await one.Client.GetAsync($"/api/images/{old.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        // One listed community only: the other goes back to the server default.
        var narrowed = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { two.CommunityId } }, Ct);
        narrowed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await UploadAsync(one.Client, _factory, one.CaseId, "again.png")).StorageProfileId.Should().Be("local");
        (await UploadAsync(two.Client, _factory, two.CaseId, "still.png")).StorageProfileId.Should().Be(id);
        (await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { Guid.NewGuid() } }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/admin/storage/profiles/not-there/communities", new { communityIds = Array.Empty<Guid>() }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = Array.Empty<Guid>() }, Ct);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_WhoseSecretCannotBeRead_ShowsWhy_IsNotChoosable_NewFilesGoToTheDefault_OldFilesReadAsMissing()
    {
        var admin = await AdminAsync();
        var id = NewId("lost");
        await SaveOkAsync(admin, id, "Fake", "bucket-x", Secret);
        var scene = await SceneAsync("Storage lost");
        await AssignAsync(scene.CommunityId, id);
        var image = await UploadAsync(scene.Client, _factory, scene.CaseId);
        image.StorageProfileId.Should().Be(id);

        // The key ring that protected the secret is gone: what is stored can no longer be read.
        await _factory.SaveAsync(db =>
        {
            var row = db.SystemSettings.Single();
            var profile = row.GetStorageProfiles().Single(p => p.Id == id);
            row.SaveStorageProfile(profile with { SecretProtected = "not-a-protected-value" }, [], true, _factory.Time.GetUtcNow());
        }, Ct);

        var profile = Profile(await ReadAsync(admin), id)!;
        profile["status"]!.GetValue<string>().Should().Be("SecretUnreadable");
        profile["secretUnreadable"]!.GetValue<bool>().Should().BeTrue();
        (await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { scene.CommunityId } }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await UploadAsync(scene.Client, _factory, scene.CaseId, "next.png")).StorageProfileId.Should().Be("local");
        var read = await scene.Client.GetAsync($"/api/images/{image.Id}", Ct);
        read.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
        var check = await BodyAsync(await admin.PostAsync($"/api/admin/storage/profiles/{id}/check", null, Ct));
        check["reason"]!.GetValue<string>().Should().Be("SecretUnreadable");
        var repaired = await SaveAsync(admin, id, "Fake", "bucket-x", Secret);
        repaired.StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.Client.GetAsync($"/api/images/{image.Id}", Ct)).Headers.Contains("X-iPath-Placeholder").Should().BeFalse("entering the key again brings the files back");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_FileSystemProfile_OkAndTheReasonWhenTheFolderCannotBeWritten()
    {
        var admin = await AdminAsync();
        var good = NewFolder();
        var blocker = NewFolder();
        await File.WriteAllTextAsync(blocker, "a file where a folder is wanted", Ct);

        var ok = await BodyAsync(await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "check-good", type = "FileSystem", fields = new { root = good } }, Ct));
        var broken = await BodyAsync(await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "check-bad", type = "FileSystem", fields = new { root = blocker } }, Ct));
        var configured = await BodyAsync(await admin.PostAsync("/api/admin/storage/profiles/local/check", null, Ct));

        ok["ok"]!.GetValue<bool>().Should().BeTrue();
        Directory.EnumerateFiles(good, "*", SearchOption.AllDirectories).Should().BeEmpty("the test object is deleted again");
        broken["ok"]!.GetValue<bool>().Should().BeFalse();
        broken["reason"]!.GetValue<string>().Should().Be("WriteFailed");
        configured["ok"]!.GetValue<bool>().Should().BeTrue();
        (await admin.PostAsync("/api/admin/storage/profiles/no-such/check", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var delegation = await BodyAsync(await admin.PostAsJsonAsync("/api/admin/storage/check", new { id = "check-del", type = "Fake", fields = new { bucket = "b" }, secret = "no-delegation" }, Ct));
        delegation["reason"]!.GetValue<string>().Should().Be("DelegationMissing");
    }

    public void Dispose()
    {
        foreach (var folder in _folders.Where(Directory.Exists))
        {
            Directory.Delete(folder, recursive: true);
        }

        foreach (var file in _folders.Where(File.Exists))
        {
            File.Delete(file);
        }

        GC.SuppressFinalize(this);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteStorageApiFactory : ApiFactory
{
    public SqliteStorageApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraServices = StorageFakes.Register;
}

public sealed class PostgresStorageApiFactory : ApiFactory
{
    public PostgresStorageApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        ExtraServices = StorageFakes.Register;
}

public sealed class SqliteStorageSettingsTests(SqliteStorageApiFactory factory) : StorageSettingsTests(factory), IClassFixture<SqliteStorageApiFactory>;

public sealed class PostgresStorageSettingsTests(PostgresStorageApiFactory factory) : StorageSettingsTests(factory), IClassFixture<PostgresStorageApiFactory>;
