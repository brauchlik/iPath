using System.Net;
using System.Net.Http.Json;
using iPath.Api.Observability;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Communities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Serilog.Events;

namespace iPath.Api.Tests.Communities;

// The same tests run once per database provider; see the derived classes at the bottom of this file.
// A1's tests of the create path, run by a system admin since A5 (only a system admin creates communities).
public abstract class CommunityApiTests(ApiFactory factory) : IAsyncLifetime
{
    // Serilog's request log only; ASP.NET Core's own hosting log also carries RequestPath and StatusCode.
    private const string SerilogRequestLogTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode}";

    private HttpClient _client = null!;
    private TestAccount _account = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        factory.SkipIfUnavailable();
        (_client, _account) = await factory.SignedInClientAsync("communities", Ct, Roles.Admin);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_Anonymous_Returns401WithoutTouchingTheDatabase()
    {
        var name = UniqueName("Anonymous");
        using var anonymous = factory.CreateBrowser();

        var response = await anonymous.PostAsJsonAsync("/api/communities", new { name }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.Name == name, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_ValidRequest_Returns201WithLocationAndExactAuditValues()
    {
        var name = UniqueName("Pathology");
        var now = factory.Time.GetUtcNow();

        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name, description = "Cases" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await response.Content.ReadFromJsonAsync<CommunityDto>(Ct);
        dto.Should().BeEquivalentTo(new
        {
            Name = name,
            Description = "Cases",
            CreatedOn = now,
            CreatedBy = _account.Id.ToString(),
            ModifiedOn = now,
            ModifiedBy = _account.Id.ToString(),
        });
        response.Headers.Location.Should().Be($"/api/communities/{dto!.Id}");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(0, "Community.NameRequired")]
    [InlineData(2, "Community.NameLength")]
    [InlineData(101, "Community.NameLength")]
    public async Task CreateCommunity_InvalidName_Returns400WithErrorCode(int length, string expectedCode)
    {
        var response = await _client.PostAsJsonAsync("/api/communities", new { slug = TestCommunities.NewSlug(), name = new string('x', length) }, Ct);

        await AssertValidationProblemAsync(response, "Name", expectedCode);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_DescriptionTooLong_Returns400WithErrorCode()
    {
        var description = new string('d', Community.DescriptionMaxLength + 1);

        var response = await _client.PostAsJsonAsync("/api/communities", new { slug = TestCommunities.NewSlug(), name = UniqueName("Long"), description }, Ct);

        await AssertValidationProblemAsync(response, "Description", "Community.DescriptionLength");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_NameTakenIgnoringCase_Returns409Problem()
    {
        var name = UniqueName("Dermatology");
        await CreateAsync(name);

        var response = await _client.PostAsJsonAsync("/api/communities", new { slug = TestCommunities.NewSlug(), name = name.ToUpperInvariant() }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be("Community.NameTaken");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetCommunity_Existing_Returns200WithDto()
    {
        var created = await CreateAsync(UniqueName("Cytology"));

        var dto = await _client.GetFromJsonAsync<CommunityDto>($"/api/communities/{created.Id}", Ct);

        // The client is a system admin: the only reader who gets the storage profile choices (rule C1); the created answer carries none.
        dto.Should().BeEquivalentTo(created, o => o.Excluding(c => c.StorageProfiles));
        dto!.StorageProfiles.Should().Contain("local");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetCommunity_Unknown_Returns404Problem()
    {
        var response = await _client.GetAsync($"/api/communities/{Guid.CreateVersion7()}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be("Community.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_UnexpectedException_Returns500ProblemWithoutDetails()
    {
        var name = UniqueName("Broken");
        factory.Faults.Arm(name, Fault.ThrowOnSave);

        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Status.Should().Be((int)HttpStatusCode.InternalServerError);
        problem.Detail.Should().BeNull("exception details must not leak to clients");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_HandlerFails_MessagePayloadNeverLogged()
    {
        var name = UniqueName("Secret");
        factory.Faults.Arm(name, Fault.ThrowOnSave);
        var logsBefore = factory.Logs.Events.Count;

        await PostAsync(new { slug = TestCommunities.NewSlug(), name, description = "confidential" });

        var events = factory.Logs.Events.Skip(logsBefore).ToList();
        events.Should().Contain(e => e.MessageTemplate.Text == MessagePayloadRedactor.WolverineInvocationFailedTemplate,
            "the test must exercise Wolverine's failure log");
        events.Select(LogCapture.FullText).Should().NotContain(text => text.Contains(name) || text.Contains("confidential"));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_Succeeds_AuditEntryWrittenWithTheChange()
    {
        var name = UniqueName("Hematology");
        var now = factory.Time.GetUtcNow();

        var slug = TestCommunities.NewSlug();

        var response = await PostAsync(new { slug, name });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var dto = await response.Content.ReadFromJsonAsync<CommunityDto>(Ct);
        var entries = await factory.WithDbContextAsync(db =>
            db.AuditLog.Where(e => e.ObjectId == dto!.Id.ToString()).ToListAsync(Ct));
        entries.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            OccurredOn = now,
            UserId = _account.Id.ToString(),
            Action = "Created",
            ObjectType = "Community",
            ObjectId = dto!.Id.ToString(),
            Payload = $"{{\"Name\":\"{name}\",\"Slug\":\"{slug}\"}}",
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_ClockAdvancesDuringRequest_ResponseStoredRowAndAuditShareOneTimestamp()
    {
        // Every clock read advances time, so anything that reads the clock separately gets a different value.
        factory.Time.AutoAdvanceAmount = TimeSpan.FromMilliseconds(1);
        try
        {
            var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name = UniqueName("Clock") });

            var dto = await response.Content.ReadFromJsonAsync<CommunityDto>(Ct);
            var stored = await factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == dto!.Id, Ct));
            var audit = await factory.WithDbContextAsync(db => db.AuditLog.SingleAsync(e => e.ObjectId == dto!.Id.ToString(), Ct));
            new[] { dto!.ModifiedOn, stored.CreatedOn, stored.ModifiedOn, audit.OccurredOn }.Should().AllBeEquivalentTo(dto.CreatedOn);
        }
        finally
        {
            factory.Time.AutoAdvanceAmount = TimeSpan.Zero;
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Communities_FilterAndOrderByCreatedOn_TranslatesOnProvider()
    {
        var prefix = UniqueName("Ordered");
        var created = new List<CommunityDto>();
        for (var i = 0; i < 3; i++)
        {
            factory.Time.Advance(TimeSpan.FromMinutes(1));
            created.Add(await CreateAsync($"{prefix} {i}"));
        }

        var from = created[1].CreatedOn;
        var ids = await factory.WithDbContextAsync(db => db.Communities
            .Where(c => c.Name.StartsWith(prefix) && c.CreatedOn >= from)
            .OrderByDescending(c => c.CreatedOn)
            .Select(c => c.Id)
            .ToListAsync(Ct));

        ids.Should().Equal(created[2].Id, created[1].Id);
    }

    // The insert itself fails, so nothing reaches the commit. The commit-failure test below proves the shared transaction.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_InsertFailsOnUniqueIndex_NothingPersisted()
    {
        var name = UniqueName("Neuropathology");
        var logsBefore = factory.Logs.Events.Count;
        factory.Faults.Arm(name, Fault.CollidingInsert);

        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        problem!.Extensions["code"]!.ToString().Should().Be("Conflict.UniqueViolation");
        var normalized = Community.Normalize(name);
        (await factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.NormalizedName == normalized, Ct)))
            .Should().Be(1, "only the colliding row, committed on its own before the save, exists");
        (await factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains(name), Ct))).Should().Be(0);
        (await RequestLogStatusesAsync(logsBefore)).Should().Equal([409], "request logging must see the status the client receives");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_CommitFails_NoRowNoAuditEntry()
    {
        var name = UniqueName("Commit");
        factory.Faults.Arm(name, Fault.FailCommit);

        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        await AssertNothingPersistedAsync(name);
    }

    // The audit insert comes after the community insert in the same SaveChanges. If the audit entry were written in a
    // transaction of its own, the community would be committed although its audit entry is missing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateCommunity_AuditInsertFails_CommunityRolledBack()
    {
        var name = UniqueName("Audit");
        factory.Faults.Arm(name, Fault.CollidingAuditInsert);

        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name });

        response.IsSuccessStatusCode.Should().BeFalse();
        await AssertNothingPersistedAsync(name);
    }

    private static string UniqueName(string prefix) => $"{prefix} {Guid.NewGuid():N}";

    private static async Task AssertValidationProblemAsync(HttpResponseMessage response, string field, string expectedCode)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);
        problem!.Errors.Should().ContainKey(field);
        problem.Extensions["code"]!.ToString().Should().Be(expectedCode);
    }

    private async Task AssertNothingPersistedAsync(string name)
    {
        var normalized = Community.Normalize(name);
        (await factory.WithDbContextAsync(db => db.Communities.CountAsync(c => c.NormalizedName == normalized, Ct)))
            .Should().Be(0, "the row was written in the rolled back transaction");
        (await factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains(name), Ct)))
            .Should().Be(0);
    }

    private async Task<List<int>> RequestLogStatusesAsync(int logsBefore)
    {
        var events = await factory.Logs.WaitForAsync(
            logsBefore,
            e => e.MessageTemplate.Text.StartsWith(SerilogRequestLogTemplate, StringComparison.Ordinal)
                && e.Properties.TryGetValue("RequestPath", out var path) && path.ToString().Contains("/api/communities"),
            Ct);
        return events.Select(e => (int)((ScalarValue)e.Properties["StatusCode"]).Value!).ToList();
    }

    private async Task<CommunityDto> CreateAsync(string name)
    {
        var response = await PostAsync(new { slug = TestCommunities.NewSlug(), name });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<CommunityDto>(Ct))!;
    }

    private Task<HttpResponseMessage> PostAsync(object body) => _client.PostAsJsonAsync("/api/communities", body, Ct);
}

public sealed class SqliteCommunityApiTests(SqliteApiFactory factory)
    : CommunityApiTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommunityApiTests(PostgresApiFactory factory)
    : CommunityApiTests(factory), IClassFixture<PostgresApiFactory>;
