using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.UploadLinks;
using iPath.Application.UploadSessions;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.UploadSessions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.UploadSessions;

// UPRES1, what depends on the clock (a fixture of its own, so moving the clock touches no other test): a session lives its 48 hours whatever the link that made it lives (24), it is gone from the
// second it expires, and the hourly sweep removes expired and orphaned folders and keeps live ones.
public abstract class ResumableUploadTimeTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Text.Json.JsonSerializerOptions Json = Cases.CaseAccessTests.JsonOptions;

    // The brief's "the session lives its 48 hours independent of the link's 24": a link makes the session and sends a chunk, the link expires, the creator's cookie goes on and completes the file; and a
    // session is gone from exactly the second it expires.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Session_OutlivesTheLinkThatMadeIt_AndIsGoneFromTheSecondItExpires()
    {
        var s = await SceneAsync("restime-link");
        var link = (await (await s.Owner.PostAsync($"/api/cases/{s.Case.Id}/upload-links", null, Ct)).Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
        using var client = _factory.CreateTokenClient(link.Ticket);
        var slide = WsiContent.DziZip();
        var started = (await (await client.PostAsJsonAsync($"/api/cases/{s.Case.Id}/uploads", new { fileName = "slide.dzi.zip", size = slide.Length, sha256 = ResumableUploadTests.Sha(slide) }, Ct)).Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
        (await Put(client, started.UploadId, 0, ResumableUploadTests.Slice(slide, 0, started.ChunkSize))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var createdAt = _factory.Time.GetUtcNow();
        started.ExpiresOn.Should().Be(createdAt.AddHours(48));

        _factory.Time.SetUtcNow(link.ExpiresOn);
        await AccountTests.AssertProblemAsync(await client.GetAsync($"/api/uploads/{started.UploadId}", Ct), HttpStatusCode.Unauthorized, "UploadLink.Refused");
        for (var i = 1; i < started.ChunkCount; i++)
        {
            (await Put(s.Owner, started.UploadId, i, ResumableUploadTests.Slice(slide, i, started.ChunkSize))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var complete = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        complete.StatusCode.Should().Be(HttpStatusCode.Created, await complete.Content.ReadAsStringAsync(Ct));
        (await complete.Content.ReadFromJsonAsync<CaseImageDto>(Json, Ct))!.Kind.Should().Be(CaseDocumentKind.Wsi);

        var second = await StartAsync(s.Owner, s.Case.Id, ResumableUploadTests.Content(100));
        _factory.Time.SetUtcNow(second.ExpiresOn - TimeSpan.FromSeconds(1));
        (await s.Owner.GetAsync($"/api/uploads/{second.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "one second before");
        _factory.Time.SetUtcNow(second.ExpiresOn);
        await AccountTests.AssertProblemAsync(await s.Owner.GetAsync($"/api/uploads/{second.UploadId}", Ct), HttpStatusCode.NotFound, "Upload.NotFound");
        await AccountTests.AssertProblemAsync(await Put(s.Owner, second.UploadId, 0, ResumableUploadTests.Content(100)), HttpStatusCode.NotFound, "Upload.NotFound");
    }

    // The sweep: an expired session, one whose case is removed, one whose owner may no longer act, one whose owner left the community, a folder with no manifest (a crash) that is old, are removed; a live
    // session, a folder with no manifest that is new, and a completed session (until it expires) stay; a stale temporary file inside a live session goes, the chunks of the live one stay.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sweep_RemovesExpiredAndOrphanedFolders_KeepsLiveOnes()
    {
        var sweep = _factory.Services.GetRequiredService<UploadSessionSweep>();
        await sweep.RunOnceAsync(Ct);
        var expiring = await SceneAsync("restime-expiring");
        var expired = await StartAsync(expiring.Owner, expiring.Case.Id, ResumableUploadTests.Content(100));
        _factory.Time.Advance(TimeSpan.FromHours(30));

        var live = await SceneAsync("restime-live");
        var content = ResumableUploadTests.Content((int)ResumableUploadTests.Chunk + 10);
        var kept = await StartAsync(live.Owner, live.Case.Id, content);
        (await Put(live.Owner, kept.UploadId, 0, ResumableUploadTests.Slice(content, 0))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var stale = Path.Combine(Folder(kept.UploadId), "00000001.deadbeef.part");
        await File.WriteAllBytesAsync(stale, [1, 2, 3], Ct);
        File.SetLastWriteTimeUtc(stale, _factory.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(2));
        var done = await SceneAsync("restime-done");
        var doneContent = ResumableUploadTests.Content(300);
        var completed = await StartAsync(done.Owner, done.Case.Id, doneContent);
        (await Put(done.Owner, completed.UploadId, 0, doneContent)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await done.Owner.PostAsync($"/api/uploads/{completed.UploadId}/complete", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        var removedCase = await SceneAsync("restime-case");
        var ofRemovedCase = await StartAsync(removedCase.Owner, removedCase.Case.Id, ResumableUploadTests.Content(100));
        var locked = await SceneAsync("restime-locked");
        var ofLocked = await StartAsync(locked.Owner, locked.Case.Id, ResumableUploadTests.Content(100));
        var left = await SceneAsync("restime-left");
        var ofLeft = await StartAsync(left.Owner, left.Case.Id, ResumableUploadTests.Content(100));
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == removedCase.Case.Id).Remove("Test removal", _factory.Time.GetUtcNow()), Ct);
        await _factory.MakeUnableToActAsync(locked.OwnerId, UnableToAct.Locked);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == left.OwnerId)), Ct);
        _factory.Time.Advance(TimeSpan.FromHours(20));

        // Made after the last advance, with their times set against the fake clock (their real file times are another date altogether).
        var oldOrphan = Directory.CreateDirectory(Folder(Guid.NewGuid()));
        await File.WriteAllBytesAsync(Path.Combine(oldOrphan.FullName, "00000000.chunk"), [1], Ct);
        oldOrphan.LastWriteTimeUtc = _factory.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(3);
        var newOrphan = Directory.CreateDirectory(Folder(Guid.NewGuid()));
        newOrphan.LastWriteTimeUtc = _factory.Time.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(5);
        var foreign = Directory.CreateDirectory(Folder(Guid.NewGuid()));
        await File.WriteAllTextAsync(Path.Combine(foreign.FullName, "notes.txt"), "not ours", Ct);
        foreign.LastWriteTimeUtc = _factory.Time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(3);


        // Advancing the clock also fires the sweep's own hourly timer, so the folders may be gone before this call: the state afterwards is what counts.
        await sweep.RunOnceAsync(Ct);

        Directory.Exists(Folder(expired.UploadId)).Should().BeFalse("expired");
        Directory.Exists(Folder(ofRemovedCase.UploadId)).Should().BeFalse("its case was removed");
        Directory.Exists(Folder(ofLocked.UploadId)).Should().BeFalse("its owner may no longer act");
        Directory.Exists(Folder(ofLeft.UploadId)).Should().BeFalse("its owner may no longer upload to the case");
        oldOrphan.Refresh();
        oldOrphan.Exists.Should().BeFalse("no manifest and older than an hour: a crash left it");
        Directory.Exists(Folder(kept.UploadId)).Should().BeTrue("live");
        File.Exists(Path.Combine(Folder(kept.UploadId), "00000000.chunk")).Should().BeTrue("the live session keeps its chunks");
        File.Exists(stale).Should().BeFalse("a stale temporary file goes");
        Directory.Exists(Folder(completed.UploadId)).Should().BeTrue("a completed session stays (its manifest) until it expires");
        newOrphan.Refresh();
        newOrphan.Exists.Should().BeTrue("a folder without a manifest, five minutes old, may be one that is being made right now");
        foreign.Refresh();
        foreign.Exists.Should().BeTrue("a folder with a file this store never writes is not ours to delete");
        (await live.Owner.GetAsync($"/api/uploads/{kept.UploadId}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        _factory.Time.Advance(TimeSpan.FromHours(40));
        await sweep.RunOnceAsync(Ct);
        Directory.Exists(Folder(kept.UploadId)).Should().BeFalse("it expired too");
        Directory.Exists(Folder(completed.UploadId)).Should().BeFalse();
    }

    private async Task<UploadSessionCreatedDto> StartAsync(HttpClient client, Guid caseId, byte[] content)
    {
        var response = await client.PostAsJsonAsync($"/api/cases/{caseId}/uploads", new { fileName = $"{Guid.NewGuid():N}.dat", size = content.Length, sha256 = ResumableUploadTests.Sha(content) }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
    }

    private static async Task<HttpResponseMessage> Put(HttpClient client, Guid uploadId, int index, byte[] bytes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/{index}") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Chunk-Sha256", ResumableUploadTests.Sha(bytes));
        return await client.SendAsync(request, Ct);
    }

    private string Folder(Guid id) => Path.Combine(_factory.FilesRoot, "uploads", id.ToString("N"));

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return new Scene(owner, account.Id, @case);
    }

    private sealed record Scene(HttpClient Owner, Guid OwnerId, Case Case);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteResumableUploadTimeTests(SqliteResumableApiFactory factory) : ResumableUploadTimeTests(factory), IClassFixture<SqliteResumableApiFactory>;

public sealed class PostgresResumableUploadTimeTests(PostgresResumableApiFactory factory) : ResumableUploadTimeTests(factory), IClassFixture<PostgresResumableApiFactory>;
