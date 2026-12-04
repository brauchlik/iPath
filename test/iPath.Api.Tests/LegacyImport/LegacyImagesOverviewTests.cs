using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Domain.Cases;

namespace iPath.Api.Tests.LegacyImport;

// IMG1 item 7: the overview on the System page (counts per status, whether the feature is on). System admin only; never a path.
public abstract class LegacyImagesOverviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory Create(IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Overview_AfterACheck_CountsEveryStatusAndTheTotalWithoutAPath()
    {
        await using var scene = await LegacyShareScene.CreateAsync(Create);
        scene.Put(1001, LegacyShareScene.Jpeg());
        scene.Put(2001, LegacyShareScene.Garbage());
        await scene.AddPlaceholderAsync(1001);
        await scene.AddPlaceholderAsync(1002);
        await scene.AddPlaceholderAsync(2001);
        await scene.RunAsync(sniff: true);
        await scene.AddPlaceholderAsync(3001);

        var response = await scene.Client.GetAsync("/api/admin/legacy-images", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain(scene.Share).And.NotContain(Path.GetFileName(scene.Share)).And.NotContain(".data");
        var overview = (await response.Content.ReadFromJsonAsync<LegacyImagesOverviewDto>(AdminJson, Ct))!;
        (overview.Enabled, overview.Reachable, overview.Total).Should().Be((true, true, 4));
        overview.Counts.Should().BeEquivalentTo(
        [
            new LegacyImageStatusCount(LegacyImageStatus.NotChecked, 1),
            new LegacyImageStatusCount(LegacyImageStatus.OnShare, 1),
            new LegacyImageStatusCount(LegacyImageStatus.Moved, 0),
            new LegacyImageStatusCount(LegacyImageStatus.Missing, 1),
            new LegacyImageStatusCount(LegacyImageStatus.NeedsConversion, 1),
        ]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Overview_FileRows_CountedInTheTotalAndOnTheirOwnLine()
    {
        await using var scene = await LegacyShareScene.CreateAsync(Create);
        await scene.AddPlaceholderAsync(1001);
        await scene.AddFilePlaceholderAsync(1002);
        await scene.AddFilePlaceholderAsync(1003);

        var overview = (await scene.Client.GetFromJsonAsync<LegacyImagesOverviewDto>("/api/admin/legacy-images", AdminJson, Ct))!;

        (overview.Total, overview.Files).Should().Be((3, 2));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Overview_FeatureOff_SaysSoAndStillCounts()
    {
        await using var scene = await LegacyShareScene.CreateAsync(Create, shareConfigured: false);
        await scene.AddPlaceholderAsync(1001);

        var overview = (await scene.Client.GetFromJsonAsync<LegacyImagesOverviewDto>("/api/admin/legacy-images", AdminJson, Ct))!;

        (overview.Enabled, overview.Reachable).Should().Be((false, false));
        overview.Counts.Single(c => c.Status == LegacyImageStatus.NotChecked).Count.Should().Be(1);
    }

    private static System.Text.Json.JsonSerializerOptions AdminJson => Admin.AdminUserTests.JsonOptions;
}

public sealed class SqliteLegacyImagesOverviewTests : LegacyImagesOverviewTests
{
    protected override ApiFactory Create(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}
