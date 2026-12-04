using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using static iPath.Api.Tests.Infrastructure.WsiContent;

namespace iPath.Api.Tests.Cases;

// V1a: the "files" policy covers downloads, descriptors and tiles per signed-in caller; over the limit is 429, and uploads
// (their own policy) and other callers are unaffected.
public abstract class FilesRateLimitTests
{
    private const int Permits = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FilesEndpoints_OverTheLimit_429ForThatCallerOnlyAndUploadsStillWork()
    {
        await using var host = CreateHost(new Dictionary<string, string> { ["RateLimiting:Files:PermitLimit"] = Permits.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var scene = await D1Scene.OfAsync(host);
        var @case = await host.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var slide = await host.AddSlideAsync(@case.Id, DziZip(), Ct);
        var member = scene.Clients[D1Role.Member];

        var statuses = new List<HttpStatusCode>();
        var paths = new[] { $"/api/files/{slide.Id}", $"/api/files/{slide.Id}/dzi", $"/api/files/{slide.Id}/dzi_files/10/0_0.jpeg", $"/api/files/{slide.Id}/dzi_files/10/1_0.jpeg", $"/api/files/{slide.Id}", $"/api/files/{slide.Id}/dzi" };
        foreach (var path in paths)
        {
            statuses.Add((await member.GetAsync(path, Ct)).StatusCode);
        }

        statuses.Should().Equal(Enumerable.Repeat(HttpStatusCode.OK, Permits).Concat(Enumerable.Repeat(HttpStatusCode.TooManyRequests, paths.Length - Permits)));
        (await scene.Clients[D1Role.SecondMember].GetAsync($"/api/files/{slide.Id}/dzi", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the budget is per caller");
        var owner = scene.Clients[D1Role.Owner];
        var created = await owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "Upload while limited" }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<CaseVersionDto>(D1Scene.JsonOptions, Ct))!;
        for (var i = 0; i < Permits + 2; i++)
        {
            await owner.GetAsync($"/api/files/{slide.Id}/dzi", Ct);
        }

        (await owner.GetAsync($"/api/files/{slide.Id}/dzi", Ct)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        var uploaded = await CaseEntryTests.UploadAsync(owner, draft.Id, Text("still works"), "note.txt", "application/octet-stream");
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, "uploads have their own policy");
    }
}

public sealed class SqliteFilesRateLimitTests : FilesRateLimitTests
{
    protected override ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresFilesRateLimitTests : FilesRateLimitTests
{
    protected override ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings };
}
