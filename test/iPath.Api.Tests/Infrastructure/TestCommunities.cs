using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Domain.Audit;
using iPath.Domain.Communities;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Infrastructure;

// Communities and memberships as a test needs them: written straight to the database, as a system admin would have
// made them, so a test sets up exactly the scope it checks.
public static class TestCommunities
{
    public static string NewSlug(string prefix = "t") => $"{prefix}-{Guid.NewGuid():N}";

    public static string NewName(string prefix) => $"{prefix} {Guid.NewGuid():N}";

    private static readonly ConcurrentDictionary<ApiFactory, Lazy<Task<Community>>> FrontPageCommunities = new();

    public static CommunityValues Values(string name, bool acceptsRegistrations = false) =>
        new(name, null, NewSlug(), null, acceptsRegistrations);

    public static async Task<Community> CreateCommunityAsync(
        this ApiFactory factory,
        CancellationToken ct,
        string prefix = "Community",
        bool acceptsRegistrations = false)
    {
        var community = Community.Create(Guid.CreateVersion7(), Values(NewName(prefix), acceptsRegistrations), factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(db => db.Communities.Add(community), ct);
        return community;
    }

    // WSI1: Slide Scan upload is off in every new community; a test that uploads a slide switches it on (community) or sets the group's own value.
    public static Task SetSlideScanAsync(this ApiFactory factory, Guid communityId, bool on, CancellationToken ct) =>
        factory.SaveAsync(db => db.Communities.Single(c => c.Id == communityId).SetSlideScanUpload(on, factory.Time.GetUtcNow()), ct);

    // WSI1: a row as the database held it before the setting existed: the JSON has no SlideScanUpload property at all (a community made through the model has it, as false).
    public static async Task RemoveSlideScanPropertyAsync(DbContext db, Guid communityId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE communities SET settings = settings - 'SlideScanUpload' WHERE id = {communityId}", ct);
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Communities\" SET \"Settings\" = json_remove(\"Settings\", '$.SlideScanUpload') WHERE \"Id\" = {communityId}", ct);
        }
    }

    public static Task RemoveSlideScanPropertyAsync(this ApiFactory factory, Guid communityId, CancellationToken ct) =>
        factory.WithDbContextAsync(async db => { await RemoveSlideScanPropertyAsync(db, communityId, ct); return 0; });

    public static Task SetGroupSlideScanAsync(this ApiFactory factory, Guid groupId, bool? value, CancellationToken ct) =>
        factory.SaveAsync(db => db.Groups.Single(g => g.Id == groupId).SetSlideScanUpload(value, factory.Time.GetUtcNow()), ct);

    // Front-page registration needs a default community that accepts registrations (A6); one per test host.
    public static Task<Community> OpenFrontPageRegistrationAsync(this ApiFactory factory) =>
        FrontPageCommunities.GetOrAdd(factory, f => new Lazy<Task<Community>>(() => CreateDefaultCommunityAsync(f))).Value;

    public static async Task SetDefaultCommunityAsync(this ApiFactory factory, Guid? communityId, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = SystemSettings.CreateDefaults();
            db.SystemSettings.Add(settings);
        }

        settings.SetDefaultCommunity(communityId, factory.Time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    private static async Task<Community> CreateDefaultCommunityAsync(ApiFactory factory)
    {
        var community = await factory.CreateCommunityAsync(CancellationToken.None, "Front page", acceptsRegistrations: true);
        await factory.SetDefaultCommunityAsync(community.Id, CancellationToken.None);
        return community;
    }

    public static Task AddMembershipAsync(this ApiFactory factory, Guid communityId, Guid userId, CommunityRole role, CancellationToken ct) =>
        factory.SaveAsync(
            db => db.CommunityMemberships.Add(
                CommunityMembership.Add(Guid.CreateVersion7(), communityId, userId, role, factory.Time.GetUtcNow())),
            ct);

    public static Task<CommunityMembership?> MembershipAsync(this ApiFactory factory, Guid communityId, Guid userId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.CommunityMemberships.AsNoTracking()
            .SingleOrDefaultAsync(m => m.CommunityId == communityId && m.UserId == userId, ct));

    public static Task<Community> FindCommunityAsync(this ApiFactory factory, Guid id, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.Communities.AsNoTracking().SingleAsync(c => c.Id == id, ct));

    public static async Task<IReadOnlyList<string>> RolesOfAsync(this ApiFactory factory, Guid userId, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        return [.. (await users.GetRolesAsync((await users.FindByIdAsync(userId.ToString()))!)).Order(StringComparer.Ordinal)];
    }

    // Leaves exactly these accounts with the global Admin role (in this test class's database), so a last-admin test
    // knows how many there are.
    public static async Task KeepOnlyAdminsAsync(this ApiFactory factory, CancellationToken ct, params Guid[] keep)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        foreach (var admin in await users.GetUsersInRoleAsync(Roles.Admin))
        {
            if (!keep.Contains(admin.Id))
            {
                (await users.RemoveFromRoleAsync(admin, Roles.Admin)).Succeeded.Should().BeTrue();
            }
        }

        await scope.ServiceProvider.GetRequiredService<AppDbContext>().SaveChangesAsync(ct);
    }

    public static Task<List<AuditLogEntry>> CommunityAuditAsync(this ApiFactory factory, Guid communityId, CancellationToken ct) =>
        factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CommunityObjectType && e.ObjectId == communityId.ToString())
            .OrderBy(e => e.Id)
            .ToListAsync(ct));

    public static async Task<HttpResponseMessage> SendJsonAsync(this HttpClient client, HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request, ct);
    }

    // X12: a profile save names the version it was loaded with; this reads it first (the same address; a caller who may not read it sends "0"),
    // then saves.
    public static async Task<HttpResponseMessage> PutProfileAsync(this HttpClient client, string url, object body, CancellationToken ct)
    {
        var read = await client.GetAsync(url, ct);
        var version = read.IsSuccessStatusCode ? (await read.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(ct))!["version"]!.GetValue<string>() : "0";
        var node = System.Text.Json.JsonSerializer.SerializeToNode(body)!.AsObject();
        node["version"] = version;
        return await client.PutAsJsonAsync(url, node, ct);
    }

    public static async Task ShouldBeAsync(this Task<HttpResponseMessage> response, HttpStatusCode status)
    {
        var actual = await response;
        actual.StatusCode.Should().Be(status, await actual.Content.ReadAsStringAsync());
    }
}
