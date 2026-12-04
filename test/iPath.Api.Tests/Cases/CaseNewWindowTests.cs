using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Accounts;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// NEW1: only cases entered, and comments posted, within the last 30 days (Cases:NewWindowDays) are new or unread, for everybody.
// Every test works in its own community and group with fresh users, so the sidebar counts (across all of a user's groups) are exact.
// Break checks (each turns a test red): drop the window from CaseReadState.IsNew (Unread_ByEnteredAge...); drop it from
// NewComments (NewComments_ByPostedAge...); let MarkGroupRead mark with its own predicate (Counts_AndMarkAllAsRead...).
public abstract class CaseNewWindowTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private static readonly TimeSpan Window = TimeSpan.FromDays(CaseListSettings.DefaultNewWindowDays);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(Guid Group, HttpClient Reader, Guid ReaderId, Guid SenderId);

    private async Task<Scene> NewSceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Window");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (reader, readerAccount) = await _factory.SignedInClientAsync("windowreader", Ct);
        var (_, sender) = await _factory.SignedInClientAsync("windowsender", Ct);
        await _factory.AddGroupMemberAsync(group.Id, readerAccount.Id, Ct);
        await _factory.AddGroupMemberAsync(group.Id, sender.Id, Ct);
        return new Scene(group.Id, reader, readerAccount.Id, sender.Id);
    }

    // The handler's clock is cut to microseconds; the test cuts its own the same way, so "exactly at the edge" is exact.
    private DateTimeOffset Now => OperationClock.TruncateToMicroseconds(_factory.Time.GetUtcNow());

    // The case was entered `age` ago and published `publishedAge` ago (default: when it was entered, as an imported case is).
    private async Task<Guid> CaseAsync(Scene scene, TimeSpan age, bool own = false, TimeSpan? publishedAge = null)
    {
        var created = await _factory.CreateCaseAsync(scene.Group, own ? scene.ReaderId : scene.SenderId, CaseState.Published, Ct, enteredOn: Now - age);
        var published = Now - (publishedAge ?? age);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == created.Id)).Property(c => c.PublishedOn).CurrentValue = published, Ct);
        return created.Id;
    }

    private Task CommentAsync(Scene scene, Guid caseId, TimeSpan age, bool own = false) =>
        _factory.AddCommentAsync(caseId, own ? scene.ReaderId : scene.SenderId, "A comment", Now - age, Ct);

    private async Task OpenAsync(Scene scene, Guid caseId) =>
        (await scene.Reader.PostAsync($"/api/cases/{caseId}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

    private async Task<CaseListPageDto> ListAsync(Scene scene, string query = "") =>
        (await scene.Reader.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{scene.Group}/cases?pageSize=100{query}", JsonOptions, Ct))!;

    private async Task<MyCountsDto> CountsAsync(Scene scene) =>
        (await scene.Reader.GetFromJsonAsync<MyCountsDto>("/api/cases/counts", JsonOptions, Ct))!;

    private async Task<int> GroupUnreadAsync(Scene scene) =>
        (await scene.Reader.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!.Single(g => g.Id == scene.Group).UnreadCount;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1, false, false, true)]
    [InlineData(0, false, false, true)]
    [InlineData(1, false, false, false)]
    [InlineData(-1, true, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(1, true, false, false)]
    [InlineData(-1, false, true, false)]
    [InlineData(0, false, true, false)]
    [InlineData(1, false, true, false)]
    [InlineData(-1, true, true, false)]
    [InlineData(0, true, true, false)]
    [InlineData(1, true, true, false)]
    public async Task Unread_ByEnteredAge_OnlyAnUnopenedCaseOfAnotherInsideTheWindowIsNew(int secondsPastTheEdge, bool opened, bool own, bool expected)
    {
        var scene = await NewSceneAsync();
        var caseId = await CaseAsync(scene, Window + TimeSpan.FromSeconds(secondsPastTheEdge), own);
        if (opened)
        {
            await OpenAsync(scene, caseId);
        }

        var all = await ListAsync(scene);
        var unread = await ListAsync(scene, "&unread=true");
        var onlyNew = await ListAsync(scene, "&new=true");

        all.Items.Single().IsNew.Should().Be(expected);
        unread.Items.Select(c => c.Id).Should().Equal(expected ? [caseId] : []);
        onlyNew.Items.Select(c => c.Id).Should().Equal(expected ? [caseId] : []);
        all.UnreadCount.Should().Be(expected ? 1 : 0);
        (await CountsAsync(scene)).NewCases.Should().Be(expected ? 1 : 0);
        (await GroupUnreadAsync(scene)).Should().Be(expected ? 1 : 0);
    }

    // A draft started long before the window and published inside it is new: the window counts from the publication.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Unread_StartedBeforeTheWindowButPublishedInside_CountsFromThePublication(int secondsPastTheEdge, bool expected)
    {
        var scene = await NewSceneAsync();
        var caseId = await CaseAsync(scene, Window * 2, publishedAge: Window + TimeSpan.FromSeconds(secondsPastTheEdge));

        var unread = await ListAsync(scene, "&unread=true");

        unread.Items.Select(c => c.Id).Should().Equal(expected ? [caseId] : []);
        (await CountsAsync(scene)).NewCases.Should().Be(expected ? 1 : 0);
        (await GroupUnreadAsync(scene)).Should().Be(expected ? 1 : 0);
    }

    // The case itself is old (outside the window) in every row, so only the comment can make it unread.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1, false, false, true)]
    [InlineData(0, false, false, true)]
    [InlineData(1, false, false, false)]
    [InlineData(-1, true, false, false)]
    [InlineData(0, true, false, false)]
    [InlineData(1, true, false, false)]
    [InlineData(-1, false, true, false)]
    [InlineData(0, false, true, false)]
    [InlineData(1, false, true, false)]
    public async Task NewComments_ByPostedAge_OnlyAnotherPersonsCommentInsideTheWindowAndAfterTheLastVisitCounts(int secondsPastTheEdge, bool visitedAfter, bool own, bool expected)
    {
        var scene = await NewSceneAsync();
        var caseId = await CaseAsync(scene, Window * 2);
        await CommentAsync(scene, caseId, Window + TimeSpan.FromSeconds(secondsPastTheEdge), own);
        if (visitedAfter)
        {
            await OpenAsync(scene, caseId);
        }

        var all = await ListAsync(scene);
        var commented = await ListAsync(scene, "&newComments=true");
        var unread = await ListAsync(scene, "&unread=true");

        all.Items.Single().IsNew.Should().BeFalse();
        all.Items.Single().NewComments.Should().Be(expected ? 1 : 0);
        commented.Items.Select(c => c.Id).Should().Equal(expected ? [caseId] : []);
        unread.Items.Select(c => c.Id).Should().Equal(expected ? [caseId] : []);
        all.UnreadCount.Should().Be(expected ? 1 : 0);
        (await CountsAsync(scene)).NewComments.Should().Be(expected ? 1 : 0);
        (await GroupUnreadAsync(scene)).Should().Be(expected ? 1 : 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Counts_AndMarkAllAsRead_AgreeWithTheListedUnreadCases()
    {
        var scene = await NewSceneAsync();
        var day = TimeSpan.FromDays(1);
        var fresh = await CaseAsync(scene, day);
        var staleCase = await CaseAsync(scene, Window + day);
        var staleCaseFreshComment = await CaseAsync(scene, Window * 2);
        await CommentAsync(scene, staleCaseFreshComment, day);
        var staleCaseStaleComment = await CaseAsync(scene, Window * 2);
        await CommentAsync(scene, staleCaseStaleComment, Window + day);
        var opened = await CaseAsync(scene, day);
        await OpenAsync(scene, opened);
        var own = await CaseAsync(scene, day, own: true);

        var unread = (await ListAsync(scene, "&unread=true")).Items.Select(c => c.Id).Order().ToList();
        var counts = await CountsAsync(scene);

        unread.Should().Equal(new[] { fresh, staleCaseFreshComment }.Order());
        counts.Should().Be(new MyCountsDto(NewCases: 1, NewComments: 1));
        (await ListAsync(scene)).UnreadCount.Should().Be(2);
        (await GroupUnreadAsync(scene)).Should().Be(2);

        var response = await scene.Reader.PostAsync($"/api/groups/{scene.Group}/cases/read", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<MarkedReadDto>(JsonOptions, Ct))!.Count.Should().Be(2);
        (await ListAsync(scene, "&unread=true")).Items.Should().BeEmpty();
        (await CountsAsync(scene)).Should().Be(new MyCountsDto(0, 0));
        var visited = await _factory.WithDbContextAsync(db => db.CaseVisits.AsNoTracking().Where(v => v.UserId == scene.ReaderId).Select(v => v.CaseId).ToListAsync(Ct));
        visited.Should().BeEquivalentTo(new[] { fresh, staleCaseFreshComment, opened }, "what was not shown as unread is not marked");
        visited.Should().NotContain([staleCase, staleCaseStaleComment, own]);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, 30)]
    [InlineData("", 30)]
    [InlineData("0", 30)]
    [InlineData("-7", 30)]
    [InlineData("7", 7)]
    [InlineData("3650", 3650)]
    public void CaseList_MissingOrNonPositiveWindow_IsTheDefault(string? configured, int expected)
    {
        var settings = D1Settings.CaseList(Configuration(configured));

        settings.NewWindowDays.Should().Be(expected);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("soon")]
    [InlineData("1.5")]
    [InlineData("3651")]
    public void CaseList_InvalidWindow_ThrowsAtStartupRead(string configured)
    {
        var read = () => D1Settings.CaseList(Configuration(configured));

        read.Should().Throw<InvalidOperationException>();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseList_InvalidWindow_TheHostDoesNotStart()
    {
        using var host = _factory.WithWebHostBuilder(b => b.UseSetting(CaseListSettings.NewWindowDaysKey, "soon"));

        var start = () => host.Services;

        start.Should().Throw<Exception>().Which.ToString().Should().Contain(CaseListSettings.NewWindowDaysKey);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void CaseList_ConfiguredWindow_ReachesTheHost()
    {
        using var host = _factory.WithWebHostBuilder(b => b.UseSetting(CaseListSettings.NewWindowDaysKey, "7"));

        host.Services.GetRequiredService<CaseListSettings>().NewWindowDays.Should().Be(7);
    }

    private static IConfiguration Configuration(string? days) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(days is null ? [] : new Dictionary<string, string?> { [CaseListSettings.NewWindowDaysKey] = days })
            .Build();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseNewWindowTests(SqliteApiFactory factory) : CaseNewWindowTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseNewWindowTests(PostgresApiFactory factory) : CaseNewWindowTests(factory), IClassFixture<PostgresApiFactory>;
