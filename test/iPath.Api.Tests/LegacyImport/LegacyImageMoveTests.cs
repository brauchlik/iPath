using iPath.Api.Tests.Infrastructure;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.LegacyImport;

// MV1: the move job, on a temporary folder of tiny synthetic files. Never a real share, path or database.
internal static class MoveScenes
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Guid> OnShareAsync(this LegacyShareScene scene, int legacyId, byte[]? content = null)
    {
        scene.Put(legacyId, content ?? LegacyShareScene.Jpeg());
        var id = await scene.AddPlaceholderAsync(legacyId);
        await scene.RunAsync();
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        return id;
    }

    public static LegacyImageMove Move(this LegacyShareScene scene) => scene.Host.Services.GetRequiredService<LegacyImageMove>();

    public static Task<LegacyImageMoveReport> RunMoveAsync(this LegacyShareScene scene, LegacyImageMoveRequest? request = null, List<string>? progress = null) =>
        scene.Move().RunAsync(request ?? new LegacyImageMoveRequest(), line => progress?.Add(line), Ct);

    public static LegacyImageMove MoveWith(this LegacyShareScene scene, IBlobStorage blobs) =>
        new(scene.Host.Services.GetRequiredService<IServiceScopeFactory>(), blobs, scene.Host.Services.GetRequiredService<FileSettings>(), scene.Host.Time, NullLogger<LegacyImageMove>.Instance);

    public static IBlobStorage Blobs(this LegacyShareScene scene) => scene.Host.Services.GetRequiredService<IBlobStorage>();

    public static async Task<byte[]?> StoredBytesOfAsync(this LegacyShareScene scene, Guid id)
    {
        await using var stream = await scene.Blobs().OpenReadAsync(scene.Blobs().DefaultProfileId, CaseImage.BlobKeyFor(scene.CaseId, id), Ct);
        if (stream is null)
        {
            return null;
        }

        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    public static Task<long> StoredTotalAsync(this LegacyShareScene scene) =>
        scene.Host.WithDbContextAsync(db => db.CaseImages.Where(i => i.CaseId == scene.CaseId).InStore().SumAsync(i => i.Size, Ct));

    public static async Task<T> PumpAsync<T>(this FakeTimeProvider time, Task<T> run)
    {
        while (!run.IsCompleted)
        {
            time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(5, Ct);
        }

        return await run;
    }
}

// Wraps the real storage to watch, break or interrupt writes.
internal sealed class SpyBlobStorage(IBlobStorage inner) : IBlobStorage
{
    public int Writes { get; private set; }

    public Func<string, Task>? AfterWrite { get; set; }

    public string DefaultProfileId => inner.DefaultProfileId;

    public IReadOnlyCollection<string> ProfileIds => inner.ProfileIds;

    public bool IsReadOnly(string profileId) => inner.IsReadOnly(profileId);

    public async Task<StoredBlob> WriteAsync(string key, Stream content, CancellationToken ct)
    {
        Writes++;
        var written = await inner.WriteAsync(key, content, ct);
        if (AfterWrite is { } after)
        {
            await after(key);
        }

        return written;
    }

    public int ShareOpens { get; private set; }

    public Action<int>? OnShareOpen { get; set; }

    public long ShareBytesRead { get; private set; }

    public async Task<Stream?> OpenReadAsync(string profileId, string key, CancellationToken ct)
    {
        if (profileId != FileSettings.LegacyImagesProfile)
        {
            return await inner.OpenReadAsync(profileId, key, ct);
        }

        OnShareOpen?.Invoke(++ShareOpens);
        var stream = await inner.OpenReadAsync(profileId, key, ct);
        return stream is null ? null : new CountingStream(stream, read => ShareBytesRead += read);
    }

    public Task DeleteAsync(string profileId, string key, CancellationToken ct) => inner.DeleteAsync(profileId, key, ct);
}

