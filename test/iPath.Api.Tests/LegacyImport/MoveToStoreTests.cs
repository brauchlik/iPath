using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Files;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using iPath.Infrastructure.Files.Drive;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// STORE3: one copy engine, two sources. move-legacy-images into a Google Drive profile (fake Drive behind the real client library): the placement comes from the
// live case at move time, the daily budget and a quota refusal end a run cleanly and a re-run continues, the share is never touched. move-blobs (profile to
// profile): copy, verify size and SHA-256, switch the row, delete the source only when asked; a duplicate left by a crash is finished; a changed source is
// never switched to; dry run; filters. All synthetic files on temporary folders.
public abstract class MoveToStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    private sealed record Drive(FakeDrive Fake, string Profile);

    private async Task<(LegacyShareScene Scene, Drive Drive)> SceneAsync(bool share = true)
    {
        var scene = await LegacyShareScene.CreateAsync(Create, share);
        var fake = scene.Host.Services.GetRequiredService<FakeDrive>();
        var id = $"drive-{Guid.NewGuid():N}"[..20];
        var version = JsonNode.Parse(await scene.Client.GetStringAsync("/api/admin/storage", Ct))!["version"]!.GetValue<string>();
        var saved = await scene.Client.PutAsJsonAsync($"/api/admin/storage/profiles/{id}", new
        {
            version,
            type = "GoogleDrive",
            fields = new { userToActAs = "storage@example.org", rootFolderId = fake.NewRoot(), writeCaseJson = "false" },
            secret = """{"type":"service_account","client_email":"fake@fake-project.iam.gserviceaccount.com","private_key":"-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\n"}""",
        }, Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        return (scene, new Drive(fake, id));
    }

    private static async Task<string> FolderOfAsync(LegacyShareScene scene, Guid caseId)
    {
        var home = await scene.Host.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new { c.Title, c.EnteredOn, GroupName = g.Name, g.CommunityId })
            .Join(db.Communities, x => x.CommunityId, m => m.Id, (x, m) => new { x.Title, x.EnteredOn, x.GroupName, CommunityName = m.Name }).SingleAsync(Ct));
        return $"{DriveNames.Safe(home.CommunityName, "x")}/{DriveNames.Safe(home.GroupName, "x")}/{home.EnteredOn.UtcDateTime:yyyy-MM-dd} - {DriveNames.Safe(home.Title, "x")}";
    }

    private static Task RetitleAsync(LegacyShareScene scene, Guid caseId, string title) =>
        scene.Host.SaveAsync(db => db.Cases.Single(c => c.Id == caseId).Edit(title, null, null, null, scene.Host.Time.GetUtcNow()), Ct);

    private static LegacyImageMoveRequest To(Drive drive, int? limit = null, long maxBytesPerDay = 0) => new(TargetProfile: drive.Profile, Limit: limit, MaxBytesPerDay: maxBytesPerDay);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Legacy_IntoDrive_PlacedByTheLiveCase_RowMoved_ShareNeverTouched()
    {
        var (scene, drive) = await SceneAsync();
        await using var _ = scene;
        var id = await scene.OnShareAsync(1001);
        await RetitleAsync(scene, scene.CaseId, "Renamed after the import");
        var before = scene.Snapshot();
        var jpeg = LegacyShareScene.Jpeg();

        var report = await scene.RunMoveAsync(To(drive) with { DeleteSource = true });

        var image = await scene.ImageAsync(id);
        (image.ImportStatus, image.StorageProfileId, image.Size, image.BlobKey).Should().Be((LegacyImageStatus.Moved, drive.Profile, (long)jpeg.Length, CaseImage.BlobKeyFor(scene.CaseId, id)));
        drive.Fake.Read($"{await FolderOfAsync(scene, scene.CaseId)}/placeholder.jpg").Should().Equal(jpeg, "the folder carries the title of the live case, not the one at import");
        drive.Fake.Paths().Should().Contain(p => p.Contains("Renamed after the import", StringComparison.Ordinal));
        (report.Moved, report.RowsLeft, report.Stop).Should().Be((1, 0, LegacyImageMoveStop.None));
        report.Totals.GetValueOrDefault(LegacyImageStatus.OnShare).Should().Be(0, "the OnShare count shrinks");
        scene.Snapshot().Should().Equal(before, "the share is read only: no write, no deletion, whatever the flags say");
        (await scene.Blobs().OpenReadAsync(drive.Profile, CaseImage.BlobKeyFor(scene.CaseId, id), Ct)).Should().NotBeNull();
        report.ToText().Should().Contain("Progress:").And.Contain("Nothing is left");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Legacy_IntoDrive_BudgetEndsARunCleanly_AndTheNextDayContinues()
    {
        var (scene, drive) = await SceneAsync();
        await using var _ = scene;
        var size = LegacyShareScene.Jpeg().Length;
        foreach (var legacyId in new[] { 1001, 1002, 1003 })
        {
            await scene.OnShareAsync(legacyId);
        }

        var first = await scene.RunMoveAsync(To(drive, maxBytesPerDay: (2 * size) + (size / 2)));

        (first.Moved, first.Stop, first.RowsLeft, first.BytesLeft).Should().Be((2, LegacyImageMoveStop.BudgetReached, 1, size));
        first.Stopped.Should().BeFalse("the budget is the normal end of a day's run");
        first.RunAgainAfter.Should().BeCloseTo(scene.Host.Time.GetUtcNow() + TimeSpan.FromHours(24), TimeSpan.FromMinutes(1));
        first.ToText().Should().Contain("Next run: run the command again after");
        var sameDay = await scene.RunMoveAsync(To(drive, maxBytesPerDay: (2 * size) + (size / 2)));
        (sameDay.Moved, sameDay.Stop).Should().Be((0, LegacyImageMoveStop.BudgetReached), "the bytes of the last 24 hours count, also those of an earlier run");

        scene.Host.Time.Advance(TimeSpan.FromHours(25));
        var next = await scene.RunMoveAsync(To(drive, maxBytesPerDay: (2 * size) + (size / 2)));

        (next.Moved, next.Stop, next.RowsLeft, next.Totals[LegacyImageStatus.Moved]).Should().Be((1, LegacyImageMoveStop.None, 0, 3));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Legacy_IntoDrive_StopAfterNFilesAndReRun_EndsInTheStateOfOneFullRun()
    {
        var (scene, drive) = await SceneAsync();
        await using var _ = scene;
        foreach (var legacyId in new[] { 1001, 1002, 1003, 1004 })
        {
            await scene.OnShareAsync(legacyId);
        }

        var first = await scene.RunMoveAsync(To(drive, limit: 2));
        var second = await scene.RunMoveAsync(To(drive));

        (first.Moved, first.LimitReached, first.RowsLeft).Should().Be((2, true, 2));
        (second.Moved, second.RowsLeft, second.Stop).Should().Be((2, 0, LegacyImageMoveStop.None));
        var rows = await scene.Host.WithDbContextAsync(db => db.CaseImages.AsNoTracking().Where(i => i.CaseId == scene.CaseId).ToListAsync(Ct));
        rows.Should().OnlyContain(i => i.ImportStatus == LegacyImageStatus.Moved && i.StorageProfileId == drive.Profile);
        drive.Fake.Paths().Count(p => p.Contains("placeholder", StringComparison.Ordinal)).Should().Be(4, "four files in Drive, none twice");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Legacy_IntoDrive_QuotaRefusalStopsCleanlyWithoutHammering_AndTheReRunFinishes()
    {
        var (scene, drive) = await SceneAsync();
        await using var _ = scene;
        foreach (var legacyId in new[] { 1001, 1002, 1003 })
        {
            await scene.OnShareAsync(legacyId);
        }

        drive.Fake.Fail("upload", HttpStatusCode.Forbidden, "storageQuotaExceeded");
        var refused = await scene.RunMoveAsync(To(drive));

        (refused.Moved, refused.Stop, refused.RowsLeft).Should().Be((0, LegacyImageMoveStop.QuotaReached, 3));
        drive.Fake.Calls("upload").Should().BeLessThanOrEqualTo(2, "it stops at the first refusal instead of trying every file");
        drive.Fake.FileCount().Should().Be(0);
        refused.RunAgainAfter.Should().NotBeNull();
        (await scene.Host.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.ImportStatus == LegacyImageStatus.OnShare, Ct))).Should().Be(3, "every row stays on the share");

        drive.Fake.ClearFaults();
        var done = await scene.RunMoveAsync(To(drive));

        (done.Moved, done.RowsLeft).Should().Be((3, 0));
    }

    private async Task<(Guid CaseId, Guid ImageId, byte[] Bytes)> StoredLocallyAsync(LegacyShareScene scene, Guid? caseId = null, string name = "slide.png")
    {
        var bytes = LegacyShareScene.Png();
        var image = await scene.Host.AddImageAsync(caseId ?? scene.CaseId, 0, name, "image/png", [.. bytes, .. Guid.NewGuid().ToByteArray()], Ct);
        return (image.CaseId, image.Id, bytes);
    }

    private static LegacyImageMoveRequest Blobs(Drive drive, string from, bool delete = false, Guid? caseId = null, Guid? groupId = null, Guid? communityId = null, bool dry = false) =>
        new(Estimate: dry, TargetProfile: drive.Profile, MaxBytesPerDay: 0, Kind: MoveKind.Blobs, FromProfile: from, DeleteSource: delete, CaseId: caseId, GroupId: groupId, CommunityId: communityId);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blobs_CopyVerifySwitch_TheSourceStaysUnlessAskedToDelete()
    {
        var (scene, drive) = await SceneAsync(share: false);
        await using var _ = scene;
        var local = scene.Blobs().DefaultProfileId;
        await StoredLocallyAsync(scene);
        await StoredLocallyAsync(scene, name: "other.png");

        var first = await scene.Host.Services.GetRequiredService<LegacyImageMove>().RunAsync(Blobs(drive, local, caseId: scene.CaseId) with { Limit = 1 }, _ => { }, Ct);

        first.Moved.Should().Be(1);
        var row = await scene.Host.WithDbContextAsync(db => db.CaseImages.AsNoTracking().Where(i => i.CaseId == scene.CaseId).OrderBy(i => i.Id).ToListAsync(Ct));
        var moved = row.Single(i => i.StorageProfileId == drive.Profile);
        (await scene.Blobs().OpenReadAsync(local, moved.BlobKey, Ct)).Should().NotBeNull("the source is kept by default");
        (await scene.Blobs().OpenReadAsync(drive.Profile, moved.BlobKey, Ct)).Should().NotBeNull();
        moved.ContentHash.Should().Be(row.Single(i => i.Id == moved.Id).ContentHash);

        var second = await scene.Host.Services.GetRequiredService<LegacyImageMove>().RunAsync(Blobs(drive, local, delete: true), _ => { }, Ct);

        (second.Moved, second.SourceDeleted, second.RowsLeft).Should().Be((1, 1, 0));
        var other = (await scene.Host.WithDbContextAsync(db => db.CaseImages.AsNoTracking().Where(i => i.CaseId == scene.CaseId && i.Id != moved.Id).SingleAsync(Ct)));
        other.StorageProfileId.Should().Be(drive.Profile);
        (await scene.Blobs().OpenReadAsync(local, other.BlobKey, Ct)).Should().BeNull("deleted only after the row points at the target, and only with the flag");
        (await scene.Blobs().OpenReadAsync(local, moved.BlobKey, Ct)).Should().NotBeNull("the first one was moved without the flag");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blobs_ACrashBetweenCopyAndSwitchLeavesADuplicate_TheReRunFinishesIt()
    {
        var (scene, drive) = await SceneAsync(share: false);
        await using var _ = scene;
        var local = scene.Blobs().DefaultProfileId;
        var (caseId, imageId, _) = await StoredLocallyAsync(scene);
        var key = CaseImage.BlobKeyFor(caseId, imageId);
        // What a crash after the copy leaves: the bytes are in the target, the row still names the source.
        await using (var source = await scene.Blobs().OpenReadAsync(local, key, Ct))
        {
            var placement = (await scene.Host.WithDbContextAsync(db => iPath.Application.Files.BlobPlacements.ForCaseAsync(db, caseId, "slide.png", Ct)))!.Value.Placement;
            await scene.Blobs().WriteAsync(drive.Profile, key, placement, source!, Ct);
        }

        (await scene.ImageAsync(imageId)).StorageProfileId.Should().Be(local);

        var report = await scene.Host.Services.GetRequiredService<LegacyImageMove>().RunAsync(Blobs(drive, local), _ => { }, Ct);

        (report.Moved, report.Failed).Should().Be((1, false));
        (await scene.ImageAsync(imageId)).StorageProfileId.Should().Be(drive.Profile);
        drive.Fake.Paths().Count(p => p.EndsWith("slide.png", StringComparison.Ordinal)).Should().Be(1, "a duplicate, never a second copy after the re-run");
        (await scene.Blobs().OpenReadAsync(local, key, Ct)).Should().NotBeNull("the source stays");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blobs_ASourceThatChangedSinceItWasStored_IsNeverSwitchedTo_AndTheCaseIsListed()
    {
        var (scene, drive) = await SceneAsync(share: false);
        await using var _ = scene;
        var local = scene.Blobs().DefaultProfileId;
        var (caseId, imageId, _) = await StoredLocallyAsync(scene);
        var key = CaseImage.BlobKeyFor(caseId, imageId);
        var stored = await scene.ImageAsync(imageId);
        var changed = new byte[stored.Size];
        Array.Fill(changed, (byte)7);
        await scene.Blobs().WriteAsync(local, key, new MemoryStream(changed), Ct);

        var report = await scene.Host.Services.GetRequiredService<LegacyImageMove>().RunAsync(Blobs(drive, local, delete: true), _ => { }, Ct);

        (report.HashMismatch, report.Moved, report.Failed).Should().Be((1, 0, true));
        report.FailedCases.Should().Equal(caseId);
        (await scene.ImageAsync(imageId)).StorageProfileId.Should().Be(local, "the switch was refused");
        drive.Fake.FileCount().Should().Be(0, "the copy this run made was removed");
        (await scene.Blobs().OpenReadAsync(local, key, Ct)).Should().NotBeNull("never delete a source that was not switched");
        report.ToText().Should().Contain(caseId.ToString());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Blobs_DryRunWritesNothing_FiltersSelectByCaseGroupAndCommunity_AndTheSameProfileIsRefused()
    {
        var (scene, drive) = await SceneAsync(share: false);
        await using var _ = scene;
        var local = scene.Blobs().DefaultProfileId;
        var inScene = await StoredLocallyAsync(scene);
        var communityB = await scene.Host.CreateCommunityAsync(Ct, "Other");
        var groupB = await scene.Host.CreateGroupAsync(communityB.Id, iPath.Domain.Groups.GroupMembershipMode.Own, Ct);
        var owner = await scene.Host.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == scene.CaseId).Select(c => c.OwnerId).SingleAsync(Ct));
        var caseB = await scene.Host.CreateCaseAsync(groupB.Id, owner, CaseState.Published, Ct);
        var inOther = await StoredLocallyAsync(scene, caseB.Id, "b.png");
        var move = scene.Host.Services.GetRequiredService<LegacyImageMove>();

        var dry = await move.RunAsync(Blobs(drive, local, dry: true), _ => { }, Ct);

        (dry.Estimate, dry.Rows).Should().Be((true, 2));
        drive.Fake.FileCount().Should().Be(0);
        (await scene.Host.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.StorageProfileId == local, Ct))).Should().Be(2, "nothing changed");
        (await move.RunAsync(Blobs(drive, local, dry: true, caseId: caseB.Id), _ => { }, Ct)).Rows.Should().Be(1);
        (await move.RunAsync(Blobs(drive, local, dry: true, groupId: groupB.Id), _ => { }, Ct)).Rows.Should().Be(1);
        (await move.RunAsync(Blobs(drive, local, dry: true, communityId: communityB.Id), _ => { }, Ct)).Rows.Should().Be(1);
        (await move.RunAsync(Blobs(drive, local, dry: true, communityId: Guid.NewGuid()), _ => { }, Ct)).Rows.Should().Be(0);

        var only = await move.RunAsync(Blobs(drive, local, communityId: communityB.Id), _ => { }, Ct);

        only.Moved.Should().Be(1);
        (await scene.ImageAsync(inOther.ImageId)).StorageProfileId.Should().Be(drive.Profile);
        (await scene.ImageAsync(inScene.ImageId)).StorageProfileId.Should().Be(local, "outside the filter");

        var same = await move.RunAsync(Blobs(new Drive(drive.Fake, local), local), _ => { }, Ct);
        same.Stop.Should().Be(LegacyImageMoveStop.TargetUnusable);
        var share = await move.RunAsync(Blobs(drive, FileSettings.LegacyImagesProfile), _ => { }, Ct);
        share.Stop.Should().Be(LegacyImageMoveStop.TargetUnusable, "the share is moved by move-legacy-images only");
    }
}

public sealed class SqliteMoveToStoreTests : MoveToStoreTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings, ExtraServices = DriveFakes.Register };
}

public sealed class PostgresMoveToStoreTests : MoveToStoreTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings, ExtraServices = DriveFakes.Register };
}
