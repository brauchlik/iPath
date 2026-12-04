using System.Net;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Application.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// The image endpoints as a system admin (access itself: CaseAccessTests): types, headers, thumbnails, the cache, the
// placeholder and unknown ids.
public abstract class ImageEndpointTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("jpg", "image/jpeg")]
    [InlineData("png", "image/png")]
    [InlineData("bmp", "image/bmp")]
    [InlineData("tif", "image/tiff")]
    public async Task Original_StoredType_ServedAsStoredWithNosniffAndPrivateRevalidatedCache(string extension, string contentType)
    {
        var content = TestContent.ImageBytes(FormatOf(extension));
        var (client, image) = await ImageAsync($"slide.{extension}", contentType, content);

        var response = await client.GetAsync($"/api/images/{image.Id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(contentType);
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.CacheControl!.Private.Should().BeTrue();
        response.Headers.CacheControl.NoCache.Should().BeTrue();
        response.Headers.ETag!.Tag.Should().Be($"\"{image.Id:N}\"");
        response.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
    }

    // The type comes from the stored row (an allowed image type), never from the file name.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("page.html")]
    [InlineData("script.js")]
    [InlineData("drawing.svg")]
    public async Task Original_FileNameOfAnotherType_ServedWithTheStoredType(string fileName)
    {
        var (client, image) = await ImageAsync(fileName, "image/png", TestContent.ImageBytes(MagickFormat.Png));

        var response = await client.GetAsync($"/api/images/{image.Id}", Ct);

        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("jpg", "image/jpeg", "small", 160u, 120u)]
    [InlineData("png", "image/png", "medium", 480u, 360u)]
    [InlineData("bmp", "image/bmp", "small", 160u, 120u)]
    [InlineData("tif", "image/tiff", "medium", 480u, 360u)]
    [InlineData("tif", "image/tiff", "large", 640u, 480u)]
    public async Task Thumbnail_EachSourceType_JpegScaledIntoTheBoxNeverEnlarged(
        string extension,
        string contentType,
        string size,
        uint width,
        uint height)
    {
        var (client, image) = await ImageAsync($"slide.{extension}", contentType, TestContent.ImageBytes(FormatOf(extension)));

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/{size}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.CacheControl!.Private.Should().BeTrue();
        TestContent.Describe(await response.Content.ReadAsByteArrayAsync(Ct)).Should().Be((width, height, MagickFormat.Jpeg));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("/thumbnails/small")]
    public async Task Image_IfNoneMatchWithItsETag_304WithoutBody(string path)
    {
        var (client, image) = await ImageAsync("slide.png", "image/png", TestContent.ImageBytes(MagickFormat.Png));
        var first = await client.GetAsync($"/api/images/{image.Id}{path}", Ct);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/images/{image.Id}{path}");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        response.Headers.ETag.Should().Be(first.Headers.ETag);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().BeEmpty();
    }

    // The browser asks again on every use, so a member's kept copy is refused once the case is removed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Image_KeptCopyAfterTheCaseIsRemoved_404()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("member", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(@case.Id, 0, "slide.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        var first = await client.GetAsync($"/api/images/{image.Id}", Ct);
        await _factory.WithDbContextAsync(async db =>
        {
            (await db.Cases.SingleAsync(c => c.Id == @case.Id, Ct)).Remove("Test removal", _factory.Time.GetUtcNow());
            return await db.SaveChangesAsync(Ct);
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/images/{image.Id}");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var response = await client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // Once made, a thumbnail is served from the disk cache: here the original is gone, and the thumbnail still comes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_SecondRequest_ServedFromTheCache()
    {
        var (client, image) = await ImageAsync("slide.png", "image/png", TestContent.ImageBytes(MagickFormat.Png));
        var first = await (await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct)).Content.ReadAsByteArrayAsync(Ct);
        File.Delete(Path.Combine(_factory.FilesRoot, "blobs", image.BlobKey.Replace('/', Path.DirectorySeparatorChar)));

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);

        response.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(first);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("/thumbnails/small")]
    [InlineData("/thumbnails/large")]
    public async Task Image_OriginalMissing_PlaceholderPngNotCached(string path)
    {
        var (client, image) = await ImageAsync("lost.jpg", "image/jpeg", content: null);

        var response = await client.GetAsync($"/api/images/{image.Id}{path}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        TestContent.Describe(await response.Content.ReadAsByteArrayAsync(Ct)).Format.Should().Be(MagickFormat.Png);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OriginalNotAnImage_Placeholder()
    {
        var (client, image) = await ImageAsync("broken.jpg", "image/jpeg", "<html>not an image</html>"u8.ToArray());

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);

        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
    }

    // 12,000 × 12,000 is above MaxPixels but within ImageMagick's own limits: only the header check stops the decode.
    // The hard timeout covers the set-up as well (sign-in, the 12,000 × 12,000 upload), which is slow on a loaded machine; the 3 s limit below
    // is on the thumbnail request alone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OriginalDeclaresMoreThanMaxPixels_PlaceholderWithoutDecoding()
    {
        var (client, image) = await ImageAsync("huge.png", "image/png", TestContent.ZeroPng(12_000, 12_000));
        var timer = System.Diagnostics.Stopwatch.StartNew();

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);

        response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        timer.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Thumbnail_OriginalLargerThanMaxBytes_Placeholder()
    {
        var content = new byte[MagickSetup.MaxOriginalBytes + 1];
        TestContent.ImageBytes(MagickFormat.Png).CopyTo(content, 0);
        var (client, image) = await ImageAsync("large.png", "image/png", content);

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);

        response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("/thumbnails/small")]
    public async Task Image_UnknownId_404ImageNotFound(string path)
    {
        var (client, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

        var response = await client.GetAsync($"/api/images/{Guid.CreateVersion7()}{path}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Image.NotFound");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("huge")]
    [InlineData("160")]
    [InlineData("Small")]
    [InlineData("1")]
    public async Task Thumbnail_UnknownSize_400UnknownSize(string size)
    {
        var (client, image) = await ImageAsync("slide.png", "image/png", TestContent.ImageBytes(MagickFormat.Png));

        var response = await client.GetAsync($"/api/images/{image.Id}/thumbnails/{size}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Image.UnknownSize");
    }

    private static MagickFormat FormatOf(string extension) => extension switch
    {
        "jpg" => MagickFormat.Jpeg,
        "png" => MagickFormat.Png,
        "bmp" => MagickFormat.Bmp,
        "tif" => MagickFormat.Tiff,
        _ => throw new ArgumentOutOfRangeException(nameof(extension)),
    };

    private async Task<(HttpClient Client, CaseImage Image)> ImageAsync(string fileName, string contentType, byte[]? content)
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var @case = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return (client, await _factory.AddImageAsync(@case.Id, 0, fileName, contentType, content, Ct));
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteImageEndpointTests(SqliteApiFactory factory) : ImageEndpointTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresImageEndpointTests(PostgresApiFactory factory) : ImageEndpointTests(factory), IClassFixture<PostgresApiFactory>;
