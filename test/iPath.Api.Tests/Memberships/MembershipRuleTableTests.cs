using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using iPath.Api.Tests.Admin;
using iPath.Application.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Memberships;

// The rule table (MembershipRuleTable) over route x actor x target, through HTTP, on both databases. Each case gets its own
// community and groups; a refused request must leave the target's row exactly as it was, an allowed one must leave it as the
// action says.
public abstract partial class MembershipRuleTableTests(ApiFactory factory)
{
    private static readonly ConcurrentDictionary<ApiFactory, Task<Dictionary<RuleActor, (HttpClient Client, Guid Id)>>> ActorsByHost = new();

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(MembershipRuleTable.GroupCases), MemberType = typeof(MembershipRuleTable))]
    public async Task GroupRoute_ByActorAndTarget_AnswersAsTheRuleTableSays(GroupMembershipMode mode, GroupAction action, GroupRoute route, RuleActor actor, GroupTargetKind target)
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules");
        var group = await _factory.CreateGroupAsync(community.Id, mode, Ct);
        var elsewhere = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var actorId = actor == RuleActor.Anonymous ? Guid.Empty : actors[actor].Id;
        await RelateToGroupAsync(actor, actorId, community.Id, group.Id, elsewhere.Id);
        var targetId = await GroupTargetAsync(target, actorId, community.Id);
        var before = MembershipRuleTable.GroupBefore(action, target);
        if (before is not null && target != GroupTargetKind.Self)
        {
            await SetGroupRowAsync(group.Id, targetId, before.Value);
        }

        var response = await SendGroupAsync(action, route, actor, group.Id, targetId, before);

        var expected = MembershipRuleTable.ExpectedForGroup(mode, action, route, actor, target);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var row = await _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleOrDefaultAsync(m => m.GroupId == group.Id && m.UserId == targetId, Ct));
        if (response.IsSuccessStatusCode)
        {
            var after = MembershipRuleTable.GroupAfter(action, target);
            (row?.Role).Should().Be(after, "the action's row");
            if (action == GroupAction.Consultant)
            {
                row!.Consultant.Should().BeTrue();
            }

            if (action == GroupAction.ChangeBanReason)
            {
                row!.BanReason.Should().Be("Changed");
            }
        }
        else
        {
            (row?.Role).Should().Be(target == GroupTargetKind.Self ? GroupRole.Moderator : before, "a refused request changes nothing");
            (row?.Consultant ?? false).Should().BeFalse();
            if (before == GroupRole.Banned)
            {
                row!.BanReason.Should().Be("Before");
            }
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(MembershipRuleTable.CommunityCases), MemberType = typeof(MembershipRuleTable))]
    public async Task CommunityRoute_ByActorAndTarget_AnswersAsTheRuleTableSays(CommunityAction action, CommunityRoute route, RuleActor actor, CommunityTargetKind target)
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules", acceptsRegistrations: true);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var actorId = actor == RuleActor.Anonymous ? Guid.Empty : actors[actor].Id;
        switch (actor)
        {
            case RuleActor.Moderator:
                await _factory.AddMembershipAsync(community.Id, actorId, CommunityRole.Member, Ct);
                await _factory.AssignModeratorAsync(group.Id, actorId, Ct);
                break;
            case RuleActor.HomeAdmin or RuleActor.Locked:
                await _factory.AddMembershipAsync(community.Id, actorId, CommunityRole.Admin, Ct);
                break;
        }

        var targetId = target switch
        {
            CommunityTargetKind.Self => actorId,
            CommunityTargetKind.Missing => Guid.CreateVersion7(),
            _ => (await _factory.CreateAccountAsync("rt-ctarget", Ct, password: null)).Id,
        };
        if (target == CommunityTargetKind.CannotAct)
        {
            await _factory.MakeUnableToActAsync(targetId, UnableToAct.Locked);
        }
        var before = MembershipRuleTable.CommunityBefore(action, target);
        if (before is not null && target != CommunityTargetKind.Self)
        {
            await SetCommunityRowAsync(community.Id, targetId, before.Value);
        }

        var response = await SendCommunityAsync(action, route, actor, community.Id, targetId, before);

        var expected = MembershipRuleTable.ExpectedForCommunity(action, route, actor, target);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var row = await _factory.MembershipAsync(community.Id, targetId, Ct);
        if (response.IsSuccessStatusCode)
        {
            (row?.Role).Should().Be(MembershipRuleTable.CommunityAfter(action));
            if (action == CommunityAction.ChangeBanReason)
            {
                row!.BanReason.Should().Be("Changed");
            }
        }
        else
        {
            (row?.Role).Should().Be(before, "a refused request changes nothing");
            if (before == CommunityRole.Banned)
            {
                row!.BanReason.Should().Be("Before");
            }
        }
    }

    // Every route that writes a membership row is in the table (a new one cannot ship without its rows).
    [Fact(Timeout = TestTimeouts.Flow)]
    public void RuleTable_CoversEveryMembershipWriteRoute()
    {
        var writers = AuthorizationMatrix.MappedAs.Values
            .Where(r => !r.StartsWith("GET ", StringComparison.Ordinal) && MembershipWrite().IsMatch(r) && !ReadOnlyPost().IsMatch(r))
            .ToHashSet();

        MembershipRuleTable.RouteEndpoints.Values.ToHashSet().Should().BeEquivalentTo(writers);
    }

    // B1: banning or removing an account that cannot act is allowed, but never marks it as changed by an admin: an imported account that
    // still awaits its takeover must not be pinned against the re-import by a community admin.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Banned")]
    [InlineData("None")]
    public async Task CommunityWrite_AccountAwaitingTakeover_IsNotMarkedChangedByAdmin(string role)
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules takeover");
        await _factory.AddMembershipAsync(community.Id, actors[RuleActor.HomeAdmin].Id, CommunityRole.Admin, Ct);
        var imported = await _factory.CreateAccountAsync("rt-imported", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, imported.Id, CommunityRole.Member, Ct);
        await _factory.MakeUnableToActAsync(imported.Id, UnableToAct.AwaitingTakeover);

        var response = await actors[RuleActor.HomeAdmin].Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/communities/{community.Id}/member-rows",
            new { items = new[] { new { userId = imported.Id, role, banReason = role == "Banned" ? "Rules" : null, expectedRole = "Member" } } },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.FindUserAsync(imported.Id, Ct)).KeepOnReimport.Should().BeFalse();
    }

    // X3/X15 (H1 rule K3): every membership write route marks an imported account it changes when that account can act (taken over),
    // and never one that still awaits its takeover. One row per route of the rule table; a granting row is refused for the latter.
    public static readonly IReadOnlyDictionary<string, (bool Group, int Action, int? Before)> KeepCases = new Dictionary<string, (bool, int, int?)>
    {
        [$"group.{GroupRoute.GridSave}"] = (true, (int)GroupAction.Ban, (int)GroupRole.Member),
        [$"group.{GroupRoute.UserSave}"] = (true, (int)GroupAction.Remove, (int)GroupRole.Member),
        [$"community.{CommunityRoute.GridSave}"] = (false, (int)CommunityAction.Ban, (int)CommunityRole.Member),
        [$"community.{CommunityRoute.UserSave}"] = (false, (int)CommunityAction.Remove, (int)CommunityRole.Member),
        [$"community.{CommunityRoute.AddById}"] = (false, (int)CommunityAction.AddMember, null),
        [$"community.{CommunityRoute.Grant}"] = (false, (int)CommunityAction.AddMember, null),
        [$"community.{CommunityRoute.SetRole}"] = (false, (int)CommunityAction.AddAdmin, (int)CommunityRole.Member),
        [$"community.{CommunityRoute.Delete}"] = (false, (int)CommunityAction.Remove, (int)CommunityRole.Member),
    };

    public static TheoryData<string, bool> KeepCaseRows() =>
        new(KeepCases.Keys.SelectMany(route => new[] { (route, true), (route, false) }));

    // X15 (H1): every admin write to an account (the admin user routes, the profile PUT) is a row of AdminKeepOnReimportTests or of
    // the membership rule table, so a new one cannot ship without its keep-on-reimport row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void KeepOnReimportTables_CoverEveryAdminWriteToAnAccount()
    {
        var writes = AuthorizationMatrix.MappedAs.Values.Where(r => AdminAccountWrite().IsMatch(r) && !AdminUserRead().IsMatch(r)).ToList();
        var covered = LegacyImport.AdminKeepOnReimportTests.CommandRoutes.Values.Concat(MembershipRuleTable.RouteEndpoints.Values).ToHashSet();

        writes.Should().NotBeEmpty().And.OnlyContain(r => covered.Contains(r));
        LegacyImport.AdminKeepOnReimportTests.Commands().Select(row => row.Data)
            .Should().Contain(LegacyImport.AdminKeepOnReimportTests.CommandRoutes.Keys, "every listed route has a running keep-on-reimport row");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void KeepOnReimportTable_CoversEveryMembershipWriteRoute() =>
        KeepCases.Keys.Should().BeEquivalentTo(MembershipRuleTable.RouteEndpoints.Keys);

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(KeepCaseRows))]
    public async Task MembershipWrite_ImportedAccount_MarkedChangedByAdminOnlyWhenItCanAct(string route, bool canAct)
    {
        var (isGroup, action, before) = KeepCases[route];
        var community = await _factory.CreateCommunityAsync(Ct, "Rules keep", acceptsRegistrations: true);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("rt-keep", Ct, password: null);
        if (isGroup || before is not null)
        {
            await _factory.AddMembershipAsync(community.Id, target.Id, CommunityRole.Member, Ct);
        }

        if (isGroup && before is { } groupRole)
        {
            await SetGroupRowAsync(group.Id, target.Id, (GroupRole)groupRole);
        }

        await _factory.SaveAsync(
            db =>
            {
                var user = db.Users.Single(u => u.Id == target.Id);
                db.Entry(user).Property(u => u.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
                db.Entry(user).Property(u => u.TakenOverOn).CurrentValue = canAct ? _factory.Time.GetUtcNow() : null;
            },
            Ct);

        var response = isGroup
            ? await SendGroupAsync((GroupAction)action, Enum.Parse<GroupRoute>(route.Split('.')[1]), RuleActor.SystemAdmin, group.Id, target.Id, (GroupRole?)before)
            : await SendCommunityAsync((CommunityAction)action, Enum.Parse<CommunityRoute>(route.Split('.')[1]), RuleActor.SystemAdmin, community.Id, target.Id, (CommunityRole?)before);

        var grants = isGroup ? (GroupAction)action is GroupAction.AddMember or GroupAction.AddModerator : (CommunityAction)action is CommunityAction.AddMember or CommunityAction.AddAdmin;
        response.IsSuccessStatusCode.Should().Be(canAct || !grants, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.FindUserAsync(target.Id, Ct)).KeepOnReimport.Should().Be(canAct);
    }

    // R1b: the single-member routes (add by id, assign) are gone from the KeepCases table; the granting rows they pinned (K3: an
    // account that awaits its takeover is refused and not marked, one that can act is marked) now run through both Saves.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(GroupRoute.GridSave, GroupAction.AddMember, true)]
    [InlineData(GroupRoute.GridSave, GroupAction.AddMember, false)]
    [InlineData(GroupRoute.GridSave, GroupAction.AddModerator, true)]
    [InlineData(GroupRoute.GridSave, GroupAction.AddModerator, false)]
    [InlineData(GroupRoute.UserSave, GroupAction.AddMember, true)]
    [InlineData(GroupRoute.UserSave, GroupAction.AddMember, false)]
    [InlineData(GroupRoute.UserSave, GroupAction.AddModerator, true)]
    [InlineData(GroupRoute.UserSave, GroupAction.AddModerator, false)]
    public async Task GroupSave_GrantingRow_ImportedAccount_MarkedChangedByAdminOnlyWhenItCanAct(GroupRoute route, GroupAction action, bool canAct)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Rules keep grant", acceptsRegistrations: true);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("rt-grant", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, target.Id, CommunityRole.Member, Ct);
        await _factory.SaveAsync(
            db =>
            {
                var user = db.Users.Single(u => u.Id == target.Id);
                db.Entry(user).Property(u => u.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
                db.Entry(user).Property(u => u.TakenOverOn).CurrentValue = canAct ? _factory.Time.GetUtcNow() : null;
            },
            Ct);

        var response = await SendGroupAsync(action, route, RuleActor.SystemAdmin, group.Id, target.Id, null);

        response.IsSuccessStatusCode.Should().Be(canAct, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.FindUserAsync(target.Id, Ct)).KeepOnReimport.Should().Be(canAct);
    }

    // R1b: the Unassign row of KeepCases (Moderator to Member) through both Saves; taking rights away is never refused.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(GroupRoute.GridSave, true)]
    [InlineData(GroupRoute.GridSave, false)]
    [InlineData(GroupRoute.UserSave, true)]
    [InlineData(GroupRoute.UserSave, false)]
    public async Task GroupSave_DemoteRow_ImportedAccount_MarkedChangedByAdminOnlyWhenItCanAct(GroupRoute route, bool canAct)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Rules keep demote", acceptsRegistrations: true);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var target = await _factory.CreateAccountAsync("rt-demote", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, target.Id, CommunityRole.Member, Ct);
        await SetGroupRowAsync(group.Id, target.Id, GroupRole.Moderator);
        await _factory.SaveAsync(
            db =>
            {
                var user = db.Users.Single(u => u.Id == target.Id);
                db.Entry(user).Property(u => u.ImportedOn).CurrentValue = _factory.Time.GetUtcNow();
                db.Entry(user).Property(u => u.TakenOverOn).CurrentValue = canAct ? _factory.Time.GetUtcNow() : null;
            },
            Ct);

        var response = await SendGroupAsync(GroupAction.Demote, route, RuleActor.SystemAdmin, group.Id, target.Id, GroupRole.Moderator);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.FindUserAsync(target.Id, Ct)).KeepOnReimport.Should().Be(canAct);
    }

    // R1b: T1 through the Saves. A moderator gets one answer for an outsider's id and for a missing id (403), the system admin a 404
    // for the missing one; nothing is written. By email nobody is found (MemberSearchTests: GroupCandidates_ByUserNameFullNameOrEmail...).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSave_ModeratorForAnOutsiderOrAMissingId_SameForbidden_SystemAdminGets404ForTheMissingOne()
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules oracle save");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await RelateToGroupAsync(RuleActor.Moderator, actors[RuleActor.Moderator].Id, community.Id, group.Id, group.Id);
        var outsider = await _factory.CreateAccountAsync("rt-oracle-out2", Ct, password: null);
        var moderator = actors[RuleActor.Moderator].Client;

        var byOutsiderId = await _factory.SaveGroupRowAsync(moderator, group.Id, outsider.Id, "Member", Ct);
        var byMissingId = await _factory.SaveGroupRowAsync(moderator, group.Id, Guid.CreateVersion7(), "Member", Ct);
        var byAdmin = await _factory.SaveGroupRowAsync(actors[RuleActor.SystemAdmin].Client, group.Id, Guid.CreateVersion7(), "Member", Ct);

        byOutsiderId.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        byMissingId.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await byOutsiderId.ProblemCodeAsync(Ct)).Should().Be(await byMissingId.ProblemCodeAsync(Ct)).And.Be("Authorization.Forbidden");
        byAdmin.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == group.Id && m.UserId == outsider.Id, Ct))).Should().Be(0);
    }

    // The handler side of the pin (the test above finds writers by path): every write of a membership row in the Application layer
    // sits in the handlers the table drives. A new writer (another file, or another call in these) fails here until the table has it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public void RuleTable_EveryMembershipRowWriteInTheApplicationIsAKnownHandler()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "iPath.slnx")))
        {
            root = root.Parent;
        }

        var application = Path.Combine(root!.FullName, "src", "iPath.Application");
        var writes = Directory.EnumerateFiles(application, "*.cs", SearchOption.AllDirectories)
            .Select(f => (File: Path.GetRelativePath(application, f).Replace('\\', '/'), Count: RowWrite().Matches(File.ReadAllText(f)).Count))
            .Where(f => f.Count > 0)
            .ToDictionary(f => f.File, f => f.Count);

        writes.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["Communities/Applications.cs"] = 1,
            ["Communities/Members.cs"] = 4,
            ["Memberships/CommunityMemberships.cs"] = 3,
            ["Memberships/GroupMemberships.cs"] = 3,
        });
    }

    // The community add by email is for the community's admins and the system admin, who may search every account (A5 Q1, audited);
    // everyone else gets the same 403 for a known and an unknown address, before any lookup, and nothing is audited.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(RuleActor.Moderator)]
    [InlineData(RuleActor.OtherAdmin)]
    [InlineData(RuleActor.PlainUser)]
    public async Task CommunityAddByEmail_CallerWhoMayNotSearchEveryAccount_SameAnswerForKnownAndUnknown(RuleActor actor)
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules oracle");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await RelateToGroupAsync(actor, actors[actor].Id, community.Id, group.Id, group.Id);
        var known = await _factory.CreateAccountAsync("rt-known", Ct, password: null);
        var client = actors[actor].Client;
        var auditBefore = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));

        var forKnown = await client.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = known.Email }, Ct);
        var forUnknown = await client.PostAsJsonAsync($"/api/communities/{community.Id}/members", new { email = $"nobody-{Guid.NewGuid():N}@example.org" }, Ct);

        forKnown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        forUnknown.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await forKnown.ProblemCodeAsync(Ct)).Should().Be(await forUnknown.ProblemCodeAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(auditBefore);
    }

    // X8 (H1 rule A): the user views are the system admin's alone. A community admin and a moderator get the same 403 for a person of
    // their community, an outsider and a missing id (no account oracle); the system admin gets 404 for the missing one.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(RuleActor.HomeAdmin)]
    [InlineData(RuleActor.Moderator)]
    public async Task UserViews_NotASystemAdmin_SameForbiddenForEveryUserId_SystemAdminGets404ForMissing(RuleActor actor)
    {
        var actors = await ActorsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Rules oracle");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        await RelateToGroupAsync(actor, actors[actor].Id, community.Id, group.Id, group.Id);
        var member = await _factory.CreateAccountAsync("rt-view-in", Ct, password: null);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(group.Id, member.Id, Ct);
        var outsider = await _factory.CreateAccountAsync("rt-view", Ct, password: null);
        var missing = Guid.CreateVersion7();
        var routes = new (HttpMethod Method, string Path, object Body)[]
        {
            (HttpMethod.Post, "group-memberships/search", new { }),
            (HttpMethod.Put, "group-memberships", new { items = new[] { new { groupId = group.Id, role = "None", expectedRole = "Member" } } }),
            (HttpMethod.Post, "group-choices", new { text = "Group" }),
            (HttpMethod.Post, "community-memberships/search", new { }),
            (HttpMethod.Put, "community-memberships", new { items = new[] { new { communityId = community.Id, role = "None", expectedRole = "Member" } } }),
            (HttpMethod.Post, "community-choices", new { text = "Rules" }),
        };

        foreach (var (method, path, body) in routes)
        {
            foreach (var userId in new[] { member.Id, outsider.Id, missing })
            {
                var response = await actors[actor].Client.SendJsonAsync(method, $"/api/admin/users/{userId}/{path}", body, Ct);
                response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {path}");
                (await response.ProblemCodeAsync(Ct)).Should().Be("Authorization.Forbidden");
            }

            var byAdmin = await actors[RuleActor.SystemAdmin].Client.SendJsonAsync(method, $"/api/admin/users/{missing}/{path}", method == HttpMethod.Put ? new { items = Array.Empty<object>() } : body, Ct);
            byAdmin.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{method} {path}");
        }

        (await _factory.MembershipAsync(community.Id, member.Id, Ct)).Should().NotBeNull("a refused Save changes nothing");
        (await _factory.WithDbContextAsync(db => db.GroupMembers.AnyAsync(m => m.GroupId == group.Id && m.UserId == member.Id, Ct))).Should().BeTrue();
    }

    private async Task RelateToGroupAsync(RuleActor actor, Guid actorId, Guid communityId, Guid groupId, Guid elsewhereId)
    {
        switch (actor)
        {
            case RuleActor.GroupMember:
                await _factory.AddMembershipAsync(communityId, actorId, CommunityRole.Member, Ct);
                await _factory.AddGroupMemberAsync(groupId, actorId, Ct);
                break;
            case RuleActor.Moderator or RuleActor.Locked:
                await _factory.AddMembershipAsync(communityId, actorId, CommunityRole.Member, Ct);
                await _factory.AssignModeratorAsync(groupId, actorId, Ct);
                break;
            case RuleActor.ModeratorElsewhere:
                await _factory.AddMembershipAsync(communityId, actorId, CommunityRole.Member, Ct);
                await _factory.AssignModeratorAsync(elsewhereId, actorId, Ct);
                break;
            case RuleActor.HomeAdmin:
                await _factory.AddMembershipAsync(communityId, actorId, CommunityRole.Admin, Ct);
                break;
            case RuleActor.CommunityBannedModerator:
                await SetCommunityRowAsync(communityId, actorId, CommunityRole.Banned);
                await _factory.AssignModeratorAsync(groupId, actorId, Ct);
                break;
        }
    }

    private async Task<Guid> GroupTargetAsync(GroupTargetKind target, Guid actorId, Guid communityId)
    {
        if (target == GroupTargetKind.Self)
        {
            return actorId;
        }

        if (target == GroupTargetKind.Missing)
        {
            return Guid.CreateVersion7();
        }

        var account = await _factory.CreateAccountAsync("rt-target", Ct, password: null);
        await _factory.SaveAsync(
            db =>
            {
                var profile = db.UserProfiles.Single(p => p.Id == account.Id);
                profile.Update(profile.ToValues() with { IsConsultant = true });
            },
            Ct);
        switch (target)
        {
            case GroupTargetKind.CommunityMember or GroupTargetKind.ModeratorRow:
                await _factory.AddMembershipAsync(communityId, account.Id, CommunityRole.Member, Ct);
                break;
            case GroupTargetKind.CannotAct:
                await _factory.AddMembershipAsync(communityId, account.Id, CommunityRole.Member, Ct);
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);
                break;
            case GroupTargetKind.CommunityBanned:
                await SetCommunityRowAsync(communityId, account.Id, CommunityRole.Banned);
                break;
        }

        return account.Id;
    }

    private Task SetGroupRowAsync(Guid groupId, Guid userId, GroupRole role) => _factory.SaveAsync(
        db => db.GroupMembers.Add(GroupMember.Create(Guid.CreateVersion7(), groupId, userId, role, false, role == GroupRole.Banned ? "Before" : null, _factory.Time.GetUtcNow()).Value),
        Ct);

    private Task SetCommunityRowAsync(Guid communityId, Guid userId, CommunityRole role) => _factory.SaveAsync(
        db => db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), communityId, userId, role, role == CommunityRole.Banned ? "Before" : null, _factory.Time.GetUtcNow()).Value),
        Ct);

    private async Task<HttpResponseMessage> SendGroupAsync(GroupAction action, GroupRoute route, RuleActor actor, Guid groupId, Guid userId, GroupRole? before)
    {
        var role = action switch
        {
            GroupAction.AddMember or GroupAction.Demote or GroupAction.Unban => "Member",
            GroupAction.AddModerator => "Moderator",
            GroupAction.Ban or GroupAction.ChangeBanReason => "Banned",
            GroupAction.LiftBan or GroupAction.Remove => "None",
            _ => before!.Value.ToString(),
        };
        var consultant = action == GroupAction.Consultant;
        var reason = action == GroupAction.ChangeBanReason ? "Changed" : action == GroupAction.Ban ? "Rules" : null;
        var expectedRole = before?.ToString();
        using var anonymous = _factory.CreateBrowser();
        var client = actor == RuleActor.Anonymous ? anonymous : (await ActorsAsync())[actor].Client;
        return route switch
        {
            GroupRoute.GridSave => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/groups/{groupId}/member-rows",
                new { items = new[] { new { userId, role, consultant, banReason = reason, expectedRole, expectedConsultant = false } } },
                Ct),
            _ => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/admin/users/{userId}/group-memberships",
                new { items = new[] { new { groupId, role, consultant, banReason = reason, expectedRole, expectedConsultant = false } } },
                Ct),
        };
    }

    private async Task<HttpResponseMessage> SendCommunityAsync(CommunityAction action, CommunityRoute route, RuleActor actor, Guid communityId, Guid userId, CommunityRole? before)
    {
        var role = action switch
        {
            CommunityAction.AddMember or CommunityAction.Unban => "Member",
            CommunityAction.AddAdmin => "Admin",
            CommunityAction.Ban or CommunityAction.ChangeBanReason => "Banned",
            _ => "None",
        };
        var reason = action == CommunityAction.ChangeBanReason ? "Changed" : action == CommunityAction.Ban ? "Rules" : null;
        var expectedRole = before?.ToString();
        var application = Guid.Empty;
        if (route == CommunityRoute.Grant)
        {
            var submitted = CommunityApplication.Submit(Guid.CreateVersion7(), communityId, userId, "Rule table", null, null, _factory.Time.GetUtcNow());
            await _factory.SaveAsync(db => db.CommunityApplications.Add(submitted), Ct);
            application = submitted.Id;
        }

        using var anonymous = _factory.CreateBrowser();
        var client = actor == RuleActor.Anonymous ? anonymous : (await ActorsAsync())[actor].Client;
        return route switch
        {
            CommunityRoute.GridSave => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/communities/{communityId}/member-rows",
                new { items = new[] { new { userId, role, banReason = reason, expectedRole } } },
                Ct),
            CommunityRoute.UserSave => await client.SendJsonAsync(
                HttpMethod.Put,
                $"/api/admin/users/{userId}/community-memberships",
                new { items = new[] { new { communityId, role, banReason = reason, expectedRole } } },
                Ct),
            CommunityRoute.AddById => await client.SendJsonAsync(HttpMethod.Post, $"/api/communities/{communityId}/members", new { userId }, Ct),
            CommunityRoute.Grant => await client.SendJsonAsync(HttpMethod.Post, $"/api/communities/{communityId}/applications/{application}/grant", null, Ct),
            CommunityRoute.SetRole => await client.SendJsonAsync(HttpMethod.Put, $"/api/communities/{communityId}/members/{userId}/role", new { role }, Ct),
            _ => await client.SendJsonAsync(HttpMethod.Delete, $"/api/communities/{communityId}/members/{userId}", null, Ct),
        };
    }

    private Task<Dictionary<RuleActor, (HttpClient Client, Guid Id)>> ActorsAsync() => ActorsByHost.GetOrAdd(_factory, CreateActorsAsync);

    private static async Task<Dictionary<RuleActor, (HttpClient Client, Guid Id)>> CreateActorsAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var actors = new Dictionary<RuleActor, (HttpClient, Guid)>();
        foreach (var actor in Enum.GetValues<RuleActor>().Where(a => a != RuleActor.Anonymous))
        {
            var (client, account) = await factory.SignedInClientAsync($"rt-{actor}".ToLowerInvariant(), ct, actor == RuleActor.SystemAdmin ? [Roles.Admin] : []);
            actors[actor] = (client, account.Id);
        }

        var other = await factory.CreateCommunityAsync(ct, "Rules other");
        await factory.AddMembershipAsync(other.Id, actors[RuleActor.OtherAdmin].Item2, CommunityRole.Admin, ct);
        await factory.MakeUnableToActAsync(actors[RuleActor.Locked].Item2, UnableToAct.Locked);
        return actors;
    }

    [GeneratedRegex(@"/(members|member-rows|group-memberships|community-memberships|moderators)(/|$)|/grant$")]
    private static partial Regex MembershipWrite();

    [GeneratedRegex(@"(GroupMembers|CommunityMemberships)\.(Add|Remove|AddRange|RemoveRange)\(|\.(Change|ChangeRole)\(")]
    private static partial Regex RowWrite();

    [GeneratedRegex(@"/search$")]
    private static partial Regex ReadOnlyPost();

    // Any write under /api/admin/users/ (whatever its route parameters, or none), and the profile PUT; the read-only POSTs are AdminUserRead.
    [GeneratedRegex(@"^(POST|PUT|DELETE) /api/(admin/users/.+|users/\{[^}]+\}/profile)$")]
    private static partial Regex AdminAccountWrite();

    [GeneratedRegex(@"^POST /api/admin/users/(.+/)?(search|counts|[a-z-]*choices)$")]
    private static partial Regex AdminUserRead();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteMembershipRuleTableTests(SqliteApiFactory factory) : MembershipRuleTableTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresMembershipRuleTableTests(PostgresApiFactory factory) : MembershipRuleTableTests(factory), IClassFixture<PostgresApiFactory>;
