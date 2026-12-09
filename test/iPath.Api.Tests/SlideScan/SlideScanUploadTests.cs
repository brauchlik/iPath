using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Cases;
using iPath.Api.Tests.Infrastructure;
using iPath.Api.Tests.UploadSessions;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Application.UploadLinks;
using iPath.Application.UploadSessions;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.SlideScan;

// WSI1: Slide Scan upload (a file stored as kind Wsi) is off by default and switched on per community or group; every route that stores a new slide asks at the time of the call. The host is the
// resumable upload's (1 MiB chunks, a daily quota, so a refund is visible). A refused slide leaves nothing stored and counts no quota; a picture still goes through.
public abstract class SlideScanUploadTests(ApiFactory factory)
{
    private const string Message = "Slide Scan upload is not switched on for this community or group. Ask your administrator.";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly System.Text.Json.JsonSerializerOptions Json = CaseAccessTests.JsonOptions;

    // The effective value is the group's own value, else the community's; the case page's can.addSlides and the browser upload follow it. A picture is not affected by any of it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BrowserUpload_SlideFollowsTheEffectiveValue_NothingLeftWhenRefused_APictureStillGoes()
    {
        var s = await SceneAsync("wsi-browser", community: false);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();

        // Default: a new community is off, a new group inherits.
        (await CanAddSlidesAsync(s)).Should().BeFalse();
        var refused = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/zip");
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "Slides.NotEnabled");
        (await refused.Content.ReadAsStringAsync(Ct)).Should().Contain(Message);
        NothingStored(s).Should().BeTrue("the stored file was removed again and no row was added");
        ledger.Today(s.OwnerId).Should().Be(0, "a refused slide counts no quota");
        var picture = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, TestContent.ImageBytes(ImageMagick.MagickFormat.Jpeg, 16, 16), "photo.jpg", "image/jpeg");
        picture.StatusCode.Should().Be(HttpStatusCode.Created, "a picture is no slide");
        var plain = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, WsiContent.PlainZip(), "notes.zip", "application/zip");
        plain.StatusCode.Should().Be(HttpStatusCode.Created, "a zip that is no slide is an ordinary file");

        // (community, group's own value) -> may a slide be uploaded?
        var rows = new (bool Community, bool? Group, bool Allowed)[]
        {
            (false, null, false), (false, true, true), (false, false, false), (true, null, true), (true, true, true), (true, false, false),
        };
        foreach (var (community, group, allowed) in rows)
        {
            await _factory.SetSlideScanAsync(s.Community, community, Ct);
            await _factory.SetGroupSlideScanAsync(s.Group, group, Ct);
            var response = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, WsiContent.DziZip(), "slide.dzi.zip", "application/zip");
            if (allowed)
            {
                response.StatusCode.Should().Be(HttpStatusCode.Created, $"community {community}, group {group}: {await response.Content.ReadAsStringAsync(Ct)}");
            }
            else
            {
                await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Slides.NotEnabled");
            }

            (await CanAddSlidesAsync(s)).Should().Be(allowed, $"community {community}, group {group}");
        }

        // The same through the group's answer (own and effective).
        await _factory.SetGroupSlideScanAsync(s.Group, null, Ct);
        await _factory.SetSlideScanAsync(s.Community, false, Ct);
        var group2 = (await s.Owner.GetFromJsonAsync<JsonNode>($"/api/groups/{s.Group}", Ct))!["slideScan"]!;
        group2["own"].Should().BeNull();
        group2["effective"]!.GetValue<bool>().Should().BeFalse();
    }

    // Existing slides stay viewable and deletable whatever the setting says; no slide is made or taken away by the switch.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ExistingSlides_StayReadableAndDeletable_WhenOff()
    {
        var s = await SceneAsync("wsi-existing", community: true);
        var slide = await _factory.AddSlideAsync(s.Case.Id, WsiContent.DziZip(), Ct);
        await _factory.SetSlideScanAsync(s.Community, false, Ct);

        (await s.Owner.GetAsync($"/api/files/{slide.Id}", HttpCompletionOption.ResponseHeadersRead, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.Owner.GetAsync($"/api/files/{slide.Id}/dzi", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the descriptor is still served");
        var tile = await s.Owner.GetAsync($"/api/files/{slide.Id}/dzi_files/10/0_0.jpeg", Ct);
        tile.StatusCode.Should().Be(HttpStatusCode.OK, "the tiles are still served");
        (await tile.Content.ReadAsByteArrayAsync(Ct)).Take(2).Should().Equal([0xFF, 0xD8]);
        var detail = await s.Owner.GetFromJsonAsync<CaseDto>($"/api/cases/{s.Case.Id}", Json, Ct);
        detail!.Documents.Should().Contain(d => d.Id == slide.Id && d.Kind == CaseDocumentKind.Wsi);
        (await s.Owner.DeleteAsync($"/api/cases/{s.Case.Id}/images/{slide.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // The link: none is made while off; one issued earlier is refused at its next use with the stable code (not as a dead link, it is not revoked) and works again when the setting is back on.
    // The refusal reads the setting at the time of the call, so it holds for a slide that was already on its way; nothing is stored, no quota counted.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Link_NoneIsMadeWhenOff_AnIssuedOneIsRefusedAtItsNextUse_AndWorksAgainWhenOn()
    {
        var s = await SceneAsync("wsi-link", community: false);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/cases/{s.Case.Id}/upload-links", null, Ct), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        (await _factory.WithDbContextAsync(db => db.UploadLinks.CountAsync(l => l.CaseId == s.Case.Id, Ct))).Should().Be(0);

        await _factory.SetSlideScanAsync(s.Community, true, Ct);
        var created = await LinkAsync(s);
        using var link = _factory.CreateTokenClient(created.Ticket);
        (await CaseEntryTests.UploadAsync(link, s.Case.Id, WsiContent.DziZip(), "one.dzi.zip", "application/zip")).StatusCode.Should().Be(HttpStatusCode.Created);
        var todayWhenOn = ledger.Today(s.OwnerId);

        await _factory.SetSlideScanAsync(s.Community, false, Ct);
        var refused = await CaseEntryTests.UploadAsync(link, s.Case.Id, WsiContent.DziZip(), "two.dzi.zip", "application/zip");
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "Slides.NotEnabled");
        (await refused.Content.ReadAsStringAsync(Ct)).Should().Contain(Message);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1);
        BlobFiles(s.Case.Id).Should().HaveCount(1, "nothing of the refused upload is on disk");
        ledger.Today(s.OwnerId).Should().Be(todayWhenOn);
        (await _factory.WithDbContextAsync(db => db.UploadLinks.AsNoTracking().SingleAsync(l => l.Id == created.Id, Ct))).RevokedOn.Should().BeNull("a switch-off does not revoke the link");
        var self = await link.GetAsync("/api/upload-link/self", Ct);
        self.StatusCode.Should().Be(HttpStatusCode.OK, "the link itself is alive");
        (await self.Content.ReadFromJsonAsync<JsonNode>(Ct))!["slideUploadEnabled"]!.GetValue<bool>().Should().BeFalse("the converter can say it before the first chunk");

        // The group may opt in on its own while the community is off.
        await _factory.SetGroupSlideScanAsync(s.Group, true, Ct);
        (await CaseEntryTests.UploadAsync(link, s.Case.Id, WsiContent.DziZip(), "three.dzi.zip", "application/zip")).StatusCode.Should().Be(HttpStatusCode.Created);
        (await (await link.GetAsync("/api/upload-link/self", Ct)).Content.ReadFromJsonAsync<JsonNode>(Ct))!["slideUploadEnabled"]!.GetValue<bool>().Should().BeTrue();
    }

    // The chunked upload through a link: start, every chunk and complete ask again. A refusal keeps the session (it is retryable): switched on again, the same upload goes on and completes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChunkedUpload_ThroughALink_IsRefusedAtStartChunkAndComplete_TheSessionIsKept()
    {
        var s = await SceneAsync("wsi-chunks", community: true);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        var created = await LinkAsync(s);
        using var link = _factory.CreateTokenClient(created.Ticket);
        var slide = WsiContent.DziZip();

        var started = await StartOkAsync(link, s.Case.Id, slide, "chunked.dzi.zip");
        await _factory.SetSlideScanAsync(s.Community, false, Ct);

        var sessionsBefore = Directory.GetDirectories(Path.Combine(_factory.FilesRoot, "uploads")).Length;
        await AccountTests.AssertProblemAsync(await PutAsync(link, started.UploadId, 0, slide), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        await AccountTests.AssertProblemAsync(await PostStartAsync(link, s.Case.Id, "another.dzi.zip", slide.Length, ResumableUploadTests.Sha(slide)), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        Directory.Exists(SessionFolder(started.UploadId)).Should().BeTrue("a refused chunk keeps the session");
        Directory.GetFiles(SessionFolder(started.UploadId)).Select(Path.GetFileName).Should().Equal(["manifest.json"], "the refused chunk was not written");
        Directory.GetDirectories(Path.Combine(_factory.FilesRoot, "uploads")).Should().HaveCount(sessionsBefore, "the refused start made no session");
        (await GetAsync(s.Owner, started.UploadId)).Received.Should().BeEmpty();

        await _factory.SetSlideScanAsync(s.Community, true, Ct);
        (await PutAsync(link, started.UploadId, 0, slide)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await _factory.SetSlideScanAsync(s.Community, false, Ct);
        var todayBefore = ledger.Today(s.OwnerId);
        await AccountTests.AssertProblemAsync(await link.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        Directory.Exists(SessionFolder(started.UploadId)).Should().BeTrue("a refused complete keeps the session and its chunks");
        (await GetAsync(s.Owner, started.UploadId)).Completed.Should().BeFalse();
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(todayBefore, "a refused complete counts no quota");

        await _factory.SetSlideScanAsync(s.Community, true, Ct);
        var done = await link.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.Created, await done.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id, Ct))).Should().Be(1);
    }

    // The creator's own chunked upload: a slide is refused at complete (the content says what it is), a picture is not; the refusal keeps the session, which completes when the setting is on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ChunkedUpload_OwnSession_ASlideIsRefusedAtComplete_APictureIsNot_TheSessionIsKept()
    {
        var s = await SceneAsync("wsi-own", community: false);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        var slide = WsiContent.DziZip();
        var picture = TestContent.ImageBytes(ImageMagick.MagickFormat.Jpeg, 16, 16);

        var asSlide = await StartOkAsync(s.Owner, s.Case.Id, slide, "own.dzi.zip");
        (await PutAsync(s.Owner, asSlide.UploadId, 0, slide)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var todayBefore = ledger.Today(s.OwnerId);
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{asSlide.UploadId}/complete", null, Ct), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(todayBefore, "the bytes the refused complete streamed are given back");
        Directory.Exists(SessionFolder(asSlide.UploadId)).Should().BeTrue("retryable: the session is kept");

        var asPicture = await StartOkAsync(s.Owner, s.Case.Id, picture, "photo.jpg");
        (await PutAsync(s.Owner, asPicture.UploadId, 0, picture)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await s.Owner.PostAsync($"/api/uploads/{asPicture.UploadId}/complete", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);

        await _factory.SetGroupSlideScanAsync(s.Group, true, Ct);
        var done = await s.Owner.PostAsync($"/api/uploads/{asSlide.UploadId}/complete", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.Created, await done.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.CaseId == s.Case.Id && d.Kind == CaseDocumentKind.Wsi, Ct))).Should().Be(1);
    }

    // WSI2: an original scanner file (a pyramid TIFF, which is what NDPI, SVS, SCN and BIF are; classified from the content, whatever the name) is a whole-slide upload like the converter's .dzi.zip:
    // refused with the switch off on both direct routes (the browser upload and the resumable upload of the creator), accepted with it on; an ordinary picture is accepted either way.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("scan.svs", true)]
    [InlineData("scan.ndpi", false)]
    public async Task ScannerFormat_DirectUpload_IsRefusedWhenOff_OnBothRoutes_AndAcceptedWhenOn(string name, bool ycbcr)
    {
        var s = await SceneAsync("wsi-scanner-" + name[^3..], community: false);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        var scan = WsiContent.PyramidTiff(ycbcr);

        var direct = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, scan, name, "image/tiff");
        await AccountTests.AssertProblemAsync(direct, HttpStatusCode.Forbidden, "Slides.NotEnabled");
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(0);

        var started = await StartOkAsync(s.Owner, s.Case.Id, scan, name);
        (await PutAsync(s.Owner, started.UploadId, 0, scan)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(0);

        var picture = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, TestContent.ImageBytes(ImageMagick.MagickFormat.Jpeg, 16, 16), "photo.jpg", "image/jpeg");
        picture.StatusCode.Should().Be(HttpStatusCode.Created, "a picture is no whole-slide upload");

        await _factory.SetSlideScanAsync(s.Community, true, Ct);
        var accepted = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, scan, name, "image/tiff");
        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync(Ct));
        var done = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.Created, await done.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.CaseId == s.Case.Id && d.Kind == CaseDocumentKind.Wsi, Ct))).Should().Be(2, "both scans are stored as slides");
    }

    // WSI2b: MRXS and VSI are not TIFF-based and stay plain files (no viewer), but count as slide scans for the switch by file type: the name extension, or a zip with their data. Off: refused on both
    // direct routes, nothing stored, no quota. On: stored as a plain file. An ordinary zip, a picture and a loose .dat are no slide scans.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("scan.mrxs", false)]
    [InlineData("SCAN.VSI", false)]
    [InlineData("scan-folder.zip", true)]
    public async Task Mrxs_Vsi_AndScanDataZip_AreGatedByFileType_OnBothRoutes_AndStoredAsPlainFilesWhenOn(string name, bool zip)
    {
        var s = await SceneAsync("wsi-filetype-" + name.Replace('.', '-').ToLowerInvariant(), community: false);
        var ledger = _factory.Services.GetRequiredService<UploadLedger>();
        var content = zip ? WsiContent.ScanDataZip() : WsiContent.Text("not a tiff, no content signature");
        var contentType = zip ? "application/zip" : "application/octet-stream";

        var direct = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, content, name, contentType);
        await AccountTests.AssertProblemAsync(direct, HttpStatusCode.Forbidden, "Slides.NotEnabled");
        (await direct.Content.ReadAsStringAsync(Ct)).Should().Contain(Message);
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(0);

        var started = await StartOkAsync(s.Owner, s.Case.Id, content, name);
        (await PutAsync(s.Owner, started.UploadId, 0, content)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AccountTests.AssertProblemAsync(await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct), HttpStatusCode.Forbidden, "Slides.NotEnabled");
        NothingStored(s).Should().BeTrue();
        BlobFiles(s.Case.Id).Should().BeEmpty();
        ledger.Today(s.OwnerId).Should().Be(0);

        // Not slide scans: an ordinary zip, a picture, a loose .dat.
        foreach (var (bytes, fileName, type) in new[]
        {
            (WsiContent.PlainZip(), "notes.zip", "application/zip"),
            (TestContent.ImageBytes(ImageMagick.MagickFormat.Jpeg, 16, 16), "photo.jpg", "image/jpeg"),
            (WsiContent.Text("loose data"), "Data0000.dat", "application/octet-stream"),
        })
        {
            var ok = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, bytes, fileName, type);
            ok.StatusCode.Should().Be(HttpStatusCode.Created, $"{fileName}: {await ok.Content.ReadAsStringAsync(Ct)}");
        }

        await _factory.SetSlideScanAsync(s.Community, true, Ct);
        var accepted = await CaseEntryTests.UploadAsync(s.Owner, s.Case.Id, content, name, contentType);
        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync(Ct));
        var done = await s.Owner.PostAsync($"/api/uploads/{started.UploadId}/complete", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.Created, await done.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CaseDocuments.CountAsync(d => d.CaseId == s.Case.Id && d.Kind == CaseDocumentKind.Wsi, Ct))).Should().Be(0, "they stay plain files, no slide");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == s.Case.Id && i.OriginalFileName == name, Ct))).Should().Be(2);
    }

    private async Task<bool> CanAddSlidesAsync(Scene s) =>
        (await s.Owner.GetFromJsonAsync<CaseDto>($"/api/cases/{s.Case.Id}", Json, Ct))!.Can.AddSlides;

    // True when the case has no stored file row and no document row.
    private bool NothingStored(Scene s) =>
        _factory.WithDbContextAsync(async db => !await db.CaseImages.AnyAsync(i => i.CaseId == s.Case.Id, Ct) && !await db.CaseDocuments.AnyAsync(d => d.CaseId == s.Case.Id, Ct)).GetAwaiter().GetResult();

    private async Task<UploadLinkCreatedDto> LinkAsync(Scene s)
    {
        var response = await s.Owner.PostAsync($"/api/cases/{s.Case.Id}/upload-links", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadLinkCreatedDto>(Ct))!;
    }

    private Task<HttpResponseMessage> PostStartAsync(HttpClient client, Guid caseId, string fileName, long size, string sha256) =>
        client.PostAsJsonAsync($"/api/cases/{caseId}/uploads", new { fileName, size, sha256 }, Ct);

    private async Task<UploadSessionCreatedDto> StartOkAsync(HttpClient client, Guid caseId, byte[] content, string name)
    {
        var response = await PostStartAsync(client, caseId, name, content.Length, ResumableUploadTests.Sha(content));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionCreatedDto>(Ct))!;
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, Guid uploadId, int index, byte[] bytes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/uploads/{uploadId}/chunks/{index}") { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Headers.Add("X-Chunk-Sha256", ResumableUploadTests.Sha(bytes));
        return await client.SendAsync(request, Ct);
    }

    private static async Task<UploadSessionDto> GetAsync(HttpClient client, Guid uploadId)
    {
        var response = await client.GetAsync($"/api/uploads/{uploadId}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<UploadSessionDto>(Ct))!;
    }

    private string SessionFolder(Guid id) => Path.Combine(_factory.FilesRoot, "uploads", id.ToString("N"));

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private async Task<Scene> SceneAsync(string prefix, bool community)
    {
        var home = await _factory.CreateCommunityAsync(Ct, prefix);
        if (community)
        {
            await _factory.SetSlideScanAsync(home.Id, true, Ct);
        }

        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, account) = await _factory.SignedInClientAsync(prefix, Ct);
        await _factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return new Scene(home.Id, group.Id, owner, account.Id, @case);
    }

    private sealed record Scene(Guid Community, Guid Group, HttpClient Owner, Guid OwnerId, Case Case);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSlideScanUploadTests(SqliteResumableApiFactory factory) : SlideScanUploadTests(factory), IClassFixture<SqliteResumableApiFactory>;

public sealed class PostgresSlideScanUploadTests(PostgresResumableApiFactory factory) : SlideScanUploadTests(factory), IClassFixture<PostgresResumableApiFactory>;
