using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Domain.ApiTokens;
using iPath.Infrastructure.ApiTokens;
using iPath.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Api.Tests.ApiTokens;

// TOKEN3: how the API tokens are used, as the admin sees it. The counters (reads, writes, refused per token and day), the period filter, tokens that do not
// mix, the log of a token (newest first, paged, with the changes its writes made), who may look, and what the flush and the cleanup do. The fake clock decides
// the day; the minute timer is left out of the test host, the tests flush by hand.
public abstract class ApiTokenUsageTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Questionnaires = "/api/admin/questionnaires";

    // Reads (GET), writes (the other methods that were answered) and refusals (401, 403, 429 of a token that exists) are counted per token and day; a token of
    // another account does not mix; an unknown token is not counted, and neither is a request to a function no token may call (refused before the token is
    // looked at, and not audited either); 7 days leave out what is older, 30 days keep it; an unused token says so; a revoked token
    // that was used stays in the table, one that was not does not; and the total row adds the rows up.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Usage_CountsReadsWritesRefusals_PerTokenAndDay_ForThePeriod_AndTokensDoNotMix()
    {
        await DrainAsync();
        var (admin, adminAccount) = await _factory.SignedInClientAsync("tok3-usage", Ct, Roles.Admin);
        var (otherAdmin, _) = await _factory.SignedInClientAsync("tok3-other", Ct, Roles.Admin);
        var writer = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead, ApiScopes.QuestionnairesWrite]);
        var reader = await _factory.CreateApiTokenAsync(otherAdmin, Ct, [ApiScopes.QuestionnairesRead]);
        var idle = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);
        var gone = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);

        (await writer.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await writer.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await writer.Client.PostAsync(Questionnaires, TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())), Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await AccountTests.AssertProblemAsync(await writer.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        (await reader.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await reader.Client.PostAsync(Questionnaires, null, Ct), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        (await gone.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        using var unknown = _factory.CreateTokenClient("ipt_unknown-for-the-usage-test");
        (await unknown.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await FlushAsync(7);

        // Eight days later: one more read of the writer, and the revoked token is refused (a refusal of a token that exists is counted too).
        _factory.Time.Advance(TimeSpan.FromDays(8));
        admin = await _factory.SignInAsync(adminAccount, Ct);
        (await admin.DeleteAsync($"/api/admin/api-tokens/{gone.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await writer.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await gone.Client.GetAsync(Questionnaires, Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
        await FlushAsync(2);

        var week = await UsageAsync(admin, "7d");
        Counts(Row(week, writer.Id)).Should().Be((1, 0, 0), "the first day is outside the 7 days");
        Row(week, writer.Id)["unused"]!.GetValue<bool>().Should().BeFalse();
        Counts(Row(week, reader.Id)).Should().Be((0, 0, 0));
        Row(week, reader.Id)["unused"]!.GetValue<bool>().Should().BeTrue();
        Row(week, idle.Id)["unused"]!.GetValue<bool>().Should().BeTrue();
        Counts(Row(week, gone.Id)).Should().Be((0, 0, 1), "a revoked token that was used in the period stays");
        Row(week, gone.Id)["state"]!.GetValue<string>().Should().Be("Revoked");
        Row(week, gone.Id)["unused"]!.GetValue<bool>().Should().BeFalse();

        var month = await UsageAsync(admin, "30d");
        Counts(Row(month, writer.Id)).Should().Be((3, 1, 1));
        Counts(Row(month, reader.Id)).Should().Be((1, 0, 1));
        Counts(Row(month, gone.Id)).Should().Be((1, 0, 1));
        Row(month, writer.Id)["actsAs"]!["id"]!.GetValue<Guid>().Should().Be(adminAccount.Id);
        var rows = month["rows"]!.AsArray().Select(r => r!.AsObject()).ToList();
        Counts(month["total"]!.AsObject()).Should().Be((rows.Sum(r => Counts(r).Reads), rows.Sum(r => Counts(r).Writes), rows.Sum(r => Counts(r).Refused)));
        (await UsageAsync(admin, null))["period"]!.GetValue<string>().Should().Be("7d", "7 days is the default");

        // Who may look: system admins only, with the web session only; an unknown period is refused.
        await AccountTests.AssertProblemAsync(await admin.GetAsync("/api/admin/api-tokens/usage?period=1y", Ct), HttpStatusCode.BadRequest, "ApiToken.PeriodInvalid");
        var (member, _) = await _factory.SignedInClientAsync("tok3-member", Ct);
        (await member.GetAsync("/api/admin/api-tokens/usage", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await member.GetAsync($"/api/admin/api-tokens/{writer.Id}/log", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var asToken = await _factory.CreateApiTokenAsync(admin, Ct);
        await AccountTests.AssertProblemAsync(await asToken.Client.GetAsync("/api/admin/api-tokens/usage", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await asToken.Client.GetAsync($"/api/admin/api-tokens/{writer.Id}/log", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await FlushAsync(0);
    }

    // The log of a token: its requests as the "Used" entries record them (method, route pattern, status), newest first, in pages, and the audit entries of
    // the changes its writes made, with what they changed and no content; another token's requests are not in it; an unknown token is 404.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Log_NewestFirst_Paged_ShowsTheWritesOfTheToken_AndNothingOfOthers()
    {
        var (admin, _) = await _factory.SignedInClientAsync("tok3-log", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead, ApiScopes.QuestionnairesWrite]);
        var other = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);

        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.ApiTokenAuditAsync(token.Id, "Used", 1, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await token.Client.PostAsync(Questionnaires, TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId())), Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await _factory.ApiTokenAuditAsync(token.Id, "Used", 2, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await other.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        await _factory.ApiTokenAuditAsync(token.Id, "Used", 3, Ct);

        var all = (await admin.GetFromJsonAsync<JsonNode>($"/api/admin/api-tokens/{token.Id}/log?pageSize=10", Ct))!;
        var items = all["items"]!.AsArray().Select(i => i!.AsObject()).ToList();
        all["totalCount"]!.GetValue<int>().Should().Be(4, "three requests and one change; nothing of the other token");
        items.Select(i => i["occurredOn"]!.GetValue<DateTimeOffset>()).Should().BeInDescendingOrder();
        items[0]["kind"]!.GetValue<string>().Should().Be("Used");
        (items[0]["method"]!.GetValue<string>(), items[0]["route"]!.GetValue<string>(), items[0]["status"]!.GetValue<int>()).Should().Be(("GET", "/api/groups", 403), "newest first");
        items.Single(i => i["kind"]!.GetValue<string>() == "Change")["objectType"]!.GetValue<string>().Should().Be("Questionnaire");
        items.Single(i => i["kind"]!.GetValue<string>() == "Change")["action"]!.GetValue<string>().Should().Be("Created");
        items.Where(i => i["method"]?.GetValue<string>() == "POST").Should().ContainSingle().Which["status"]!.GetValue<int>().Should().Be(201);
        items.Should().OnlyContain(i => !i.ContainsKey("payload"));
        (await admin.GetStringAsync($"/api/admin/api-tokens/{token.Id}/log?pageSize=10", Ct)).Should().NotContain(token.Secret);

        var first = (await admin.GetFromJsonAsync<JsonNode>($"/api/admin/api-tokens/{token.Id}/log?page=1&pageSize=3", Ct))!["items"]!.AsArray();
        var second = (await admin.GetFromJsonAsync<JsonNode>($"/api/admin/api-tokens/{token.Id}/log?page=2&pageSize=3", Ct))!["items"]!.AsArray();
        first.Concat(second).Select(i => i!["id"]!.GetValue<Guid>()).Should().Equal(items.Select(i => i["id"]!.GetValue<Guid>()), "the pages are the one list cut in two");
        second.Should().HaveCount(1);
        (await admin.GetFromJsonAsync<JsonNode>($"/api/admin/api-tokens/{other.Id}/log", Ct))!["totalCount"]!.GetValue<int>().Should().Be(1);

        await AccountTests.AssertProblemAsync(await admin.GetAsync($"/api/admin/api-tokens/{Guid.NewGuid()}/log", Ct), HttpStatusCode.NotFound, "ApiToken.NotFound");
        (await admin.GetAsync($"/api/admin/api-tokens/{token.Id}/log?pageSize=0", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // The flush adds to the row of the day (a second flush the same day, a new day a new row), drops what belongs to a token that is gone, and the host writes
    // what is left when it stops. The cleanup removes days older than 400 and keeps the 400th.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flush_AddsToTheDay_DropsGoneTokens_HostFlushesAtStop_CleanupKeeps400Days()
    {
        await DrainAsync();
        var (admin, _) = await _factory.SignedInClientAsync("tok3-flush", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);
        var counter = _factory.Services.GetRequiredService<ApiTokenUsageCounter>();
        var today = DateOnly.FromDateTime(_factory.Time.GetUtcNow().UtcDateTime);

        counter.Count(token.Id, ApiTokenUse.Read);
        counter.Count(token.Id, ApiTokenUse.Write);
        counter.Count(Guid.NewGuid(), ApiTokenUse.Read);
        (await _factory.Services.GetRequiredService<ApiTokenUsageFlush>().FlushAsync(Ct)).Should().Be(1, "the count of a token that is gone is dropped");
        counter.PendingRequests.Should().Be(0);
        counter.Count(token.Id, ApiTokenUse.Refused);
        counter.Count(token.Id, "GET", 429);
        var host = new ApiTokenUsageHost(_factory.Services.GetRequiredService<ApiTokenUsageFlush>(), _factory.Time, _factory.Services.GetRequiredService<ILogger<ApiTokenUsageHost>>());
        await host.StopAsync(Ct);

        (await Rows(token.Id)).Should().BeEquivalentTo([new { Day = today, Reads = 1, Writes = 1, Refused = 2 }]);

        await _factory.SaveAsync(db => db.ApiTokenUsage.AddRange(
            new ApiTokenUsageDay { TokenId = token.Id, Day = today.AddDays(-ApiTokenUsageDay.RetentionDays - 1), Reads = 1 },
            new ApiTokenUsageDay { TokenId = token.Id, Day = today.AddDays(-ApiTokenUsageDay.RetentionDays), Reads = 1 }), Ct);
        var cleanup = _factory.Services.GetServices<IDailyCleanup>().Single(c => c.Name == "ApiTokenUsage");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await cleanup.RunAsync(scope.ServiceProvider, Ct);
        }

        (await Rows(token.Id)).Select(r => r.Day).Should().BeEquivalentTo([today, today.AddDays(-ApiTokenUsageDay.RetentionDays)]);
    }

    private Task<List<ApiTokenUsageDay>> Rows(Guid tokenId) =>
        _factory.WithDbContextAsync(db => db.ApiTokenUsage.AsNoTracking().Where(u => u.TokenId == tokenId).OrderBy(u => u.Day).ToListAsync(Ct));

    // What the other tests of the class left in the counter goes to the table first.
    private Task DrainAsync() => _factory.Services.GetRequiredService<ApiTokenUsageFlush>().FlushAsync(Ct);

    // The counter is written after the response has been handed on, so the test waits until it holds the requests it made, then flushes.
    private async Task FlushAsync(int expected)
    {
        var counter = _factory.Services.GetRequiredService<ApiTokenUsageCounter>();
        for (var attempt = 0; counter.PendingRequests < expected && attempt < 100; attempt++)
        {
            await Task.Delay(50, Ct);
        }

        counter.PendingRequests.Should().Be(expected);
        await _factory.Services.GetRequiredService<ApiTokenUsageFlush>().FlushAsync(Ct);
    }

    private async Task<JsonNode> UsageAsync(HttpClient admin, string? period) =>
        (await admin.GetFromJsonAsync<JsonNode>(period is null ? "/api/admin/api-tokens/usage" : $"/api/admin/api-tokens/usage?period={period}", Ct))!;

    private static (int Reads, int Writes, int Refused) Counts(JsonObject row) =>
        (row["reads"]!.GetValue<int>(), row["writes"]!.GetValue<int>(), row["refused"]!.GetValue<int>());

    private static JsonObject Row(JsonNode usage, Guid id) =>
        usage["rows"]!.AsArray().Single(r => r!["id"]!.GetValue<Guid>() == id)!.AsObject();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteApiTokenUsageTests(SqliteApiFactory factory) : ApiTokenUsageTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresApiTokenUsageTests(PostgresApiFactory factory) : ApiTokenUsageTests(factory), IClassFixture<PostgresApiFactory>;
