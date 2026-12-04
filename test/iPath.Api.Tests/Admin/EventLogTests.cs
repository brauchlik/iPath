using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Domain.Audit;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Admin;

// S1, rules E1 to E3 of the S1 report (project archive): the event log is a read-only list over the audit table, for system admins and
// developers; it never carries the payload. Who may call it is the matrix rows events.search and events.counts. Break check: add the
// payload to the row (the payload test turns red).
public abstract class EventLogTests(ApiFactory factory)
{
    private const string PayloadMarker = "PAYLOAD-MARKER-MUST-NOT-SHOW";

    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_ListsNewestFirstInPages_WithTheFiltersAndWhoDidIt()
    {
        var (admin, _) = await _factory.SignedInClientAsync("evadmin", Ct, Roles.Admin);
        var (_, actor) = await _factory.SignedInClientAsync("evactor", Ct);
        var (_, addressLike) = await _factory.SignedInClientAsync("evaddr", Ct);
        await _factory.SaveAsync(db => db.Users.Where(u => u.Id == addressLike.Id).ExecuteUpdate(s => s.SetProperty(u => u.UserName, "someone@example.test")), Ct);
        var type = $"EvType{Guid.NewGuid():N}"[..20];
        await AddAsync(type, "First", "o1", actor.Id.ToString(), daysAgo: 5);
        await AddAsync(type, "Second", "o2", "system", daysAgo: 3);
        await AddAsync(type, "Third", "o3", addressLike.Id.ToString(), daysAgo: 1);
        await AddAsync("EvOther", "Fourth", "o4", actor.Id.ToString(), daysAgo: 1);

        var page1 = await SearchAsync(admin, new { objectType = type, pageSize = 2, page = 1 });
        var page2 = await SearchAsync(admin, new { objectType = type, pageSize = 2, page = 2 });
        var byAction = await SearchAsync(admin, new { objectType = type, search = "Second" });
        var period = await SearchAsync(admin, new { objectType = type, from = Now - TimeSpan.FromDays(4), to = Now - TimeSpan.FromDays(2) });

        page1.TotalCount.Should().Be(3);
        page1.Items.Select(i => i.Action).Should().Equal("Third", "Second");
        page2.Items.Select(i => i.Action).Should().Equal("First");
        page1.Items[0].Should().BeEquivalentTo(new { By = (string?)null, BySystem = false }, "an address-shaped user name is never shown");
        page1.Items[1].Should().BeEquivalentTo(new { BySystem = true });
        page2.Items[0].By.Should().Be(actor.UserName);
        byAction.Items.Select(i => i.ObjectId).Should().Equal("o2");
        period.Items.Select(i => i.Action).Should().Equal("Second");
    }

    // WIZ4: the group's wizard kind was removed and its audit mapping with it; entries written before stay in the log and list as plain rows.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_AnEntryOfTheRemovedWizardKindEvent_StillListsAsAPlainRow()
    {
        var (admin, _) = await _factory.SignedInClientAsync("evwizard", Ct, Roles.Admin);
        var group = Guid.CreateVersion7().ToString();
        await AddAsync("Group", "WizardKindChanged", group, "system", daysAgo: 2, payload: "{\"Old\":\"Simple\",\"New\":\"Forms\"}");

        var found = await SearchAsync(admin, new { objectType = "Group", search = group });

        found.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Action = "WizardKindChanged", ObjectId = group, BySystem = true });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Counts_PerObjectType_ForTheSamePeriodAndSearch()
    {
        var (admin, _) = await _factory.SignedInClientAsync("evcount", Ct, Roles.Admin);
        var a = $"EvA{Guid.NewGuid():N}"[..14];
        var b = $"EvB{Guid.NewGuid():N}"[..14];
        var marker = $"Mk{Guid.NewGuid():N}"[..12];
        await AddAsync(a, marker, "1", "system", daysAgo: 1);
        await AddAsync(a, marker, "2", "system", daysAgo: 2);
        await AddAsync(b, marker, "3", "system", daysAgo: 1);
        await AddAsync(b, "Other", "4", "system", daysAgo: 1);

        var response = await admin.PostAsJsonAsync("/api/admin/events/counts", new { search = marker, from = Now - TimeSpan.FromDays(10) }, Ct);
        var counts = (await response.Content.ReadFromJsonAsync<EventChipCounts>(JsonOptions, Ct))!;

        counts.ByObjectType.Should().BeEquivalentTo(new Dictionary<string, int> { [a] = 2, [b] = 1 });
        counts.All.Should().Be(3);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_NeverCarriesThePayload_OnlyTheFixedColumns()
    {
        var (admin, _) = await _factory.SignedInClientAsync("evpayload", Ct, Roles.Admin);
        var type = $"EvP{Guid.NewGuid():N}"[..14];
        await AddAsync(type, "Edited", "p1", "system", daysAgo: 0, payload: $"{{\"Secret\":\"{PayloadMarker}\"}}");

        var response = await admin.PostAsJsonAsync("/api/admin/events/search", new { objectType = type }, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        text.Should().NotContain(PayloadMarker).And.NotContain("payload", "the row has no payload member");
        JsonDocument.Parse(text).RootElement.GetProperty("items")[0].EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("id", "occurredOn", "objectType", "objectId", "action", "by", "bySystem");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_ADeveloperWhoIsNoAdmin_MayRead()
    {
        var (developer, _) = await _factory.SignedInClientAsync("evdev", Ct, Roles.Developer);

        var response = await developer.PostAsJsonAsync("/api/admin/events/search", new { }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public async Task Search_BadPage_400(int page, int pageSize)
    {
        var (admin, _) = await _factory.SignedInClientAsync("evbad", Ct, Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/admin/events/search", new { page, pageSize }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<PagedResult<EventRow>> SearchAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/admin/events/search", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PagedResult<EventRow>>(JsonOptions, Ct))!;
    }

    private Task AddAsync(string type, string action, string objectId, string userId, int daysAgo, string payload = "{}") =>
        _factory.SaveAsync(db => db.Set<AuditLogEntry>().Add(new AuditLogEntry(Guid.CreateVersion7(), Now - TimeSpan.FromDays(daysAgo), userId, action, type, objectId, payload)), Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteEventLogTests(SqliteApiFactory factory) : EventLogTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresEventLogTests(PostgresApiFactory factory) : EventLogTests(factory), IClassFixture<PostgresApiFactory>;
