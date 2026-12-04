using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Memberships;

// M1: one role per membership row, the three group modes, the three ban levels, the four Saves (changed rows only, all or
// nothing, per-item authorization) and the per-row rights the server returns. Access is read through the API, so the
// resolver is tested the way callers meet it.
public abstract class MembershipGridTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Person(HttpClient Client, Guid Id, string UserName);

    private sealed record Scene(
        Community Community,
        Group Own,
        Group Inherit,
        Group Delta,
        Person SysAdmin,
        Person CommunityAdmin,
        Person Moderator,
        Person Member,
        Person Target,
        Person Outsider);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ModeratorOnlyRow_IsAMember_SeesTheGroupAndItsCases_AndCounts()
    {
        var s = await SceneAsync();
        var @case = await _factory.CreateCaseAsync(s.Own.Id, s.Member.Id, CaseState.Published, Ct);
        await _factory.AssignModeratorAsync(s.Own.Id, s.Target.Id, Ct);

        (await s.Target.Client.GetAsync($"/api/groups/{s.Own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await MemberCountAsync(s, s.Own)).Should().Be(3, "member, moderator and the moderator-only row");
        var created = await s.Target.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/cases", new { title = "From a moderator-only row", caseType = "biopsy" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedRow_IsANonMember_NoVisibilityNoCountNoWrites()
    {
        var s = await SceneAsync();
        var @case = await _factory.CreateCaseAsync(s.Own.Id, s.Member.Id, CaseState.Published, Ct);
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var before = await MemberCountAsync(s, s.Own);

        var ban = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "Spam"));

        ban.StatusCode.Should().Be(HttpStatusCode.NoContent, await ban.Content.ReadAsStringAsync(Ct));
        (await s.Target.Client.GetAsync($"/api/groups/{s.Own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MemberCountAsync(s, s.Own)).Should().Be(before - 1);
        var write = await s.Target.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/cases", new { title = "Banned", caseType = "biopsy" }, Ct);
        write.IsSuccessStatusCode.Should().BeFalse();
        (await ListMineAsync(s.Target)).Should().NotContain(s.Own.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RoleTransitionToBanned_ModeratorLosesEveryModeratorRight()
    {
        var s = await SceneAsync();
        await _factory.AssignModeratorAsync(s.Own.Id, s.Target.Id, Ct);
        (await SaveGroupRowsAsync(s.Target, s.Own, Item(s.Member.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.NoContent, "a moderator manages the members");

        var ban = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Banned", reason: "Misuse"));

        ban.StatusCode.Should().Be(HttpStatusCode.NoContent, await ban.Content.ReadAsStringAsync(Ct));
        (await SaveGroupRowsAsync(s.Target, s.Own, Item(s.Member.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.Target.Client.GetAsync($"/api/groups/{s.Own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, "Member", "Moderator")]
    [InlineData("Member", "Moderator", "Banned")]
    [InlineData("Moderator", "Banned", "Member")]
    [InlineData("Banned", "Member", "None")]
    public async Task EachRoleTransition_ByTheCommunityAdmin_IsStored(string? from, string via, string to)
    {
        var s = await SceneAsync();
        if (from is not null)
        {
            (await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, from, reason: "Start"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        foreach (var role in new[] { via, to })
        {
            var response = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, role, reason: "Because"));
            response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
            var row = await RowAsync(s.Own.Id, s.Target.Id);
            row?.Role.ToString().Should().Be(role == "None" ? null : role);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Ban_NeedsAReason_StoredOnTheRow_AndAudited()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);

        var missing = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "   "));
        var tooLong = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: new string('x', 501)));
        var ok = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "Spam\u0007‮ account"));

        (await missing.ProblemCodeAsync(Ct)).Should().Be("Group.BanReasonRequired");
        (await tooLong.ProblemCodeAsync(Ct)).Should().Be("Group.BanReasonLength");
        ok.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var row = await RowAsync(s.Own.Id, s.Target.Id);
        row!.BanReason.Should().Be("Spam account", "control and format characters are stripped");
        var audit = await GroupAuditAsync(s.Own.Id);
        var banned = audit.Should().ContainSingle(e => e.Action == "MemberBanned").Subject;
        banned.UserId.Should().Be(s.Moderator.Id.ToString(), "who");
        banned.Payload.Should().NotContain("Spam", "the reason stays on the row, the audit holds who and when");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Consultant_NeedsTheProfileFlag_IsClearedOnBan_AndRefusedOnABannedRow()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        var off = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Member", consultant: true));
        (await off.ProblemCodeAsync(Ct)).Should().Be("Group.ConsultantNotAvailable");
        (await RowAsync(s.Own.Id, s.Target.Id)).Should().BeNull("a refused item changes nothing");

        await SetConsultantAvailableAsync(s.Target.Id);
        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Member", consultant: true))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowAsync(s.Own.Id, s.Target.Id))!.Consultant.Should().BeTrue();

        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", consultant: true, reason: "x"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var banned = await RowAsync(s.Own.Id, s.Target.Id);
        banned!.Role.Should().Be(GroupRole.Banned);
        banned.Consultant.Should().BeFalse("setting Banned clears Consultant");

        var again = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", consultant: true, reason: "x"));
        (await again.ProblemCodeAsync(Ct)).Should().Be("Group.ConsultantOnBanned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_OneForbiddenItem_RefusesEverything()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);

        var response = await SaveGroupRowsAsync(
            s.Moderator,
            s.Own,
            Item(s.Target.Id, "Banned", reason: "Fine"),
            Item(s.Outsider.Id, "Moderator"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Member, "nothing was applied");
        (await RowAsync(s.Own.Id, s.Outsider.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Moderator_CannotBanDemoteRemoveOrAppointAModerator_NorEscalateThroughTheSet()
    {
        var s = await SceneAsync();
        await _factory.AssignModeratorAsync(s.Own.Id, s.Target.Id, Ct);

        foreach (var role in new[] { "Banned", "Member", "None" })
        {
            (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, role, reason: "x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden, role);
            (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Moderator.Id, role, reason: "x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden, $"own row to {role}");
        }

        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Member.Id, "Moderator"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Outsider.Id, "Member"), Item(s.Member.Id, "Moderator"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowAsync(s.Own.Id, s.Outsider.Id)).Should().BeNull();
        (await RowAsync(s.Own.Id, s.Member.Id))!.Role.Should().Be(GroupRole.Member);
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Moderator);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Moderator_OfAnotherGroup_AndAPlainMember_GetNoAccessToTheSet()
    {
        var s = await SceneAsync();

        (await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Target.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveGroupRowsAsync(s.Member, s.Own, Item(s.Target.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveGroupRowsAsync(s.Outsider, s.Own, Item(s.Target.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Search(s.Member, $"/api/groups/{s.Own.Id}/member-rows/search", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Search(s.Moderator, $"/api/groups/{s.Delta.Id}/member-rows/search", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RowRights_AreReturnedByTheServer_PerCaller()
    {
        var s = await SceneAsync();
        await _factory.AssignModeratorAsync(s.Own.Id, s.Target.Id, Ct);

        var byAdmin = await RolesOfAsync(s.CommunityAdmin, s.Own, s.Target.Id);
        var byModeratorOnModerator = await RolesOfAsync(s.Moderator, s.Own, s.Target.Id);
        var byModeratorOnMember = await RolesOfAsync(s.Moderator, s.Own, s.Member.Id);
        var bySysAdmin = await RolesOfAsync(s.SysAdmin, s.Own, s.Member.Id);

        byAdmin.Should().BeEquivalentTo("None", "Member", "Banned");
        byModeratorOnModerator.Should().BeEmpty("a moderator never changes a Moderator row");
        byModeratorOnMember.Should().BeEquivalentTo("None", "Banned");
        bySysAdmin.Should().BeEquivalentTo("None", "Moderator", "Banned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Email_OnlyForTheSystemAdmin()
    {
        var s = await SceneAsync();

        var admin = await (await Search(s.SysAdmin, $"/api/groups/{s.Own.Id}/member-rows/search", new { })).Content.ReadAsStringAsync(Ct);
        var moderator = await (await Search(s.Moderator, $"/api/groups/{s.Own.Id}/member-rows/search", new { })).Content.ReadAsStringAsync(Ct);

        admin.Should().Contain("@");
        moderator.Should().NotContain("@").And.NotContain("\"email\":\"");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritGroup_TakesNoMemberOrBannedRow_ModeratorNeedsTheCommunity_AndFollowsTheCommunity()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(s.Community.Id, s.Member.Id, CommunityRole.Member, Ct);

        (await ListMineAsync(s.Target)).Should().Contain(s.Inherit.Id);
        (await ListMineAsync(s.Outsider)).Should().NotContain(s.Inherit.Id);
        var member = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Member"));
        var ban = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Banned", reason: "x"));
        var outsider = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Outsider.Id, "Moderator"));
        var moderator = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Moderator"));

        (await member.ProblemCodeAsync(Ct)).Should().Be("Group.MembersInherited");
        (await ban.ProblemCodeAsync(Ct)).Should().Be("Group.MembersInherited");
        (await outsider.ProblemCodeAsync(Ct)).Should().Be("Group.ModeratorNeedsCommunity");
        moderator.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SaveGroupRowsAsync(s.Target, s.Inherit, Item(s.Member.Id, "Banned", reason: "x"))).StatusCode.Should().Be(HttpStatusCode.Conflict, "pure Inherit takes no Banned rows");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritGroupModerator_WhoLeavesTheCommunity_LosesTheModeratorRights()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Moderator"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Search(s.Target, $"/api/groups/{s.Inherit.Id}/member-rows/search", new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "None", null))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await Search(s.Target, $"/api/groups/{s.Inherit.Id}/member-rows/search", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await s.Target.Client.GetAsync($"/api/groups/{s.Inherit.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritGroup_ExistingBannedRow_StillExcludes_AndIsReadOnly()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Inherit.Id, s.Target.Id, "From before", Ct);

        (await ListMineAsync(s.Target)).Should().NotContain(s.Inherit.Id);
        var lift = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "None"));
        lift.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await RolesOfAsync(s.CommunityAdmin, s.Inherit, s.Target.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDelta_CommunityMembersPlusAdded_MinusBanned_OutsidersAllowed()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Member.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        (await ListMineAsync(s.Member)).Should().Contain(s.Delta.Id);

        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Member"), Item(s.Target.Id, "Banned", reason: "Excluded"))).StatusCode
            .Should().Be(HttpStatusCode.NoContent);

        (await ListMineAsync(s.Outsider)).Should().Contain(s.Delta.Id, "an added outsider is a member");
        (await MembershipRolesAsync(s.Outsider.Id, s.Community.Id)).Should().BeEmpty("without becoming a community member");
        (await ListMineAsync(s.Target)).Should().NotContain(s.Delta.Id, "the group ban is the exclusion");
        (await ListMineAsync(s.Member)).Should().Contain(s.Delta.Id);
        (await s.Target.Client.GetAsync($"/api/groups/{s.Delta.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityBan_ShutsTheUserOutOfOwnGroupsToo_AndLiftingRestoresEverything()
    {
        var s = await SceneAsync();
        var @case = await _factory.CreateCaseAsync(s.Own.Id, s.Member.Id, CaseState.Published, Ct);
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        var before = await MemberCountAsync(s, s.Own);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var ban = await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Community rules"));

        ban.StatusCode.Should().Be(HttpStatusCode.NoContent, await ban.Content.ReadAsStringAsync(Ct));
        (await s.Target.Client.GetAsync($"/api/groups/{s.Own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MemberCountAsync(s, s.Own)).Should().Be(before - 1);
        (await s.Target.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/cases", new { title = "x", caseType = "biopsy" }, Ct)).IsSuccessStatusCode.Should().BeFalse();
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Member, "the group row is kept");
        var rows = await Search(s.CommunityAdmin, $"/api/groups/{s.Own.Id}/member-rows/search", new { });
        (await rows.Content.ReadAsStringAsync(Ct)).Should().Contain("\"bannedInCommunity\":true");
        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "x"))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Member", null))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await s.Target.Client.GetAsync($"/api/groups/{s.Own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await s.Target.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await MemberCountAsync(s, s.Own)).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityBan_BlocksApplyingAndAdding_AndIsNotAMembership()
    {
        var s = await SceneAsync();
        var open = await _factory.CreateCommunityAsync(Ct, "Open grid community", acceptsRegistrations: true);
        (await SaveCommunityRowsAsync(s.SysAdmin, open, CommunityItem(s.Target.Id, "Banned", "Spam"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var add = await s.SysAdmin.Client.PostAsJsonAsync($"/api/communities/{open.Id}/members", new { userId = s.Target.Id }, Ct);
        var apply = await s.Target.Client.PostAsJsonAsync($"/api/communities/{open.Id}/applications", new { message = (string?)null }, Ct);

        (await add.ProblemCodeAsync(Ct)).Should().Be("Community.UserBannedHere");
        (await apply.ProblemCodeAsync(Ct)).Should().Be("Community.UserBannedHere");
        var me = await s.Target.Client.GetStringAsync("/api/account/me", Ct);
        me.Should().NotContain(open.Slug, "a banned row is not a membership");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunitySave_AdminRolesAreTheSystemAdminsOnly_BanReasonIsRequired_ScopeIsEnforced()
    {
        var s = await SceneAsync();
        var other = await _factory.CreateCommunityAsync(Ct, "Other community");
        await _factory.AddMembershipAsync(s.Community.Id, s.Member.Id, CommunityRole.Member, Ct);

        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Member.Id, "Admin", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.CommunityAdmin.Id, "Member", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "an admin cannot demote an admin");
        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.CommunityAdmin.Id, "Banned", "x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveCommunityRowsAsync(s.CommunityAdmin, other, CommunityItem(s.Member.Id, "Member", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var noReason = await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Member.Id, "Banned", null));
        (await noReason.ProblemCodeAsync(Ct)).Should().Be("Community.BanReasonRequired");
        (await SaveCommunityRowsAsync(s.SysAdmin, s.Community, CommunityItem(s.Member.Id, "Admin", null))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await MembershipRolesAsync(s.Member.Id, s.Community.Id)).Should().Equal(CommunityRole.Admin);
        (await SaveCommunityRowsAsync(s.Member, s.Community, CommunityItem(s.Target.Id, "Member", null))).StatusCode.Should().Be(HttpStatusCode.NoContent, "now an admin");
        var audit = await _factory.CommunityAuditAsync(s.Community.Id, Ct);
        audit.Should().Contain(e => e.Action == "CommunityAdminAppointed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityBan_IsAudited_WithWhoAndNotTheReason()
    {
        var s = await SceneAsync();

        (await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Private reason"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var audit = await _factory.CommunityAuditAsync(s.Community.Id, Ct);
        var entry = audit.Should().ContainSingle(e => e.Action == "MemberBanned").Subject;
        entry.UserId.Should().Be(s.CommunityAdmin.Id.ToString());
        entry.Payload.Should().NotContain("Private reason");
        (await MembershipRowAsync(s.Community.Id, s.Target.Id))!.BanReason.Should().Be("Private reason");
    }

    // X8 (H1 rule A): the user views are the system admin's alone.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UserViews_SystemAdminOnly_ListAndSaveByGroup()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await _factory.AddGroupMemberAsync(s.Delta.Id, s.Target.Id, Ct);

        var bySystemAdmin = await Search(s.SysAdmin, $"/api/admin/users/{s.Target.Id}/group-memberships/search", new { });

        (await Ids(bySystemAdmin, "groupId")).Should().BeEquivalentTo([s.Own.Id, s.Delta.Id]);
        foreach (var caller in new[] { s.Moderator, s.CommunityAdmin, s.Member })
        {
            (await Search(caller, $"/api/admin/users/{s.Target.Id}/group-memberships/search", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var save = await s.SysAdmin.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/group-memberships",
            new { items = new object[] { new { groupId = s.Own.Id, role = "Banned", banReason = "x", expectedRole = "Member" } } },
            Ct);
        save.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var outside = await s.Moderator.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/group-memberships",
            new { items = new object[] { new { groupId = s.Delta.Id, role = "None", expectedRole = "Member" } } },
            Ct);
        outside.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a moderator may not use the user view");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task UserCommunities_SaveAndFilters()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);

        var list = await Search(s.SysAdmin, $"/api/admin/users/{s.Target.Id}/community-memberships/search", new { filter = "banned" });
        var save = await s.SysAdmin.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/community-memberships",
            new { items = new object[] { new { communityId = s.Community.Id, role = "Banned", banReason = "x", expectedRole = "Member" } } },
            Ct);
        var banned = await Search(s.SysAdmin, $"/api/admin/users/{s.Target.Id}/community-memberships/search", new { filter = "banned" });

        (await Ids(list, "communityId")).Should().BeEmpty();
        save.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Ids(banned, "communityId")).Should().BeEquivalentTo([s.Community.Id]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_Validation_UnknownRoleDuplicateAndTooManyRows()
    {
        var s = await SceneAsync();

        var unknown = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Owner"));
        var numeric = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "1"));
        var duplicate = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Member"), Item(s.Target.Id, "Banned", reason: "x"));
        var tooMany = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, [.. Enumerable.Range(0, 501).Select(_ => Item(Guid.CreateVersion7(), "Member"))]);

        (await unknown.ProblemCodeAsync(Ct)).Should().Be("Group.UnknownRole");
        (await numeric.ProblemCodeAsync(Ct)).Should().Be("Group.UnknownRole");
        (await duplicate.ProblemCodeAsync(Ct)).Should().Be("Membership.DuplicateItem");
        (await tooMany.ProblemCodeAsync(Ct)).Should().Be("Membership.TooManyItems");
        (await RowAsync(s.Own.Id, s.Target.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_AccountThatCannotAct_CannotBeAddedAsMember_ButCanBeBanned()
    {
        var s = await SceneAsync();
        await _factory.MakeUnableToActAsync(s.Target.Id, UnableToAct.Banned);

        var add = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Member"));
        var ban = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Banned", reason: "Known spammer"));

        (await add.ProblemCodeAsync(Ct)).Should().Be("Group.UserBanned");
        ban.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StaleSave_ConsultantOnlyEditOrRemoveOnAnAlreadyBannedRow_409_TheBanStays()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await SetConsultantAvailableAsync(s.Target.Id);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Banned", reason: "Spam"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var consultantOnly = await SaveGroupRowsAsync(s.Moderator, s.Own, WithExpected(Item(s.Target.Id, "Member", consultant: true), "Member"));
        var remove = await SaveGroupRowsAsync(s.Moderator, s.Own, WithExpected(Item(s.Target.Id, "None"), "Member"));
        var noExpectedState = await s.Moderator.Client.SendJsonAsync(HttpMethod.Put, $"/api/groups/{s.Own.Id}/member-rows", new { items = new[] { new { userId = s.Target.Id, role = "Member" } } }, Ct);

        foreach (var response in new[] { consultantOnly, remove, noExpectedState })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale");
        }

        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
        (await GroupAuditAsync(s.Own.Id)).Should().NotContain(e => e.Action == "MemberUnbanned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StaleSave_RowChangedMeanwhile_RefusesTheWholeSet_AlsoFromTheUserAndCommunityViews()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Member.Id, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Meanwhile", Ct);
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Meanwhile"));

        var userView = await s.SysAdmin.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/group-memberships",
            new { items = new object[] { new { groupId = s.Own.Id, role = "Member", expectedRole = "Member" } } },
            Ct);
        var communityView = await s.SysAdmin.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/community-memberships",
            new { items = new object[] { new { communityId = s.Community.Id, role = "Member", expectedRole = "Member" } } },
            Ct);
        var mixed = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Member.Id, "Banned", reason: "x"), WithExpected(Item(s.Target.Id, "Member"), "Member"));

        (await userView.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale");
        (await communityView.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale");
        (await mixed.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale");
        (await RowAsync(s.Own.Id, s.Member.Id))!.Role.Should().Be(GroupRole.Member, "all or nothing");
        (await MembershipRolesAsync(s.Target.Id, s.Community.Id)).Should().Equal(CommunityRole.Banned);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Moderator", "Member", HttpStatusCode.NoContent)]
    [InlineData("Moderator", "Moderator", HttpStatusCode.Forbidden)]
    [InlineData("CommunityAdmin", "Moderator", HttpStatusCode.NoContent)]
    [InlineData("CommunityAdmin", "Member", HttpStatusCode.NoContent)]
    [InlineData("SysAdmin", "Moderator", HttpStatusCode.NoContent)]
    public async Task ConsultantEdit_ByActorKindAndTargetRole_AsDecided(string actor, string targetRole, HttpStatusCode expected)
    {
        var s = await SceneAsync();
        await SetConsultantAvailableAsync(s.Target.Id);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, targetRole))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var caller = actor switch { "Moderator" => s.Moderator, "CommunityAdmin" => s.CommunityAdmin, _ => s.SysAdmin };

        var response = await SaveGroupRowsAsync(caller, s.Own, Item(s.Target.Id, targetRole, consultant: true));

        response.StatusCode.Should().Be(expected);
        (await RowAsync(s.Own.Id, s.Target.Id))!.Consultant.Should().Be(expected == HttpStatusCode.NoContent);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Moderator_CannotChangeAnythingOnAModeratorRow_TheirOwnIncluded_ConsultantOrBanReason()
    {
        var s = await SceneAsync();
        await SetConsultantAvailableAsync(s.Moderator.Id);

        var own = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Moderator.Id, "Moderator", consultant: true));

        own.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowAsync(s.Own.Id, s.Moderator.Id))!.Consultant.Should().BeFalse();
        (await GroupAuditAsync(s.Own.Id)).Should().NotContain(e => e.Action == "ConsultantChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BanReasonChange_IsAudited_AndRefusedOnReadOnlyRows()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "First reason"));

        var change = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "Second reason"));

        change.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowAsync(s.Own.Id, s.Target.Id))!.BanReason.Should().Be("Second reason");
        var entry = (await GroupAuditAsync(s.Own.Id)).Should().ContainSingle(e => e.Action == "BanReasonChanged").Subject;
        entry.UserId.Should().Be(s.Moderator.Id.ToString());
        entry.Payload.Should().NotContain("reason");

        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Inherit.Id, s.Target.Id, "Old", Ct);
        var inherit = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Banned", reason: "Changed"));
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Community reason"));
        var communityBanned = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Banned", reason: "Third reason"));
        var communityReason = await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Community reason 2"));

        inherit.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await communityBanned.ProblemCodeAsync(Ct)).Should().Be("Group.UserBannedInCommunity");
        (await RowAsync(s.Inherit.Id, s.Target.Id))!.BanReason.Should().Be("Old");
        (await RowAsync(s.Own.Id, s.Target.Id))!.BanReason.Should().Be("Second reason");
        communityReason.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.CommunityAuditAsync(s.Community.Id, Ct)).Should().Contain(e => e.Action == "BanReasonChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityBan_OfSomeoneWithAPendingApplication_DoesNotGrantIt()
    {
        var s = await SceneAsync();
        var open = await _factory.CreateCommunityAsync(Ct, "Pending application community", acceptsRegistrations: true);
        await _factory.SaveAsync(db => db.CommunityApplications.Add(CommunityApplication.Submit(Guid.CreateVersion7(), open.Id, s.Target.Id, null, null, null, _factory.Time.GetUtcNow())), Ct);

        (await SaveCommunityRowsAsync(s.SysAdmin, open, CommunityItem(s.Target.Id, "Banned", "Spam"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var application = await _factory.WithDbContextAsync(db => db.CommunityApplications.AsNoTracking().SingleAsync(a => a.CommunityId == open.Id && a.UserId == s.Target.Id, Ct));
        application.Status.Should().NotBe(ApplicationStatus.Granted);
        (await _factory.CommunityAuditAsync(open.Id, Ct)).Should().NotContain(e => e.Action == "ApplicationGranted");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.AwaitingTakeover)]
    [InlineData(UnableToAct.Unconfirmed)]
    [InlineData(UnableToAct.Disabled)]
    [InlineData(UnableToAct.Banned)]
    public async Task CandidateSearch_OffersOnlyWhatTheSaveWouldAccept(UnableToAct state)
    {
        var s = await SceneAsync();
        var tag = $"zq{Guid.NewGuid():N}"[..12];
        var fine = await _factory.CreateAccountAsync("elig", Ct, userName: $"{tag}-fine");
        var refused = await _factory.CreateAccountAsync("elig", Ct, userName: $"{tag}-refused");
        await _factory.MakeUnableToActAsync(refused.Id, state);

        var found = await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Own.Id}/member-candidates", new { text = $"{tag}-", allUsers = true }, Ct);
        var save = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(refused.Id, "Member"));

        var body = (await found.Content.ReadAsStringAsync(Ct)).ToLowerInvariant();
        body.Should().Contain(fine.Id.ToString().ToLowerInvariant());
        body.Should().NotContain(refused.Id.ToString().ToLowerInvariant(), "the search never offers what the Save refuses");
        save.StatusCode.Should().Be(HttpStatusCode.Conflict, "the Save refuses it");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommunityBannedUser_IsShownAsBannedInGroupAddChoices()
    {
        var s = await SceneAsync();
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"));

        foreach (var group in new[] { s.Own, s.Inherit, s.Delta })
        {
            var choices = await s.SysAdmin.Client.PostAsJsonAsync($"/api/admin/users/{s.Target.Id}/group-choices", new { text = group.Name }, Ct);

            var items = (await choices.Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().ToList();
            items.Should().ContainSingle().Which.GetProperty("banned").GetBoolean().Should().BeTrue();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LiftingABan_ByRemovingTheRow_IsAuditedAsItsOwnEvent_GroupAndCommunity()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Spam", Ct);
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"));

        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "None"))).StatusCode.Should().Be(HttpStatusCode.Conflict, "the community ban makes the row read-only");
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "None", null));
        (await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "None"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await GroupAuditAsync(s.Own.Id)).Should().Contain(e => e.Action == "MemberUnbanned");
        (await _factory.CommunityAuditAsync(s.Community.Id, Ct)).Should().Contain(e => e.Action == "MemberUnbanned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupDetails_DoNotListACommunityBannedUser()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"));

        var details = await s.CommunityAdmin.Client.GetStringAsync($"/api/groups/{s.Own.Id}", Ct);

        details.Should().NotContain(s.Target.Id.ToString(), "a community-banned user is not listed as a member");
    }

    // R1b: the Save refuses a community-banned user as a member and as a moderator alike (the single-item routes are retired).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_ACommunityBannedUser_RefusedAsMemberAndAsModerator()
    {
        var s = await SceneAsync();
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"));

        var member = await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Target.Id, "Member"));
        var moderator = await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Target.Id, "Moderator"));

        (await member.ProblemCodeAsync(Ct)).Should().Be("Group.UserBannedInCommunity");
        (await moderator.ProblemCodeAsync(Ct)).Should().Be("Group.UserBannedInCommunity");
        (await RowAsync(s.Delta.Id, s.Target.Id)).Should().BeNull();
    }

    // R1b: what the unassign route did in Inherit + delta: the Moderator row of a person of the community goes (they stay a member
    // through the community); an outsider's becomes a Member row. Now the admin saves None or Member.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDelta_ModeratorRow_OfAPersonOfTheCommunityIsRemoved_OfAnOutsiderDemotedToMember()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Member.Id, CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(s.Delta.Id, s.Member.Id, Ct);
        await _factory.AssignModeratorAsync(s.Delta.Id, s.Outsider.Id, Ct);

        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Member.Id, "None"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RowAsync(s.Delta.Id, s.Member.Id)).Should().BeNull("a person of the community loses the row");
        (await ListMineAsync(s.Member)).Should().Contain(s.Delta.Id);
        (await RowAsync(s.Delta.Id, s.Outsider.Id))!.Role.Should().Be(GroupRole.Member);
        (await ListMineAsync(s.Outsider)).Should().Contain(s.Delta.Id);
    }

    // R1b S1: the retired Assign refused a Banned row; the Save lets an admin go Banned to Moderator in one step (documented since M1).
    // Only an admin may set Moderator; the account must be able to act and not be banned from the community; Inherit keeps a Banned row read-only.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("CommunityAdmin")]
    [InlineData("SysAdmin")]
    public async Task BannedToModerator_ByAnAdmin_WhenTheAccountCanAct_204AndTheRowIsAModerator(string admin)
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Spam", Ct);

        var response = await SaveGroupRowsAsync(admin == "SysAdmin" ? s.SysAdmin : s.CommunityAdmin, s.Own, Item(s.Target.Id, "Moderator"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        var row = await RowAsync(s.Own.Id, s.Target.Id);
        row!.Role.Should().Be(GroupRole.Moderator);
        row.BanReason.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedToModerator_ByAModerator_403AndTheBanStays()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Spam", Ct);

        var response = await SaveGroupRowsAsync(s.Moderator, s.Own, Item(s.Target.Id, "Moderator"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedToModerator_ForACommunityBannedAccount_409AndTheBanStays()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Spam", Ct);
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"));

        var response = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Moderator"));

        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.UserBannedInCommunity");
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedToModerator_ForAnAccountThatCannotAct_409AndTheBanStays()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Own.Id, s.Target.Id, "Spam", Ct);
        await _factory.MakeUnableToActAsync(s.Target.Id, UnableToAct.Disabled);

        var response = await SaveGroupRowsAsync(s.CommunityAdmin, s.Own, Item(s.Target.Id, "Moderator"));

        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.UserDisabled");
        (await RowAsync(s.Own.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedToModerator_InAnInheritGroup_409AndTheBanStays()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await _factory.BanGroupMemberAsync(s.Inherit.Id, s.Target.Id, "Spam", Ct);

        var response = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Target.Id, "Moderator"));

        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.MembersInherited");
        (await RowAsync(s.Inherit.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConcurrentSaves_OfTheSameGroupRow_TheSecondFails_BanNotLostNoBannedConsultant()
    {
        var s = await SceneAsync();
        await _factory.AddGroupMemberAsync(s.Own.Id, s.Target.Id, Ct);
        await using var first = _factory.Services.CreateAsyncScope();
        await using var second = _factory.Services.CreateAsyncScope();
        await using var third = _factory.Services.CreateAsyncScope();
        var db1 = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var db2 = second.ServiceProvider.GetRequiredService<AppDbContext>();
        var db3 = third.ServiceProvider.GetRequiredService<AppDbContext>();
        var row1 = await db1.GroupMembers.SingleAsync(m => m.GroupId == s.Own.Id && m.UserId == s.Target.Id, Ct);
        var row2 = await db2.GroupMembers.SingleAsync(m => m.GroupId == s.Own.Id && m.UserId == s.Target.Id, Ct);
        var row3 = await db3.GroupMembers.SingleAsync(m => m.GroupId == s.Own.Id && m.UserId == s.Target.Id, Ct);

        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        row1.Change(GroupRole.Banned, false, "Spam", _factory.Time.GetUtcNow());
        await db1.SaveChangesAsync(Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        row2.Change(GroupRole.Member, true, null, _factory.Time.GetUtcNow());
        row3.Remove(_factory.Time.GetUtcNow());
        db3.GroupMembers.Remove(row3);

        await FluentActions.Awaiting(() => db2.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>("the Consultant tick read the row before the ban");
        await FluentActions.Awaiting(() => db3.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>("the removal read the row before the ban");
        var stored = await RowAsync(s.Own.Id, s.Target.Id);
        stored!.Role.Should().Be(GroupRole.Banned);
        stored.Consultant.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ConcurrentSaves_OfTheSameCommunityRow_TheSecondFails()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Target.Id, CommunityRole.Member, Ct);
        await using var first = _factory.Services.CreateAsyncScope();
        await using var second = _factory.Services.CreateAsyncScope();
        var db1 = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var db2 = second.ServiceProvider.GetRequiredService<AppDbContext>();
        var row1 = await db1.CommunityMemberships.SingleAsync(m => m.CommunityId == s.Community.Id && m.UserId == s.Target.Id, Ct);
        var row2 = await db2.CommunityMemberships.SingleAsync(m => m.CommunityId == s.Community.Id && m.UserId == s.Target.Id, Ct);

        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        row1.ChangeRole(CommunityRole.Banned, "Spam", _factory.Time.GetUtcNow());
        await db1.SaveChangesAsync(Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        row2.Remove(_factory.Time.GetUtcNow());
        db2.CommunityMemberships.Remove(row2);

        await FluentActions.Awaiting(() => db2.SaveChangesAsync(Ct)).Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await MembershipRolesAsync(s.Target.Id, s.Community.Id)).Should().Equal(CommunityRole.Banned);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PendingApplication_OfAUserWithAMembershipRow_IsNotListedNorWaiting_AndGrantRefusedWhileBanned()
    {
        var s = await SceneAsync();
        var open = await _factory.CreateCommunityAsync(Ct, "Banned applicant community", acceptsRegistrations: true);
        var application = CommunityApplication.Submit(Guid.CreateVersion7(), open.Id, s.Target.Id, null, null, null, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.CommunityApplications.Add(application), Ct);
        string Queue() => $"/api/communities/{open.Id}/applications";
        (await s.SysAdmin.Client.GetStringAsync(Queue(), Ct)).Should().Contain(application.Id.ToString());

        await SaveCommunityRowsAsync(s.SysAdmin, open, CommunityItem(s.Target.Id, "Banned", "Spam"));

        (await s.SysAdmin.Client.GetStringAsync(Queue(), Ct)).Should().NotContain(application.Id.ToString());
        var grant = await s.SysAdmin.Client.PostAsync($"/api/communities/{open.Id}/applications/{application.Id}/grant", null, Ct);
        grant.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await grant.ProblemCodeAsync(Ct)).Should().Be("Community.UserBannedHere");

        (await WaitingAsync(s.Target)).Should().Be(0, "not Waiting while banned");
        await SaveCommunityRowsAsync(s.SysAdmin, open, CommunityItem(s.Target.Id, "Member", null));

        (await s.SysAdmin.Client.GetStringAsync(Queue(), Ct)).Should().NotContain(application.Id.ToString(), "a member is no applicant");
        (await WaitingAsync(s.Target)).Should().Be(0, "a member is not Waiting");

        await SaveCommunityRowsAsync(s.SysAdmin, open, CommunityItem(s.Target.Id, "None", null));

        (await s.SysAdmin.Client.GetStringAsync(Queue(), Ct)).Should().Contain(application.Id.ToString(), "without a row the application is pending again");
        (await WaitingAsync(s.Target)).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDeltaList_ShowsEveryEffectiveMember_InheritedRowsReadOnlyExceptBanAndModerator()
    {
        var s = await SceneAsync();
        foreach (var person in new[] { s.Member, s.Target, s.Moderator })
        {
            await _factory.AddMembershipAsync(s.Community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await _factory.AssignModeratorAsync(s.Delta.Id, s.Moderator.Id, Ct);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var byAdmin = await ListAsync(s.CommunityAdmin, s.Delta, new { pageSize = 100 });
        var byModerator = await ListAsync(s.Moderator, s.Delta, new { pageSize = 100 });

        byAdmin.Total.Should().Be(5, "the community admin, member and target through the community, the moderator and the added outsider as rows");
        var inherited = byAdmin.Items.Where(i => i.GetProperty("inherited").GetBoolean()).ToList();
        inherited.Select(i => i.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([s.CommunityAdmin.Id, s.Member.Id, s.Target.Id]);
        inherited.Should().OnlyContain(i => i.GetProperty("role").GetString() == "Member" && !i.GetProperty("canEditConsultant").GetBoolean());
        Allowed(byAdmin.Items, s.Member.Id).Should().BeEquivalentTo("Moderator", "Banned");
        Allowed(byModerator.Items, s.Member.Id).Should().BeEquivalentTo(["Banned"], "a moderator may ban an inherited member, not appoint");
        Allowed(byAdmin.Items, s.Outsider.Id).Should().BeEquivalentTo("None", "Moderator", "Banned");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDeltaList_PagingSearchAndFilterCoverTheFullList()
    {
        var s = await SceneAsync();
        foreach (var person in new[] { s.Member, s.Target, s.Moderator })
        {
            await _factory.AddMembershipAsync(s.Community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Member"));
        var firstPage = await ListAsync(s.CommunityAdmin, s.Delta, new { pageSize = 2, page = 1, sort = "name" });
        var secondPage = await ListAsync(s.CommunityAdmin, s.Delta, new { pageSize = 2, page = 2, sort = "name" });
        var onlyInherited = await ListAsync(s.CommunityAdmin, s.Delta, new { filter = "inherited" });
        var members = await ListAsync(s.CommunityAdmin, s.Delta, new { filter = "member" });
        var search = await ListAsync(s.CommunityAdmin, s.Delta, new { search = s.Target.UserName.ToUpperInvariant() });

        firstPage.Total.Should().Be(5);
        firstPage.Items.Concat(secondPage.Items).Select(i => i.GetProperty("userId").GetGuid()).Should().OnlyHaveUniqueItems().And.HaveCount(4, "two pages of two of five");
        onlyInherited.Total.Should().Be(4);
        members.Total.Should().Be(5, "inherited members and the explicit Member row");
        search.Items.Should().ContainSingle().Which.GetProperty("userId").GetGuid().Should().Be(s.Target.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritedRow_ModeratorBans_CreatesTheBannedRow_NotAppoint_StaleCheckUsesAbsent()
    {
        var s = await SceneAsync();
        foreach (var person in new[] { s.Member, s.Target, s.Moderator })
        {
            await _factory.AddMembershipAsync(s.Community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await _factory.AssignModeratorAsync(s.Delta.Id, s.Moderator.Id, Ct);

        var appoint = await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Target.Id, "Moderator"));
        var staleClaim = await SaveGroupRowsAsync(s.Moderator, s.Delta, WithExpected(Item(s.Target.Id, "Banned", reason: "Spam"), "Member"));
        var ban = await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Target.Id, "Banned", reason: "Spam"));

        appoint.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await staleClaim.ProblemCodeAsync(Ct)).Should().Be("Membership.Stale", "an inherited row has no row yet: absent");
        ban.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowAsync(s.Delta.Id, s.Target.Id))!.Role.Should().Be(GroupRole.Banned);
        (await ListMineAsync(s.Target)).Should().NotContain(s.Delta.Id);
        var list = await ListAsync(s.CommunityAdmin, s.Delta, new { pageSize = 100 });
        list.Items.Single(i => i.GetProperty("userId").GetGuid() == s.Target.Id).GetProperty("inherited").GetBoolean().Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritedList_CommunityBannedMembersAreNotInherited_TheirRowIsReadOnly_AndOwnGroupsListNoInheritedRows()
    {
        var s = await SceneAsync();
        foreach (var person in new[] { s.Member, s.Target })
        {
            await _factory.AddMembershipAsync(s.Community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await _factory.AddGroupMemberAsync(s.Delta.Id, s.Target.Id, Ct);
        await SaveCommunityRowsAsync(s.CommunityAdmin, s.Community, CommunityItem(s.Target.Id, "Banned", "Spam"), CommunityItem(s.Member.Id, "Banned", "Spam"));

        var delta = await ListAsync(s.CommunityAdmin, s.Delta, new { pageSize = 100 });
        var own = await ListAsync(s.CommunityAdmin, s.Own, new { pageSize = 100 });

        var ids = delta.Items.Select(i => i.GetProperty("userId").GetGuid()).ToList();
        ids.Should().Contain(s.Target.Id, "the community-banned member with a row is listed, read-only").And.NotContain(s.Member.Id, "a community-banned member without a row is no effective member");
        var row = delta.Items.Single(i => i.GetProperty("userId").GetGuid() == s.Target.Id);
        row.GetProperty("bannedInCommunity").GetBoolean().Should().BeTrue();
        row.GetProperty("allowedRoles").GetArrayLength().Should().Be(0);
        own.Items.Should().OnlyContain(i => !i.GetProperty("inherited").GetBoolean());
        own.Total.Should().Be(2, "the moderator and the member of the Own group");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PureInheritList_ShowsTheCommunityMembers_ReadOnlyExceptModerator_NoBan()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Member.Id, CommunityRole.Member, Ct);

        var list = await ListAsync(s.CommunityAdmin, s.Inherit, new { pageSize = 100 });
        var ban = await SaveGroupRowsAsync(s.CommunityAdmin, s.Inherit, Item(s.Member.Id, "Banned", reason: "x"));

        list.Items.Should().ContainSingle(i => i.GetProperty("userId").GetGuid() == s.Member.Id && i.GetProperty("inherited").GetBoolean());
        Allowed(list.Items, s.Member.Id).Should().BeEquivalentTo("Moderator");
        (await ban.ProblemCodeAsync(Ct)).Should().Be("Group.MembersInherited");
    }

    // T3: in Inherit + delta a person of the community is a member through it. No Save makes a Member row for them (the group's and
    // the user view's, a lifted ban, a demoted moderator), the Add offers them as listed, and a moderator there has nothing to add.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDelta_NoMemberRowForAPersonOfTheCommunity_RefusedOnBothSaves_NotOfferedByAdd()
    {
        var s = await SceneAsync();
        foreach (var person in new[] { s.Member, s.Target, s.Moderator })
        {
            await _factory.AddMembershipAsync(s.Community.Id, person.Id, CommunityRole.Member, Ct);
        }

        await _factory.AssignModeratorAsync(s.Delta.Id, s.Moderator.Id, Ct);

        var byModerator = await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Target.Id, "Member"));
        var byAdmin = await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Target.Id, "Member"));
        var byUserView = await s.SysAdmin.Client.SendJsonAsync(
            HttpMethod.Put,
            $"/api/admin/users/{s.Target.Id}/group-memberships",
            new { items = new object[] { new { groupId = s.Delta.Id, role = "Member", expectedRole = (string?)null } } },
            Ct);

        (await byModerator.ProblemCodeAsync(Ct)).Should().Be("Group.MemberThroughCommunity");
        (await byAdmin.ProblemCodeAsync(Ct)).Should().Be("Group.MemberThroughCommunity");
        (await byUserView.ProblemCodeAsync(Ct)).Should().Be("Group.MemberThroughCommunity");
        (await RowAsync(s.Delta.Id, s.Target.Id)).Should().BeNull();

        var candidates = await (await s.CommunityAdmin.Client.PostAsJsonAsync($"/api/groups/{s.Delta.Id}/member-candidates", new { text = s.Target.UserName[..8] }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        candidates.EnumerateArray().Single(c => c.GetProperty("userId").GetGuid() == s.Target.Id).GetProperty("listed").GetBoolean().Should().BeTrue();
        var choices = await (await s.SysAdmin.Client.PostAsJsonAsync($"/api/admin/users/{s.Target.Id}/group-choices", new { text = s.Delta.Name }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        choices.EnumerateArray().Single(c => c.GetProperty("groupId").GetGuid() == s.Delta.Id).GetProperty("listed").GetBoolean().Should().BeTrue();
        var page = await (await Search(s.Moderator, $"/api/groups/{s.Delta.Id}/member-rows/search", new { })).Content.ReadFromJsonAsync<JsonElement>(Ct);
        page.GetProperty("canAdd").GetBoolean().Should().BeFalse("a moderator of an Inherit + delta group adds only people of the community, who are members already");

        await _factory.BanGroupMemberAsync(s.Delta.Id, s.Target.Id, "Spam", Ct);
        (await RolesOfAsync(s.CommunityAdmin, s.Delta, s.Target.Id)).Should().BeEquivalentTo("None", "Moderator");
        (await (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Target.Id, "Member"))).ProblemCodeAsync(Ct)).Should().Be("Group.MemberThroughCommunity", "a lifted ban removes the row");
        (await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Target.Id, "None"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ListMineAsync(s.Target)).Should().Contain(s.Delta.Id, "a member through the community again");

        await _factory.AssignModeratorAsync(s.Delta.Id, s.Member.Id, Ct);
        (await (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Member.Id, "Member"))).ProblemCodeAsync(Ct)).Should().Be("Group.MemberThroughCommunity");
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Member.Id, "None"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowAsync(s.Delta.Id, s.Member.Id)).Should().BeNull("unassigning removes the row of a person of the community");
        (await ListMineAsync(s.Member)).Should().Contain(s.Delta.Id);
    }

    // Outsiders in Inherit + delta stay the admins' (decision 1): an admin adds one, and a demoted outsider moderator keeps a Member row.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task InheritDelta_Outsider_AddedByAnAdmin_NotByAModerator_DemotedKeepsAMemberRow()
    {
        var s = await SceneAsync();
        await _factory.AddMembershipAsync(s.Community.Id, s.Moderator.Id, CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(s.Delta.Id, s.Moderator.Id, Ct);

        (await SaveGroupRowsAsync(s.Moderator, s.Delta, Item(s.Outsider.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Moderator"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await SaveGroupRowsAsync(s.CommunityAdmin, s.Delta, Item(s.Outsider.Id, "Member"))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RowAsync(s.Delta.Id, s.Outsider.Id))!.Role.Should().Be(GroupRole.Member);
        (await ListMineAsync(s.Outsider)).Should().Contain(s.Delta.Id);
    }

    private async Task<(List<JsonElement> Items, int Total)> ListAsync(Person caller, Group group, object body)
    {
        var response = await Search(caller, $"/api/groups/{group.Id}/member-rows/search", body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (json.GetProperty("items").EnumerateArray().ToList(), json.GetProperty("totalCount").GetInt32());
    }

    private static List<string> Allowed(List<JsonElement> items, Guid userId) =>
        items.Single(i => i.GetProperty("userId").GetGuid() == userId).GetProperty("allowedRoles").EnumerateArray().Select(r => r.GetString()!).ToList();

    private async Task<int> WaitingAsync(Person person) =>
        (await person.Client.GetFromJsonAsync<JsonElement>("/api/account/me", Ct)).GetProperty("pendingApplications").GetArrayLength();

    private async Task<int> MemberCountAsync(Scene s, Group group)
    {
        var response = await s.CommunityAdmin.Client.GetAsync($"/api/groups/{group.Id}", Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("memberCount").GetInt32();
    }

    private async Task<List<Guid>> ListMineAsync(Person person)
    {
        var list = await person.Client.GetFromJsonAsync<JsonElement>("/api/groups", Ct);
        return list.EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).ToList();
    }

    private async Task<List<string>> RolesOfAsync(Person caller, Group group, Guid userId)
    {
        var response = await Search(caller, $"/api/groups/{group.Id}/member-rows/search", new { pageSize = 100 });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");
        var row = items.EnumerateArray().First(i => i.GetProperty("userId").GetGuid() == userId);
        return row.GetProperty("allowedRoles").EnumerateArray().Select(r => r.GetString()!).ToList();
    }

    private static async Task<List<Guid>> Ids(HttpResponseMessage response, string property)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("items");
        return items.EnumerateArray().Select(i => i.GetProperty(property).GetGuid()).ToList();
    }

    private static Task<HttpResponseMessage> Search(Person caller, string url, object body) => caller.Client.PostAsJsonAsync(url, body, Ct);

    private static object Item(Guid userId, string? role, bool consultant = false, string? reason = null) => new { userId, role, consultant, banReason = reason };

    private static object CommunityItem(Guid userId, string? role, string? reason) => new { userId, role, banReason = reason };

    // A client sends the state it loaded with every item; these helpers load it from the database unless the test names it
    // (WithExpected), so a test says what it changes and not what it saw.
    private async Task<HttpResponseMessage> SaveGroupRowsAsync(Person caller, Group group, params object[] items)
    {
        var nodes = new List<JsonNode?>();
        foreach (var item in items)
        {
            var node = JsonSerializer.SerializeToNode(item)!.AsObject();
            if (!node.ContainsKey("expectedRole"))
            {
                var row = await RowAsync(group.Id, node["userId"]!.GetValue<Guid>());
                node["expectedRole"] = row?.Role.ToString();
                node["expectedConsultant"] = row?.Consultant ?? false;
            }

            nodes.Add(node);
        }

        return await caller.Client.SendJsonAsync(HttpMethod.Put, $"/api/groups/{group.Id}/member-rows", new { items = nodes }, Ct);
    }

    private async Task<HttpResponseMessage> SaveCommunityRowsAsync(Person caller, Community community, params object[] items)
    {
        var nodes = new List<JsonNode?>();
        foreach (var item in items)
        {
            var node = JsonSerializer.SerializeToNode(item)!.AsObject();
            if (!node.ContainsKey("expectedRole"))
            {
                node["expectedRole"] = (await MembershipRowAsync(community.Id, node["userId"]!.GetValue<Guid>()))?.Role.ToString();
            }

            nodes.Add(node);
        }

        return await caller.Client.SendJsonAsync(HttpMethod.Put, $"/api/communities/{community.Id}/member-rows", new { items = nodes }, Ct);
    }

    private static object WithExpected(object item, string? role, bool consultant = false)
    {
        var node = JsonSerializer.SerializeToNode(item)!.AsObject();
        node["expectedRole"] = role;
        node["expectedConsultant"] = consultant;
        return node;
    }

    private Task<GroupMember?> RowAsync(Guid groupId, Guid userId) =>
        _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleOrDefaultAsync(m => m.GroupId == groupId && m.UserId == userId, Ct));

    private Task<CommunityMembership?> MembershipRowAsync(Guid communityId, Guid userId) => _factory.MembershipAsync(communityId, userId, Ct);

    private Task<List<CommunityRole>> MembershipRolesAsync(Guid userId, Guid communityId) =>
        _factory.WithDbContextAsync(db => db.CommunityMemberships.Where(m => m.UserId == userId && m.CommunityId == communityId).Select(m => m.Role).ToListAsync(Ct));

    private Task<List<iPath.Domain.Audit.AuditLogEntry>> GroupAuditAsync(Guid groupId) =>
        _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectType == "Group" && e.ObjectId == groupId.ToString()).ToListAsync(Ct));

    private Task SetConsultantAvailableAsync(Guid userId) => _factory.SaveAsync(
        db =>
        {
            var profile = db.UserProfiles.Single(p => p.Id == userId);
            profile.Update(profile.ToValues() with { IsConsultant = true });
        },
        Ct);

    private async Task<Scene> SceneAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Grid community");
        var own = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var inherit = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var delta = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.InheritDelta, Ct);
        async Task<Person> PersonAsync(string prefix, params string[] roles)
        {
            var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles);
            return new Person(client, account.Id, account.UserName);
        }

        var sysAdmin = await PersonAsync("mg-sys", Application.Accounts.Roles.Admin);
        var communityAdmin = await PersonAsync("mg-cadmin");
        var moderator = await PersonAsync("mg-mod");
        var member = await PersonAsync("mg-member");
        var target = await PersonAsync("mg-target");
        var outsider = await PersonAsync("mg-outsider");
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        await _factory.AddGroupMemberAsync(own.Id, moderator.Id, Ct);
        await _factory.AssignModeratorAsync(own.Id, moderator.Id, Ct);
        await _factory.AddGroupMemberAsync(own.Id, member.Id, Ct);
        return new Scene(community, own, inherit, delta, sysAdmin, communityAdmin, moderator, member, target, outsider);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteMembershipGridTests(SqliteApiFactory factory) : MembershipGridTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresMembershipGridTests(PostgresApiFactory factory) : MembershipGridTests(factory), IClassFixture<PostgresApiFactory>;