public abstract class LegacyImageMoveRowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_OneOnShareRow_CopiesIntoTheStoreAndMarksMovedInOneStep()
    {
        await using var scene = await LegacyShareScene.CreateAsync(Create);
        var png = LegacyShareScene.Png();
        var id = await scene.OnShareAsync(1001, png);
        var before = scene.Snapshot();
        var storedBefore = await scene.StoredTotalAsync();

        var report = await scene.RunMoveAsync();

        var image = await scene.ImageAsync(id);
        (image.ImportStatus, image.StorageProfileId, image.BlobKey, image.Size, image.ContentType)
            .Should().Be((LegacyImageStatus.Moved, scene.Blobs().DefaultProfileId, CaseImage.BlobKeyFor(scene.CaseId, id), (long)png.Length, "image/jpeg"));
        image.ContentHash.Should().Be(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(png)));
        (await scene.StoredBytesOfAsync(id)).Should().Equal(png);
        (report.Rows, report.Moved, report.MovedBytes, report.Stop).Should().Be((1, 1, (long)png.Length, LegacyImageMoveStop.None));
        (await scene.StoredTotalAsync()).Should().Be(storedBefore + png.Length, "a move raises the stored bytes by the file size");
        scene.Snapshot().Should().Equal(before, "the share is only ever read");
    }
}

public sealed class SqliteLegacyImageMoveRowTests : LegacyImageMoveRowTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresLegacyImageMoveRowTests : LegacyImageMoveRowTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings };
}

