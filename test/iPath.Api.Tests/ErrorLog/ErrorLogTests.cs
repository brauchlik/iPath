using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Tests.Admin;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.ErrorLog;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.ErrorLog;
using iPath.Infrastructure.ErrorLog;
using iPath.Infrastructure.Jobs;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace iPath.Api.Tests.ErrorLog;

// ERRLOG1, with a database (both providers): the real wiring from a failing request to the row, what the row never holds, the dedupe and the row
// cap, the daily retention, and who may read the page. Direct recorder tests use a minute of their own far in the future, so nothing else a test
// class writes to the shared table gets in the way.
public abstract class ErrorLogTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions Json = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    // One failing request makes one row: stack trace, method, the route template without the query, trace id, signed-in user, version. Neither the query
    // string, the body, a header, nor the person's name or address is anywhere in it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FailingRequest_OneRowWithStackMethodTemplateTraceAndUser_NothingTheRequestCarried()
    {
        var (admin, account) = await _factory.SignedInClientAsync("errlog", Ct, Roles.Admin);
        var name = $"Broken {Guid.NewGuid():N}";
        _factory.Faults.Arm(name, Fault.ThrowOnSave);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/communities?probe=query-secret-4711")
        {
            Content = JsonContent.Create(new { slug = TestCommunities.NewSlug(), name, description = "body-secret-text" }),
        };
        request.Headers.Add("X-Probe", "header-secret-value");

        var response = await admin.SendAsync(request, Ct);
        await DrainAsync();

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var rows = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.UserId == account.Id).ToListAsync(Ct));
        var row = rows.Should().ContainSingle("the same exception is logged twice on its way up and stored once").Subject;
        row.Level.Should().Be("Error");
        row.RequestMethod.Should().Be("POST");
        row.RequestPath.Should().Be("/api/communities");
        row.TraceId.Should().NotBeNullOrEmpty();
        row.AppVersion.Should().NotBeNullOrEmpty();
        row.Count.Should().Be(1);
        row.ExceptionType.Should().Contain(nameof(InvalidOperationException));
        row.StackTrace.Should().Contain("Simulated save failure").And.Contain("   at ");
        var everything = JsonSerializer.Serialize(row);
        everything.Should().NotContain("query-secret").And.NotContain("probe=").And.NotContain("body-secret").And.NotContain("header-secret")
            .And.NotContain(name).And.NotContain(account.Email).And.NotContain(account.UserName);
    }

    // A real unique violation on a user row (the same address): on Postgres the key value is in the error's detail. Neither the address nor the user name
    // may be in the stored row, in any column.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UniqueViolationOnAUserRow_RowHasTheCodeAndNames_NeitherAddressNorUserName()
    {
        var existing = await _factory.CreateAccountAsync("dupmail", Ct);
        var started = DateTimeOffset.UtcNow;
        var otherName = TestAccounts.NewUserName("dupname");
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => _factory.SaveAsync(
            db =>
            {
                var user = User.Register(Guid.CreateVersion7(), otherName, existing.Email, RegistrationMethods.EmailAndPassword, true, Now);
                user.NormalizedEmail = existing.Email.ToUpperInvariant();
                user.NormalizedUserName = otherName.ToUpperInvariant();
                db.Users.Add(user);
            },
            Ct));

        // EF Core logs the failed save itself, at Error, with this exception: that is the row (a second log of the same exception adds none).
        _factory.Services.GetRequiredService<ILogger<ErrorLogTests>>().LogError(exception, "Saving an account failed");
        await DrainAsync();

        var rows = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.OccurredOn >= started && e.ExceptionType == typeof(DbUpdateException).FullName).ToListAsync(Ct));
        var row = rows.Should().ContainSingle().Subject;
        var everything = JsonSerializer.Serialize(row);
        everything.Should().NotContainEquivalentOf(existing.Email).And.NotContainEquivalentOf(existing.Email.Split('@')[0]).And.NotContainEquivalentOf(otherName);
        row.StackTrace.Should().MatchRegex("SQLSTATE 23505|SQLite error 19");
    }

    // The same error (message and stack) again within a minute is counted on its row; after the minute it is a row of its own.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SameErrorWithinAMinute_RaisesTheCount_AfterTheMinuteItIsANewRow()
    {
        var recorder = new ErrorLogRecorder(ErrorLogOptions.Default, TimeProvider.System);
        var start = new DateTimeOffset(2032, 3, 4, 10, 0, 5, TimeSpan.Zero);
        var message = $"same-{Guid.NewGuid():N}";

        await RecordAsync(recorder, Item(message, start), Item(message, start.AddSeconds(10)), Item(message, start.AddSeconds(40)));
        await RecordAsync(recorder, Item(message, start.AddSeconds(30)));
        var withinMinute = await RowsAsync(message);
        await RecordAsync(recorder, Item(message, start.AddSeconds(70)), Item(message, start.AddSeconds(71)));
        var afterwards = await RowsAsync(message);

        withinMinute.Should().ContainSingle().Which.Count.Should().Be(4);
        afterwards.Select(r => r.Count).Should().BeEquivalentTo([4, 2]);
    }

    // At most MaxRowsPerMinute new rows a minute; the rest, and what the full queue refused, are counted in one summary row of that minute.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RowCap_DropsTheRest_AndCountsThemInOneSummaryRow()
    {
        var recorder = new ErrorLogRecorder(new ErrorLogOptions(3, 100), TimeProvider.System);
        var minute = new DateTimeOffset(2033, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var tag = Guid.NewGuid().ToString("N");

        await RecordAsync(recorder, [.. Enumerable.Range(0, 5).Select(i => Item($"storm-{tag}-{i}", minute.AddSeconds(i)))]);
        await RecordAsync(recorder, [.. Enumerable.Range(5, 5).Select(i => Item($"storm-{tag}-{i}", minute.AddSeconds(i)))], refused: 4);
        var inMinute = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.OccurredOn >= minute && e.OccurredOn < minute.AddMinutes(1)).ToListAsync(Ct));
        await RecordAsync(recorder, Item($"storm-{tag}-next", minute.AddMinutes(1)));
        var nextMinute = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.OccurredOn >= minute.AddMinutes(1) && e.OccurredOn < minute.AddMinutes(2)).ToListAsync(Ct));

        inMinute.Where(e => e.Message != ErrorLogRecorder.CapMessage).Should().HaveCount(3);
        inMinute.Where(e => e.Message == ErrorLogRecorder.CapMessage).Should().ContainSingle().Which.Count.Should().Be(7 + 4);
        nextMinute.Should().ContainSingle().Which.Message.Should().Be($"storm-{tag}-next");
    }

    // The row cap: the writer trims the oldest beyond MaxRows (once a minute at most); nothing is refused for it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RowCap_TheOldestBeyondMaxRowsAreTrimmed()
    {
        var recorder = new ErrorLogRecorder(new ErrorLogOptions(100, 100, 5), TimeProvider.System);
        var start = new DateTimeOffset(2035, 1, 1, 10, 0, 0, TimeSpan.Zero);
        var tag = Guid.NewGuid().ToString("N");

        for (var i = 0; i < 8; i++)
        {
            await RecordAsync(recorder, Item($"trim-{tag}-{i}", start.AddMinutes(i)));
        }

        var kept = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.OccurredOn >= start).OrderBy(e => e.OccurredOn).Select(e => e.Message).ToListAsync(Ct));
        kept.Should().Equal(Enumerable.Range(3, 5).Select(i => $"trim-{tag}-{i}"));
    }

    // The daily cleanup: rows older than the setting go (30 days unless set), younger ones stay; an id of an account that is gone is cleared.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Retention_DeletesOldRowsOnly_HonoursTheSetting_ClearsMissingAccounts()
    {
        var present = await _factory.CreateAccountAsync("keepuser", Ct);
        var tag = Guid.NewGuid().ToString("N");
        var old = await AddRowAsync($"old-{tag}", Now - TimeSpan.FromDays(31), null);
        var recent = await AddRowAsync($"recent-{tag}", Now - TimeSpan.FromDays(29), present.Id);
        var gone = await AddRowAsync($"gone-{tag}", Now - TimeSpan.FromDays(1), Guid.CreateVersion7());
        var tenDays = await AddRowAsync($"ten-{tag}", Now - TimeSpan.FromDays(10), null);

        await RunCleanupAsync();
        var afterDefault = await ExistingAsync(old, recent, gone, tenDays);
        await SetRetentionAsync(7);
        await RunCleanupAsync();
        var afterSeven = await ExistingAsync(old, recent, gone, tenDays);
        var users = await _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.Id == recent || e.Id == gone).ToDictionaryAsync(e => e.Id, e => e.UserId, Ct));
        await SetRetentionAsync(null);

        afterDefault.Should().BeEquivalentTo([recent, gone, tenDays]);
        afterSeven.Should().BeEquivalentTo([gone]);
        users.Should().ContainKey(gone).WhoseValue.Should().BeNull("the account behind the id is gone");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(6)]
    [InlineData(366)]
    public async Task RetentionSetting_OutOfRange_IsRefused(int days)
    {
        var (admin, _) = await _factory.SignedInClientAsync("errlogset", Ct, Roles.Admin);
        var current = await admin.GetFromJsonAsync<SystemSettingsView>("/api/admin/settings", Json, Ct);

        var response = await admin.PutAsJsonAsync("/api/admin/settings", Save(current!, days), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("errorLogRetentionDays");
    }

    // The page: only the Developer role. An administrator is not one by being an administrator; a signed-out caller gets 401.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Page_OnlyTheDeveloperRoleReadsIt()
    {
        var id = await AddRowAsync($"auth-{Guid.NewGuid():N}", Now, null, stack: "the full stack");
        var (developer, _) = await _factory.SignedInClientAsync("errdev", Ct, Roles.Developer);
        var (admin, _) = await _factory.SignedInClientAsync("erradmin", Ct, Roles.Admin);

        var asDeveloper = await developer.GetAsync($"/api/errors/{id}", Ct);
        var asAdmin = await admin.GetAsync($"/api/errors/{id}", Ct);
        var asAnonymous = await _factory.CreateBrowser().GetAsync($"/api/errors/{id}", Ct);
        var searchAdmin = await admin.PostAsJsonAsync("/api/errors/search", new { }, Ct);
        var searchAnonymous = await _factory.CreateBrowser().PostAsJsonAsync("/api/errors/search", new { }, Ct);

        asDeveloper.StatusCode.Should().Be(HttpStatusCode.OK);
        (await asDeveloper.Content.ReadFromJsonAsync<ErrorLogDetail>(Json, Ct))!.StackTrace.Should().Be("the full stack");
        asAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        asAnonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        searchAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        searchAnonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Newest first, the filters (level, text, period), paging; the list rows carry no stack trace.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Search_NewestFirst_FiltersByLevelTextAndPeriod_Pages()
    {
        var tag = Guid.NewGuid().ToString("N");
        var day = new DateTimeOffset(2034, 6, 1, 8, 0, 0, TimeSpan.Zero);
        await AddRowAsync($"first {tag}", day, null);
        await AddRowAsync($"second {tag} special", day.AddHours(1), null);
        await AddRowAsync($"third {tag}", day.AddHours(2), null, level: "Fatal");
        var (developer, _) = await _factory.SignedInClientAsync("errsearch", Ct, Roles.Developer);

        var all = await SearchAsync(developer, new { text = tag });
        var fatal = await SearchAsync(developer, new { text = tag, level = "Fatal" });
        var special = await SearchAsync(developer, new { text = $"SPECIAL" , from = day, to = day.AddHours(5) });
        var period = await SearchAsync(developer, new { text = tag, from = day.AddMinutes(30), to = day.AddHours(2) });
        var paged = await SearchAsync(developer, new { text = tag, page = 2, pageSize = 2 });
        var badLevel = await developer.PostAsJsonAsync("/api/errors/search", new { level = "Warning" }, Ct);

        all.Items.Select(r => r.Message).Should().Equal($"third {tag}", $"second {tag} special", $"first {tag}");
        all.TotalCount.Should().Be(3);
        fatal.Items.Should().ContainSingle().Which.Message.Should().Be($"third {tag}");
        special.Items.Should().ContainSingle().Which.Message.Should().Be($"second {tag} special");
        period.Items.Should().ContainSingle().Which.Message.Should().Be($"second {tag} special");
        paged.Items.Should().ContainSingle().Which.Message.Should().Be($"first {tag}");
        badLevel.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<PagedResult<ErrorLogRow>> SearchAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/api/errors/search", body, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PagedResult<ErrorLogRow>>(Json, Ct))!;
    }

    private static ErrorLogItem Item(string message, DateTimeOffset at) =>
        new(at, "Error", message, "Test.Exception", "   at Test.Frame()", "GET", "/api/test", null, null, "0.0.0");

    private async Task RecordAsync(ErrorLogRecorder recorder, params ErrorLogItem[] items) => await RecordAsync(recorder, items, 0);

    private async Task RecordAsync(ErrorLogRecorder recorder, ErrorLogItem[] items, long refused)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await recorder.RecordAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), items, refused, Ct);
    }

    private Task<List<ErrorLogEntry>> RowsAsync(string message) =>
        _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => e.Message == message).OrderBy(e => e.OccurredOn).ToListAsync(Ct));

    private async Task<Guid> AddRowAsync(string message, DateTimeOffset at, Guid? userId, string level = "Error", string? stack = null)
    {
        var id = Guid.CreateVersion7();
        await _factory.SaveAsync(db => db.ErrorLogEntries.Add(new ErrorLogEntry(id, at, level, message, null, stack, null, null, null, userId, null, 1)), Ct);
        return id;
    }

    private Task<List<Guid>> ExistingAsync(params Guid[] ids) =>
        _factory.WithDbContextAsync(db => db.ErrorLogEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => e.Id).ToListAsync(Ct));

    private async Task RunCleanupAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var cleanup = scope.ServiceProvider.GetServices<IDailyCleanup>().Single(c => c.Name == "ErrorLogRetention");
        await cleanup.RunAsync(scope.ServiceProvider, Ct);
    }

    private Task SetRetentionAsync(int? days) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ErrorLogRetentionDays = days }, Now);
        },
        Ct);

    // The writer is a background service: wait until what the sink handed over is stored.
    private async Task DrainAsync()
    {
        var queue = _factory.Services.GetRequiredService<ErrorLogQueue>();
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (queue.Pending > 0 && TimeProvider.System.GetUtcNow() < deadline)
        {
            await Task.Delay(50, Ct);
        }

        queue.Pending.Should().Be(0);
    }

    private static object Save(SystemSettingsView current, int errorLogDays) => new
    {
        version = current.Version,
        defaultCommunityId = current.DefaultCommunityId,
        contactAddress = current.ContactAddress,
        draftRetentionDays = current.DraftRetentionDays,
        eventLogRetentionDays = current.EventLogRetentionDays,
        readOnly = current.ReadOnly,
        readOnlyMessage = current.ReadOnlyMessage,
        activeLanguages = current.ActiveLanguages,
        adminSetsImportedPasswords = current.AdminSetsImportedPasswords,
        errorLogRetentionDays = errorLogDays,
    };

    private sealed record SystemSettingsView(string Version, Guid? DefaultCommunityId, string? ContactAddress, int DraftRetentionDays, int EventLogRetentionDays, bool ReadOnly, string? ReadOnlyMessage, string[]? ActiveLanguages, bool AdminSetsImportedPasswords, int ErrorLogRetentionDays);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteErrorLogTests(SqliteApiFactory factory) : ErrorLogTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresErrorLogTests(PostgresApiFactory factory) : ErrorLogTests(factory), IClassFixture<PostgresApiFactory>;
