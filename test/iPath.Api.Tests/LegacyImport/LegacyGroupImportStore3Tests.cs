using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Api.Tests.Files;
using iPath.Api.Tests.Infrastructure;
using iPath.Domain.Cases;
using iPath.Domain.LegacyImport;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// STORE3, the import and the Drive side: an original that arrives in a later run goes into the profile of the group's community, placed by the live case;
// a row already moved keeps its profile on a re-import; the import queues case.json only for the cases it changed (an unchanged re-import queues nothing);
// a re-import that changes a title leads to the rename job (one folder renamed, no second folder). Synthetic legacy rows only.
public abstract partial class LegacyGroupImportTests
{
    private async Task<string> DriveProfileForAsync(HttpClient admin, int legacyGroup)
    {
        var fake = _factory.Services.GetRequiredService<FakeDrive>();
        var id = $"drive-{Guid.NewGuid():N}"[..20];
        var version = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
        var saved = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new
        {
            version,
            type = "GoogleDrive",
            fields = new { userToActAs = "storage@example.org", rootFolderId = fake.NewRoot() },
            secret = """{"type":"service_account","client_email":"fake@fake-project.iam.gserviceaccount.com","private_key":"-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\n"}""",
        }, Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        var community = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.LegacyId == legacyGroup).Select(g => g.CommunityId).SingleAsync(Ct));
        var assigned = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{id}/communities", new { communityIds = new[] { community } }, Ct);
        assigned.StatusCode.Should().Be(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Ct));
        return id;
    }

    // The host is shared with the other import tests, some of which move the fake clock inside an open write transaction: a Drive profile that still has work
    // would then write on that thread. So a test hands the profile back: no community, no case.json, queue flushed.
    private async Task DriveRetireAsync(HttpClient admin, string profile)
    {
        (await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{profile}/communities", new { communityIds = Array.Empty<Guid>() }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var settings = JsonNode.Parse(await admin.GetStringAsync("/api/admin/storage", Ct))!;
        var root = settings["profiles"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == profile)!["fields"]!["rootFolderId"]!.GetValue<string>();
        var off = await admin.PutAsJsonAsync($"/api/admin/storage/profiles/{profile}", new { version = settings["version"]!.GetValue<string>(), type = "GoogleDrive", fields = new { userToActAs = "storage@example.org", rootFolderId = root, writeCaseJson = "false" }, secret = (string?)null }, Ct);
        off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        await _factory.Services.GetRequiredService<DriveFolderSync>().RunOnceAsync(Ct);
    }

    private Task DriveSettleAsync()
    {
        _factory.Time.Advance(DriveFolderSync.CaseJsonDelay + TimeSpan.FromSeconds(5));
        return _factory.Services.GetRequiredService<DriveFolderSync>().RunOnceAsync(Ct);
    }

    private Task<List<Guid>> QueuedCasesAsync() =>
        _factory.WithDbContextAsync(db => db.Set<CaseJsonChange>().Select(c => c.CaseId).Distinct().ToListAsync(Ct));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_IntoADriveCommunity_OriginalGoesToDrive_CaseJsonOnlyForChangedCases_TitleChangeIsOneRename()
    {
        var (group, firstLegacy, owner) = await SmallGroupAsync();
        var secondLegacy = LegacyMySql.NextId();
        await _content.AddObjectAsync(secondLegacy, "case", group, null, owner, LegacyContent.CaseData($"Second case {secondLegacy}"), Ct);
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, firstLegacy, owner, LegacyContent.ImageData("scan.jpg", "image/jpeg"), Ct);
        var client = await DeveloperAdminAsync();
        var fake = _factory.Services.GetRequiredService<FakeDrive>();
        await ImportAsync(client, group);
        var profile = await DriveProfileForAsync(client, group);
        var bytes = TestContent.ImageBytes(MagickFormat.Jpeg);
        _fixture.Images.Add(image, bytes);

        await ImportAsync(client, group);

        var row = await ImageOfAsync(image);
        row.StorageProfileId.Should().Be(profile, "the original goes into the profile of the community of the group");
        var firstCase = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == firstLegacy, Ct));
        var secondCase = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.LegacyId == secondLegacy, Ct));
        var home = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == firstCase.GroupId).Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { Group = g.Name, Community = c.Name }).SingleAsync(Ct));
        string Folder(Case c) => $"{DriveNames.Safe(home.Community, "x")}/{DriveNames.Safe(home.Group, "x")}/{c.EnteredOn.UtcDateTime:yyyy-MM-dd} - {DriveNames.Safe(c.Title, "x")}";
        fake.Read($"{Folder(firstCase)}/scan.jpg").Should().Equal(bytes);

        // Both cases get a case.json (the changed one by its queue, the other as a case never written); then an unchanged re-import queues nothing.
        await DriveSettleAsync();
        fake.Exists($"{Folder(firstCase)}/case.json").Should().BeTrue();
        fake.Exists($"{Folder(secondCase)}/case.json").Should().BeTrue();
        await ImportAsync(client, group);
        (await QueuedCasesAsync()).Should().BeEmpty("an unchanged re-import writes no row, so nothing is queued");
        var secondWritten = await _factory.WithDbContextAsync(db => db.Set<ExternalCaseJson>().AsNoTracking().SingleAsync(x => x.CaseId == secondCase.Id && x.ProfileId == profile, Ct));

        // The old system changes one title: the re-import overwrites it, queues that case only, and the rename job renames the one folder.
        var newTitle = $"Retitled {firstLegacy}";
        await _content.SetObjectDataAsync(firstLegacy, LegacyContent.CaseData(newTitle), Ct);
        await ImportAsync(client, group);

        (await QueuedCasesAsync()).Should().Equal(firstCase.Id);
        await DriveSettleAsync();
        await DriveSettleAsync();
        var folders = fake.Paths().Where(p => p.StartsWith($"{DriveNames.Safe(home.Community, "x")}/{DriveNames.Safe(home.Group, "x")}/", StringComparison.Ordinal) && p.Split('/').Length == 3).ToList();
        folders.Should().HaveCount(2, "two cases, two folders: a re-import that changes a title renames, it never makes a second folder");
        var renamed = (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == firstCase.Id, Ct)));
        renamed.Title.Should().Be(newTitle);
        fake.Read($"{Folder(renamed)}/scan.jpg").Should().Equal(bytes);
        JsonNode.Parse(Encoding.UTF8.GetString(fake.Read($"{Folder(renamed)}/case.json")!))!["case"]!["title"]!.GetValue<string>().Should().Be(newTitle);
        (await _factory.WithDbContextAsync(db => db.Set<ExternalCaseJson>().AsNoTracking().SingleAsync(x => x.CaseId == secondCase.Id && x.ProfileId == profile, Ct))).WrittenOn
            .Should().Be(secondWritten.WrittenOn, "the unchanged case was not written again");
        await DriveRetireAsync(client, profile);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Import_ARowAlreadyMovedIntoDrive_KeepsItsProfileOnAReImport_AndWritesNothing()
    {
        var (group, @case, owner) = await SmallGroupAsync();
        var image = LegacyMySql.NextId();
        await _content.AddObjectAsync(image, "image", group, @case, owner, LegacyContent.ImageData("moved.jpg", "image/jpeg"), Ct);
        var client = await DeveloperAdminAsync();
        await ImportAsync(client, group);
        var profile = await DriveProfileForAsync(client, group);
        var bytes = TestContent.ImageBytes(MagickFormat.Jpeg);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        // What move-legacy-images leaves: the row was placed on the share, then moved into the Drive profile.
        await _factory.SaveAsync(db =>
        {
            var row = db.CaseImages.Single(i => db.CaseDocuments.Any(d => d.Id == i.Id && d.LegacyId == image));
            row.PlaceOnShare(image, bytes.Length, FileSettings.LegacyImagesProfile).IsSuccess.Should().BeTrue();
            row.MarkMoved(bytes.Length, profile, hash).IsSuccess.Should().BeTrue();
        }, Ct);
        _fixture.Images.Add(image, bytes);
        var fake = _factory.Services.GetRequiredService<FakeDrive>();
        var uploads = fake.Calls("upload");

        var second = await ImportAsync(client, group);

        var row = await ImageOfAsync(image);
        (row.ImportStatus, row.StorageProfileId, row.ContentHash).Should().Be((LegacyImageStatus.Moved, profile, hash));
        fake.Calls("upload").Should().Be(uploads, "a moved row is not copied again");
        second.Counts.Should().Contain(c => c.Kind == "Image" && c.Outcome == LegacyRowOutcome.Unchanged);
        await DriveRetireAsync(client, profile);
    }
}