public sealed class LegacyImageMoveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<LegacyShareScene> SceneAsync() => LegacyShareScene.CreateAsync(settings => new SqliteApiFactory { ExtraSettings = settings });

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_AfterAStop_ContinuesWithTheRowsLeft()
    {
        await using var scene = await SceneAsync();
        var ids = new[] { await scene.OnShareAsync(1001), await scene.OnShareAsync(1002), await scene.OnShareAsync(1003) };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var spy = new SpyBlobStorage(scene.Blobs()) { AfterWrite = _ => cancel.CancelAsync() };

        var first = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, cancel.Token);

        (first.Moved, first.Stop).Should().Be((1, LegacyImageMoveStop.Cancelled), "Ctrl+C stops after the current file");
        (await scene.ImageAsync(ids[0])).ImportStatus.Should().Be(LegacyImageStatus.Moved);
        (await scene.ImageAsync(ids[1])).ImportStatus.Should().Be(LegacyImageStatus.OnShare);

        var second = await scene.RunMoveAsync();

        (second.Rows, second.Moved, second.Stop).Should().Be((2, 2, LegacyImageMoveStop.None));
        foreach (var id in ids)
        {
            (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.Moved);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_CancelledDuringAByteThrottleWait_StopsPromptlyAndKeepsNothing()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = scene.Move().RunAsync(new LegacyImageMoveRequest(MaxBytesPerMinute: 6L * jpeg.Length), _ => { }, cancel.Token);
        await Task.Delay(500, Ct);
        run.IsCompleted.Should().BeFalse("the fake clock never reaches the end of the wait");
        await cancel.CancelAsync();
        var report = await run.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        report.Stop.Should().Be(LegacyImageMoveStop.Cancelled);
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        (await scene.StoredBytesOfAsync(id)).Should().BeNull("the half-finished copy is removed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_FileOfAnotherSizeThanRecorded_StaysOnShareWithNoBlob()
    {
        await using var scene = await SceneAsync();
        var id = await scene.OnShareAsync(1001);
        scene.Put(1001, [.. LegacyShareScene.Jpeg(), 0, 0, 0]);

        var report = await scene.RunMoveAsync();

        (report.Moved, report.SizeMismatch).Should().Be((0, 1));
        var image = await scene.ImageAsync(id);
        (image.ImportStatus, image.ContentHash).Should().Be((LegacyImageStatus.OnShare, (string?)null));
        (await scene.StoredBytesOfAsync(id))
            .Should().BeNull("the blob this run wrote is removed again");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ShareFileMuchLargerThanRecorded_IsAbortedEarlyAndNothingKept()
    {
        await using var scene = await SceneAsync();
        var id = await scene.OnShareAsync(1001);
        scene.Put(1001, new byte[8 * 1024 * 1024]);
        var spy = new SpyBlobStorage(scene.Blobs());

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        (report.Moved, report.SizeMismatch).Should().Be((0, 1));
        spy.ShareBytesRead.Should().BeLessThan(1024 * 1024, "the copy stops soon after the recorded size is passed");
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        (await scene.StoredBytesOfAsync(id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_TargetWriteFails_RowStaysOnShare_NoBlobLeft_RunStops()
    {
        await using var scene = await SceneAsync();
        var first = await scene.OnShareAsync(1001);
        var second = await scene.OnShareAsync(1002);
        var spy = new SpyBlobStorage(scene.Blobs()) { AfterWrite = _ => throw new IOException("There is not enough space on the disk.") };

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        (report.Moved, report.Stop, spy.Writes).Should().Be((0, LegacyImageMoveStop.WriteFailed, 1), "the second row is not even tried");
        report.Stopped.Should().BeTrue();
        foreach (var id in new[] { first, second })
        {
            var image = await scene.ImageAsync(id);
            image.ImportStatus.Should().Be(LegacyImageStatus.OnShare);
            image.ContentHash.Should().BeNull();
            (await scene.Blobs().OpenReadAsync(scene.Blobs().DefaultProfileId, CaseImage.BlobKeyFor(scene.CaseId, id), Ct)).Should().BeNull();
        }

        report.ToText().Should().Contain("write").And.NotContain("disk.");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_SaveThrowsAfterTheDatabaseCommitted_TheMovedRowKeepsItsBlob()
    {
        var lostAck = new ThrowAfterSaveInterceptor();
        await using var scene = await LegacyShareScene.CreateAsync(settings => new SqliteApiFactory
        {
            ExtraSettings = settings,
            ExtraServices = services => services.AddSingleton<IInterceptor>(lostAck),
        });
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        lostAck.Armed = true;

        var report = await scene.RunMoveAsync();

        lostAck.Fired.Should().BeTrue("the save really ran and committed before it threw");
        report.Stop.Should().Be(LegacyImageMoveStop.WriteFailed);
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.Moved);
        (await scene.StoredBytesOfAsync(id)).Should().Equal(jpeg, "a Moved row must never be left without its blob");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_SaveThrowsBeforeAnythingCommitted_TheBlobIsStillLeftInPlace()
    {
        var failing = new ThrowAfterSaveInterceptor();
        await using var scene = await LegacyShareScene.CreateAsync(settings => new SqliteApiFactory
        {
            ExtraSettings = settings,
            ExtraServices = services => services.AddSingleton<IInterceptor>(failing),
        });
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        failing.ArmedBefore = true;

        var report = await scene.RunMoveAsync();

        failing.Fired.Should().BeTrue();
        report.Stop.Should().Be(LegacyImageMoveStop.WriteFailed);
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        (await scene.StoredBytesOfAsync(id)).Should().Equal(jpeg, "once a save was attempted the blob is never deleted; the sweep handles it");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ReusedBlobDisappearsDuringTheProbe_IsWrittenAgainNeverMovedWithoutABlob()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        var key = CaseImage.BlobKeyFor(scene.CaseId, id);
        await scene.Blobs().WriteAsync(key, new MemoryStream(jpeg), Ct);
        var path = new LocalFolderBlobStore(scene.Host.Services.GetRequiredService<FileSettings>().Profiles[scene.Blobs().DefaultProfileId]).PathOf(key);
        var spy = new SpyBlobStorage(scene.Blobs()) { OnShareOpen = n => File.Delete(path) };

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        (report.Moved, report.Reused, spy.Writes).Should().Be((1, 0, 1), "the sweep took the blob while the share file was read: the file is copied again");
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.Moved);
        (await scene.StoredBytesOfAsync(id)).Should().Equal(jpeg);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ImportLockLost_StopsTheRunAndMovesNothingMore()
    {
        await using var scene = await SceneAsync();
        var id = await scene.OnShareAsync(1001);
        var lost = new FakeLock { IsHeld = false };

        var report = await scene.Move().RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct, lost);

        (report.Moved, report.Stop).Should().Be((0, LegacyImageMoveStop.LockLost));
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        report.ToText().Should().Contain("import lock was lost");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_TargetBlobAlreadyThereWithTheSameHash_OnlyTheRowIsUpdated()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        await scene.Blobs().WriteAsync(CaseImage.BlobKeyFor(scene.CaseId, id), new MemoryStream(jpeg), Ct);
        var spy = new SpyBlobStorage(scene.Blobs());

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        (report.Moved, report.Reused, spy.Writes).Should().Be((1, 1, 0));
        var image = await scene.ImageAsync(id);
        (image.ImportStatus, image.Size).Should().Be((LegacyImageStatus.Moved, (long)jpeg.Length));
        (await scene.StoredBytesOfAsync(id)).Should().Equal(jpeg);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ReusedOldBlob_IsMadeYoungAgainSoTheOrphanSweepLeavesIt()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        await scene.Blobs().WriteAsync(CaseImage.BlobKeyFor(scene.CaseId, id), new MemoryStream(jpeg), Ct);
        var settings = scene.Host.Services.GetRequiredService<FileSettings>();
        var path = new LocalFolderBlobStore(settings.Profiles[scene.Blobs().DefaultProfileId]).PathOf(CaseImage.BlobKeyFor(scene.CaseId, id));
        var now = scene.Host.Time.GetUtcNow().UtcDateTime;
        File.SetLastWriteTimeUtc(path, now.AddDays(-3));

        var report = await scene.RunMoveAsync();

        report.Reused.Should().Be(1);
        (now - File.GetLastWriteTimeUtc(path)).Should().BeLessThan(TimeSpan.FromMinutes(1));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ReusedBlobOfAnHourAgo_IsRefreshedRightBeforeTheCommit()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        var key = CaseImage.BlobKeyFor(scene.CaseId, id);
        await scene.Blobs().WriteAsync(key, new MemoryStream(jpeg), Ct);
        var path = new LocalFolderBlobStore(scene.Host.Services.GetRequiredService<FileSettings>().Profiles[scene.Blobs().DefaultProfileId]).PathOf(key);
        var now = scene.Host.Time.GetUtcNow().UtcDateTime;
        File.SetLastWriteTimeUtc(path, now.AddHours(-1));

        var report = await scene.RunMoveAsync();

        report.Reused.Should().Be(1);
        (now - File.GetLastWriteTimeUtc(path)).Should().BeLessThan(TimeSpan.FromMinutes(1), "younger than two hours is not skipped just before the commit");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_FailedCopyWhileAnotherRunMovedTheRow_LeavesTheBlobTheOtherRunCommitted()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        scene.Put(1001, jpeg[..^3]);
        var spy = new SpyBlobStorage(scene.Blobs())
        {
            OnShareOpen = _ => scene.Host.SaveAsync(
                db => db.CaseImages.Single(i => i.Id == id).MarkMoved(jpeg.Length, scene.Blobs().DefaultProfileId, new string('c', 64)),
                Ct).GetAwaiter().GetResult(),
        };

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        report.SizeMismatch.Should().Be(1);
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.Moved);
        (await scene.StoredBytesOfAsync(id)).Should().NotBeNull("the row is Moved, so its blob is not this run's to delete");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_TargetBlobAlreadyThereWithOtherBytes_IsReplacedByTheShareFile()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var id = await scene.OnShareAsync(1001, jpeg);
        await scene.Blobs().WriteAsync(CaseImage.BlobKeyFor(scene.CaseId, id), new MemoryStream([1, 2, 3]), Ct);

        var report = await scene.RunMoveAsync();

        (report.Moved, report.Reused).Should().Be((1, 0));
        (await scene.StoredBytesOfAsync(id)).Should().Equal(jpeg);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_FilesPerMinuteLimit_WaitsOnTheFakeClock()
    {
        await using var scene = await SceneAsync();
        for (var i = 1; i <= 3; i++)
        {
            await scene.OnShareAsync(1000 + i);
        }

        var start = scene.Host.Time.GetUtcNow();
        var report = await scene.Host.Time.PumpAsync(scene.RunMoveAsync(new LegacyImageMoveRequest(MaxFilesPerMinute: 60)));

        report.Moved.Should().Be(3);
        (scene.Host.Time.GetUtcNow() - start).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(2.3));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_BytesPerMinuteLimit_WaitsOnTheFakeClock()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        for (var i = 1; i <= 3; i++)
        {
            await scene.OnShareAsync(1000 + i, jpeg);
        }

        var start = scene.Host.Time.GetUtcNow();
        var report = await scene.Host.Time.PumpAsync(scene.RunMoveAsync(new LegacyImageMoveRequest(MaxBytesPerMinute: 60L * jpeg.Length)));

        report.Moved.Should().Be(3);
        (scene.Host.Time.GetUtcNow() - start).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(2.3));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_StopAfter_StopsOnTheClockAndLeavesTheRest()
    {
        await using var scene = await SceneAsync();
        for (var i = 1; i <= 3; i++)
        {
            await scene.OnShareAsync(1000 + i);
        }

        var report = await scene.Host.Time.PumpAsync(scene.RunMoveAsync(new LegacyImageMoveRequest(MaxFilesPerMinute: 1, StopAfter: TimeSpan.FromSeconds(30))));

        (report.Moved, report.Stop).Should().Be((1, LegacyImageMoveStop.TimeUp));
        (await scene.Host.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.ImportStatus == LegacyImageStatus.OnShare, Ct))).Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ShareGoneBeforeTheRun_StopsAndMarksNothingMissing()
    {
        await using var scene = await SceneAsync();
        var id = await scene.OnShareAsync(1001);
        Directory.Delete(scene.Share, recursive: true);

        var report = await scene.RunMoveAsync();

        (report.Moved, report.Stop).Should().Be((0, LegacyImageMoveStop.ShareLost));
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        report.ToText().Should().NotContain(scene.Share);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ShareLostDuringTheRun_StopsAndTheRestStaysOnShare()
    {
        await using var scene = await SceneAsync();
        var ids = new[] { await scene.OnShareAsync(1001), await scene.OnShareAsync(1002) };
        var spy = new SpyBlobStorage(scene.Blobs())
        {
            OnShareOpen = n =>
            {
                if (n == 2)
                {
                    Directory.Delete(scene.Share, recursive: true);
                }
            },
        };

        var report = await scene.MoveWith(spy).RunAsync(new LegacyImageMoveRequest(), _ => { }, Ct);

        (report.Moved, report.Stop).Should().Be((1, LegacyImageMoveStop.ShareLost));
        (await scene.ImageAsync(ids[1])).ImportStatus.Should().Be(LegacyImageStatus.OnShare, "a lost share is not a missing file");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_OnShareRowOfAFileDocument_IsMovedLikeAnImage()
    {
        await using var scene = await SceneAsync();
        var bytes = "a plain text file"u8.ToArray();
        scene.Put(2001, bytes);
        var id = await scene.AddFilePlaceholderAsync(2001);
        await scene.RunAsync();
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);

        var report = await scene.RunMoveAsync();

        report.Moved.Should().Be(1);
        var file = await scene.ImageAsync(id);
        (file.ImportStatus, file.Size, file.ContentType).Should().Be((LegacyImageStatus.Moved, (long)bytes.Length, "text/plain"));
        (await scene.StoredBytesOfAsync(id)).Should().Equal(bytes);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_OnlyOnShareRowsAreTouched()
    {
        await using var scene = await SceneAsync();
        var onShare = await scene.OnShareAsync(1001);
        var done = await scene.OnShareAsync(1002);
        await scene.RunMoveAsync(new LegacyImageMoveRequest(Limit: 1));
        scene.Put(1003, LegacyShareScene.Garbage());
        scene.Put(1004, LegacyShareScene.Jpeg());
        var (conversion, missing, notChecked) = (await scene.AddPlaceholderAsync(1003), await scene.AddPlaceholderAsync(1005), await scene.AddPlaceholderAsync(1004));
        await scene.RunAsync(sniff: true);
        (await scene.ImageAsync(conversion)).ImportStatus.Should().Be(LegacyImageStatus.NeedsConversion);
        (await scene.ImageAsync(missing)).ImportStatus.Should().Be(LegacyImageStatus.Missing);
        (await scene.ImageAsync(notChecked)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
        var alreadyMoved = (await scene.ImageAsync(onShare)).ImportStatus == LegacyImageStatus.Moved ? onShare : done;
        var before = await scene.ImageAsync(alreadyMoved);

        var report = await scene.RunMoveAsync();

        report.Rows.Should().Be(2, "the one still on the share and the new one; Moved, Missing and NeedsConversion are skipped");
        (await scene.ImageAsync(conversion)).ImportStatus.Should().Be(LegacyImageStatus.NeedsConversion);
        (await scene.ImageAsync(missing)).ImportStatus.Should().Be(LegacyImageStatus.Missing);
        (await scene.ImageAsync(alreadyMoved)).ContentHash.Should().Be(before.ContentHash);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_LimitAndConcurrency_MoveExactlyTheAskedRows()
    {
        await using var scene = await SceneAsync();
        for (var i = 1; i <= 7; i++)
        {
            await scene.OnShareAsync(1000 + i);
        }

        var limited = await scene.RunMoveAsync(new LegacyImageMoveRequest(Limit: 3));
        var rest = await scene.RunMoveAsync(new LegacyImageMoveRequest(Concurrency: 4));

        (limited.Moved, limited.LimitReached).Should().Be((3, true));
        (rest.Moved, rest.Totals.GetValueOrDefault(LegacyImageStatus.Moved)).Should().Be((4, 7));
        (await scene.StoredTotalAsync()).Should().BeGreaterThan(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_ByGroup_OnlyThatLegacyGroupsRows()
    {
        await using var scene = await SceneAsync();
        var id = await scene.OnShareAsync(1001);
        await scene.Host.WithDbContextAsync(async db =>
        {
            var group = (await db.Cases.SingleAsync(c => c.Id == scene.CaseId, Ct)).GroupId;
            return await db.Groups.Where(g => g.Id == group).ExecuteUpdateAsync(s => s.SetProperty(g => g.LegacyId, 77), Ct);
        });

        var other = await scene.RunMoveAsync(new LegacyImageMoveRequest(LegacyGroupId: 78));
        var matching = await scene.RunMoveAsync(new LegacyImageMoveRequest(LegacyGroupId: 77));

        (other.Rows, matching.Moved).Should().Be((0, 1));
        (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.Moved);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Estimate_CountsOnShareRowsAndBytes_WritesNothing()
    {
        await using var scene = await SceneAsync();
        var jpeg = LegacyShareScene.Jpeg();
        var ids = new[] { await scene.OnShareAsync(1001, jpeg), await scene.OnShareAsync(1002, jpeg) };
        var before = scene.Snapshot();

        var report = await scene.RunMoveAsync(new LegacyImageMoveRequest(Estimate: true));

        (report.Rows, report.Bytes, report.Moved).Should().Be((2, 2L * jpeg.Length, 0));
        foreach (var id in ids)
        {
            (await scene.ImageAsync(id)).ImportStatus.Should().Be(LegacyImageStatus.OnShare);
            (await scene.Blobs().OpenReadAsync(scene.Blobs().DefaultProfileId, CaseImage.BlobKeyFor(scene.CaseId, id), Ct)).Should().BeNull();
        }

        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Move_Output_CarriesNoFileNamesOrPaths()
    {
        await using var scene = await SceneAsync();
        await scene.OnShareAsync(1001);
        await scene.OnShareAsync(2001);
        var progress = new List<string>();

        var report = await scene.RunMoveAsync(progress: progress);

        var output = string.Join('\n', progress.Append(report.ToText()));
        output.Should().NotContain(scene.Share).And.NotContain(Path.GetFileName(scene.Share)).And.NotContain(".data").And.NotContain("placeholder.jpg");
        scene.Host.Logs.Events.Select(e => e.RenderMessage()).Should().NotContain(m => m.Contains(".data", StringComparison.Ordinal) || m.Contains(scene.Share, StringComparison.Ordinal));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(60, 60, 1.0)]
    [InlineData(120, 60, 0.5)]
    public async Task TokenBucket_Take_WaitsForTheRate(double perMinute, double burstPerMinute, double secondsPerTake)
    {
        var time = new FakeTimeProvider(ApiFactory.StartTime);
        var bucket = new TokenBucket(perMinute / 60, burstPerMinute / 60, time);
        var start = time.GetUtcNow();

        var run = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                await bucket.TakeAsync(1, Ct);
            }
        }, Ct);
        await time.PumpAsync(run.ContinueWith(_ => 0, Ct));

        (time.GetUtcNow() - start).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(3 * secondsPerTake)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds((3 * secondsPerTake) + 0.3));
    }
}

// The save has run and committed; the caller still sees an exception, as when the connection drops on the commit acknowledgement.
internal sealed class ThrowAfterSaveInterceptor : SaveChangesInterceptor
{
    public bool Armed { get; set; }

    public bool Fired { get; private set; }

    public bool ArmedBefore { get; set; }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (ArmedBefore)
        {
            (ArmedBefore, Fired) = (false, true);
            throw new IOException("The connection was lost before the save.");
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (Armed)
        {
            (Armed, Fired) = (false, true);
            throw new IOException("The connection was lost after the commit.");
        }

        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }
}

internal sealed class CountingStream(Stream inner, Action<int> counted) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await inner.ReadAsync(buffer, cancellationToken);
        counted(read);
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class FakeLock : iPath.Infrastructure.LegacyImport.IImportLockHandle
{
    public bool IsHeld { get; set; } = true;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
