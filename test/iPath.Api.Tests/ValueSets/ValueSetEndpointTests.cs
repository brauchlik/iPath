using System.Net;
using System.Net.Http.Json;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.ValueSets;

// K1c, rule table V of the K1c report (project archive): the three reads of the loaded value sets, for any signed-in user.
public abstract class ValueSetEndpointTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> SignedInAsync(string name = "valuesets")
    {
        var (client, _) = await _factory.SignedInClientAsync(name, Ct);
        return client;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("/api/value-sets")]
    [InlineData("/api/value-sets/icdo-morpho/codes")]
    [InlineData("/api/value-sets/icdo-morpho/titles?codes=9901/3")]
    public async Task Reads_Anonymous_401(string url)
    {
        using var anonymous = _factory.CreateClient();

        (await anonymous.GetAsync(url, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_AnySignedInUser_TitleInTheirLanguageWithFallback_BadLanguage400()
    {
        var client = await SignedInAsync();

        var english = (await client.GetFromJsonAsync<List<ValueSetInfo>>("/api/value-sets", K1Scene.JsonOptions, Ct))!;
        var german = (await client.GetFromJsonAsync<List<ValueSetInfo>>("/api/value-sets?lang=de", K1Scene.JsonOptions, Ct))!;
        var french = (await client.GetFromJsonAsync<List<ValueSetInfo>>("/api/value-sets?lang=fr", K1Scene.JsonOptions, Ct))!;
        var bad = await client.GetAsync("/api/value-sets?lang=DE", Ct);

        english.Select(s => s.Id).Should().Equal("icdo-morpho", "icdo-morpho-4", "icdo-topo", "icdo-topo-bones");
        german.Single(s => s.Id == "icdo-morpho").Title.Should().Be("Beispiel-Morphologie");
        french.Single(s => s.Id == "icdo-morpho").Title.Should().Be("Sample morphology set");
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Codes_FlatSearchTreeLevelsAndLanguage()
    {
        var client = await SignedInAsync();

        var all = await CodesAsync(client, "icdo-morpho");
        var hit = await CodesAsync(client, "icdo-morpho?q=neoplasm%20d");
        var german = await CodesAsync(client, "icdo-morpho?lang=de&q=beispiel");
        var roots = await CodesAsync(client, "icdo-topo");
        var children = await CodesAsync(client, "icdo-topo?parent=C92");
        var nothing = await CodesAsync(client, "icdo-topo?parent=C99");

        all.Items.Select(i => i.Code).Should().Equal("9901/3", "9902/0", "9903/1", "9904/2", "9905/6");
        hit.Items.Select(i => i.Code).Should().Equal("9904/2");
        german.Items.Select(i => i.Code).Should().Equal("9901/3", "9902/0");
        roots.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Code = "C91-C93", Pickable = false, HasChildren = true });
        children.Items.Select(i => i.Code).Should().Equal("C92.0", "C92.1");
        nothing.Items.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Codes_PagedAndCapped_OutOfRangeQueries400_UnknownOrPathLikeIds404()
    {
        var client = await SignedInAsync();

        var page = await CodesAsync(client, "icdo-morpho?skip=3&take=2");
        var top = await client.GetAsync($"/api/value-sets/icdo-morpho/codes?take={ValueSetQueryLimits.MaxTake}", Ct);
        var tooMany = await client.GetAsync($"/api/value-sets/icdo-morpho/codes?take={ValueSetQueryLimits.MaxTake + 1}", Ct);
        var none = await client.GetAsync("/api/value-sets/icdo-morpho/codes?take=0", Ct);
        var negative = await client.GetAsync("/api/value-sets/icdo-morpho/codes?skip=-1", Ct);
        var longQuery = await client.GetAsync($"/api/value-sets/icdo-morpho/codes?q={new string('a', ValueSetQueryLimits.MaxQueryLength + 1)}", Ct);
        var badLanguage = await client.GetAsync("/api/value-sets/icdo-morpho/codes?lang=x", Ct);

        (page.Total, page.Items.Select(i => i.Code)).Should().BeEquivalentTo((5, new[] { "9904/2", "9905/6" }));
        top.StatusCode.Should().Be(HttpStatusCode.OK);
        new[] { tooMany, none, negative, longQuery, badLanguage }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.BadRequest);
        foreach (var id in new[] { "nope", "..", "%2e%2e%2fValueSet%2ficdo-morpho", "icdo-morpho.json", "C%3A%5Cwindows" })
        {
            (await client.GetAsync($"/api/value-sets/{id}/codes", Ct)).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
        }

        (await client.GetAsync("/api/value-sets/nope/codes", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Titles_OnlyTheCodesTheSetHolds_CapAndUnknownSet()
    {
        var client = await SignedInAsync();

        var titles = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/value-sets/icdo-morpho/titles?codes=9901/3,9910/3,9902/0&lang=de", K1Scene.JsonOptions, Ct);
        var tooMany = await client.GetAsync($"/api/value-sets/icdo-morpho/titles?codes={string.Join(',', Enumerable.Range(0, ValueSetQueryLimits.MaxTitleCodes + 1).Select(i => $"99{i:00}/3"))}", Ct);
        var unknown = await client.GetAsync("/api/value-sets/nope/titles?codes=9901/3", Ct);
        var empty = await client.GetFromJsonAsync<Dictionary<string, string>>("/api/value-sets/icdo-morpho/titles", K1Scene.JsonOptions, Ct);

        titles.Should().BeEquivalentTo(new Dictionary<string, string> { ["9901/3"] = "Beispielneoplasie A, maligne", ["9902/0"] = "Beispielneoplasie B, benigne" });
        tooMany.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        empty.Should().BeEmpty();
    }

    // Reference data, no case data: the answer is the same for every signed-in user and carries nothing but codes and titles.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Codes_SameAnswerForEveryone_NoCaseOrUserFieldsInIt()
    {
        var scene = await K1Scene.OfAsync(_factory);

        var outsider = await scene.Clients[K1Role.Outsider].GetStringAsync("/api/value-sets/icdo-topo/codes", Ct);
        var admin = await scene.Clients[K1Role.SystemAdmin].GetStringAsync("/api/value-sets/icdo-topo/codes", Ct);

        outsider.Should().Be(admin);
        System.Text.Json.JsonDocument.Parse(outsider).RootElement.GetProperty("items")[0].EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("code", "title", "pickable", "hasChildren", "path");
    }

    // The handlers ask the authorizer like every other one: a banned or locked account whose cookie is still live is refused on the next request.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("ban", "Account.Banned")]
    [InlineData("lock", "Account.LockedByAdmin")]
    public async Task Reads_BannedOrLockedAccountWithALiveCookie_RefusedLikeOtherHandlers(string action, string code)
    {
        var (admin, _) = await _factory.SignedInClientAsync("vsadmin" + action, Ct, iPath.Application.Accounts.Roles.Admin);
        var (session, account) = await _factory.SignedInClientAsync("vsvictim" + action, Ct);
        (await session.GetAsync("/api/value-sets", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var done = action == "ban"
            ? await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = "Stop now" }, Ct)
            : await admin.PostAsync($"/api/admin/users/{account.Id}/lock", null, Ct);
        done.StatusCode.Should().Be(HttpStatusCode.NoContent);

        foreach (var url in new[] { "/api/value-sets", "/api/value-sets/icdo-morpho/codes", "/api/value-sets/icdo-morpho/titles?codes=9901/3" })
        {
            var response = await session.GetAsync(url, Ct);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
            (await response.ProblemCodeAsync(Ct)).Should().Be(code, url);
        }
    }

    // VS1: the admin section shows the code count (on the list) and the folder NAME, never the full path.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Folder_AdminSeesSettingAndNameOnly_CodeCountOnTheList()
    {
        var (admin, _) = await _factory.SignedInClientAsync("vsfolderadmin", Ct, iPath.Application.Accounts.Roles.Admin);

        var folder = (await admin.GetFromJsonAsync<ValueSetFolderDto>("/api/admin/value-sets", K1Scene.JsonOptions, Ct))!;
        var sets = (await admin.GetFromJsonAsync<List<ValueSetInfo>>("/api/value-sets", K1Scene.JsonOptions, Ct))!;

        folder.Should().Be(new ValueSetFolderDto("ValueSets:Folder", "ValueSets"));
        sets.Single(s => s.Id == "icdo-morpho").CodeCount.Should().Be(5);
    }

    private static async Task<ValueSetPage> CodesAsync(HttpClient client, string idAndQuery)
    {
        var slash = idAndQuery.IndexOf('?', StringComparison.Ordinal);
        var url = slash < 0 ? $"/api/value-sets/{idAndQuery}/codes" : $"/api/value-sets/{idAndQuery[..slash]}/codes{idAndQuery[slash..]}";
        return (await client.GetFromJsonAsync<ValueSetPage>(url, K1Scene.JsonOptions, Ct))!;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteValueSetEndpointTests(SqliteApiFactory factory) : ValueSetEndpointTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresValueSetEndpointTests(PostgresApiFactory factory) : ValueSetEndpointTests(factory), IClassFixture<PostgresApiFactory>;

// The rate limit (a budget per signed-in user) and the host without a value-set folder, each on its own host.
public abstract class ValueSetHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reads_OverTheLimit_429ForThatUserOnly()
    {
        await using var host = CreateHost(new Dictionary<string, string> { ["RateLimiting:ValueSets:PermitLimit"] = "3" });
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var (first, _) = await host.SignedInClientAsync("limited-one", Ct);
        var (second, _) = await host.SignedInClientAsync("limited-two", Ct);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await first.GetAsync("/api/value-sets", Ct)).StatusCode);
        }

        statuses.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests);
        (await second.GetAsync("/api/value-sets", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // D5: without the folder the app starts, the catalog is empty, a set cannot be chosen, the toggle works and a well-formed code is accepted.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NoFolderConfigured_AppStarts_NothingListed_NoSetChoosable_ToggleWorks_PatternOnly()
    {
        await using var host = CreateHost(new Dictionary<string, string> { [ValueSetFixture.FolderKey] = string.Empty });
        await host.InitializeAsync();
        host.SkipIfUnavailable();
        var scene = await K1Scene.OfAsync(host);
        var (group, caseId) = await scene.NewCaseAsync(host, GroupMembershipMode.Own, true, Ct);
        var version = (await host.WithDbContextAsync(db => db.Groups.FindAsync([group], Ct).AsTask()))!.Version;

        var list = await scene.Clients[K1Role.Member].GetFromJsonAsync<List<ValueSetInfo>>("/api/value-sets", K1Scene.JsonOptions, Ct);
        var codes = await scene.Clients[K1Role.Member].GetAsync("/api/value-sets/icdo-morpho/codes", Ct);
        var choose = await scene.Clients[K1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/settings", new { version, morphologyValueSet = "icdo-morpho" }, Ct);
        var toggle = await scene.Clients[K1Role.Moderator].PutAsJsonAsync($"/api/groups/{group}/settings", new { version, morphologyField = new { Comment = "on" } }, Ct);
        var coded = await scene.PostCodedAsync(K1Role.Member, caseId, "Coded.", "Comment", ValueSetFixture.CodeNotInSet, Ct);
        var malformed = await scene.PostCodedAsync(K1Role.Member, caseId, "Bad.", "Comment", "nope", Ct);

        list.Should().BeEmpty();
        codes.StatusCode.Should().Be(HttpStatusCode.NotFound);
        choose.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        toggle.StatusCode.Should().Be(HttpStatusCode.OK, await toggle.Content.ReadAsStringAsync(Ct));
        (coded.StatusCode, malformed.StatusCode).Should().Be((HttpStatusCode.Created, HttpStatusCode.BadRequest));
    }
}

public sealed class SqliteValueSetHostTests : ValueSetHostTests
{
    protected override ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings) => new SqliteApiFactory { ExtraSettings = settings };
}

public sealed class PostgresValueSetHostTests : ValueSetHostTests
{
    protected override ApiFactory CreateHost(IReadOnlyDictionary<string, string> settings) => new PostgresApiFactory { ExtraSettings = settings };
}
