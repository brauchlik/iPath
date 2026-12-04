using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using iPath.Api.Cases;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Cases;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.UploadLinks;
using iPath.Application.UploadSessions;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.UploadSessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.UploadSessions;

// UPRES1: the resumable chunked upload. The protocol (start, chunks, which chunks, complete, abort), what makes it safe (every call re-checks the owner and the right, nothing is kept on a refusal, the
// hash of every chunk and of the whole file), and that the stored file is the normal upload's. The test host runs with the smallest chunk size the setting allows (1 MiB) and an 8 MiB cap, so a file of
// a few MiB is several chunks; nothing big is sent. What depends on the clock (expiry, the sweep, a link that dies while the upload lives on) is ResumableUploadTimeTests.
public abstract class ResumableUploadTests(ApiFactory factory)
{
    internal const long Chunk = 1024 * 1024;
    private const string Title = "Confidential case title for the resumable tests";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Text.Json.JsonSerializerOptions Json = CaseAccessTests.JsonOptions;

    // Three chunks (1 MiB, 1 MiB, 0.5 MiB) through a cookie session: the file is stored once, like the normal upload stores it (kind, size, sha256, the creator's audit entry), the chunks are gone,
    // a restart (another store over the same folder) sees what the folder holds, and neither a file name nor a hash reaches a log.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_InSeveralChunksWithAShortLastOne_StoresOneFile_LikeTheNormalUpload()
    {
        var s = await SceneAsync("res-happy");
        var content = Content(2 * Chunk + Chunk / 2);
        var name = $"res-happy-{Guid.NewGuid():N}.dat";
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, name);

        started.ChunkSize.Should().Be(Chunk);
        started.ChunkCount.Should().Be(3);
        started.ExpiresOn.Should().BeCloseTo(_factory.Time.GetUtcNow().AddHours(48), TimeSpan.FromMinutes(1));
        Directory.GetDirectories(UploadsRoot).Should().Contain(SessionFolder(started.UploadId), "one folder per upload, named by the id only");
        Path.GetFileName(SessionFolder(started.UploadId)).Should().Be(started.UploadId.ToString("N"));

