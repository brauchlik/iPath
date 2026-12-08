using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using ImageMagick;
using iPath.Api.Security;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Cases;

// F1, uploads of any file through HTTP: the kind each content lands as (never by name), the download-only serving with its
// headers, the size cap while streaming, the .dzi.zip checks, the WSI thumbnails and their colours, rights and drafts.
public abstract class FileUploadTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string P(string url) => new Uri(url).PathAndQuery;

    public static TheoryData<string, string, CaseDocumentKind, string> Contents() => new()
    {
        { "text", "note.txt", CaseDocumentKind.File, "application/octet-stream" },
        { "html", "page.html", CaseDocumentKind.File, "application/octet-stream" },
        { "svg", "picture.svg", CaseDocumentKind.File, "application/octet-stream" },
        { "pdf", "report.pdf", CaseDocumentKind.File, "application/pdf" },
        { "zip", "data.zip", CaseDocumentKind.File, "application/zip" },
        { "fake-dzi", "slide.dzi.zip", CaseDocumentKind.File, "application/zip" },
        { "dzi", "slide.dzi.zip", CaseDocumentKind.Wsi, "application/zip" },
        { "dzi-webp", "slide.dzi.zip", CaseDocumentKind.Wsi, "application/zip" },
        { "dzi-other-name", "slide.zip", CaseDocumentKind.Wsi, "application/zip" },
        { "dzi-metadata-beside-levels", "slide.dzi.zip", CaseDocumentKind.Wsi, "application/zip" },
        { "pyramid", "slide.tif", CaseDocumentKind.Wsi, "image/tiff" },
        { "svs", "slide.svs", CaseDocumentKind.Wsi, "image/tiff" },
        { "multipage", "scan.tif", CaseDocumentKind.Image, "image/tiff" },
        { "png", "photo.png", CaseDocumentKind.Image, "image/png" },
    };

    public static TheoryData<string, string> NonImages() => new()
    {
        { "text", "note.txt" },
        { "html", "page.html" },
        { "svg", "picture.svg" },
        { "zip", "data.zip" },
        { "dzi", "slide.dzi.zip" },
        { "dzi-beyond-the-upload-limit", "big.dzi.zip" },
        { "pyramid", "slide.tif" },
    };

    public static TheoryData<string> NotSlides() => new()
    {
        { "fake-dzi" },
        { "dzi-no-descriptor-name-only" },
        { "dzi-missing-top-tile" },
        { "dzi-tile-outside-grid" },
        { "dzi-dot-dot-entry" },
        { "dzi-absolute-entry" },
        { "dzi-backslash-entry" },
        { "dzi-unknown-file-in-a-level" },
        { "dzi-doctype" },
        { "dzi-zip-bomb" },
        { "dzi-huge-dimensions" },
        { "dzi-wrong-format" },
    };

    internal static byte[] Content(string name) => name switch
    {
        "text" => Text("Plain text of a file."),
        "html" => Html(),
        "svg" => Svg(),
        "pdf" => Text("%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n"),
        "zip" => PlainZip(),
        "fake-dzi" or "dzi-no-descriptor-name-only" => DziZip(new DziOptions(Descriptor: false)),
        "dzi" or "dzi-other-name" => DziZip(),
        "dzi-webp" => DziZip(new DziOptions(Format: "webp")),
        "dzi-metadata-beside-levels" => DziZip(new DziOptions(Format: "webp", BesideTheLevels: "meta.xml")),
        "dzi-backslash-entry" => DziZip(new DziOptions(EvilEntry: "slide_files\\9\\0_0.jpeg")),
        "dzi-unknown-file-in-a-level" => DziZip(new DziOptions(BesideTheLevels: "10/readme.txt")),
        "dzi-corrupt-tiles" => DziZip(new DziOptions(CorruptTiles: true)),
        "dzi-huge-tiles" => DziZip(new DziOptions(HugeDeclaredTiles: true)),
        "dzi-missing-top-tile" => DziZip(new DziOptions(OmitOneTopTile: true)),
        "dzi-tile-outside-grid" => DziZip(new DziOptions(TileOutsideTheGrid: true)),
        "dzi-dot-dot-entry" => DziZip(new DziOptions(EvilEntry: "../outside.txt")),
        "dzi-absolute-entry" => DziZip(new DziOptions(EvilEntry: "/etc/passwd")),
        "dzi-doctype" => DziZip(new DziOptions(DescriptorXml: $"<?xml version=\"1.0\"?><!DOCTYPE Image [<!ENTITY x \"y\">]><Image xmlns=\"{DeepZoomNamespace}\" Format=\"jpeg\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"400\" Width=\"600\"/></Image>")),
        // X9 (H1): 8 MiB of zeros, beyond the uncompressed limit (4 x the test's upload limit of 1 MiB).
        "dzi-zip-bomb" => DziZip(new DziOptions(BombEntries: 8)),
        "dzi-beyond-the-upload-limit" => DziZipBeyondTheUploadLimit(),
        "dzi-huge-dimensions" => DziZip(new DziOptions(DescriptorXml: $"<?xml version=\"1.0\"?><Image xmlns=\"{DeepZoomNamespace}\" Format=\"jpeg\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"900000000\" Width=\"900000000\"/></Image>")),
        "dzi-wrong-format" => DziZip(new DziOptions(DescriptorXml: $"<?xml version=\"1.0\"?><Image xmlns=\"{DeepZoomNamespace}\" Format=\"exe\" Overlap=\"1\" TileSize=\"254\"><Size Height=\"400\" Width=\"600\"/></Image>")),
        "pyramid" => PyramidTiff(ycbcr: false),
        "svs" => PyramidTiff(ycbcr: true),
        "multipage" => MultiPageTiff(),
        "png" => TestContent.ImageBytes(MagickFormat.Png, 32, 32),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Contents))]
    public async Task Upload_ByContent_LandsAsTheRightKind(string content, string fileName, CaseDocumentKind kind, string contentType)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = Content(content);

        var uploaded = await UploadOkAsync(scene.Owner, draft, bytes, fileName);

        uploaded.Should().BeEquivalentTo(new { Kind = kind, ContentType = contentType, OriginalFileName = fileName, Size = (long)bytes.Length });
        var stored = await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == uploaded.Id, Ct));
        stored.Should().BeEquivalentTo(new { ContentType = contentType, ContentHash = Convert.ToHexStringLower(SHA256.HashData(bytes)), StorageProfileId = "local" });
        var document = await _factory.WithDbContextAsync(db => db.CaseDocuments.AsNoTracking().SingleAsync(d => d.Id == uploaded.Id, Ct));
        document.Kind.Should().Be(kind);
        var details = await DetailsAsync(scene.Owner, draft);
        details.Images.Select(i => i.Id).Should().BeEquivalentTo(kind == CaseDocumentKind.Image ? [uploaded.Id] : Array.Empty<Guid>());
        var node = details.Documents.Should().ContainSingle().Subject;
        node.Kind.Should().Be(kind);
        (kind == CaseDocumentKind.Image ? node.Image : node.File).Should().NotBeNull().And.BeEquivalentTo(new { uploaded.Id, Kind = kind });
        (kind == CaseDocumentKind.File ? uploaded.Thumbnails : null).Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NotSlides))]
    public async Task Upload_ZipThatIsNotADziStructure_IsAPlainFileWhateverItsName(string content)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);

        var uploaded = await UploadOkAsync(scene.Owner, draft, Content(content), "slide.dzi.zip");

        uploaded.Kind.Should().Be(CaseDocumentKind.File);
    }

    // CONV10: a converter may add slide.json (pixel size) at the root of a .dzi.zip. The server neither reads nor strips it: the slide
    // is accepted, the stored zip is the uploaded one byte for byte, and the file is not reachable as a tile. Any other root file
    // (here notes.txt) is treated the same, as before; a stray file inside a level folder still makes it a plain File (NotSlides).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("slide.json")]
    [InlineData("notes.txt")]
    public async Task Upload_DziZipWithAFileAtTheRoot_IsAWsiAndTheStoredZipIsUntouched(string rootFile)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = DziZip(new DziOptions(RootFile: rootFile, RootFileBytes: SlideJson));

        var uploaded = await UploadOkAsync(scene.Owner, draft, bytes, "slide.dzi.zip");

        uploaded.Kind.Should().Be(CaseDocumentKind.Wsi);
        var stored = await _factory.WithDbContextAsync(db => db.CaseImages.AsNoTracking().SingleAsync(i => i.Id == uploaded.Id, Ct));
        var blobs = _factory.Services.GetRequiredService<iPath.Application.Files.IBlobStorage>();
        await using var content = await blobs.OpenReadAsync(stored.StorageProfileId, stored.BlobKey, Ct);
        using var copy = new MemoryStream();
        await content!.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(bytes);
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(copy.ToArray()), System.IO.Compression.ZipArchiveMode.Read);
        using var entry = zip.GetEntry(rootFile)!.Open();
        using var entryBytes = new MemoryStream();
        await entry.CopyToAsync(entryBytes, Ct);
        entryBytes.ToArray().Should().Equal(SlideJson);
        (await scene.Owner.GetAsync($"/api/files/{uploaded.Id}/dzi_files/{rootFile}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await scene.Owner.GetAsync($"/api/files/{uploaded.Id}/dzi_files/10/0_0.jpeg", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NonImages))]
    public async Task Download_EveryNonImage_IsAnAttachmentWithASafeName(string content, string fileName)
    {
        var (response, _) = await DownloadAsync(content, fileName);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var disposition = response.Content.Headers.ContentDisposition;
        disposition.Should().NotBeNull("the file must never be shown inside the page");
        disposition!.DispositionType.Should().Be("attachment");
        (disposition.FileNameStar ?? disposition.FileName)!.Trim('"').Should().Be(fileName);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NonImages))]
    public async Task Download_EveryNonImage_IsSentWithNosniff(string content, string fileName)
    {
        var (response, _) = await DownloadAsync(content, fileName);

        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NonImages))]
    public async Task Download_EveryNonImage_IsSandboxedByContentSecurityPolicy(string content, string fileName)
    {
        var (response, _) = await DownloadAsync(content, fileName);

        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("text", "note.txt", "application/octet-stream")]
    [InlineData("html", "page.html", "application/octet-stream")]
    [InlineData("svg", "picture.svg", "application/octet-stream")]
    [InlineData("zip", "data.zip", "application/zip")]
    [InlineData("dzi", "slide.dzi.zip", "application/zip")]
    [InlineData("pyramid", "slide.tif", "image/tiff")]
    public async Task Download_ContentType_NeutralUnlessAKnownSafeType(string content, string fileName, string expected)
    {
        var (response, bytes) = await DownloadAsync(content, fileName);

        response.Content.Headers.ContentType!.MediaType.Should().Be(expected);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(NonImages))]
    public async Task ImageEndpoint_ForANonImage_NeverServesTheOriginalInline(string content, string fileName)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Content(content), fileName);

        var response = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_OfAnImage_IsAnAttachmentAndTheInlineAddressStaysInline()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Content("png"), "photo.png");

        var inline = await scene.Owner.GetAsync(P(uploaded.Original), Ct);
        var download = await scene.Owner.GetAsync(P(uploaded.Download), Ct);

        inline.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        inline.Content.Headers.ContentDisposition.Should().BeNull();
        download.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
    }

    // R19: the inline preview is for a PDF only; the download of the same file stays an attachment with the neutral type.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Preview_OfAPdf_IsInlineForOurOwnFrameWithoutScript_AndNothingElseIsPreviewed()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var pdf = await UploadOkAsync(scene.Owner, draft, Content("pdf"), "report.pdf");
        var html = await UploadOkAsync(scene.Owner, draft, Content("html"), "page.html");

        var preview = await scene.Owner.GetAsync($"{P(pdf.Download)}/preview", Ct);
        var download = await scene.Owner.GetAsync(P(pdf.Download), Ct);
        var notPdf = await scene.Owner.GetAsync($"{P(html.Download)}/preview", Ct);

        preview.StatusCode.Should().Be(HttpStatusCode.OK);
        preview.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        preview.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        preview.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        preview.Headers.GetValues("X-Frame-Options").Should().Equal("SAMEORIGIN");
        preview.Headers.GetValues("Content-Security-Policy").Should().Equal("default-src 'none'; frame-ancestors 'self'");
        (await preview.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Content("pdf"));
        download.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        download.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        notPdf.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_FileNameWithQuotesAndUnicode_IsEncodedAndRoundTrips()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        const string name = "report \"final\"; 100% é中.txt";
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(Text("x"));
        part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"file\"", FileNameStar = name };
        form.Add(part);
        var created = await scene.Owner.PostAsync($"/api/cases/{draft.Id}/images", form, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var uploaded = (await created.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;

        var response = await scene.Owner.GetAsync(P(uploaded.Download), Ct);

        var raw = string.Join(" ", response.Content.Headers.GetValues("Content-Disposition"));
        raw.Should().NotContain("\r").And.NotContain("\n").And.Contain("filename*=UTF-8''");
        response.Content.Headers.ContentDisposition!.FileNameStar.Should().Be(name);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_RangeRequest_AnswersPartialContent()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray();
        var uploaded = await UploadOkAsync(scene.Owner, draft, bytes, "ranged.bin");
        using var request = new HttpRequestMessage(HttpMethod.Get, P(uploaded.Download));
        request.Headers.Range = new RangeHeaderValue(100, 199);

        var response = await scene.Owner.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        response.Content.Headers.ContentRange!.ToString().Should().Be("bytes 100-199/5000");
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(bytes[100..200]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_WithTheEtag_AnswersNotModified()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Text("cached"), "cached.txt");
        var first = await scene.Owner.GetAsync(P(uploaded.Download), Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, P(uploaded.Download));
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);

        var second = await scene.Owner.SendAsync(request, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_Anonymous_401()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Text("private"), "private.txt");
        using var anonymous = _factory.CreateClient();

        var response = await anonymous.GetAsync(P(uploaded.Download), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_OfADraft_OnlyItsSenderSeesIt()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Text("draft"), "draft.txt");

        var asOwner = await scene.Owner.GetAsync(P(uploaded.Download), Ct);
        var asMember = await scene.Member.GetAsync(P(uploaded.Download), Ct);
        var asOutsider = await scene.Outsider.GetAsync(P(uploaded.Download), Ct);

        asOwner.StatusCode.Should().Be(HttpStatusCode.OK);
        asMember.StatusCode.Should().Be(HttpStatusCode.NotFound);
        asOutsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Download_AfterPublishing_MembersSeeItOutsidersStillDont()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, PyramidTiff(ycbcr: false), "slide.tif");
        await PublishAsync(scene.Owner, draft.Id);

        (await scene.Member.GetAsync(P(uploaded.Download), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.Member.GetAsync(P(uploaded.Thumbnails!.Small), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.Outsider.GetAsync(P(uploaded.Download), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await scene.Outsider.GetAsync(P(uploaded.Thumbnails.Small), Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, HttpStatusCode.Forbidden)]
    [InlineData(true, HttpStatusCode.NotFound)]
    public async Task Upload_File_ByANonEditor_RefusedAsForImages(bool outsider, HttpStatusCode expected)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        await PublishAsync(scene.Owner, draft.Id);

        var response = await CaseEntryTests.UploadAsync(outsider ? scene.Outsider : scene.Member, draft.Id, Text("nope"), "nope.txt", "text/plain");

        response.StatusCode.Should().Be(expected);
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == draft.Id, Ct))).Should().Be(0);
    }

    // Break: the size cap checked only after the whole body was read.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_FileBodyFarOverTheCap_RefusedWithoutReadingItAll()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var body = new GeneratedStream(Text("plain text, not an image, then zeros"), ApiFactory.MaxUploadBytes * 16);
        using var form = new MultipartFormDataContent();
        var part = new StreamContent(body);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", "endless.bin");

        HttpResponseMessage response;
        try
        {
            response = await scene.Owner.PostAsync($"/api/cases/{draft.Id}/images", form, Ct);
        }
        catch (HttpRequestException)
        {
            response = new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge);
        }

        if (response.StatusCode != HttpStatusCode.RequestEntityTooLarge)
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await response.ProblemCodeAsync(Ct)).Should().Be("Image.TooLarge");
        }

        body.BytesRead.Should().BeLessThan(ApiFactory.MaxUploadBytes * 4, "the server stops reading near the cap, it never buffers the file");
        BlobFiles(draft.Id).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == draft.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_FileOfExactlyTheCap_IsStoredWhole()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = new byte[ApiFactory.MaxUploadBytes];
        RandomNumberGenerator.Fill(bytes);
        bytes[0] = 0x00;

        var uploaded = await UploadOkAsync(scene.Owner, draft, bytes, "exact.bin");

        uploaded.Size.Should().Be(ApiFactory.MaxUploadBytes);
        var back = await scene.Owner.GetByteArrayAsync(P(uploaded.Download), Ct);
        SHA256.HashData(back).Should().Equal(SHA256.HashData(bytes));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_FileOneByteOverTheCap_RefusedAndNothingStored()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = new byte[ApiFactory.MaxUploadBytes + 1];

        var response = await CaseEntryTests.UploadAsync(scene.Owner, draft.Id, bytes, "over.bin", "application/octet-stream");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Image.TooLarge");
        BlobFiles(draft.Id).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_EmptyFile_IsAFileOfSizeZero()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);

        var uploaded = await UploadOkAsync(scene.Owner, draft, [], "empty.bin");

        uploaded.Should().BeEquivalentTo(new { Kind = CaseDocumentKind.File, Size = 0L });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Upload_Endpoint_RaisesItsOwnBodyLimitAndTheHostKeepsASmallOne()
    {
        var limits = _factory.Services.GetRequiredService<Application.Files.UploadLimits>();
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        var upload = endpoints.Single(e => e.RoutePattern.RawText == "/api/cases/{id:guid}/images" && e.Metadata.GetMetadata<IAcceptsMetadata>() is not null);

        upload.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(limits.MaxBytes + (1024 * 1024));
        var questionnaireCap = _factory.Services.GetRequiredService<Application.Questionnaires.QuestionnaireLimits>().MaxBytes + (1024 * 1024);
        var questionnaireUploads = endpoints.Where(e => e.RoutePattern.RawText is "/api/admin/questionnaires/" or "/api/admin/questionnaires/{id:guid}/versions"
            && e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains("POST")).ToList();
        questionnaireUploads.Should().HaveCount(2);
        questionnaireUploads.Should().OnlyContain(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize == questionnaireCap);
        // FB1: the feedback endpoint carries a limit too, but it LOWERS the host's 1 MB (48 KB); it is pinned in FeedbackTests, not an upload.
        var feedbackSend = endpoints.Single(e => e.RoutePattern.RawText == "/api/feedback");
        feedbackSend.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().BeLessThan(HostingSetup.DefaultMaxRequestBodyBytes);
        // CT1: the news and page writes carry a limit too, 256 KB (a text of at most 50 000 characters), pinned by name; it lowers the host's 1 MB.
        var contentWrites = endpoints.Where(e => (e.RoutePattern.RawText, string.Join(",", e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])) is
            ("/api/admin/news/", "POST") or ("/api/admin/news/{id:guid}", "PUT") or ("/api/admin/pages/", "POST") or ("/api/admin/pages/{name}", "PUT")).ToList();
        contentWrites.Should().HaveCount(4);
        contentWrites.Should().OnlyContain(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize == 256 * 1024);
        // UPRES1: the chunk endpoint carries the largest chunk size (64 MiB), pinned by name; the cap of the whole file is checked at start and again while the file is stored at complete.
        var chunkPut = endpoints.Single(e => e.RoutePattern.RawText == "/api/uploads/{uploadId:guid}/chunks/{index:int}");
        chunkPut.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(Application.UploadSessions.UploadSessionSettings.MaxChunkBytes, "the largest chunk the setting allows; the Content-Length check does the exact work");
        endpoints.Except(questionnaireUploads).Where(e => e != upload && e != feedbackSend && e != chunkPut && !contentWrites.Contains(e)).Should().OnlyContain(e => e.Metadata.GetMetadata<IRequestSizeLimitMetadata>() == null, "no other endpoint raises the limit");
        _factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits.MaxRequestBodySize.Should().Be(HostingSetup.DefaultMaxRequestBodyBytes);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Upload_DefaultCap_IsFourGigabytes()
    {
        Application.Files.UploadLimits.DefaultMaxBytes.Should().Be(4L * 1024 * 1024 * 1024);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Remove_FileAndSlide_DeletesRowFileAndLeavesImagesAlone()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var image = await UploadOkAsync(scene.Owner, draft, Content("png"), "keep.png");
        var file = await UploadOkAsync(scene.Owner, draft, Text("go"), "go.txt");
        var slide = await UploadOkAsync(scene.Owner, draft, PyramidTiff(ycbcr: false), "go.tif");

        foreach (var id in new[] { file.Id, slide.Id })
        {
            var response = await scene.Owner.DeleteAsync($"/api/cases/{draft.Id}/images/{id}", Ct);
            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var details = await DetailsAsync(scene.Owner, draft.Id);
        details.Images.Select(i => i.Id).Should().Equal(image.Id);
        BlobFiles(draft.Id).Should().ContainSingle();
    }

    // Real Aperio files (checked locally) are JPEG tiles with photometric YCbCr; the decoder gives their colours as they are.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfAJpegYCbCrPyramid_KeepsTheTissueColour()
    {
        var pixel = await ThumbnailPixelAsync("svs", "CMU-like.svs", "small");

        AssertNear(pixel, Tissue);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfAPlainPyramidTiff_KeepsTheTissueColourToo()
    {
        var pixel = await ThumbnailPixelAsync("pyramid", "slide.tif", "small");

        AssertNear(pixel, Tissue);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("dzi")]
    [InlineData("dzi-webp")]
    [InlineData("dzi-beyond-the-upload-limit")]
    public async Task Thumbnail_OfADziZip_IsBuiltFromALevelWithTheTissueColour(string content)
    {
        var pixel = await ThumbnailPixelAsync(content, "slide.dzi.zip", "medium");

        AssertNear(pixel, Tissue);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfAPyramid_IsMadeFromASmallLevelAtMostTheRequestedSize()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, PyramidTiff(ycbcr: false), "slide.tif");

        var thumbnail = await scene.Owner.GetByteArrayAsync(P(uploaded.Thumbnails!.Small), Ct);

        var info = new MagickImageInfo(thumbnail);
        info.Format.Should().Be(MagickFormat.Jpeg);
        Math.Max(info.Width, info.Height).Should().BeLessThanOrEqualTo(160);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfASlideWithUnreadableTiles_IsThePlaceholderNotAServerError()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Content("dzi-corrupt-tiles"), "broken.dzi.zip");
        uploaded.Kind.Should().Be(CaseDocumentKind.Wsi);

        var response = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}/thumbnails/small", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfASlideWhoseTilesDeclareAHugeSize_IsThePlaceholderWithoutDecodingAndNotTriedAgain()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Content("dzi-huge-tiles"), "huge.dzi.zip");
        uploaded.Kind.Should().Be(CaseDocumentKind.Wsi);
        var thumbnails = (iPath.Infrastructure.Files.MagickThumbnails)_factory.Services.GetRequiredService<iPath.Application.Files.IThumbnails>();
        var (attempts, decodes) = (thumbnails.RenderAttempts, thumbnails.TileDecodes);

        var first = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}/thumbnails/small", Ct);
        var second = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}/thumbnails/small", Ct);

        first.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
        second.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
        thumbnails.TileDecodes.Should().Be(decodes, "a tile that declares more than a tile can hold is refused from its header");
        thumbnails.RenderAttempts.Should().Be(attempts + 1, "the failure is remembered per image and size");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("negative")]
    [InlineData("past-the-end")]
    public async Task Thumbnail_OfASlideWithACraftedTileEntry_IsThePlaceholderNotAServerError(string variant)
    {
        var scene = await SceneAsync();
        Action<byte[], List<byte>> patch = variant == "negative" ? ZipCraft.NegativeZip64Offset : ZipCraft.OffsetPastTheEnd;
        var crafted = ZipCraft.PatchCentral(DziZip(), "slide_files/10/0_0.jpeg", patch);
        var published = await _factory.CreateCaseAsync(scene.Group, scene.OwnerId, CaseState.Published, Ct);
        var slide = await AddSlideAsync(published.Id, crafted);

        var response = await scene.Member.GetAsync($"/api/images/{slide}/thumbnails/medium", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-iPath-Placeholder").Should().Equal("missing");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("negative", "slide.dzi")]
    [InlineData("negative", "slide_files/10/0_0.jpeg")]
    [InlineData("past-the-end", "slide.dzi")]
    [InlineData("past-the-end", "slide_files/10/0_0.jpeg")]
    public async Task Upload_ZipWithACraftedEntry_IsAPlainFileNotAServerError(string variant, string entry)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        Action<byte[], List<byte>> patch = variant == "negative" ? ZipCraft.NegativeZip64Offset : ZipCraft.OffsetPastTheEnd;

        var uploaded = await UploadOkAsync(scene.Owner, draft, ZipCraft.PatchCentral(DziZip(), entry, patch), "crafted.dzi.zip");

        uploaded.Kind.Should().Be(CaseDocumentKind.File);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("a\r\nX-Evil: 1.png", "aX-Evil: 1.png")]
    [InlineData("​​", "download")]
    [InlineData("tab\there.png", "tabhere.png")]
    public async Task Download_LegacyFileNameWithControlCharacters_IsCleanedNotA500(string stored, string served)
    {
        var scene = await SceneAsync();
        var published = await _factory.CreateCaseAsync(scene.Group, scene.OwnerId, CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(published.Id, 0, stored, "image/png", Content("png"), Ct);

        var response = await scene.Member.GetAsync($"/api/files/{image.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var raw = string.Join(" ", response.Content.Headers.GetValues("Content-Disposition"));
        raw.Should().NotContain("\r").And.NotContain("\n");
        (response.Content.Headers.ContentDisposition!.FileNameStar ?? response.Content.Headers.ContentDisposition.FileName)!.Trim('"').Should().Be(served);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_ManyFormFieldsBeforeTheFile_RefusedBeforeTheFileIsLookedAt()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        using var form = new MultipartFormDataContent();
        for (var i = 0; i < 20; i++)
        {
            form.Add(new StringContent("x"), $"field{i}");
        }

        form.Add(new ByteArrayContent(Text("late")), "file", "late.txt");
        var response = await scene.Owner.PostAsync($"/api/cases/{draft.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Upload.FormInvalid");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == draft.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_HugeFormFieldBeforeTheFile_RefusedWithoutReadingItAll()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var body = new GeneratedStream(Text("not a file, a field"), 512 * 1024);
        using var form = new MultipartFormDataContent();
        form.Add(new StreamContent(body), "field");
        form.Add(new ByteArrayContent(Text("late")), "file", "late.txt");

        HttpResponseMessage response;
        try
        {
            response = await scene.Owner.PostAsync($"/api/cases/{draft.Id}/images", form, Ct);
        }
        catch (HttpRequestException)
        {
            response = new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.BytesRead.Should().BeLessThan(512 * 1024, "the form field is not read to its end");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Upload_OneSmallFormFieldBeforeTheFile_StillWorks()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("note"), "comment");
        form.Add(new ByteArrayContent(Text("fine")), "file", "fine.txt");

        var response = await scene.Owner.PostAsync($"/api/cases/{draft.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OfAFile_404()
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Text("no thumbnail"), "plain.txt");

        var response = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}/thumbnails/small", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // A Wsi row written straight, as one from before the stricter directory check could exist: no upload check ran.
    private async Task<Guid> AddSlideAsync(Guid caseId, byte[] zip)
    {
        var document = CaseDocument.StoredFile(CaseDocumentKind.Wsi, Guid.CreateVersion7(), caseId, null, 0, null).Value;
        var key = CaseImage.BlobKeyFor(caseId, document.Id);
        var storage = _factory.Services.GetRequiredService<iPath.Application.Files.IBlobStorage>();
        await storage.WriteAsync(key, new MemoryStream(zip), Ct);
        var file = CaseImage.CreateFile(document.Id, caseId, "old.dzi.zip", "application/zip", zip.Length, storage.DefaultProfileId, key, Convert.ToHexStringLower(SHA256.HashData(zip))).Value;
        await _factory.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(file);
            },
            Ct);
        return document.Id;
    }

    private async Task<(HttpResponseMessage Response, byte[] Bytes)> DownloadAsync(string content, string fileName)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var bytes = Content(content);
        var uploaded = await UploadOkAsync(scene.Owner, draft, bytes, fileName);
        return (await scene.Owner.GetAsync(P(uploaded.Download), Ct), bytes);
    }

    private async Task<(int R, int G, int B)> ThumbnailPixelAsync(string content, string fileName, string size)
    {
        var scene = await SceneAsync();
        var draft = await StartAsync(scene.Owner, scene.Group);
        var uploaded = await UploadOkAsync(scene.Owner, draft, Content(content), fileName);
        uploaded.Kind.Should().Be(CaseDocumentKind.Wsi);

        var response = await scene.Owner.GetAsync($"/api/images/{uploaded.Id}/thumbnails/{size}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("X-iPath-Placeholder").Should().BeFalse("a real thumbnail, not the placeholder");
        using var image = new MagickImage(await response.Content.ReadAsByteArrayAsync(Ct));
        var pixel = image.GetPixels().GetPixel((int)(image.Width / 2), (int)(image.Height / 2)).ToColor()!;
        return (pixel.R, pixel.G, pixel.B);
    }

    private static void AssertNear((int R, int G, int B) actual, (byte R, byte G, byte B) expected)
    {
        const int tolerance = 14;
        actual.R.Should().BeCloseTo(expected.R, tolerance);
        actual.G.Should().BeCloseTo(expected.G, tolerance);
        actual.B.Should().BeCloseTo(expected.B, tolerance);
    }

    private string[] BlobFiles(Guid caseId)
    {
        var folder = Path.Combine(_factory.FilesRoot, "blobs", "cases", caseId.ToString("N"));
        return Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
    }

    private static async Task<CaseVersionDto> StartAsync(HttpClient client, Guid groupId)
    {
        var response = await client.PostAsJsonAsync($"/api/groups/{groupId}/cases", new { title = "Files" }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
    }

    private static async Task<CaseImageDto> UploadOkAsync(HttpClient client, CaseVersionDto draft, byte[] bytes, string fileName)
    {
        var response = await CaseEntryTests.UploadAsync(client, draft.Id, bytes, fileName, "application/octet-stream");
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseImageDto>(JsonOptions, Ct))!;
    }

    private static async Task PublishAsync(HttpClient client, Guid caseId)
    {
        var version = (await DetailsAsync(client, caseId)).Version;
        var response = await client.PostAsJsonAsync($"/api/cases/{caseId}/publish", new { version }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<CaseDto> DetailsAsync(HttpClient client, CaseVersionDto draft) => await DetailsAsync(client, draft.Id);

    private static async Task<CaseDto> DetailsAsync(HttpClient client, Guid caseId)
    {
        var response = await client.GetAsync($"/api/cases/{caseId}", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CaseDto>(JsonOptions, Ct))!;
    }

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private sealed record Scene(HttpClient Owner, HttpClient Member, HttpClient Outsider, Guid Home, Guid Group, Guid OwnerId);

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Files");
        await factory.SetSlideScanAsync(home.Id, true, ct);
        var other = await factory.CreateCommunityAsync(ct, "Files elsewhere");
        var group = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        var (owner, ownerAccount) = await factory.SignedInClientAsync("filesowner", ct);
        var (member, memberAccount) = await factory.SignedInClientAsync("filesmember", ct);
        var (outsider, outsiderAccount) = await factory.SignedInClientAsync("filesoutsider", ct);
        await factory.AddMembershipAsync(home.Id, ownerAccount.Id, CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, memberAccount.Id, CommunityRole.Member, ct);
        await factory.AddMembershipAsync(other.Id, outsiderAccount.Id, CommunityRole.Member, ct);
        return new Scene(owner, member, outsider, home.Id, group.Id, ownerAccount.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteFileUploadTests(SqliteApiFactory factory) : FileUploadTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresFileUploadTests(PostgresApiFactory factory) : FileUploadTests(factory), IClassFixture<PostgresApiFactory>;
