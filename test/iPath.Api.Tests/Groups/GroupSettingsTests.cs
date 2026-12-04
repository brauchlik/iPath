using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Groups;

// UI P3: the group's settings, all on one rule (Permission.EditGroupSettings: the group's moderators, the home community's
// admins, the system admin; members 403, whoever does not see the group 404): the description and the blind opinions
// setting (Never, Optional, Default). The setting pre-fills new cases and changes no existing case; Never waits until no case
// of the group has blind opinions on. Break checks: let a member change settings (the rule's role rows turn red); let a
// moderator of another group change them (the "other group" tests turn red); let Never through with blind cases (the
// refusal test turns red); apply the setting to existing cases (the unchanged-cases test turns red).
public abstract class GroupSettingsTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.Member, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task GroupSettings_ByRole_OneRuleForEverySetting(D1Role role, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var blind = await SetModeAsync(scene, role, group, "Default");
        var description = await SetDescriptionAsync(scene, role, group, "A short description.");

        blind.StatusCode.Should().Be(expected, await blind.Content.ReadAsStringAsync(Ct));
        description.StatusCode.Should().Be(expected, await description.Content.ReadAsStringAsync(Ct));
        var seen = await GroupAsync(scene, D1Role.SystemAdmin, group);
        seen.BlindOpinions.Should().Be(expected == HttpStatusCode.OK ? BlindOpinionsMode.Default : BlindOpinionsMode.Optional);
        seen.Description.Should().Be(expected == HttpStatusCode.OK ? "A short description." : null);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettings_ModeratorOfAnotherGroup_Gets403()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);

        var blind = await SetModeAsync(scene, D1Role.Moderator, group.Id, "Default");
        var description = await SetDescriptionAsync(scene, D1Role.Moderator, group.Id, "Not mine.");

        blind.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        description.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettings_ModeratorWhoIsNoMember_MayChangeThem()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "Settings own");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("settingsmod", Ct);
        await _factory.AssignModeratorAsync(group.Id, account.Id, Ct);

        var response = await client.PutAsJsonAsync($"/api/groups/{group.Id}/blind-opinions", new { mode = "Never" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        scene.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewGroup_StartsOptional()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        (await GroupAsync(scene, D1Role.Member, group)).BlindOpinions.Should().Be(BlindOpinionsMode.Optional);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindOpinions_UnknownMode_Is400()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await SetModeAsync(scene, D1Role.CommunityAdmin, group, "Always");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.UnknownBlindMode");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindOpinions_ModeIsAnyCase_AndAudited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        (await SetModeAsync(scene, D1Role.Moderator, group, "default")).StatusCode.Should().Be(HttpStatusCode.OK);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.GroupObjectType && e.ObjectId == group.ToString() && e.Action == "BlindOpinionsChanged")
            .ToListAsync(Ct));
        var payload = entries.Should().ContainSingle().Which.Payload;
        payload.Should().Contain("\"Old\":\"Optional\"").And.Contain("\"New\":\"Default\"");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Description_TooLongBlankAndSet()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var tooLong = await SetDescriptionAsync(scene, D1Role.Moderator, group, new string('x', Group.DescriptionMaxLength + 1));
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooLong.ProblemCodeAsync(Ct)).Should().Be("Group.DescriptionLength");

        (await SetDescriptionAsync(scene, D1Role.Moderator, group, "  Two lines at most.  ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, D1Role.Member, group)).Description.Should().Be("Two lines at most.");

        (await SetDescriptionAsync(scene, D1Role.Moderator, group, "   ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, D1Role.Member, group)).Description.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(BlindOpinionsMode.Default, null, true)]
    [InlineData(BlindOpinionsMode.Optional, null, false)]
    [InlineData(BlindOpinionsMode.Never, null, false)]
    [InlineData(BlindOpinionsMode.Default, false, false)]
    [InlineData(BlindOpinionsMode.Optional, true, true)]
    public async Task StartCase_GroupSetting_PreFillsTheCaseAndAnExplicitValueWins(BlindOpinionsMode mode, bool? explicitValue, bool expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, mode);

        var response = await StartAsync(scene, group, explicitValue);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var started = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        (await scene.DetailsAsync(D1Role.Owner, started.Id, Ct)).BlindOpinions.Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task StartCase_ExplicitOnInANeverGroup_Conflicts()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, BlindOpinionsMode.Never);

        var response = await StartAsync(scene, group, true);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.BlindOpinionsNotOffered");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditCase_SwitchOnInANeverGroup_Conflicts_AndCanSaysNo()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, BlindOpinionsMode.Never);
        var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: "Never case");

        var response = await scene.Clients[D1Role.Owner].PutAsJsonAsync(
            $"/api/cases/{@case.Id}",
            new { version = @case.Version, title = "Never case", accessionNo = "T-1", caseType = "Histology", blindOpinions = true },
            Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.BlindOpinionsNotOffered");
        var details = await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct);
        details.Can.ChangeBlindOpinions.Should().BeFalse();
        details.BlindOpinions.Should().BeFalse();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(BlindOpinionsMode.Optional, true)]
    [InlineData(BlindOpinionsMode.Default, true)]
    public async Task CaseDetails_GroupOffersTheSwitch_CanSaysYesToEditors(BlindOpinionsMode mode, bool expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, mode);
        var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);

        (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).Can.ChangeBlindOpinions.Should().Be(expected);
        (await scene.DetailsAsync(D1Role.Member, @case.Id, Ct)).Can.ChangeBlindOpinions.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Setting_ChangesNoExistingCase()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, BlindOpinionsMode.Optional);
        var blind = await BlindCaseAsync(scene, group);
        var plain = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);

        (await SetModeAsync(scene, D1Role.CommunityAdmin, group, "Default")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.DetailsAsync(D1Role.Owner, blind, Ct)).BlindOpinions.Should().BeTrue();
        (await scene.DetailsAsync(D1Role.Owner, plain.Id, Ct)).BlindOpinions.Should().BeFalse();

        (await SetModeAsync(scene, D1Role.CommunityAdmin, group, "Optional")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.DetailsAsync(D1Role.Owner, blind, Ct)).BlindOpinions.Should().BeTrue();
        (await scene.DetailsAsync(D1Role.Owner, plain.Id, Ct)).BlindOpinions.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Never_WhileBlindCasesExist_IsRefusedWithTheCount_AndAllowedOnceNoneIsLeft()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, BlindOpinionsMode.Optional);
        var first = await BlindCaseAsync(scene, group);
        var second = await BlindCaseAsync(scene, group);

        var refused = await SetModeAsync(scene, D1Role.Moderator, group, "Never");

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Group.BlindCasesExist");
        var body = await refused.Content.ReadAsStringAsync(Ct);
        body.Should().Contain("2 cases").And.Contain("\"count\":2");
        (await GroupAsync(scene, D1Role.Member, group)).BlindOpinions.Should().Be(BlindOpinionsMode.Optional);

        foreach (var id in new[] { first, second })
        {
            var details = await scene.DetailsAsync(D1Role.Owner, id, Ct);
            var off = await scene.Clients[D1Role.Owner].PutAsJsonAsync(
                $"/api/cases/{id}",
                new { version = details.Version, title = details.Title, accessionNo = details.AccessionNo, caseType = details.CaseType, blindOpinions = false },
                Ct);
            off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        }

        (await SetModeAsync(scene, D1Role.Moderator, group, "Never")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, D1Role.Member, group)).BlindOpinions.Should().Be(BlindOpinionsMode.Never);
    }

    // The enum's default is Never: inserting Never must store Never (no database default may turn it into Optional).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Group_CreatedAsNever_StoresNever()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = Group.Create(Guid.CreateVersion7(), scene.Home, $"Never {Guid.NewGuid():N}", GroupMembershipMode.Own, null, _factory.Time.GetUtcNow()).Value;
        group.SetBlindOpinions(BlindOpinionsMode.Never, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.Groups.Add(group), Ct);

        var stored = await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().Where(g => g.Id == group.Id).Select(g => g.BlindOpinions).SingleAsync(Ct));

        stored.Should().Be(BlindOpinionsMode.Never);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettings_BannedModerator_Gets403()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "Settings banned");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("settingsbanned", Ct);
        await _factory.AssignModeratorAsync(group.Id, account.Id, Ct);
        await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Banned);

        var response = await client.PutAsJsonAsync($"/api/groups/{group.Id}/blind-opinions", new { mode = "Default" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        scene.Should().NotBeNull();
    }

    // A community the group is only linked into is no home community: its admin does not even see the group.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupSettings_AdminOfACommunityTheGroupIsOnlyLinkedInto_Gets404()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var linked = await _factory.CreateCommunityAsync(Ct, "Settings linked");
        var group = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);
        await _factory.SaveAsync(db => db.GroupCommunityLinks.Add(GroupCommunityLink.Link(Guid.CreateVersion7(), group.Id, linked.Id)), Ct);
        var (client, account) = await _factory.SignedInClientAsync("settingslinked", Ct);
        await _factory.AddMembershipAsync(linked.Id, account.Id, iPath.Domain.Communities.CommunityRole.Admin, Ct);

        var blind = await client.PutAsJsonAsync($"/api/groups/{group.Id}/blind-opinions", new { mode = "Default" }, Ct);
        var description = await client.PutAsJsonAsync($"/api/groups/{group.Id}/description", new { description = "Linked." }, Ct);

        blind.StatusCode.Should().Be(HttpStatusCode.NotFound);
        description.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(2000, HttpStatusCode.OK)]
    [InlineData(2001, HttpStatusCode.BadRequest)]
    public async Task Description_ExactlyTheMaximumIsAllowed_OneMoreIsNot(int length, HttpStatusCode expected)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await SetDescriptionAsync(scene, D1Role.Moderator, group, new string('x', length));

        response.StatusCode.Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    // I1 fix round: the two-line limit is gone (imported descriptions have many lines); only the length is capped.
    public async Task Description_ControlCharactersAreDropped_LineBreaksKept()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        (await SetDescriptionAsync(scene, D1Role.Moderator, group, "  Line one\u0007\r\nline two\u0000  ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, D1Role.Member, group)).Description.Should().Be("Line one\nline two");

        (await SetDescriptionAsync(scene, D1Role.Moderator, group, "One\nTwo\nThree")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, D1Role.Member, group)).Description.Should().Be("One\nTwo\nThree");
    }

    // A case that is still on in a Never group (a legacy flag, say) can always be switched off, and not on again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NeverGroup_CaseStillOn_CanBeSwitchedOffOnly()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await GroupWithModeAsync(scene, BlindOpinionsMode.Never);
        var id = await BlindCaseAsync(scene, group);
        var details = await scene.DetailsAsync(D1Role.Owner, id, Ct);
        details.Can.ChangeBlindOpinions.Should().BeTrue();

        Task<HttpResponseMessage> Edit(int version, bool blind) => scene.Clients[D1Role.Owner].PutAsJsonAsync(
            $"/api/cases/{id}", new { version, title = details.Title, accessionNo = details.AccessionNo, caseType = details.CaseType, blindOpinions = blind }, Ct);
        var off = await Edit(details.Version, false);
        off.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await scene.DetailsAsync(D1Role.Owner, id, Ct);
        after.Can.ChangeBlindOpinions.Should().BeFalse();

        var on = await Edit(after.Version, true);

        on.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await on.ProblemCodeAsync(Ct)).Should().Be("Case.BlindOpinionsNotOffered");
    }

    // Switching a case on and setting Never both touch the group's version: of two overlapping saves one fails.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupVersion_TwoOverlappingChanges_TheSecondSaveFails()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var id = await scene.NewGroupAsync(_factory, Ct);
        await using var first = _factory.Services.CreateAsyncScope();
        await using var second = _factory.Services.CreateAsyncScope();
        var firstDb = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<AppDbContext>();
        var one = await firstDb.Groups.SingleAsync(g => g.Id == id, Ct);
        var two = await secondDb.Groups.SingleAsync(g => g.Id == id, Ct);
        one.Touch();
        await firstDb.SaveChangesAsync(Ct);
        two.SetBlindOpinions(BlindOpinionsMode.Never, _factory.Time.GetUtcNow());

        var act = () => secondDb.SaveChangesAsync(Ct);

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    // The same through HTTP: whatever the interleaving, the group never ends up Never with a blind case, and every answer is a
    // clean 200 or 409.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NeverAndSwitchOn_InParallel_NeverLeaveABlindCaseInANeverGroup()
    {
        var scene = await D1Scene.OfAsync(_factory);
        for (var round = 0; round < 4; round++)
        {
            var group = await scene.NewGroupAsync(_factory, Ct);
            var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct, title: "Race case");

            var never = SetModeAsync(scene, D1Role.CommunityAdmin, group, "Never");
            var on = scene.Clients[D1Role.Owner].PutAsJsonAsync(
                $"/api/cases/{@case.Id}", new { version = @case.Version, title = "Race case", accessionNo = "T-1", caseType = "Histology", blindOpinions = true }, Ct);
            var answers = await Task.WhenAll(never, on);

            answers.Select(a => a.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.OK || s == HttpStatusCode.Conflict);
            var mode = (await GroupAsync(scene, D1Role.SystemAdmin, group)).BlindOpinions;
            var blind = (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).BlindOpinions;
            (mode == BlindOpinionsMode.Never && blind).Should().BeFalse("a Never group has no blind case");
        }
    }

    private async Task<Guid> GroupWithModeAsync(D1Scene scene, BlindOpinionsMode mode)
    {
        var group = await scene.NewGroupAsync(_factory, Ct);
        if (mode != BlindOpinionsMode.Optional)
        {
            (await SetModeAsync(scene, D1Role.SystemAdmin, group, mode.ToString())).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return group;
    }

    private async Task<Guid> BlindCaseAsync(D1Scene scene, Guid group)
    {
        var @case = await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        return @case.Id;
    }

    private static Task<HttpResponseMessage> StartAsync(D1Scene scene, Guid group, bool? blind) =>
        scene.Clients[D1Role.Owner].PostAsJsonAsync($"/api/groups/{group}/cases", new { title = "Setting case", blindOpinions = blind }, Ct);

    private static Task<HttpResponseMessage> SetModeAsync(D1Scene scene, D1Role role, Guid group, string mode) =>
        scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/blind-opinions", new { mode }, Ct);

    private static Task<HttpResponseMessage> SetDescriptionAsync(D1Scene scene, D1Role role, Guid group, string description) =>
        scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/description", new { description }, Ct);

    private static async Task<GroupDto> GroupAsync(D1Scene scene, D1Role role, Guid group) =>
        (await scene.Clients[role].GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupSettingsTests(SqliteApiFactory factory) : GroupSettingsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupSettingsTests(PostgresApiFactory factory) : GroupSettingsTests(factory), IClassFixture<PostgresApiFactory>;
