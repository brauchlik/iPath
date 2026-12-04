using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Api.Tests.Mail;
using iPath.Application.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.Cases;

// CE1 fix round, item 4: the per-case image cap and the per-user upload rate limit, each on a host of its own with
// small limits.
public abstract class UploadLimitTests(TestBackend backend)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_CaseAtTheImageCap_409TooManyImages()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync(new() { ["Files:MaxImagesPerCase"] = "2" });
        var (client, caseId) = await DraftAsync(host);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add((await CaseEntryTests.UploadAsync(client, caseId, TestContent.ImageBytes(MagickFormat.Png, 16, 16), $"{i}.png")).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Conflict);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadImage_OverTheRateLimit_429()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync(new() { ["RateLimiting:Upload:PermitLimit"] = "2" });
        var (client, caseId) = await DraftAsync(host);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add((await CaseEntryTests.UploadAsync(client, caseId, TestContent.ImageBytes(MagickFormat.Png, 16, 16), $"{i}.png")).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.TooManyRequests);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadFile_FilesCountTowardsTheCaseCap_409TooManyImages()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync(new() { ["Files:MaxImagesPerCase"] = "2" });
        var (client, caseId) = await DraftAsync(host);

        var answers = new List<HttpStatusCode>
        {
            (await CaseEntryTests.UploadAsync(client, caseId, "a note"u8.ToArray(), "a.txt", "text/plain")).StatusCode,
            (await CaseEntryTests.UploadAsync(client, caseId, TestContent.ImageBytes(MagickFormat.Png, 16, 16), "b.png")).StatusCode,
            (await CaseEntryTests.UploadAsync(client, caseId, "another"u8.ToArray(), "c.txt", "text/plain")).StatusCode,
        };

        answers.Should().Equal(HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.Conflict);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadFile_OverTheRateLimit_429()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync(new() { ["RateLimiting:Upload:PermitLimit"] = "2" });
        var (client, caseId) = await DraftAsync(host);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            answers.Add((await CaseEntryTests.UploadAsync(client, caseId, "note"u8.ToArray(), $"{i}.txt", "text/plain")).StatusCode);
        }

        answers.Should().Equal(HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.TooManyRequests);
    }

    // Fix round S3 (X9): the configured Files:MaxUncompressedBytes is the limit. 2 MiB is below what the test slide unpacks to (about
    // 3 MiB, which the default of 4 x the 1 MiB upload limit accepts), so the same file is a plain File on this host.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UploadSlide_ConfiguredUncompressedLimitBelowItsTiles_IsAFile()
    {
        Assert.SkipWhen(backend.SkipReason is not null, backend.SkipReason ?? string.Empty);
        await using var host = await StartAsync(new() { [iPath.Application.Files.UploadLimits.MaxUncompressedBytesKey] = (2 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture) });
        var (client, caseId) = await DraftAsync(host);

        var response = await CaseEntryTests.UploadAsync(client, caseId, WsiContent.DziZipBeyondTheUploadLimit(), "big.dzi.zip", "application/zip");

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Ct)).GetProperty("kind").GetString().Should().Be("File");
    }

    // Fix round S3 (X9): unset is 4 x the upload limit, a configured value is taken as it is, and both stop at 64 GiB.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(1024L * 1024, 0L, 4L * 1024 * 1024)]
    [InlineData(1024L * 1024, 3L * 1024 * 1024, 3L * 1024 * 1024)]
    [InlineData(32L * 1024 * 1024 * 1024, 0L, 64L * 1024 * 1024 * 1024)]
    [InlineData(1024L * 1024, 100L * 1024 * 1024 * 1024, 64L * 1024 * 1024 * 1024)]
    public void UncompressedLimit_DefaultConfiguredAndCeiling(long maxBytes, long configured, long expected) =>
        new iPath.Application.Files.UploadLimits(maxBytes, 500, MaxUncompressedBytes: configured).UncompressedLimit.Should().Be(expected);

    private async Task<ApiFactory> StartAsync(Dictionary<string, string> settings)
    {
        var host = CreateHost(backend, new FakeTimeProvider(ApiFactory.StartTime), settings);
        await host.InitializeAsync();
        _ = host.Services;
        return host;
    }

    private static async Task<(HttpClient Client, Guid CaseId)> DraftAsync(ApiFactory host)
    {
        var community = await host.CreateCommunityAsync(Ct, "Limits");
        var group = await host.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await host.SignedInClientAsync("limits", Ct);
        await host.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        var created = await client.PostAsJsonAsync($"/api/groups/{group.Id}/cases", new { title = "Limits" }, Ct);
        return (client, (await created.Content.ReadFromJsonAsync<CaseVersionDto>(CaseAccessTests.JsonOptions, Ct))!.Id);
    }
}

public sealed class SqliteUploadLimitTests(SqliteBackend fixture) : UploadLimitTests(fixture.Backend), IClassFixture<SqliteBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new SqliteApiFactory(backend) { Time = time, ExtraSettings = settings };
}

public sealed class PostgresUploadLimitTests(PostgresBackend fixture) : UploadLimitTests(fixture.Backend), IClassFixture<PostgresBackend>
{
    protected override ApiFactory CreateHost(TestBackend backend, FakeTimeProvider time, IReadOnlyDictionary<string, string> settings) =>
        new PostgresApiFactory(backend) { Time = time, ExtraSettings = settings };
}
