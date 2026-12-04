using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// VIEW1: a comment on a slide (Wsi) carries the area it was written on, with a small picture of it. Through the host. Break checks (each
// turns a test red): accept a view on an Image; store the client's bytes as they came; keep the view on a tombstone; take the first
// region on a retry from the second.
public abstract class CommentViewTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Other
    {
        Image,
        Folder,
        File,
        ExternalSlide,
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_WithAView_Answers201AndTheCaseReadEditAndLockCarryTheSameView()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene, blind: true);
        var region = new { x = 0.125, y = 0.25, width = 0.5, height = 0.0000125, thumbnail = Convert.ToBase64String(Jpeg(150, 150)) };

        var response = await PostAsync(scene, D1Role.Member, caseId, slide, region);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var posted = (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        posted.ViewRegion.Should().BeEquivalentTo(new { X = 0.125, Y = 0.25, Width = 0.5, Height = 0.0000125 });
        posted.ViewRegion!.Thumbnail.Should().NotBeNullOrEmpty();
        var read = (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single(c => c.Id == posted.Id);
        read.ViewRegion.Should().Be(posted.ViewRegion);

        var edited = await scene.Clients[D1Role.Member].PutAsJsonAsync($"/api/cases/{caseId}/comments/{posted.Id}", new { text = "Edited" }, Ct);
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync(Ct));
        (await edited.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.ViewRegion.Should().Be(posted.ViewRegion);

        var locked = await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{posted.Id}/lock", null, Ct);
        locked.StatusCode.Should().Be(HttpStatusCode.OK, await locked.Content.ReadAsStringAsync(Ct));
        (await locked.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.ViewRegion.Should().Be(posted.ViewRegion);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_WithoutAView_HasNoViewAndTheColumnStaysNull()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, null);

        posted.ViewRegion.Should().BeNull();
        (await StoredAsync(posted.Id)).View.Should().BeNull();
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single(c => c.Id == posted.Id).ViewRegion.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-0.1, 0.0, 0.5, 0.5)]
    [InlineData(1.0, 0.0, 0.5, 0.5)]
    [InlineData(0.0, 0.0, 0.0, 0.5)]
    [InlineData(0.0, 0.0, 0.5, 0.0000001)]
    [InlineData(0.0, 0.0, 2.0, 0.5)]
    [InlineData(0.6, 0.0, 0.5, 0.5)]
    [InlineData(0.0, 0.5, 0.5, 0.5000099)]
    public async Task Post_RegionOutsideTheImage_400AndNothingStored(double x, double y, double width, double height)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var response = await PostAsync(scene, D1Role.Member, caseId, slide, new { x, y, width, height });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ViewRegionInvalid.Code);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().BeEmpty();
    }

    // A missing number is not a 0 (a window at the top-left corner): it is refused like any other bad number.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("""{"y":0.1,"width":0.2,"height":0.2}""")]
    [InlineData("""{"x":0.1,"width":0.2,"height":0.2}""")]
    [InlineData("""{"x":0.1,"y":0.1,"height":0.2}""")]
    [InlineData("""{"x":0.1,"y":0.1,"width":0.2}""")]
    [InlineData("""{"x":0.1,"y":null,"width":0.2,"height":0.2}""")]
    [InlineData("{}")]
    public async Task Post_RegionWithAMissingNumber_400ViewRegionInvalidAndNothingStored(string region)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);
        using var body = new StringContent($$"""{"text":"Look here","documentId":"{{slide}}","viewRegion":{{region}}}""", System.Text.Encoding.UTF8, "application/json");

        var response = await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{caseId}/comments", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ViewRegionInvalid.Code);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_RegionBeyondTheEdgeByTheSlackOnly_IsClamped()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.5, y = 0.5, width = 0.5000005, height = 0.5 });

        posted.ViewRegion!.X.Should().Be(0.5);
        (posted.ViewRegion.X + posted.ViewRegion.Width).Should().Be(1.0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_ViewOnACaseComment_NeedsADocument()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, _) = await CaseWithSlideAsync(scene);

        var response = await PostAsync(scene, D1Role.Member, caseId, null, new { x = 0.1, y = 0.1, width = 0.2, height = 0.2 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ViewRegionNeedsDocument.Code);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Other.Image)]
    [InlineData(Other.Folder)]
    [InlineData(Other.File)]
    [InlineData(Other.ExternalSlide)]
    public async Task Post_ViewOnAnythingButAWsi_NotOnThisDocument(Other kind)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, _) = await CaseWithSlideAsync(scene);
        var document = await AddAsync(caseId, kind);

        var response = await PostAsync(scene, D1Role.Member, caseId, document, new { x = 0.1, y = 0.1, width = 0.2, height = 0.2 });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ViewRegionNotOnThisDocument.Code);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_RetryWithTheSameIdAndAnotherRegion_KeepsTheFirst()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);
        var id = Guid.CreateVersion7();
        var first = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.1, width = 0.2, height = 0.2 }, id);

        var retry = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.6, y = 0.6, width = 0.3, height = 0.3 }, id);

        retry.Id.Should().Be(first.Id);
        retry.ViewRegion.Should().BeEquivalentTo(new { X = 0.1, Y = 0.1, Width = 0.2, Height = 0.2 });
        (await StoredAsync(id)).View!.X.Should().Be(0.1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_ClearsTheViewInTheRowAndTheAnswers()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);
        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.1, width = 0.2, height = 0.2, thumbnail = Convert.ToBase64String(Jpeg(100, 100)) });

        var response = await scene.Clients[D1Role.Member].DeleteAsync($"/api/cases/{caseId}/comments/{posted.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.ViewRegion.Should().BeNull();
        (await StoredAsync(posted.Id)).View.Should().BeNull();
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().NotContain(c => c.Id == posted.Id, "CGRACE1: a draft its author deleted never appears, not even as a tombstone");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_ViewWithoutAThumbnail_IsAccepted()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4 });

        posted.ViewRegion.Should().BeEquivalentTo(new { X = 0.1, Y = 0.2, Width = 0.3, Height = 0.4, Thumbnail = (string?)null });
    }

    public static TheoryData<string, string> BadThumbnails() => new()
    {
        { "not base64", "this is %% not base64" },
        { "empty", "" },
        { "over 24 KB", Convert.ToBase64String(NoisyJpeg(200, 200)) },
        { "a PNG", Convert.ToBase64String(TestContent.ImageBytes(MagickFormat.Png, 100, 100)) },
        { "over 200 px wide", Convert.ToBase64String(Jpeg(201, 100)) },
        { "over 200 px high", Convert.ToBase64String(Jpeg(100, 201)) },
        { "not an image", Convert.ToBase64String("just some text bytes"u8.ToArray()) },
        { "a JPEG signature and nothing else", Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 0, 1, 2, 3]) },
        { "a small JPEG that declares 12000 x 12000 px", Convert.ToBase64String(JpegDeclaring(12000, 12000)) },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(BadThumbnails))]
    public async Task Post_BadThumbnail_400AndNothingStored(string why, string thumbnail)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var response = await PostAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4, thumbnail });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, why);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ViewThumbnailInvalid.Code, why);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().BeEmpty();
    }

    // The order the review asked for: whoever may not comment (404 no access, 409 not published) never causes a decode. A garbage picture
    // would answer 400 ViewThumbnailInvalid if the decode ran first.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_BadThumbnailFromSomeoneWhoSeesNoCase_404NotTheThumbnailError()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);

        var response = await PostAsync(scene, D1Role.NonMember, caseId, slide, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4, thumbnail = Convert.ToBase64String("not a picture"u8.ToArray()) });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotFound.Code);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Post_BadThumbnailOnACaseThatIsNotPublished_409NotTheThumbnailError()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Unpublished, Ct);
        var slide = await _factory.AddSlideAsync(@case.Id, WsiContent.PlainZip(), Ct);

        var response = await PostAsync(scene, D1Role.Owner, @case.Id, slide.Id, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4, thumbnail = Convert.ToBase64String("not a picture"u8.ToArray()) });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotPublished.Code);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(200, 200, 150, 150)]
    [InlineData(200, 100, 150, 75)]
    [InlineData(120, 200, 90, 150)]
    [InlineData(150, 150, 150, 150)]
    [InlineData(60, 40, 60, 40)]
    public async Task Post_Thumbnail_IsFittedInto150AndTheStoredBytesAreOurOwn(uint width, uint height, uint storedWidth, uint storedHeight)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene);
        var sent = JpegWithMetadata(width, height);

        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4, thumbnail = Convert.ToBase64String(sent) });

        var stored = Convert.FromBase64String((await StoredAsync(posted.Id)).View!.Thumbnail!);
        stored.Should().NotEqual(sent);
        stored.Length.Should().BeLessThanOrEqualTo(ViewRegion.MaxThumbnailBytes);
        Convert.ToBase64String(stored).Should().Be(posted.ViewRegion!.Thumbnail);
        using var image = new MagickImage(stored);
        (image.Format, image.Width, image.Height).Should().Be((MagickFormat.Jpeg, storedWidth, storedHeight));
        image.GetExifProfile().Should().BeNull("metadata is stripped");
        image.Comment.Should().BeNullOrEmpty();
        sent.AsSpan().IndexOf("secret note"u8).Should().BeGreaterThan(-1, "the picture sent did carry metadata");
        stored.AsSpan().IndexOf("secret note"u8).Should().Be(-1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_TheViewIsHiddenWithTheOpinionAndShownWhenRevealed()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, slide) = await CaseWithSlideAsync(scene, blind: true);
        var posted = await PostedAsync(scene, D1Role.Member, caseId, slide, new { x = 0.1, y = 0.2, width = 0.3, height = 0.4, thumbnail = Convert.ToBase64String(Jpeg(150, 150)) });
        var lockResponse = await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{posted.Id}/lock", null, Ct);
        lockResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var others = await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct);
        var raw = await scene.Clients[D1Role.SecondMember].GetStringAsync($"/api/cases/{caseId}", Ct);
        var revealed = await scene.Clients[D1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct);

        others.Comments.Should().BeEmpty();
        raw.Should().NotContain(posted.ViewRegion!.Thumbnail!);
        revealed.StatusCode.Should().Be(HttpStatusCode.OK, await revealed.Content.ReadAsStringAsync(Ct));
        (await revealed.Content.ReadFromJsonAsync<RevealedOpinionsDto>(JsonOptions, Ct))!.Comments.Single(c => c.Id == posted.Id).ViewRegion.Should().Be(posted.ViewRegion);
    }

    private async Task<(Guid CaseId, Guid Slide)> CaseWithSlideAsync(D1Scene scene, bool blind = false)
    {
        var group = await scene.NewGroupAsync(_factory, Ct);
        var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        if (blind)
        {
            await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        }

        var slide = await _factory.AddSlideAsync(@case.Id, WsiContent.PlainZip(), Ct);
        return (@case.Id, slide.Id);
    }

    private async Task<Guid> AddAsync(Guid caseId, Other kind)
    {
        switch (kind)
        {
            case Other.Image:
                return (await _factory.AddImageAsync(caseId, 1, "a.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct)).Id;
            case Other.Folder:
                return (await _factory.AddFolderAsync(caseId, 1, "Folder", Ct)).Id;
            case Other.File:
                return (await _factory.AddPlainFileAsync(caseId, [1, 2, 3], Ct)).Id;
            default:
                var slide = CaseDocument.ExternalSlide(Guid.CreateVersion7(), caseId, null, 1, "Slide", "https://slides.example.test/s/1", null).Value;
                await _factory.SaveAsync(db => db.CaseDocuments.Add(slide), Ct);
                return slide.Id;
        }
    }

    private static Task<HttpResponseMessage> PostAsync(D1Scene scene, D1Role role, Guid caseId, Guid? document, object? viewRegion, Guid? id = null) =>
        scene.Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Look here", documentId = document, viewRegion, id }, Ct);

    private static async Task<CommentDto> PostedAsync(D1Scene scene, D1Role role, Guid caseId, Guid? document, object? viewRegion, Guid? id = null)
    {
        var response = await PostAsync(scene, role, caseId, document, viewRegion, id);
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Created, HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
    }

    private Task<Comment> StoredAsync(Guid commentId) =>
        _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == commentId, Ct));

    private static byte[] Jpeg(uint width, uint height) => TestContent.ImageBytes(MagickFormat.Jpeg, width, height);

    // A valid small JPEG whose frame header (SOF0/SOF2) is patched to declare another size: a decompression bomb in a few hundred bytes.
    // Only the declared size is wrong, so it passes the signature and size checks and fails only on the declared pixel dimensions.
    private static byte[] JpegDeclaring(ushort width, ushort height)
    {
        var jpeg = Jpeg(100, 100);
        for (var i = 2; i + 9 < jpeg.Length;)
        {
            var marker = jpeg[i + 1];
            if (jpeg[i] == 0xFF && marker is 0xC0 or 0xC1 or 0xC2)
            {
                // marker, length (2), precision (1), height (2), width (2)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(i + 5), height);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(i + 7), width);
                return jpeg;
            }

            i += 2 + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i + 2));
        }

        throw new InvalidOperationException("no frame header in the test JPEG");
    }

    private static byte[] NoisyJpeg(uint width, uint height)
    {
        using var image = new MagickImage(MagickColors.Gray, width, height);
        image.AddNoise(NoiseType.Random);
        image.Quality = 95;
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static byte[] JpegWithMetadata(uint width, uint height)
    {
        using var image = new MagickImage(new MagickColor("#3b5f8e"), width, height);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Artist, "secret note");
        image.SetProfile(exif);
        image.Comment = "secret note";
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentViewTests(SqliteApiFactory factory) : CommentViewTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentViewTests(PostgresApiFactory factory) : CommentViewTests(factory), IClassFixture<PostgresApiFactory>;
