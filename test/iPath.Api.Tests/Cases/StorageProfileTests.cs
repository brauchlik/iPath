using System.Net;
using ImageMagick;
using iPath.Api.Cases;
using iPath.Api.Tests.Mail;
using iPath.Application.Accounts;
using iPath.Application.Files;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Cases;

// Two file-system profiles with their own roots. Each host is started with one of them as the default; reads go to the
// profile stored on the row, so changing the default between two hosts on one database moves nothing.
public abstract class StorageProfileTests(TestBackend backend) : IDisposable
{
    private readonly string _rootA = Directory.CreateTempSubdirectory("ipath-profile-a-").FullName;
    private readonly string _rootB = Directory.CreateTempSubdirectory("ipath-profile-b-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Original_WrittenUnderProfileAThenDefaultIsB_StillReadFromA()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        var content = TestContent.ImageBytes(MagickFormat.Png);
        CaseImage image;
        await using (var first = await StartAsync("profile-a"))
        {
            image = await ImageAsync(first, content, "first");
        }

        await using var second = await StartAsync("profile-b");
        var (client, _) = await second.SignedInClientAsync("second", Ct, Roles.Admin);

        var original = await client.GetAsync($"/api/images/{image.Id}", Ct);
        var thumbnail = await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct);

        image.StorageProfileId.Should().Be("profile-a");
        original.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        (await original.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(content);
        thumbnail.Headers.Contains(CaseEndpoints.PlaceholderHeader).Should().BeFalse();
        Directory.EnumerateFiles(_rootA, "*", SearchOption.AllDirectories).Should().ContainSingle();
        Directory.EnumerateFiles(_rootB, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Write_DefaultIsB_StoredUnderBAndTheRowNamesIt()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync("profile-b");

        var image = await ImageAsync(host, TestContent.ImageBytes(MagickFormat.Png), "writer");

        image.StorageProfileId.Should().Be("profile-b");
        Directory.EnumerateFiles(_rootB, "*", SearchOption.AllDirectories).Should().ContainSingle();
    }

    // S1 rule C1: the community's storage profile (settings JSON) takes the new files of its cases; a profile that is no longer
    // configured, or none, falls back to the server default; files that exist stay where they are.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("profile-b", "profile-b")]
    [InlineData(null, "profile-a")]
    [InlineData("gone-profile", "profile-a")]
    public async Task Upload_CommunityProfile_DecidesWhereTheNewFileGoes(string? communityProfile, string expected)
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync("profile-a");
        var community = await host.CreateCommunityAsync(Ct);
        await host.SaveAsync(db => db.Communities.Single(c => c.Id == community.Id).SetStorageProfile(communityProfile, host.Time.GetUtcNow()), Ct);
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await host.SignedInClientAsync("communityprofile", Ct, Roles.Admin);
        var @case = await host.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "profile.png");

        var response = await client.PostAsync($"/api/cases/{@case.Id}/images", form, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var stored = await host.WithDbContextAsync(db => db.CaseImages.SingleAsync(i => i.CaseId == @case.Id, Ct));
        stored.StorageProfileId.Should().Be(expected);
        Directory.EnumerateFiles(expected == "profile-a" ? _rootA : _rootB, "*", SearchOption.AllDirectories).Should().ContainSingle();
        Directory.EnumerateFiles(expected == "profile-a" ? _rootB : _rootA, "*", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("/thumbnails/small")]
    public async Task Image_RowNamesAnUnknownProfile_PlaceholderAndTheIdLogged(string path)
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync("profile-a");
        var community = await host.CreateCommunityAsync(Ct);
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await host.SignedInClientAsync("unknown", Ct, Roles.Admin);
        var @case = await host.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var document = CaseDocument.Image(Guid.CreateVersion7(), @case.Id, null, 0, null).Value;
        var image = CaseImage.Create(document.Id, @case.Id, "a.png", "image/png", 10, "gone-profile", CaseImage.BlobKeyFor(@case.Id, document.Id), new string('0', 64)).Value;
        await host.SaveAsync(
            db =>
            {
                db.CaseDocuments.Add(document);
                db.CaseImages.Add(image);
            },
            Ct);

        var response = await client.GetAsync($"/api/images/{image.Id}{path}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(IImagePlaceholder.ContentType);
        response.Headers.GetValues(CaseEndpoints.PlaceholderHeader).Should().Equal("missing");
        host.Logs.Events.Should().Contain(e =>
            e.MessageTemplate.Text.Contains("not configured", StringComparison.Ordinal)
            && e.Properties["StorageProfileId"].ToString() == "\"gone-profile\"");
    }

    public void Dispose()
    {
        foreach (var root in new[] { _rootA, _rootB })
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }

        GC.SuppressFinalize(this);
    }

    private async Task<ApiFactory> StartAsync(string defaultProfile)
    {
        var host = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), new Dictionary<string, string>
        {
            ["Files:Profiles:profile-a:Type"] = "FileSystem",
            ["Files:Profiles:profile-a:Root"] = _rootA,
            ["Files:Profiles:profile-b:Type"] = "FileSystem",
            ["Files:Profiles:profile-b:Root"] = _rootB,
            ["Files:DefaultProfile"] = defaultProfile,
        });
        await host.InitializeAsync();
        _ = host.Services;
        return host;
    }

    private static async Task<CaseImage> ImageAsync(ApiFactory host, byte[] content, string prefix)
    {
        var community = await host.CreateCommunityAsync(Ct);
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (_, account) = await host.SignedInClientAsync(prefix, Ct, Roles.Admin);
        var @case = await host.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        return await host.AddImageAsync(@case.Id, 0, "slide.png", "image/png", content, Ct);
    }
}

public sealed class SqliteStorageProfileTests(SqliteBackend fixture)
    : StorageProfileTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new SqliteApiFactory(backend) { Time = time, ExtraSettings = settings };
}

public sealed class PostgresStorageProfileTests(PostgresBackend fixture)
    : StorageProfileTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory(backend) { Time = time, ExtraSettings = settings };
}
