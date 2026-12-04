using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Memberships;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Memberships;

// R1b S2: the scope of the caller is checked in three places on the group Save: the handler's permission check (pinned over HTTP), the
// saver's InScope and GroupScope.Authorize's InScope. The last two are defence in depth: over HTTP the scope is built from the one group
// saved, so neither can fire there. Each is pinned here alone, at the Application level, with a scope that does not cover the group.
public abstract class GroupScopeLayersTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Actor Nobody = new(Guid.CreateVersion7(), IsSystemAdmin: false, IsDeveloper: false, AdminOf: null);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Authorize_ScopeWithoutTheGroup_Forbidden_AloneOfTheSaversCheck()
    {
        var group = await GroupAsync();
        var outside = new GroupScope(Nobody, [], []);
        var inside = new GroupScope(Nobody, [], [group.Id]);
        var member = new GroupTarget(CommunityMember: true, CommunityBanned: false);

        outside.CanSet(group, GroupRole.Member, null, member).Should().Be(AccessRules.Forbidden);
        inside.CanSet(group, GroupRole.Member, null, member).Should().BeNull("the same row is allowed once the scope covers the group");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Saver_ScopeWithoutTheGroup_Forbidden_EvenForAnUnchangedRow_AloneOfTheRulesCheck()
    {
        var group = await GroupAsync();
        var person = await _factory.CreateAccountAsync("scope-layer", Ct);
        await _factory.AddMembershipAsync(group.CommunityId, person.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(group.Id, person.Id, Ct);
        var unchanged = new GroupMemberChange(group.Id, person.Id, "Member", false, null, "Member", false);

        // An unchanged row never reaches GroupScope.Authorize, so only the saver's own check refuses it.
        (await ApplyAsync(new GroupScope(Nobody, [], []), unchanged)).Should().Be(AccessRules.Forbidden);
        (await ApplyAsync(new GroupScope(Nobody, [], [group.Id]), unchanged)).Should().BeNull();
    }

    private async Task<Error?> ApplyAsync(GroupScope scope, GroupMemberChange item)
    {
        await using var services = _factory.Services.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<iPath.Application.Abstractions.IAppDbContext>();
        var users = services.ServiceProvider.GetRequiredService<UserManager<User>>();
        return await GroupMembershipSaver.ApplyAsync([item], scope, users, db, _factory.Time.GetUtcNow(), Ct);
    }

    private async Task<Group> GroupAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Scope layers");
        return await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupScopeLayersTests(SqliteApiFactory factory) : GroupScopeLayersTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupScopeLayersTests(PostgresApiFactory factory) : GroupScopeLayersTests(factory), IClassFixture<PostgresApiFactory>;
