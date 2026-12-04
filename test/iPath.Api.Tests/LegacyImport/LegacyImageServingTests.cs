using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.LegacyImport;

// IMG1: an OnShare image is served from the read-only share like any image; Missing, NotChecked and NeedsConversion show the
// placeholder. Thumbnails are made from the share original and cached in the writable store, never on the share.
public abstract class LegacyImageServingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    private static System.Text.Json.JsonSerializerOptions AdminJson => Admin.AdminUserTests.JsonOptions;

    private Task<LegacyShareScene> SceneAsync(bool shareConfigured = true) => LegacyShareScene.CreateAsync(Create, shareConfigured);

    private static async Task<Guid> OnShareAsync(LegacyShareScene scene, int legacyId, byte[] content, string contentType = "image/jpeg")
    {
        scene.Put(legacyId, content);
        var id = await scene.AddPlaceholderAsync(legacyId, contentType);
        await scene.RunAsync();
        return id;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Original_OnShare_ServedFromTheShareWithTheUsualHeaders()
    {
        await using var scene = await SceneAsync();
        var content = LegacyShareScene.Jpeg();
        var id = await OnShareAsync(scene, 1001, content);
        var before = scene.Snapshot();

        var response = await scene.Client.GetAsync($"/api/images/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.ETag!.Tag.Should().Be($"\"{id:N}\"");
        response.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Original_OnShare_IfNoneMatchGives304_RangeIsNotSupportedAndTheWholeFileComes()
    {
        await using var scene = await SceneAsync();
        var content = LegacyShareScene.Jpeg();
        var id = await OnShareAsync(scene, 1001, content);
        var first = await scene.Client.GetAsync($"/api/images/{id}", Ct);

        using var conditional = new HttpRequestMessage(HttpMethod.Get, $"/api/images/{id}");
        conditional.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var ranged = new HttpRequestMessage(HttpMethod.Get, $"/api/images/{id}");
        ranged.Headers.Range = new RangeHeaderValue(0, 9);
        var notModified = await scene.Client.SendAsync(conditional, Ct);
        var rangeResponse = await scene.Client.SendAsync(ranged, Ct);

        notModified.StatusCode.Should().Be(HttpStatusCode.NotModified);
        rangeResponse.StatusCode.Should().Be(HttpStatusCode.OK, "image originals are never sent by range, on any profile");
        (await rangeResponse.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("tif")]
    public async Task Thumbnail_OnShare_MadeFromTheShareOriginalCachedInTheWritableStoreAndFoundAgain(string extension)
    {
        await using var scene = await SceneAsync();
        var (format, type) = extension switch
        {
            "png" => (MagickFormat.Png, "image/png"),
            "tif" => (MagickFormat.Tiff, "image/tiff"),
            _ => (MagickFormat.Jpeg, "image/jpeg"),
        };
        var id = await OnShareAsync(scene, 1001, TestContent.ImageBytes(format, 640, 480), type);
        var settings = scene.Host.Services.GetRequiredService<FileSettings>();
        var thumbnails = (MagickThumbnails)scene.Host.Services.GetRequiredService<IThumbnails>();
        var cached = Path.Combine(settings.ThumbnailRoot, $"{id:N}-160.jpg");
        var before = scene.Snapshot();

        var first = await scene.Client.GetAsync($"/api/images/{id}/thumbnails/small", Ct);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        TestContent.Describe(await first.Content.ReadAsByteArrayAsync(Ct)).Should().Be((160u, 120u, MagickFormat.Jpeg));
        File.Exists(cached).Should().BeTrue("the thumbnail is cached in the writable store");
        scene.Snapshot().Should().Equal(before, "nothing is ever written onto the share: no new file, no changed byte");
        thumbnails.RenderAttempts.Should().Be(1);

        File.Delete(scene.PathOf(1001));
        var second = await scene.Client.GetAsync($"/api/images/{id}/thumbnails/small", Ct);

        second.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse("found again in the cache, the share is not read");
        thumbnails.RenderAttempts.Should().Be(1, "a cache hit renders nothing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Image_MissingNotCheckedAndNeedsConversion_ShowThePlaceholder()
    {
        await using var scene = await SceneAsync();
        scene.Put(1003, LegacyShareScene.Garbage());
        var missing = await scene.AddPlaceholderAsync(1002);
        var conversion = await scene.AddPlaceholderAsync(1003);
        await scene.RunAsync(sniff: true);
        scene.Put(1001, LegacyShareScene.Jpeg());
        var notChecked = await scene.AddPlaceholderAsync(1001);
        (await scene.ImageAsync(missing)).ImportStatus.Should().Be(LegacyImageStatus.Missing);
        (await scene.ImageAsync(conversion)).ImportStatus.Should().Be(LegacyImageStatus.NeedsConversion);
        (await scene.ImageAsync(notChecked)).ImportStatus.Should().Be(LegacyImageStatus.NotChecked);

        foreach (var id in new[] { notChecked, missing, conversion })
        {
            foreach (var path in new[] { $"/api/images/{id}", $"/api/images/{id}/thumbnails/small" })
            {
                var response = await scene.Client.GetAsync(path, Ct);

                response.StatusCode.Should().Be(HttpStatusCode.OK);
                response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
                response.Headers.CacheControl!.NoStore.Should().BeTrue();
            }
        }
    }

    // FILES1: a File is only ever a download, whatever its type says.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("text/html", "<html><script>alert(1)</script></html>")]
    [InlineData("image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>")]
    [InlineData("application/pdf", "%PDF-1.4 synthetic")]
    public async Task File_OnShare_ServedOnlyAsAnAttachmentWithSandboxAndNoSniff(string declared, string body)
    {
        await using var scene = await SceneAsync();
        var content = System.Text.Encoding.ASCII.GetBytes(body);
        scene.Put(1001, content);
        var id = await scene.AddFilePlaceholderAsync(1001, declared);
        await scene.RunAsync();
        var before = scene.Snapshot();

        var response = await scene.Client.GetAsync($"/api/files/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal(CaseEndpoints.DownloadContentSecurityPolicy);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
        scene.Snapshot().Should().Equal(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task File_NeverThroughTheImageEndpoints()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, LegacyShareScene.Jpeg());
        var id = await scene.AddFilePlaceholderAsync(1001, "image/jpeg");
        await scene.RunAsync();

        foreach (var path in new[] { $"/api/images/{id}", $"/api/images/{id}/thumbnails/small" })
        {
            (await scene.Client.GetAsync(path, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, path);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task File_MissingOrNotChecked_NoDownloadAndTheTreeSaysUnavailable()
    {
        await using var scene = await SceneAsync();
        scene.Put(1001, "synthetic"u8.ToArray());
        var found = await scene.AddFilePlaceholderAsync(1001);
        var missing = await scene.AddFilePlaceholderAsync(1002);
        await scene.RunAsync();
        scene.Put(1003, "synthetic"u8.ToArray());
        var notChecked = await scene.AddFilePlaceholderAsync(1003);

        foreach (var id in new[] { missing, notChecked })
        {
            (await scene.Client.GetAsync($"/api/files/{id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var view = (await scene.Client.GetFromJsonAsync<CaseDto>($"/api/cases/{scene.CaseId}", AdminJson, Ct))!;
        view.Documents.Should().OnlyContain(d => d.Kind == CaseDocumentKind.File && d.Image == null && d.File!.Thumbnails == null);
        view.Documents.ToDictionary(d => d.Id, d => d.File!.Available).Should().Equal(new Dictionary<Guid, bool> { [found] = true, [missing] = false, [notChecked] = false });
        view.Images.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Image_OnShareButTheFileIsGone_ShowsThePlaceholderWithoutError()
    {
        await using var scene = await SceneAsync();
        var id = await OnShareAsync(scene, 1001, LegacyShareScene.Jpeg());
        File.Delete(scene.PathOf(1001));

        var response = await scene.Client.GetAsync($"/api/images/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeTrue();
    }
}

public sealed class SqliteLegacyImageServingTests : LegacyImageServingTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}
