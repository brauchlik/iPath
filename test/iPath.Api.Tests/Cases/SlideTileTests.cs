using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Xml.Linq;
using ImageMagick;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Cases;

// V1a, a stored .dzi.zip as a slide: the descriptor and the raw tiles of GET /api/files/{id}/dzi and .../dzi_files/..., with the
// access of the file itself (drafts, trash, removed: the same 404), strict addresses, JPEG and WebP only, and the browser
// caching of a day with the SHA-256 as ETag.
public abstract class SlideTileTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Where
    {
        Published,
        Draft,
        Trashed,
        Removed,
    }

    public static TheoryData<D1Role, Where, bool> Visibility() => new()
    {
        { D1Role.Owner, Where.Published, true },
        { D1Role.Member, Where.Published, true },
        { D1Role.SecondMember, Where.Published, true },
        { D1Role.NonMember, Where.Published, false },
        { D1Role.OtherCommunityAdmin, Where.Published, false },
        { D1Role.Owner, Where.Draft, true },
        { D1Role.Member, Where.Draft, false },
        { D1Role.CommunityAdmin, Where.Draft, false },
        { D1Role.SystemAdmin, Where.Draft, false },
        { D1Role.Owner, Where.Trashed, false },
        { D1Role.SystemAdmin, Where.Trashed, false },
        { D1Role.Member, Where.Removed, false },
        { D1Role.NonMember, Where.Removed, false },
    };

    public static TheoryData<string> NotTiles() => new()
    {
        { "11/0_0.jpeg" },
        { "99/0_0.jpeg" },
        { "10/3_0.jpeg" },
        { "10/0_2.jpeg" },
        { "10/0_0.png" },
        { "10/0_0.webp" },
        { "10/0_0.jpg.png" },
        { "10/0_0" },
        { "10/0_0." },
        { "10/_0.jpeg" },
        { "10/0_.jpeg" },
        { "10/00_0.jpeg" },
        { "10/0_00.jpeg" },
        { "010/0_0.jpeg" },
        { "10/+0_0.jpeg" },
        { "10/0_-1.jpeg" },
        { "10/ 0_0.jpeg" },
        { "10/0_0.JPEG" },
        { "10/١_0.jpeg" },
        { "10/0_0_0.jpeg" },
        { "10/9999999999_0.jpeg" },
        { "1e1/0_0.jpeg" },
        { "%2e%2e/0_0.jpeg" },
        { "10/%2e%2e%2fslide.dzi" },
        { "10%2f0_0.jpeg" },
        { "10/..%5c0_0.jpeg" },
        { "10/slide_files%2f10%2f0_0.jpeg" },
        { "10/..%2f..%2f..%2fsecret.jpeg" },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Visibility))]
    public async Task SlideEndpoints_PerRoleAndState_OnlyWhereTheFileIsSeen(D1Role role, Where where, bool sees)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), where);
        var client = scene.Clients[role];
        var expected = sees ? HttpStatusCode.OK : HttpStatusCode.NotFound;

        var download = await client.GetAsync($"/api/files/{slide.File}", Ct);
        var descriptor = await client.GetAsync($"/api/files/{slide.File}/dzi", Ct);
        var tile = await client.GetAsync($"/api/files/{slide.File}/dzi_files/10/0_0.jpeg", Ct);

        download.StatusCode.Should().Be(expected, "the slide endpoints follow the file's own visibility");
        descriptor.StatusCode.Should().Be(expected);
        tile.StatusCode.Should().Be(expected);
        if (!sees)
        {
            (await tile.Content.ReadAsByteArrayAsync(Ct)).Take(2).Should().NotEqual([0xFF, 0xD8], "a refusal carries no tile");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Descriptor_OfASlide_IsRewrittenSoOpenSeadragonFindsTheTiles()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(new DziOptions(Name: "patient-name")), Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}/dzi", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/xml");
        var xml = await response.Content.ReadAsStringAsync(Ct);
        xml.Should().NotContain("patient-name");
        var image = XDocument.Parse(xml).Root!;
        image.Name.NamespaceName.Should().Be(DeepZoomNamespace);
        image.Attribute("Url")!.Value.Should().Be($"/api/files/{slide.File}/dzi_files/");
        image.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value)
            .Should().Contain([new("Format", "jpeg"), new("Overlap", "1"), new("TileSize", "254")]);
        var size = image.Elements().Single();
        (size.Attribute("Width")!.Value, size.Attribute("Height")!.Value).Should().Be(("600", "400"));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("jpeg", "image/jpeg", false)]
    [InlineData("jpeg", "image/jpeg", true)]
    [InlineData("webp", "image/webp", false)]
    public async Task Tile_OfASlide_IsTheStoredBytesWithTheirOwnType(string format, string contentType, bool deflated)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var zip = DziZip(new DziOptions(Format: format, DeflateTiles: deflated));
        var slide = await SlideAsync(scene, zip, Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}/dzi_files/10/2_1.{format}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(contentType);
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(TileOf(zip, $"slide_files/10/2_1.{format}"));
        response.Content.Headers.ContentLength.Should().BeGreaterThan(100);
    }

    // X9 (H1): the tile index takes the one uncompressed limit, not the upload limit: a slide smaller than the upload limit that
    // unpacks to more than it serves its tiles.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tile_OfASlideUnpackingBeyondTheUploadLimit_IsServed()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var zip = DziZipBeyondTheUploadLimit();
        zip.LongLength.Should().BeLessThan(ApiFactory.MaxUploadBytes);
        var slide = await SlideAsync(scene, zip, Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}/dzi_files/10/2_1.jpeg", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(TileOf(zip, "slide_files/10/2_1.jpeg"));
    }

    // X9 (H1): a stored slide that unpacks beyond the one uncompressed limit (4 x the test's upload limit) gets neither tiles nor a
    // thumbnail; the thumbnail no longer reads it without a limit.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Slide_UnpackingBeyondTheUncompressedLimit_NoTileAndThePlaceholderThumbnail()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var slide = await _factory.AddSlideAsync(@case.Id, DziZipBeyondTheUploadLimit(paddingKiB: 512), Ct);
        var member = scene.Clients[D1Role.Member];

        var tile = await member.GetAsync($"/api/files/{slide.Id}/dzi_files/10/2_1.jpeg", Ct);
        var thumbnail = await member.GetAsync($"/api/images/{slide.Id}/thumbnails/small", Ct);

        tile.StatusCode.Should().Be(HttpStatusCode.NotFound);
        thumbnail.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Slide_WithAMetadataFileBesideTheLevels_ServesDescriptorAndTiles()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var zip = DziZip(new DziOptions(Format: "webp", Overlap: 1, TileSize: 254, BesideTheLevels: "meta.xml"));
        var slide = await SlideAsync(scene, zip, Where.Published);
        var client = scene.Clients[D1Role.Member];

        var descriptor = await client.GetAsync($"/api/files/{slide.File}/dzi", Ct);
        var tile = await client.GetAsync($"/api/files/{slide.File}/dzi_files/10/2_1.webp", Ct);
        var metadata = await client.GetAsync($"/api/files/{slide.File}/dzi_files/meta.xml", Ct);

        descriptor.StatusCode.Should().Be(HttpStatusCode.OK);
        tile.StatusCode.Should().Be(HttpStatusCode.OK);
        (await tile.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(TileOf(zip, "slide_files/10/2_1.webp"));
        metadata.StatusCode.Should().Be(HttpStatusCode.NotFound, "only tiles leave the zip");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tile_JpgAndJpegAreOneFormat_AskedWithEitherSpelling()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), Where.Published);

        var jpg = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}/dzi_files/10/0_0.jpg", Ct);

        jpg.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NotTiles))]
    public async Task Tile_UnknownOrMalformedAddress_404(string address)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync(new Uri($"/api/files/{slide.File}/dzi_files/{address}", UriKind.Relative), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("png")]
    [InlineData("html")]
    [InlineData("gif")]
    public async Task Tile_EntryHoldsOtherBytesThanJpegOrWebp_404(string kind)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var bytes = kind switch
        {
            "png" => TestContent.ImageBytes(MagickFormat.Png, 16, 16),
            "gif" => TestContent.ImageBytes(MagickFormat.Gif, 16, 16),
            _ => Html(),
        };
        var slide = await SlideAsync(scene, DziZip(new DziOptions(TileBytes: bytes)), Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}/dzi_files/10/0_0.jpeg", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("text", "note.txt")]
    [InlineData("zip", "data.zip")]
    [InlineData("pyramid", "slide.tif")]
    [InlineData("png", "photo.png")]
    public async Task SlideEndpoints_OfAFileThatIsNoDziSlide_404(string content, string fileName)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var file = await UploadAsync(scene, FileUploadTests.Content(content), fileName, Where.Published);

        var descriptor = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{file.File}/dzi", Ct);
        var tile = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{file.File}/dzi_files/0/0_0.jpeg", Ct);

        (descriptor.StatusCode, tile.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tile_ADeflatedZipBomb_NotInflatedBeyondTheTileCap()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var bomb = new byte[12 * 1024 * 1024];
        bomb[0] = 0xFF;
        bomb[1] = 0xD8;
        bomb[2] = 0xFF;
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var slide = await _factory.AddSlideAsync(@case.Id, DziZip(new DziOptions(TileBytes: bomb, DeflateTiles: true, Width: 300, Height: 200)), Ct);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.Id}/dzi_files/9/0_0.jpeg", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/dzi")]
    [InlineData("/dzi_files/10/0_0.jpeg")]
    [InlineData("")]
    public async Task Response_ForAMember_IsCachedForADayAsPrivateWithTheHashAsStrongETag(string path)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var zip = DziZip();
        var slide = await SlideAsync(scene, zip, Where.Published);

        var response = await scene.Clients[D1Role.Member].GetAsync($"/api/files/{slide.File}{path}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.ToString().Should().Be("max-age=86400, private");
        response.Headers.ETag!.IsWeak.Should().BeFalse();
        response.Headers.ETag.Tag.Should().Be($"\"{slide.Hash}\"");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/dzi")]
    [InlineData("/dzi_files/10/0_0.jpeg")]
    [InlineData("")]
    public async Task Response_IfNoneMatchWithItsETag_304WithoutBody(string path)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), Where.Published);
        var member = scene.Clients[D1Role.Member];
        var first = await member.GetAsync($"/api/files/{slide.File}{path}", Ct);

        var second = await ConditionalAsync(member, $"/api/files/{slide.File}{path}", first.Headers.ETag!);

        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
        (await second.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/dzi")]
    [InlineData("/dzi_files/10/0_0.jpeg")]
    [InlineData("")]
    public async Task Response_RevalidatedAfterTheCaseIsRemoved_404NotA304(string path)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), Where.Published);
        var member = scene.Clients[D1Role.Member];
        var first = await member.GetAsync($"/api/files/{slide.File}{path}", Ct);
        await RemoveCaseAsync(slide.Case);

        var second = await ConditionalAsync(member, $"/api/files/{slide.File}{path}", first.Headers.ETag!);

        second.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_OfASlide_AnswersARangeWithTheBytesAskedFor()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var zip = DziZip();
        var slide = await SlideAsync(scene, zip, Where.Published);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/files/{slide.File}");
        request.Headers.Range = new RangeHeaderValue(100, 199);

        var response = await scene.Clients[D1Role.Member].SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Headers.GetValues("Accept-Ranges").Should().Equal("bytes");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(zip.AsSpan(100, 100).ToArray());
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tile_OfADeletedFile_DirectoryForgottenAndTileGone()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var slide = await SlideAsync(scene, DziZip(), Where.Draft);
        var slides = (DziSlides)_factory.Services.GetRequiredService<IDziSlides>();
        var owner = scene.Clients[D1Role.Owner];
        (await owner.GetAsync($"/api/files/{slide.File}/dzi_files/10/0_0.jpeg", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        slides.IsCached(slide.File).Should().BeTrue("the directory is read once and kept");

        var removed = await owner.DeleteAsync($"/api/cases/{slide.Case}/images/{slide.File}", Ct);

        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        slides.IsCached(slide.File).Should().BeFalse("the cache entry goes with the file");
        (await owner.GetAsync($"/api/files/{slide.File}/dzi_files/10/0_0.jpeg", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static byte[] TileOf(byte[] zip, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        using var entry = archive.GetEntry(name)!.Open();
        using var bytes = new MemoryStream();
        entry.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static async Task<HttpResponseMessage> ConditionalAsync(HttpClient client, string path, EntityTagHeaderValue tag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.IfNoneMatch.Add(tag);
        return await client.SendAsync(request, Ct);
    }

    private sealed record Slide(Guid Case, Guid File, string Hash);

    private async Task<Slide> SlideAsync(D1Scene scene, byte[] zip, Where where)
    {
        var slide = await UploadAsync(scene, zip, "slide.dzi.zip", where);
        var kind = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().Where(d => d.Id == slide.File).Select(d => d.Kind).SingleAsync(Ct));
        kind.Should().Be(CaseDocumentKind.Wsi);
        return slide;
    }

    private async Task<Slide> UploadAsync(D1Scene scene, byte[] bytes, string fileName, Where where)
    {
        var owner = scene.Clients[D1Role.Owner];
        var created = await owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "Slide" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var draft = (await created.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        var uploaded = await CaseEntryTests.UploadAsync(owner, draft.Id, bytes, fileName, "application/octet-stream");
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Ct));
        var file = (await uploaded.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
        if (where is Where.Published or Where.Removed)
        {
            var version = (await owner.GetFromJsonAsync<CaseDto>($"/api/cases/{draft.Id}", JsonOptions, Ct))!.Version;
            var published = await owner.PostAsJsonAsync($"/api/cases/{draft.Id}/publish", new { version }, Ct);
            published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync(Ct));
        }

        if (where == Where.Removed)
        {
            await RemoveCaseAsync(draft.Id);
        }

        if (where == Where.Trashed)
        {
            await _factory.WithDbContextAsync(async db =>
            {
                (await db.Cases.SingleAsync(c => c.Id == draft.Id, Ct)).MoveToTrash(1, _factory.Time.GetUtcNow());
                return await db.SaveChangesAsync(Ct);
            });
        }

        return new Slide(draft.Id, file.Id, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
    }

    private Task RemoveCaseAsync(Guid caseId) =>
        _factory.WithDbContextAsync(async db =>
        {
            (await db.Cases.SingleAsync(c => c.Id == caseId, Ct)).Remove("Test removal", _factory.Time.GetUtcNow());
            return await db.SaveChangesAsync(Ct);
        });

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSlideTileTests(SqliteApiFactory factory) : SlideTileTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresSlideTileTests(PostgresApiFactory factory) : SlideTileTests(factory), IClassFixture<PostgresApiFactory>;