        for (var i = 0; i < 3; i++)
        {
            (await PutAsync(s.Owner, started.UploadId, i, Slice(content, i))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var status = await GetAsync(s.Owner, started.UploadId);
        status.Received.Should().Equal(0, 1, 2);
        status.Size.Should().Be(content.Length);
        status.ChunkSize.Should().Be(Chunk);
        new UploadSessionStore(Files(), Settings(), _factory.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<UploadSessionStore>.Instance)
            .Received((await Store().FindAsync(started.UploadId, Ct))!).Should().Equal(0, 1, 2);

        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        var file = (await complete.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        file.Kind.Should().Be(CaseDocumentKind.File);
        file.Size.Should().Be(content.Length);
        file.OriginalFileName.Should().Be(name);
        file.Sha256.Should().Be(Sha(content));
        _factory.Logs.Events.Should().NotContain(e => LogCapture.FullText(e).Contains(name) || LogCapture.FullText(e).Contains(Sha(content)), "no file name and no hash in a log");
        var stored = await s.Owner.GetByteArrayAsync($"/api/files/{file.Id}", Ct);
        stored.Should().Equal(content);
        (await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == file.Id, Ct))).CreatedBy.Should().Be(s.OwnerId.ToString());
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "Case" && e.Action == "ImageAdded" && e.ObjectId == s.Case.Id.ToString()).ToListAsync(Ct));
        audit.Should().ContainSingle().Which.UserId.Should().Be(s.OwnerId.ToString());
        Directory.GetFiles(SessionFolder(started.UploadId), "*.chunk").Should().BeEmpty("the chunks go once the file is stored");
        (await GetAsync(s.Owner, started.UploadId)).Completed.Should().BeTrue();

    }

    // Break and resume: after chunks 0 and 1 the server says what it has, complete says what is missing (and keeps the upload), the same chunk again (also at once, twice) is harmless, a chunk replaced by
    // other bytes replaces the old one, and the rest completes the file.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Resume_AskWhatIsThere_SendTheRest_SameChunkTwiceIsHarmless_ACompleteTooEarlyKeepsTheUpload()
    {
        var s = await SceneAsync("res-resume");
        var content = Content(2 * Chunk + 1000);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "resume.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GetAsync(s.Owner, started.UploadId)).Received.Should().Equal(0, 1);
        var early = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        await AccountTests.AssertProblemAsync(early, HttpStatusCode.Conflict, "Upload.Incomplete");
        (await early.Content.ReadAsStringAsync(Ct)).Should().Contain("\"missing\":1");
        (await GetAsync(s.Owner, started.UploadId)).Received.Should().Equal([0, 1], "a complete that is too early keeps the upload");

        var twice = await Task.WhenAll(PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1)), PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1)));
        twice.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NoContent);
        var other = Content(Chunk - Content(0).Length);
        (await PutAsync(s.Owner, started.UploadId, 1, other)).StatusCode.Should().Be(HttpStatusCode.NoContent, "another content with its own hash replaces the chunk");
        (await PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PutAsync(s.Owner, started.UploadId, 2, Slice(content, 2))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created);
        (await complete.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!.Sha256.Should().Be(Sha(content));
        Directory.GetFiles(SessionFolder(started.UploadId), "*.part").Should().BeEmpty("no temporary file is left");
    }

    // What a chunk may not be: a wrong hash (409, nothing kept), no or malformed hash, a wrong length, an index outside the upload, another content type. Nothing is kept for any of them.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chunk_WrongHashWrongLengthOutOfRange_AreRefused_AndNothingIsKept()
    {
        var s = await SceneAsync("res-chunk-bad");
        var content = Content(Chunk + 10);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "bad.dat");
        var first = Slice(content, 0);

        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, first, Sha(Content(5))), HttpStatusCode.Conflict, "Upload.ChunkHashMismatch");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, first, "not-a-hash"), HttpStatusCode.BadRequest, "Upload.ChunkHashInvalid");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, first, null), HttpStatusCode.BadRequest, "Upload.ChunkHashInvalid");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, first[..^1]), HttpStatusCode.BadRequest, "Upload.ChunkLengthInvalid");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 1, first), HttpStatusCode.BadRequest, "Upload.ChunkLengthInvalid");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 2, Slice(content, 1)), HttpStatusCode.BadRequest, "Upload.ChunkIndexInvalid");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, -1, first), HttpStatusCode.BadRequest, "Upload.ChunkIndexInvalid");
        using var wrongType = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{started.UploadId}/chunks/0") { Content = new ByteArrayContent(first) };
        wrongType.Content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        wrongType.Headers.Add("X-Chunk-Sha256", Sha(first));
        (await s.Owner.SendAsync(wrongType, Ct)).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType, "only application/octet-stream is accepted");

        (await GetAsync(s.Owner, started.UploadId)).Received.Should().BeEmpty();
        Directory.GetFiles(SessionFolder(started.UploadId)).Select(Path.GetFileName).Should().Equal(["manifest.json"], "only the manifest is there");
    }

    // The whole file must be the one that was announced: all chunks fine, the declared hash is another. 409, nothing stored, nothing left on disk, the quota the bytes used given back, the upload is over.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_WrongWholeFileHash_StoresNothing_LeavesNothing_GivesTheQuotaBack()
    {
        var s = await SceneAsync("res-whole");
        var content = Content(Chunk + 4096);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "whole.dat", sha: Sha(Content(77)));
        for (var i = 0; i < 2; i++)
        {
            (await PutAsync(s.Owner, started.UploadId, i, Slice(content, i))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.Conflict, "Upload.HashMismatch");

        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(0);
        BlobFiles(s.Case.Id).Should().BeEmpty("the stored file was removed again");
        Directory.Exists(SessionFolder(started.UploadId)).Should().BeFalse("a refused upload leaves nothing on disk");
        _factory.Services.GetRequiredService<UploadLedger>().Today(s.OwnerId).Should().Be(0, "the bytes of the refused upload are given back");
        await AccountTests.AssertProblemAsync(await s.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
    }

    // The start asks everything the normal upload asks, before anything is stored: the declared size against the cap, the quotas, the pending cap, the file name, the hash, the room on the disk.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Start_OverTheCap_Quota_PendingCap_BadInput_NoRoom_AreRefused_BeforeAnythingIsStored()
    {
        var s = await SceneAsync("res-start");
        var ok = Sha(Content(10));

        await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, "big.dat", 8 * Chunk + 1, ok), HttpStatusCode.BadRequest, "Image.TooLarge");
        await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, "zero.dat", 0, ok), HttpStatusCode.BadRequest, "Upload.SizeInvalid");
        await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, "hash.dat", 10, "xyz"), HttpStatusCode.BadRequest, "Upload.HashInvalid");
        await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, " ", 10, ok), HttpStatusCode.BadRequest, "Image.FileNameInvalid");
        await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, "parent.dat", 10, ok, Guid.NewGuid()), HttpStatusCode.BadRequest, "Document.ParentNotAFolderOfTheCase");
        // The temp area exists only once something has asked about room or stored a chunk, so a test that runs first may find no folder at all: nothing stored either way.
        (Directory.Exists(UploadsRoot) ? Directory.GetDirectories(UploadsRoot) : []).Where(d => Directory.GetFiles(d).Length > 0 && Owned(d, s.OwnerId)).Should().BeEmpty("nothing was stored for any refusal");

        // The pending cap is twice the upload cap (16 MiB here): two sessions of 8 MiB, the third is refused until one is aborted.
        var a = await StartOkAsync(s.Owner, s.Case.Id, size: 8 * Chunk, name: "a.dat");
        var b = await StartOkAsync(s.Owner, s.Case.Id, size: 8 * Chunk, name: "b.dat");
        var third = await PostStartAsync(s.Owner, s.Case.Id, "c.dat", 1, ok);
        await AccountTests.AssertProblemAsync(third, HttpStatusCode.RequestEntityTooLarge, "Upload.PendingLimit");
        (await s.Owner.DeleteAsync($"/api/uploads/{a.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await PostStartAsync(s.Owner, s.Case.Id, "c.dat", 1, ok)).StatusCode.Should().Be(HttpStatusCode.Created, "an aborted upload no longer counts");
        (await s.Owner.DeleteAsync($"/api/uploads/{b.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // The day's quota (100 MiB in this host): what the user has sent today plus the declared size.
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        ledger.Add(s.OwnerId, 98 * Chunk);
        var daily = await PostStartAsync(s.Owner, s.Case.Id, "daily.dat", 3 * Chunk, ok);
        await AccountTests.AssertProblemAsync(daily, HttpStatusCode.RequestEntityTooLarge, "Upload.QuotaExceeded");
        (await daily.Content.ReadAsStringAsync(Ct)).Should().Contain("daily");
        ledger.Refund(s.OwnerId, 98 * Chunk);

        // No room: the disk must keep its free space for what is declared.
        var store = Store();
        store.FreeBytesOverride = () => 0;
        try
        {
            await AccountTests.AssertProblemAsync(await PostStartAsync(s.Owner, s.Case.Id, "room.dat", 10, ok), HttpStatusCode.ServiceUnavailable, "Upload.StorageFull");
        }
        finally
        {
            store.FreeBytesOverride = null;
        }
    }

    // Complete twice is one file; after it a chunk is refused, and the status says completed with the file's id.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_Twice_IsOneFile_AndAChunkAfterwardsIsRefused()
    {
        var s = await SceneAsync("res-twice");
        var content = Content(5000);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "twice.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var first = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        var second = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created);
        var one = (await first.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        var two = (await second.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        two.Id.Should().Be(one.Id);
        two.Sha256.Should().Be(one.Sha256);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1, "no second copy");
        BlobFiles(s.Case.Id).Should().HaveCount(1);
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, content), HttpStatusCode.Conflict, "Upload.AlreadyCompleted");
        var status = await GetAsync(s.Owner, started.UploadId);
        (status.Completed, status.FileId).Should().Be((true, one.Id));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Abort_RemovesTheChunks_AndTheUploadIsGone()
    {
        var s = await SceneAsync("res-abort");
        var content = Content(Chunk + 1);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "abort.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await s.Owner.DeleteAsync($"/api/uploads/{started.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        Directory.Exists(SessionFolder(started.UploadId)).Should().BeFalse();
        await AccountTests.AssertProblemAsync(await s.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1)), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await s.Owner.DeleteAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
    }

    // Knowing an upload id is not enough: another user gets 404 for every call (the same answer as for an id that does not exist), and the owner's upload is untouched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AnotherUsersUploadId_Is404_ForEveryCall()
    {
        var s = await SceneAsync("res-owner");
        var (stranger, _) = await _factory.SignedInClientAsync("res-stranger", Ct);
        await _factory.AddMembershipAsync(s.Community, (await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.UserName!.Contains("res-stranger"), Ct))).Id, CommunityRole.Member, Ct);
        var content = Content(Chunk + 5);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "mine.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await AccountTests.AssertProblemAsync(await stranger.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await PutAsync(stranger, started.UploadId, 1, Slice(content, 1)), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await stranger.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await stranger.DeleteAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        var unknown = await stranger.GetAsync($"/api/uploads/{Guid.NewGuid()}", Ct);
        await AccountTests.AssertProblemAsync(unknown, HttpStatusCode.NotFound, "Upload.NotFound");

        (await GetAsync(s.Owner, started.UploadId)).Received.Should().Equal(0);
    }

    // The right is asked at every call, not only at the start: the owner leaves the community mid-upload, the next call answers as the normal upload would (the case is not theirs to see any more) and the
    // upload's folder is removed with it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RightLostMidUpload_TheNextCallIsRefused_AndTheFolderIsDropped()
    {
        var s = await SceneAsync("res-lost");
        var content = Content(Chunk + 5);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "lost.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == s.OwnerId)), Ct);

        (await s.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        Directory.Exists(SessionFolder(started.UploadId)).Should().BeTrue("a read deletes nothing; the write calls and the sweep do");
        (await PutAsync(s.Owner, started.UploadId, 1, Slice(content, 1))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        Directory.Exists(SessionFolder(started.UploadId)).Should().BeFalse("a call that finds the right gone drops the upload");
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(0);
    }

    // A JPEG through chunks becomes an Image exactly as the normal upload makes one: kind, content type, thumbnails.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Jpeg_ThroughChunks_IsAnImage_LikeTheNormalUpload()
    {
        var s = await SceneAsync("res-jpeg");
        var jpeg = TestContent.ImageBytes(ImageMagick.MagickFormat.Jpeg, 64, 48);
        var started = await StartOkAsync(s.Owner, s.Case.Id, jpeg, "photo.jpg");
        (await PutAsync(s.Owner, started.UploadId, 0, jpeg)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var chunked = (await (await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct)).Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        var direct = (await (await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, jpeg, "photo.jpg", "image/jpeg")).Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;

        chunked.Kind.Should().Be(CaseDocumentKind.Image).And.Be(direct.Kind);
        (chunked.ContentType, chunked.Size, chunked.Sha256, chunked.Thumbnails is not null).Should().Be((direct.ContentType, direct.Size, direct.Sha256, direct.Thumbnails is not null));
        (await s.Owner.GetAsync($"/api/images/{chunked.Id}/thumbnails/small", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The review's blocker: a retry that arrives while the first complete has written the file and not committed it yet. The upload stays locked until the commit and the marking are done, so the retry
    // gets 409 Upload.Busy (it must not store the same key again and delete the first call's blob when its own save fails). Afterwards: one file, its blob present, the bytes counted once, and the next
    // complete answers with that file.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_RetryDuringTheCommit_IsBusy_OneFile_BlobStays_QuotaCountedOnce()
    {
        var s = await SceneAsync("res-race");
        var content = Content(Chunk + 20);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "race.dat");
        for (var i = 0; i < 2; i++)
        {
            (await PutAsync(s.Owner, started.UploadId, i, Slice(content, i))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        HttpResponseMessage? during = null;
        _factory.Faults.BeforeImageSave(async () => during = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct));

        var first = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);

        first.StatusCode.Should().Be(HttpStatusCode.Created, await first.Content.ReadAsStringAsync(Ct));
        await AccountTests.AssertProblemAsync(during!, HttpStatusCode.Conflict, "Upload.Busy");
        var file = (await first.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1);
        BlobFiles(s.Case.Id).Should().HaveCount(1, "the committed file's blob is there");
        (await s.Owner.GetByteArrayAsync($"/api/files/{file.Id}", Ct)).Should().Equal(content);
        _factory.Services.GetRequiredService<UploadLedger>().Today(s.OwnerId).Should().Be(content.Length, "the bytes are counted once");
        var again = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        again.StatusCode.Should().Be(HttpStatusCode.Created);
        (await again.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!.Id.Should().Be(file.Id);
    }

    // A client (or the proxy in front of it) that gives up while the file is being committed does not roll the work back: complete runs on the application's token. The retry meets Busy while it runs and the
    // stored file afterwards.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_ClientGivesUpDuringTheCommit_TheWorkFinishes_TheRetryFindsTheFile()
    {
        var s = await SceneAsync("res-giveup");
        var content = Content(5000);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "giveup.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var release = new TaskCompletionSource();
        _factory.Faults.BeforeImageSave(async () =>
        {
            await giveUp.CancelAsync();
            await Task.Delay(300, Ct);
            release.SetResult();
        });

        var call = s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, giveUp.Token);
        await release.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        try
        {
            await call;
        }
        catch (OperationCanceledException)
        {
            // The client is gone, as the proxy's timeout would make it.
        }

        HttpResponseMessage? retry = null;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            retry = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
            if (retry.StatusCode != HttpStatusCode.Conflict)
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        retry!.StatusCode.Should().Be(HttpStatusCode.Created, await retry.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1);
        BlobFiles(s.Case.Id).Should().HaveCount(1);
    }

    // What a later try can cure keeps the upload (the quota, no room on the disk); the retry then completes it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_QuotaOrNoRoom_KeepsTheUpload_TheRetryCompletes()
    {
        var s = await SceneAsync("res-keep");
        var content = Content(Chunk + 20);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "keep.dat");
        for (var i = 0; i < 2; i++)
        {
            (await PutAsync(s.Owner, started.UploadId, i, Slice(content, i))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        ledger.Add(s.OwnerId, 99 * Chunk);
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.RequestEntityTooLarge, "Upload.QuotaExceeded");
        ledger.Refund(s.OwnerId, 99 * Chunk);
        (await GetAsync(s.Owner, started.UploadId)).Received.Should().Equal([0, 1], "a quota refusal keeps the upload");

        var store = Store();
        store.FreeBytesOverride = () => Files().Spool.MinFreeBytes + content.Length - 1;
        try
        {
            await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.ServiceUnavailable, "Upload.StorageFull");
        }
        finally
        {
            store.FreeBytesOverride = null;
        }

        (await GetAsync(s.Owner, started.UploadId)).Received.Should().Equal([0, 1], "no room keeps the upload");
        (await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // The slots: chunks and complete use the creator's upload slots (shared with the normal upload), so a user whose slots are taken gets 429 for a chunk and the slot is given back afterwards. A chunk that
    // arrives too slowly ends with a timeout and leaves no temporary file (the store's own time budget).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chunks_UseTheCreatorsSlots_AndASlowChunkIsCutOff_NothingKept()
    {
        var s = await SceneAsync("res-slots");
        var content = Content(Chunk + 5);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "slots.dat");
        var concurrency = _factory.Services.GetRequiredService<UploadConcurrency>();
        var user = s.OwnerId.ToString();
        for (var i = 0; i < 3; i++)
        {
            concurrency.TryEnter(user, 3).Should().BeTrue();
        }

        await AccountTests.AssertProblemAsync(await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0)), HttpStatusCode.TooManyRequests, "Upload.TooManyAtOnce");
        (await s.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "asking which chunks are there holds no slot");
        for (var i = 0; i < 3; i++)
        {
            concurrency.Exit(user);
        }

        (await PutAsync(s.Owner, started.UploadId, 0, Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        concurrency.Active(user).Should().Be(0, "the slot is given back when the request ends");

        var session = (await Store().FindAsync(started.UploadId, Ct))!;
        var slow = await Store().WriteChunkAsync(session, 1, Sha(Slice(content, 1)), new TrickleStream(), TimeSpan.FromMilliseconds(300), Ct);
        slow.IsFailure.Should().BeTrue();
        slow.Error.Should().Be(UploadSessionErrors.ChunkTooSlow);
        Directory.GetFiles(SessionFolder(started.UploadId)).Select(Path.GetFileName).Should().BeEquivalentTo("manifest.json", "00000000.chunk");
    }

    // UPLOAD2: a chunk request that has received no byte for the idle time is ended (store level, a small configured value): ChunkTooSlow, its temp file gone, the upload's lock free; the retry of the
    // same index then succeeds and complete works. A chunk that keeps sending, however slowly, is not cut.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Chunk_ThatStopsSending_IsEndedAfterTheIdleTime_TheRetrySucceeds_ASlowSteadyChunkIsNotCut()
    {
        var s = await SceneAsync("res-idle");
        var content = Content(20);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "idle.dat");
        var session = (await Store().FindAsync(started.UploadId, Ct))!;
        var store = new UploadSessionStore(Files(), new UploadSessionSettings(Chunk, 100 * Chunk, TimeSpan.FromHours(48), 0, TimeSpan.FromMilliseconds(1500)), _factory.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger<UploadSessionStore>.Instance);

        // Stalled: some bytes, then nothing. The total budget is a minute: only the idle time can end it.
        using (var held = Store().TryEnterChunk(started.UploadId))
        {
            held.Should().NotBeNull();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var stalled = await store.WriteChunkAsync(session, 0, Sha(content), new StallingStream(content[..10]), TimeSpan.FromMinutes(1), Ct);
            stalled.Error.Should().Be(UploadSessionErrors.ChunkTooSlow);
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(20), "ended by the idle time, not the minute of the budget");
            Directory.GetFiles(SessionFolder(started.UploadId)).Select(Path.GetFileName).Should().Equal(["manifest.json"], "the temp file of the stalled request is gone");
        }

        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent, "the retry gets in");
        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));

        // Slow but steady: a byte every 150 ms (two seconds for the chunk, longer than the 1.5 s idle time, ten times its gap) is not cut.
        var second = Content(0)[..14];
        var again = await StartOkAsync(s.Owner, s.Case.Id, second, "steady.dat");
        var steadySession = (await Store().FindAsync(again.UploadId, Ct))!;
        var steady = await store.WriteChunkAsync(steadySession, 0, Sha(second), new StallingStream(second, delayBetweenBytes: TimeSpan.FromMilliseconds(150), thenStall: false), TimeSpan.FromMinutes(1), Ct);
        steady.IsSuccess.Should().BeTrue();
        (await GetAsync(s.Owner, again.UploadId)).Received.Should().Equal(0);
    }

    // UPLOAD2, through the real request path: with Files:UploadChunkIdleSeconds=5 a chunk request that sends some bytes and then nothing ends with 408, leaves no temp file, and gives back the creator's slot and the
    // upload's lock; the retry of the same index and complete then work at once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChunkRequest_ThatStalls_IsEndedByTheIdleTime_SlotAndLockAreFree_RetryAndCompleteWork()
    {
        var s = await SceneAsync("res-idle-http");
        var content = Content(40);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "idlehttp.dat");
        Settings().ChunkIdleTime.Should().Be(TimeSpan.FromSeconds(5), "this host is configured with the smallest idle time");
        using var stop = new CancellationTokenSource();
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{started.UploadId}/chunks/0") { Content = new StallingContent(content[..10], content.Length, stop.Token) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Chunk-Sha256", Sha(content));

        HttpResponseMessage response;
        try
        {
            response = await s.Owner.SendAsync(request, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        }
        finally
        {
            await stop.CancelAsync();
        }

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.RequestTimeout, "Upload.ChunkTooSlow");
        Directory.GetFiles(SessionFolder(started.UploadId)).Select(Path.GetFileName).Should().Equal(["manifest.json"], "no temp file of the stalled request");
        _factory.Services.GetRequiredService<UploadConcurrency>().Active(s.OwnerId.ToString()).Should().Be(0, "the creator's slot is given back");
        using (var free = Store().TryEnterAlone(started.UploadId))
        {
            free.Should().NotBeNull("the upload's lock is free: no chunk holder is left");
        }

        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        _factory.Services.GetRequiredService<UploadConcurrency>().Active(s.OwnerId.ToString()).Should().Be(0);
        using (var free = Store().TryEnterAlone(started.UploadId))
        {
            free.Should().NotBeNull();
        }
    }

    // A request body that sends its first bytes and then waits (until the test lets go): a client whose connection hiccuped.
    private sealed class StallingContent(byte[] first, long length, CancellationToken release) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            await stream.WriteAsync(first, Ct);
            await stream.FlushAsync(Ct);
            try
            {
                await Task.Delay(Timeout.Infinite, release);
            }
            catch (OperationCanceledException)
            {
                // The test is over.
            }
        }

        protected override bool TryComputeLength(out long computed)
        {
            computed = length;
            return true;
        }
    }

    // UPLOAD2: complete waits a few seconds for chunk requests that are still running instead of answering Busy at once; another complete holding the upload alone is Busy at once (see the retry tests).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_WaitsForARunningChunkRequest_InsteadOfAnsweringBusy()
    {
        var s = await SceneAsync("res-wait");
        var content = Content(5000);
        var started = await StartOkAsync(s.Owner, s.Case.Id, content, "wait.dat");
        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var holder = Store().TryEnterChunk(started.UploadId);
        holder.Should().NotBeNull();
        var release = Task.Run(async () =>
        {
            await Task.Delay(1000, Ct);
            holder!.Dispose();
        }, Ct);

        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);

        await release;
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
    }

    // UPLOAD2: a file stored through a link's chunked upload raises the live event for the creator's own stream (the actor is not excluded: the upload came from another program), for another
    // person who sees the case, and for nobody who cannot see it; the payload is the two ids. Removing the file raises it again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_ThroughALink_RaisesTheCaseFilesEvent_ForTheCreatorsStream_NotForStrangers()
    {
        var s = await SceneAsync("res-live");
        var stranger = await SceneAsync("res-live-stranger");
        var link = await LinkAsync(s.Owner, s.Case.Id);
        using var client = _factory.CreateTokenClient(link.Ticket);
        var broadcaster = _factory.Services.GetRequiredService<iPath.Infrastructure.Notifications.NotificationBroadcaster>();
        using var creatorsStream = broadcaster.Subscribe(s.OwnerId, 1000)!;
        using var strangersStream = broadcaster.Subscribe(stranger.OwnerId, 1000)!;
        var slide = WsiContent.DziZip();
        var started = await StartOkAsync(client, s.Case.Id, slide, "slide.dzi.zip");
        for (var i = 0; i < started.ChunkCount; i++)
        {
            (await PutAsync(client, started.UploadId, i, Slice(slide, i, started.ChunkSize))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var complete = await client.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        var file = (await complete.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;

        await _factory.Services.GetRequiredService<iPath.Infrastructure.Notifications.LiveEventDispatcher>().IdleAsync();
        var told = Drain(creatorsStream);
        told.Should().ContainSingle().Which.Should().Be(new iPath.Infrastructure.Notifications.LiveSignal(iPath.Infrastructure.Notifications.LiveSignal.CaseFilesChanged, s.Group, s.Case.Id));
        told[0].Payload().Keys.Order().Should().Equal("caseId", "groupId");
        Drain(strangersStream).Should().BeEmpty("somebody who cannot see the case is not told");

        (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/images/{file.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _factory.Services.GetRequiredService<iPath.Infrastructure.Notifications.LiveEventDispatcher>().IdleAsync();
        Drain(creatorsStream).Should().ContainSingle().Which.Name.Should().Be(iPath.Infrastructure.Notifications.LiveSignal.CaseFilesChanged, "a removal is told too, also to the stream of the one who removed it");
        Drain(strangersStream).Should().BeEmpty();
    }

    private static List<iPath.Infrastructure.Notifications.LiveSignal> Drain(iPath.Infrastructure.Notifications.NotificationSubscription subscription)
    {
        var signals = new List<iPath.Infrastructure.Notifications.LiveSignal>();
        while (subscription.Live.TryRead(out var signal))
        {
            signals.Add(signal);
        }

        return signals;
    }

    // Who may use it: a cookie session (with the origin check), an API token with cases:write (not one with cases:read only), never a device token; nobody who is not signed in.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Credentials_Cookie_OriginCheck_Token_Device_Anonymous()
    {
        var s = await SceneAsync("res-creds");
        var content = Content(3000);
        var (_, admin) = await _factory.SignedInClientAsync("res-creds-admin", Ct, iPath.Application.Accounts.Roles.Admin);
        var token = await _factory.SeedApiTokenAsync(s.OwnerId, [iPath.Application.ApiTokens.ApiScopes.CasesWrite], Ct, admin.Id);
        var readOnly = await _factory.SeedApiTokenAsync(s.OwnerId, [iPath.Application.ApiTokens.ApiScopes.CasesRead], Ct, admin.Id);
        var device = await _factory.PairAsync(s.Owner, "Resumable", Ct);
        using var anonymous = _factory.CreateBrowser();

        using var foreign = new HttpRequestMessage(HttpMethod.Post, $"/api/cases/{s.Case.Id}/uploads") { Content = JsonContent.Create(new { fileName = "x.dat", size = 3000, sha256 = Sha(content) }) };
        foreign.Headers.Add("Origin", "https://evil.example");
        await AccountTests.AssertProblemAsync(await s.Owner.SendAsync(foreign, Ct), HttpStatusCode.Forbidden, "Request.CrossOrigin");
        await AccountTests.AssertProblemAsync(await PostStartAsync(readOnly.Client, s.Case.Id, "x.dat", 3000, Sha(content)), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        await AccountTests.AssertProblemAsync(await PostStartAsync(device.Client, s.Case.Id, "x.dat", 3000, Sha(content)), HttpStatusCode.Forbidden, "Device.NotAllowed");
        (await PostStartAsync(anonymous, s.Case.Id, "x.dat", 3000, Sha(content))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var started = await StartOkAsync(token.Client, s.Case.Id, content, "token.dat");
        using var crossPut = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{started.UploadId}/chunks/0") { Content = new ByteArrayContent(content) };
        crossPut.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        crossPut.Headers.Add("X-Chunk-Sha256", Sha(content));
        crossPut.Headers.Add("Origin", "https://evil.example");
        await AccountTests.AssertProblemAsync(await s.Owner.SendAsync(crossPut, Ct), HttpStatusCode.Forbidden, "Request.CrossOrigin");
        (await PutAsync(token.Client, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await device.Client.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");
        await AccountTests.AssertProblemAsync(await readOnly.Client.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        (await anonymous.GetAsync($"/api/uploads/{started.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var done = await token.Client.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.Created);

        // The token's session and the cookie's are the same user's: the cookie may read what the token started.
        (await GetAsync(s.Owner, started.UploadId)).Completed.Should().BeTrue();
    }

    // An upload link of the creator: for the link's case only. A session belongs to (creator, case), not to the link that made it: a new live link of the same creator for the same case and the creator's own
    // cookie continue it; a link of another creator or another case, and another user, get 404; a revoked link cannot continue anything (its own check kills the request first).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_SessionBelongsToCreatorAndCase_ANewLinkOrTheCookieContinuesIt_OthersGet404_ADeadLinkNothing()
    {
        var s = await SceneAsync("res-link");
        var other = await SceneAsync("res-link-other");
        var elsewhere = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Published, Ct);
        var slide = WsiContent.DziZip();
        var linkA = await LinkAsync(s.Owner, s.Case.Id);
        var linkB = await LinkAsync(s.Owner, s.Case.Id);
        var linkOther = await LinkAsync(other.Owner, other.Case.Id);
        var linkElsewhere = await LinkAsync(s.Owner, elsewhere.Id);
        using var a = _factory.CreateTokenClient(linkA.Ticket);
        using var b = _factory.CreateTokenClient(linkB.Ticket);
        using var o = _factory.CreateTokenClient(linkOther.Ticket);
        using var e = _factory.CreateTokenClient(linkElsewhere.Ticket);

        await AccountTests.AssertProblemAsync(await PostStartAsync(a, elsewhere.Id, "slide.dzi.zip", slide.Length, Sha(slide)), HttpStatusCode.Forbidden, "UploadLink.WrongCase");
        var started = await StartOkAsync(a, s.Case.Id, slide, "slide.dzi.zip");
        for (var i = 0; i < started.ChunkCount; i++)
        {
            (await PutAsync(a, started.UploadId, i, Slice(slide, i, started.ChunkSize))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        foreach (var stranger in new[] { o, e })
        {
            await AccountTests.AssertProblemAsync(await stranger.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
            await AccountTests.AssertProblemAsync(await PutAsync(stranger, started.UploadId, 0, Slice(slide, 0, started.ChunkSize)), HttpStatusCode.NotFound, "Upload.NotFound");
            await AccountTests.AssertProblemAsync(await stranger.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.NotFound, "Upload.NotFound");
            await AccountTests.AssertProblemAsync(await stranger.DeleteAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        }

        await AccountTests.AssertProblemAsync(await other.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        (await s.Owner.GetAsync($"/api/uploads/{started.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the creator's own cookie continues it");
        (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/upload-links/{linkA.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await a.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        await AccountTests.AssertProblemAsync(await PutAsync(a, started.UploadId, 0, Slice(slide, 0, started.ChunkSize)), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        await AccountTests.AssertProblemAsync(await a.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");

        (await b.GetFromJsonAsync<UploadSessionDto>($"/api/uploads/{started.UploadId}", Ct))!.Received.Should().HaveCount(started.ChunkCount, "a new link of the same creator for the same case continues the session");
        var complete = await b.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        var file = (await complete.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!;
        file.Kind.Should().Be(CaseDocumentKind.Wsi);
        file.Sha256.Should().Be(Sha(slide));
        (await b.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1);
        var entry = (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(x => x.ObjectType == "Case" && x.Action == "ImageAdded" && x.ObjectId == s.Case.Id.ToString()).ToListAsync(Ct))).Should().ContainSingle().Subject;
        entry.UserId.Should().Be(s.OwnerId.ToString());
        entry.Payload.Should().Contain("upload link").And.Contain(linkB.Id.ToString());
    }

    // A link adds slides only: a first chunk that is neither a TIFF nor a zip is refused at once (nothing kept, the upload is over); a zip that is no slide is refused at complete and removed, and the
    // bytes it used are given back. The same bytes through the creator's own session are stored.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_SlidesOnly_AFirstChunkOfAPicture_IsRefusedAtOnce_APlainZip_AtComplete_NothingIsLeft()
    {
        var s = await SceneAsync("res-slides");
        var link = await LinkAsync(s.Owner, s.Case.Id);
        using var client = _factory.CreateTokenClient(link.Ticket);
        var png = TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16);
        var zip = WsiContent.PlainZip();

        var picture = await StartOkAsync(client, s.Case.Id, png, "photo.png");
        await AccountTests.AssertProblemAsync(await PutAsync(client, picture.UploadId, 0, png), HttpStatusCode.UnprocessableEntity, "UploadLink.SlidesOnly");
        Directory.Exists(SessionFolder(picture.UploadId)).Should().BeFalse("refused at the first chunk, nothing kept");

        var plain = await StartOkAsync(client, s.Case.Id, zip, "data.zip");
        (await PutAsync(client, plain.UploadId, 0, zip)).StatusCode.Should().Be(HttpStatusCode.NoContent, "a zip may be a slide: it is judged on the finished file");
        await AccountTests.AssertProblemAsync(await client.PostAsync($"/api/uploads/{plain.UploadId}/complete", null, Ct), HttpStatusCode.UnprocessableEntity, "UploadLink.SlidesOnly");
        Directory.Exists(SessionFolder(plain.UploadId)).Should().BeFalse();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(0);
        _factory.Services.GetRequiredService<UploadLedger>().Today(s.OwnerId).Should().Be(0, "the refused upload gave its bytes back");

        var own = await StartOkAsync(s.Owner, s.Case.Id, png, "photo.png");
        (await PutAsync(s.Owner, own.UploadId, 0, png)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.Owner.PostAsync($"/api/uploads/{own.UploadId}/complete", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // The limits tell the configured chunk size; the settings that start the host (the file settings' folder guard is in UploadSessionSettingsTests).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limits_TellTheConfiguredChunkSize()
    {
        var s = await SceneAsync("res-limits");

        var limits = (await s.Owner.GetFromJsonAsync<JsonNode>("/api/upload-limits", Ct))!;

        limits["chunkBytes"]!.GetValue<long>().Should().Be(Chunk);
    }

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, title: Title, description: "Confidential description of the case");
        return new Scene(community.Id, group.Id, owner, account.Id, @case);
    }

    private sealed record Scene(Guid Community, Guid Group, HttpClient Owner, Guid OwnerId, Case Case);

    private async Task<UploadLinkCreatedDto> LinkAsync(HttpClient creator, Guid caseId)
    {
        var response = await creator.PostAsync($"/api/cases/{caseId}/upload-links", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
    }

    internal static byte[] Content(long length) => [.. Encoding.ASCII.GetBytes("plain text for the resumable upload tests\n"), .. RandomNumberGenerator.GetBytes((int)length)];

    internal static byte[] Slice(byte[] all, int index, long chunk = Chunk) => all.AsSpan((int)(index * chunk), (int)Math.Min(chunk, all.Length - (index * chunk))).ToArray();

    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private Task<HttpResponseMessage> PostStartAsync(HttpClient client, Guid caseId, string fileName, long size, string sha256, Guid? parentId = null) =>
        client.PostAsJsonAsync($"/api/cases/{caseId}/uploads", new { fileName, size, sha256, parentId }, Ct);

    private async Task<UploadSessionCreatedDto> StartOkAsync(HttpClient client, Guid caseId, byte[] content, string name, string? sha = null)
    {
        var response = await PostStartAsync(client, caseId, name, content.Length, sha ?? Sha(content));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
    }

    // A session that is only declared (no content ever sent).
    private async Task<UploadSessionCreatedDto> StartOkAsync(HttpClient client, Guid caseId, long size, string name)
    {
        var response = await PostStartAsync(client, caseId, name, size, Sha(Content(3)));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, Guid uploadId, int index, byte[] bytes, string? sha = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/{index}") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (sha is not null)
        {
            request.Headers.Add("X-Chunk-Sha256", sha.Length == 0 ? Sha(bytes) : sha);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<UploadSessionDto> GetAsync(HttpClient client, Guid uploadId)
    {
        var response = await client.GetAsync($"/api/uploads/{uploadId}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionDto>(Ct))!;
    }

    private UploadSessionStore Store() => _factory.Services.GetRequiredService<UploadSessionStore>();

    private iPath.Infrastructure.Files.FileSettings Files() => _factory.Services.GetRequiredService<iPath.Infrastructure.Files.FileSettings>();

    private UploadSessionSettings Settings() => _factory.Services.GetRequiredService<UploadSessionSettings>();

    private string UploadsRoot => Path.Combine(_factory.FilesRoot, "uploads");

    private string SessionFolder(Guid id) => Path.Combine(UploadsRoot, id.ToString("N"));

    private static bool Owned(string folder, Guid owner) => File.Exists(Path.Combine(folder, "manifest.json")) && File.ReadAllText(Path.Combine(folder, "manifest.json")).Contains(owner.ToString(), StringComparison.OrdinalIgnoreCase);

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    // A body that sends what it was given (all at once, or a byte at a time) and then, if asked, nothing more until it is cancelled.
    private sealed class StallingStream(byte[] bytes, TimeSpan? delayBetweenBytes = null, bool thenStall = true) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= bytes.Length)
            {
                if (thenStall)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                return 0;
            }

            if (delayBetweenBytes is { } delay)
            {
                await Task.Delay(delay, cancellationToken);
                buffer.Span[0] = bytes[_position++];
                return 1;
            }

            var count = Math.Min(buffer.Length, bytes.Length - _position);
            bytes.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // A body that never finishes: a byte now and then.
    private sealed class TrickleStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(50, cancellationToken);
            buffer.Span[0] = 1;
            return 1;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public abstract class ResumableApiFactorySettings
{
    // The smallest chunk the setting allows, an 8 MiB cap (so the pending cap is 16 MiB) and a daily quota that makes the ledger count (the refund is visible).
    public static readonly IReadOnlyDictionary<string, string> Settings = new Dictionary<string, string>
    {
        ["Files:MaxUploadBytes"] = (8L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Files:UploadChunkBytes"] = ResumableUploadTests.Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Files:MaxBytesPerUserPerDay"] = (100L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Files:UploadChunkIdleSeconds"] = "5",
    };
}

public sealed class SqliteResumableApiFactory : ApiFactory
{
    public SqliteResumableApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraSettings = ResumableApiFactorySettings.Settings;
}

public sealed class PostgresResumableApiFactory : ApiFactory
{
    public PostgresResumableApiFactory()
        : base(new TestBackend(new PostgresTestDatabase()), ownsBackend: true) =>
        ExtraSettings = ResumableApiFactorySettings.Settings;
}

public sealed class SqliteResumableUploadTests(SqliteResumableApiFactory factory) : ResumableUploadTests(factory), IClassFixture<SqliteResumableApiFactory>;

public sealed class PostgresResumableUploadTests(PostgresResumableApiFactory factory) : ResumableUploadTests(factory), IClassFixture<PostgresResumableApiFactory>;
