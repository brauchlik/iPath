using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Groups;

// The effective-members resolver through HTTP (Inherit vs Own), and the group management commands.
public abstract class GroupTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritGroup_CommunityMember_SeesTheGroupAndItsPublishedCase()
    {
        var (community, inherit, _) = await GroupsAsync();
        var (client, account) = await _factory.SignedInClientAsync("inherit", Ct);
        await _factory.AddMembershipAsync(community, account.Id, CommunityRole.Member, Ct);
        var published = await _factory.CreateCaseAsync(inherit.Id, await OwnerAsync(), CaseState.Published, Ct);

        var groups = await MyGroupsAsync(client);

        groups.Should().ContainSingle(g => g.Id == inherit.Id).Which.Access.IsMember.Should().BeTrue();
        (await client.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // Membership is never read from the rows directly: a community member without a row is no member of an Own group.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OwnGroup_CommunityMemberWithoutARow_SeesNeitherTheGroupNorItsCases()
    {
        var (community, _, own) = await GroupsAsync();
        var (client, account) = await _factory.SignedInClientAsync("notown", Ct);
        await _factory.AddMembershipAsync(community, account.Id, CommunityRole.Member, Ct);
        var published = await _factory.CreateCaseAsync(own.Id, await OwnerAsync(), CaseState.Published, Ct);

        (await MyGroupsAsync(client)).Should().NotContain(g => g.Id == own.Id);
        (await client.GetAsync($"/api/groups/{own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // A member row on an Inherit group has no effect: the community decides.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritGroup_MemberRowWithoutCommunity_NoAccess()
    {
        var (_, inherit, _) = await GroupsAsync();
        var (client, account) = await _factory.SignedInClientAsync("stalerow", Ct);
        await _factory.AddGroupMemberAsync(inherit.Id, account.Id, Ct);
        var published = await _factory.CreateCaseAsync(inherit.Id, await OwnerAsync(), CaseState.Published, Ct);

        (await MyGroupsAsync(client)).Should().NotContain(g => g.Id == inherit.Id);
        (await client.GetAsync($"/api/cases/{published.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RemovedFromCommunity_LosesTheInheritGroupNotTheOwnGroup()
    {
        var (community, inherit, own) = await GroupsAsync();
        var (client, account) = await _factory.SignedInClientAsync("leaver", Ct);
        await _factory.AddMembershipAsync(community, account.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(own.Id, account.Id, Ct);
        var owner = await OwnerAsync();
        var inInherit = await _factory.CreateCaseAsync(inherit.Id, owner, CaseState.Published, Ct);
        var inOwn = await _factory.CreateCaseAsync(own.Id, owner, CaseState.Published, Ct);
        (await MyGroupsAsync(client)).Select(g => g.Id).Should().Contain([inherit.Id, own.Id]);
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

        (await admin.DeleteAsync($"/api/communities/{community}/members/{account.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var groups = (await MyGroupsAsync(client)).Select(g => g.Id).ToList();
        groups.Should().Contain(own.Id).And.NotContain(inherit.Id);
        (await client.GetAsync($"/api/cases/{inOwn.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"/api/cases/{inInherit.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateGroup_CommunityAdmin_201AuditedAndManageableButNotListedAsMine()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var (client, account) = await _factory.SignedInClientAsync("creator", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);

        var response = await client.PostAsJsonAsync($"/api/communities/{community.Id}/groups", new { name = "  Reference panel ", membershipMode = "own" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var group = (await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions, Ct))!;
        group.Should().BeEquivalentTo(new { Name = "Reference panel", MembershipMode = GroupMembershipMode.Own, CommunityId = community.Id });
        response.Headers.Location!.ToString().Should().Be($"/api/groups/{group.Id}");
        (await MyGroupsAsync(client)).Should().NotContain(g => g.Id == group.Id, "an Own group an admin only manages is no membership");
        (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{group.Id}", JsonOptions, Ct))!.Access.CanManage.Should().BeTrue();
        (await GroupAuditAsync(group.Id)).Should().ContainSingle(e => e.Action == "Created" && e.UserId == account.Id.ToString());
    }

    // The flags in the create answer come from the same rules as every later read of the group.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Own", CommunityRole.Admin, false)]
    [InlineData("Own", null, true)]
    [InlineData("Inherit", CommunityRole.Admin, false)]
    [InlineData("Inherit", CommunityRole.Member, true)]
    [InlineData("Inherit", null, true)]
    public async Task CreateGroup_AccessFlags_SameAsTheListAndTheDetails(string mode, CommunityRole? role, bool systemAdmin)
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var (client, account) = await _factory.SignedInClientAsync("creator", Ct, systemAdmin ? [Roles.Admin] : []);
        if (role is { } r)
        {
            await _factory.AddMembershipAsync(community.Id, account.Id, r, Ct);
        }

        var response = await client.PostAsJsonAsync($"/api/communities/{community.Id}/groups", new { name = "Flags", membershipMode = mode }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var created = (await response.Content.ReadFromJsonAsync<GroupDto>(JsonOptions, Ct))!;
        var details = (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{created.Id}", JsonOptions, Ct))!;
        created.Access.Should().Be(details.Access);
        created.Access.IsMember.Should().Be(mode == "Inherit" && role is not null);
        var listed = (await MyGroupsAsync(client)).SingleOrDefault(g => g.Id == created.Id);
        if (listed is not null)
        {
            listed.Access.Should().Be(created.Access);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Own")]
    [InlineData("INHERIT")]
    public async Task CreateGroup_NameTakenInAnySpelling_409NameTaken(string mode)
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        await admin.PostAsJsonAsync($"/api/communities/{community.Id}/groups", new { name = "Panel", membershipMode = "Own" }, Ct);

        var response = await admin.PostAsJsonAsync($"/api/communities/{community.Id}/groups", new { name = "PANEL", membershipMode = mode }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NameTaken");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("1")]
    [InlineData("InheritWithDelta")]
    public async Task CreateGroup_UnknownMode_400(string? mode)
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

        var response = await admin.PostAsJsonAsync($"/api/communities/{community.Id}/groups", new { name = "Panel", membershipMode = mode }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.UnknownMode");
    }

    // R1b: the single-member routes are retired; the same rules through the grid's Save (PUT /api/groups/{id}/member-rows).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_MemberIntoAnInheritGroup_409MembersInherited()
    {
        var (_, inherit, _) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("candidate", Ct);

        var response = await _factory.SaveGroupRowAsync(admin, inherit.Id, user.Id, "Member", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.MembersInherited");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_MemberIntoAnOwnGroup_MemberSeesTheGroupAndTheAuditHasIt()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, adminAccount) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var (client, account) = await _factory.SignedInClientAsync("added", Ct);

        var response = await _factory.SaveGroupRowAsync(admin, own.Id, account.Id, "Member", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await MyGroupsAsync(client)).Should().ContainSingle(g => g.Id == own.Id);
        (await GroupAuditAsync(own.Id)).Should().ContainSingle(e => e.Action == "MemberAdded" && e.UserId == adminAccount.Id.ToString());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_TheSameMemberTwiceFromTheSameLoad_409StaleAndOneRow()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("twice", Ct);
        var item = new { userId = user.Id, role = "Member", expectedRole = (string?)null };
        await admin.SendJsonAsync(HttpMethod.Put, $"/api/groups/{own.Id}/member-rows", new { items = new[] { item } }, Ct);

        var response = await admin.SendJsonAsync(HttpMethod.Put, $"/api/groups/{own.Id}/member-rows", new { items = new[] { item } }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale");
        (await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == own.Id && m.UserId == user.Id, Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_UnknownUser_SystemAdminGets404AccountNotFound()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

        var response = await _factory.SaveGroupRowAsync(admin, own.Id, Guid.CreateVersion7(), "Member", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Account.NotFound");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned, "Group.UserBanned")]
    [InlineData(UnableToAct.Disabled, "Group.UserDisabled")]
    [InlineData(UnableToAct.Unconfirmed, "Group.UserUnconfirmed")]
    [InlineData(UnableToAct.Locked, "Group.UserCannotAct")]
    [InlineData(UnableToAct.AwaitingTakeover, "Group.UserCannotAct")]
    public async Task Save_MemberOrModeratorForAnAccountThatCannotAct_409NothingAdded(UnableToAct state, string code)
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("cannotact", Ct);
        await _factory.MakeUnableToActAsync(user.Id, state);

        var member = await _factory.SaveGroupRowAsync(admin, own.Id, user.Id, "Member", Ct);
        var moderator = await _factory.SaveGroupRowAsync(admin, own.Id, user.Id, "Moderator", Ct);

        member.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await member.ProblemCodeAsync(Ct)).Should().Be(code);
        moderator.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await moderator.ProblemCodeAsync(Ct)).Should().Be(code);
        (await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == own.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_UserOutsideTheHomeCommunity_AddedAsMemberAndAsModerator()
    {
        var (_, _, own) = await GroupsAsync();
        var other = await _factory.CreateCommunityAsync(Ct, "Elsewhere");
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var (memberClient, member) = await _factory.SignedInClientAsync("external", Ct);
        var moderator = await _factory.CreateAccountAsync("externalmod", Ct);
        await _factory.AddMembershipAsync(other.Id, member.Id, CommunityRole.Member, Ct);

        (await _factory.SaveGroupRowAsync(admin, own.Id, member.Id, "Member", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.SaveGroupRowAsync(admin, own.Id, moderator.Id, "Moderator", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await MyGroupsAsync(memberClient)).Should().ContainSingle(g => g.Id == own.Id);
        var group = (await admin.GetFromJsonAsync<GroupDto>($"/api/groups/{own.Id}", JsonOptions, Ct))!;
        group.Moderators.Should().ContainSingle(m => m.UserId == moderator.Id);
    }

    // The old DELETE answered 404 Group.MembershipNotFound; the Save names the state it loaded, and none to none is no change.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_NoneForAPersonWithoutARow_IsNoChange()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("norow", Ct);

        var response = await _factory.SaveGroupRowAsync(admin, own.Id, user.Id, "None", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.WithDbContextAsync(db => db.GroupMembers.CountAsync(m => m.GroupId == own.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ModeratorTwice_NoChangeTheSecondTime_OneAuditEntry_OutsiderNeedsTheCommunityInAnInheritGroup()
    {
        var (_, inherit, _) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("moderator", Ct);
        var outsider = await _factory.CreateAccountAsync("moderatoroutsider", Ct);
        var refused = await _factory.SaveGroupRowAsync(admin, inherit.Id, outsider.Id, "Moderator", Ct);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Group.ModeratorNeedsCommunity");
        await _factory.AddMembershipAsync(inherit.CommunityId, user.Id, CommunityRole.Member, Ct);

        (await _factory.SaveGroupRowAsync(admin, inherit.Id, user.Id, "Moderator", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.SaveGroupRowAsync(admin, inherit.Id, user.Id, "Moderator", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var group = (await admin.GetFromJsonAsync<GroupDto>($"/api/groups/{inherit.Id}", JsonOptions, Ct))!;
        group.Moderators.Should().ContainSingle(m => m.UserId == user.Id);
        (await GroupAuditAsync(inherit.Id)).Should().ContainSingle(e => e.Action == "ModeratorAssigned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_NoneForAModeratorOfAnInheritGroup_LosesAccessToUnpublishedCases()
    {
        var (_, inherit, _) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var (client, account) = await _factory.SignedInClientAsync("formermod", Ct);
        await _factory.AddMembershipAsync(inherit.CommunityId, account.Id, CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(inherit.Id, account.Id, Ct);
        var unpublished = await _factory.CreateCaseAsync(inherit.Id, await OwnerAsync(), CaseState.Unpublished, Ct);
        (await client.GetAsync($"/api/cases/{unpublished.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _factory.SaveGroupRowAsync(admin, inherit.Id, account.Id, "None", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetAsync($"/api/cases/{unpublished.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // R1b S4 (H1/X2, kept as information; the structure import re-adds such members): the Save records the removal of a legacy member or
    // moderator as the retired routes did, kind Member and Moderator; a demotion records Moderator.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_RemovingALegacyMember_RecordsAMemberLegacyRemoval()
    {
        var (admin, group, user, legacyGroup, legacyUser) = await LegacyRowAsync(GroupRole.Member);

        (await _factory.SaveGroupRowAsync(admin, group, user, "None", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RemovalsAsync(legacyGroup)).Should().Equal([(LegacyRemovalKind.Member, legacyUser)]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_RemovingALegacyModerator_RecordsAMemberAndAModeratorLegacyRemoval()
    {
        var (admin, group, user, legacyGroup, legacyUser) = await LegacyRowAsync(GroupRole.Moderator);

        (await _factory.SaveGroupRowAsync(admin, group, user, "None", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RemovalsAsync(legacyGroup)).Should().BeEquivalentTo([(LegacyRemovalKind.Member, legacyUser), (LegacyRemovalKind.Moderator, legacyUser)]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_DemotingALegacyModeratorToMember_RecordsAModeratorLegacyRemoval()
    {
        var (admin, group, user, legacyGroup, legacyUser) = await LegacyRowAsync(GroupRole.Moderator);

        (await _factory.SaveGroupRowAsync(admin, group, user, "Member", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RemovalsAsync(legacyGroup)).Should().Equal([(LegacyRemovalKind.Moderator, legacyUser)]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_RemovingAMemberOfAGroupMadeHere_RecordsNoLegacyRemoval()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var user = await _factory.CreateAccountAsync("hereonly", Ct);
        await _factory.AddGroupMemberAsync(own.Id, user.Id, Ct);
        var before = await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(Ct));

        (await _factory.SaveGroupRowAsync(admin, own.Id, user.Id, "None", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.CountAsync(Ct))).Should().Be(before);
    }

    private async Task<(HttpClient Admin, Guid Group, Guid User, int LegacyGroup, int LegacyUser)> LegacyRowAsync(GroupRole role)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Legacy rows");
        var legacyGroup = Random.Shared.Next(1_000_000, 2_000_000_000);
        var legacyUser = Random.Shared.Next(1_000_000, 2_000_000_000);
        var group = Group.Import(Guid.CreateVersion7(), community.Id, $"Legacy {Guid.NewGuid():N}", legacyGroup, _factory.Time.GetUtcNow()).Value;
        var user = await _factory.CreateAccountAsync("legacyrow", Ct);
        await _factory.SaveAsync(
            db =>
            {
                db.Groups.Add(group);
                db.UserLogins.Add(new IdentityUserLogin<Guid> { LoginProvider = LoginProviders.Legacy, ProviderKey = legacyUser.ToString(System.Globalization.CultureInfo.InvariantCulture), ProviderDisplayName = null, UserId = user.Id });
            },
            Ct);
        await _factory.AddMembershipAsync(community.Id, user.Id, CommunityRole.Member, Ct);
        await (role == GroupRole.Moderator ? _factory.AssignModeratorAsync(group.Id, user.Id, Ct) : _factory.AddGroupMemberAsync(group.Id, user.Id, Ct));
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        return (admin, group.Id, user.Id, legacyGroup, legacyUser);
    }

    private async Task<List<(LegacyRemovalKind Kind, int LegacyUser)>> RemovalsAsync(int legacyGroup) =>
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AsNoTracking().Where(r => r.LegacyGroupId == legacyGroup).Select(r => new { r.Kind, r.LegacyId }).ToListAsync(Ct)))
        .Select(r => (r.Kind, r.LegacyId)).ToList();

    // The members of an Own group are for those who manage it; a plain member sees the moderators only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetGroup_OwnGroup_MembersOnlyForThoseWhoManage()
    {
        var (_, _, own) = await GroupsAsync();
        var (admin, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);
        var (client, account) = await _factory.SignedInClientAsync("plain", Ct);
        await _factory.AddGroupMemberAsync(own.Id, account.Id, Ct);

        var asMember = (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{own.Id}", JsonOptions, Ct))!;
        var asAdmin = (await admin.GetFromJsonAsync<GroupDto>($"/api/groups/{own.Id}", JsonOptions, Ct))!;

        asMember.Members.Should().BeNull();
        asMember.Access.Should().Be(new GroupAccessDto(IsMember: true, IsModerator: false, CanManage: false, CanConfigure: false, CanStartCase: true));
        asAdmin.Members.Should().ContainSingle(m => m.UserId == account.Id);
        asAdmin.Access.CanManage.Should().BeTrue();
    }

    // UI P3: the member count is the effective one (the group's rows for Own, the community's members for Inherit), for a
    // plain member too.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GetGroup_MemberCount_IsTheEffectiveCountForAnyViewer()
    {
        var (community, inherit, own) = await GroupsAsync();
        var (client, account) = await _factory.SignedInClientAsync("counter", Ct);
        var other = await _factory.CreateAccountAsync("counted", Ct);
        await _factory.AddMembershipAsync(community, account.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community, other.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(own.Id, account.Id, Ct);

        var asInherit = (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{inherit.Id}", JsonOptions, Ct))!;
        var asOwn = (await client.GetFromJsonAsync<GroupDto>($"/api/groups/{own.Id}", JsonOptions, Ct))!;

        asInherit.MemberCount.Should().Be(2);
        asOwn.MemberCount.Should().Be(1);
    }

    private async Task<(Guid Community, Group Inherit, Group Own)> GroupsAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var inherit = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var own = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        return (community.Id, inherit, own);
    }

    private async Task<Guid> OwnerAsync() => (await _factory.CreateAccountAsync("owner", Ct)).Id;

    private async Task<IReadOnlyList<GroupListItemDto>> MyGroupsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;

    private Task<List<iPath.Domain.Audit.AuditLogEntry>> GroupAuditAsync(Guid groupId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.GroupObjectType && e.ObjectId == groupId.ToString())
            .ToListAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupTests(SqliteApiFactory factory) : GroupTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupTests(PostgresApiFactory factory) : GroupTests(factory), IClassFixture<PostgresApiFactory>;
