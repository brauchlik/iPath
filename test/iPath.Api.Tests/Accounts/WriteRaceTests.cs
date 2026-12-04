using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// X10 (H1 rule G): two requests that write the same rows take the same turn, so the later one meets the earlier one's result
// instead of the database; a unique key that still rejects a write is the standard 409, never a 500. The second request is started
// right before the first one's save (TestFaults.BeforeSaveAdding) and gets a few seconds to finish before the first saves.
public abstract class WriteRaceTests(ApiFactory factory)
{
    private static readonly TimeSpan SecondRequestHeadStart = TimeSpan.FromSeconds(3);

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnProfile_TwoFirstSavesAtOnce_TheLaterIsStale_OneProfile()
    {
        var (client, account) = await _factory.SignedInClientAsync("race-profile", Ct);
        await _factory.SaveAsync(db => db.UserProfiles.Remove(db.UserProfiles.Single(p => p.Id == account.Id)), Ct);
        Task<HttpResponseMessage>? second = null;
        _factory.Faults.BeforeSaveAdding<UserProfile>(p => p.Id == account.Id, async () =>
        {
            second = client.PutAsJsonAsync("/api/account/profile", new { version = "0", firstName = "Second", familyName = "Race" }, Ct);
            await Task.WhenAny(second, Task.Delay(SecondRequestHeadStart, Ct));
        });

        var first = await client.PutAsJsonAsync("/api/account/profile", new { version = "0", firstName = "First", familyName = "Race" }, Ct);
        var later = await second!;

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        await AccountTests.AssertProblemAsync(later, HttpStatusCode.Conflict, "Conflict.Concurrency");
        var profiles = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().Where(p => p.Id == account.Id).ToListAsync(Ct));
        profiles.Should().ContainSingle().Which.FirstName.Should().Be("First", "the later request still carried the version of a profile that did not exist; nothing is lost");
    }

    // The user's view and the group's view name the same new row: they share the group's turn, so the later Save sees the row the
    // earlier one wrote (409 Membership.Stale), never a duplicate insert.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task MembershipRow_UserViewAndGroupViewAddItAtOnce_TheLaterIsStale()
    {
        var (admin, _) = await _factory.SignedInClientAsync("race-admin", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Race");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("race-target", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, target.Id, CommunityRole.Member, Ct);
        Task<HttpResponseMessage>? second = null;
        _factory.Faults.BeforeSaveAdding<GroupMember>(m => m.GroupId == group.Id && m.UserId == target.Id, async () =>
        {
            second = admin.SendJsonAsync(HttpMethod.Put, $"/api/groups/{group.Id}/member-rows", new { items = new[] { new { userId = target.Id, role = "Member" } } }, Ct);
            await Task.WhenAny(second, Task.Delay(SecondRequestHeadStart, Ct));
        });

        var first = await admin.SendJsonAsync(HttpMethod.Put, $"/api/admin/users/{target.Id}/group-memberships", new { items = new[] { new { groupId = group.Id, role = "Member" } } }, Ct);
        var later = await second!;

        first.StatusCode.Should().Be(HttpStatusCode.NoContent, await first.Content.ReadAsStringAsync(Ct));
        (later.StatusCode, await later.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.Conflict, "Membership.Stale"));
        (await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == group.Id && m.UserId == target.Id, Ct))).Should().Be(1);
    }

    // Fix round S2: the same for a community row (the user's view and the community's view share the community's turn).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityRow_UserViewAndCommunityViewAddItAtOnce_TheLaterIsStale()
    {
        var (admin, _) = await _factory.SignedInClientAsync("race-cadmin", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Race community");
        var target = await _factory.CreateAccountAsync("race-ctarget", Ct, password: null);
        Task<HttpResponseMessage>? second = null;
        _factory.Faults.BeforeSaveAdding<CommunityMembership>(m => m.CommunityId == community.Id && m.UserId == target.Id, async () =>
        {
            second = admin.SendJsonAsync(HttpMethod.Put, $"/api/communities/{community.Id}/member-rows", new { items = new[] { new { userId = target.Id, role = "Member" } } }, Ct);
            await Task.WhenAny(second, Task.Delay(SecondRequestHeadStart, Ct));
        });

        var first = await admin.SendJsonAsync(HttpMethod.Put, $"/api/admin/users/{target.Id}/community-memberships", new { items = new[] { new { communityId = community.Id, role = "Member" } } }, Ct);
        var later = await second!;

        first.StatusCode.Should().Be(HttpStatusCode.NoContent, await first.Content.ReadAsStringAsync(Ct));
        (later.StatusCode, await later.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.Conflict, "Membership.Stale"));
        (await _factory.WithDbContextAsync(db => db.CommunityMemberships.CountAsync(m => m.CommunityId == community.Id && m.UserId == target.Id, Ct))).Should().Be(1);
    }

    // Fix round S2: the gate's turnstiles are not re-entrant, so a user view's Save that names one group (or community) twice must take
    // that key once; it then gets the handler's 400 at once instead of waiting for itself while holding the account's and the group's turn.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("group-memberships")]
    [InlineData("community-memberships")]
    public async Task UserView_SameScopeNamedTwice_400AtOnce_TheScopeStaysUsable(string view)
    {
        var (admin, _) = await _factory.SignedInClientAsync("race-twice", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "Race twice");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("race-twice-target", Ct, password: null);
        object item = view == "group-memberships" ? new { groupId = group.Id, role = "Member" } : new { communityId = community.Id, role = "Member" };

        var twice = await admin.SendJsonAsync(HttpMethod.Put, $"/api/admin/users/{target.Id}/{view}", new { items = new[] { item, item } }, Ct)
            .WaitAsync(TimeSpan.FromSeconds(15), Ct);
        var scopeSave = view == "group-memberships"
            ? admin.SendJsonAsync(HttpMethod.Put, $"/api/groups/{group.Id}/member-rows", new { items = Array.Empty<object>() }, Ct)
            : admin.SendJsonAsync(HttpMethod.Put, $"/api/communities/{community.Id}/member-rows", new { items = Array.Empty<object>() }, Ct);
        var afterwards = await scopeSave.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        (twice.StatusCode, await twice.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.BadRequest, "Membership.DuplicateItem"));
        afterwards.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Fix round N11 (rule G): the owner's first profile save and an admin's edit of the same profile share the account's turn.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Profile_OwnFirstSaveAndAdminEditAtOnce_TheLaterIsStale_OneProfile()
    {
        var (client, account) = await _factory.SignedInClientAsync("race-own", Ct);
        var (admin, _) = await _factory.SignedInClientAsync("race-own-admin", Ct, Roles.Admin);
        await _factory.SaveAsync(db => db.UserProfiles.Remove(db.UserProfiles.Single(p => p.Id == account.Id)), Ct);
        Task<HttpResponseMessage>? second = null;
        _factory.Faults.BeforeSaveAdding<UserProfile>(p => p.Id == account.Id, async () =>
        {
            second = admin.PutAsJsonAsync($"/api/users/{account.Id}/profile", new { version = "0", firstName = "Admin", familyName = "Race" }, Ct);
            await Task.WhenAny(second, Task.Delay(SecondRequestHeadStart, Ct));
        });

        var first = await client.PutAsJsonAsync("/api/account/profile", new { version = "0", firstName = "Own", familyName = "Race" }, Ct);
        var later = await second!;

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        await AccountTests.AssertProblemAsync(later, HttpStatusCode.Conflict, "Conflict.Concurrency");
        var profiles = await _factory.WithDbContextAsync(db => db.UserProfiles.AsNoTracking().Where(p => p.Id == account.Id).ToListAsync(Ct));
        profiles.Should().ContainSingle().Which.FirstName.Should().Be("Own", "the admin's edit still carried the version of a profile that did not exist; nothing is lost");
    }

    // What the host maps to 409 Conflict.UniqueViolation: a second row for a primary key (a first profile written twice) and for a
    // unique index (a membership row written twice), on both databases.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("primary-key")]
    [InlineData("unique-index")]
    public async Task UniqueViolation_PrimaryKeyOrUniqueIndex_RecognisedForTheStandard409(string key)
    {
        var account = await _factory.CreateAccountAsync("race-key", Ct, password: null);
        var community = await _factory.CreateCommunityAsync(Ct, "Race key");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (key == "primary-key")
        {
            db.UserProfiles.Add(UserProfile.Empty(account.Id));
        }
        else
        {
            db.GroupMembers.Add(GroupMember.Add(Guid.CreateVersion7(), group.Id, account.Id, _factory.Time.GetUtcNow()));
        }

        var thrown = await FluentActions.Awaiting(() => db.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateException>();

        DbExceptions.IsUniqueViolation(thrown.Which).Should().BeTrue(thrown.Which.InnerException?.Message);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteWriteRaceTests(SqliteApiFactory factory) : WriteRaceTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresWriteRaceTests(PostgresApiFactory factory) : WriteRaceTests(factory), IClassFixture<PostgresApiFactory>;
