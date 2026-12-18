using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Application.Groups;
using iPath.Domain.Groups;
using iPath.Domain.Mail;
using iPath.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Groups;

// CFIELD1: "show case type" and "show subtitle". Community: on or off (default on); group: inherit, on or off (default inherit). The group DTO carries the effective values,
// the group settings the own ones. A switch only changes what the forms offer: the server takes a value that is sent anyway, and the NOTIF2 case-type filter lets every case
// pass where the case type is hidden.
public abstract class CaseFieldSettingsTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = 60_000)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Effective_TheGroupsOwnValueCounts_ElseTheCommunitys(bool? group, bool community, bool expected) =>
        CaseFieldSetting.Effective(group, community).Should().Be(expected);

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_DefaultOn_AdminSwitchesEach_VersionMoves_StaleIs409_Audited_GroupDtoCarriesTheEffectiveValues()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "cfield-comm");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[D1Role.CommunityAdmin], Domain.Communities.CommunityRole.Admin, Ct);
        var admin = scene.Clients[D1Role.CommunityAdmin];

        var before = await ReadAsync(admin, community.Id);
        before.ShowCaseType.Should().Be(true);
        before.ShowSubtitle.Should().Be(true);
        var dto = await GroupAsync(scene, group.Id);
        dto.Should().BeEquivalentTo(new { ShowCaseType = true, ShowSubtitle = true });

        var off = await PutAsync(admin, community.Id, before, before.Version, showCaseType: false);
        off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        var answer = (await off.Content.ReadFromJsonAsync<CommunityDto>(JsonOptions, Ct))!;
        answer.Should().BeEquivalentTo(new { ShowCaseType = false, ShowSubtitle = true, Version = before.Version + 1 });
        (await GroupAsync(scene, group.Id)).Should().BeEquivalentTo(new { ShowCaseType = false, ShowSubtitle = true }, "a group that inherits follows the community");

        var stale = await PutAsync(admin, community.Id, before, before.Version, showSubtitle: false);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");

        var current = await ReadAsync(admin, community.Id);
        (await PutAsync(admin, community.Id, current, current.Version)).StatusCode.Should().Be(HttpStatusCode.OK, "a request that leaves both out does not touch them");
        var both = await ReadAsync(admin, community.Id);
        both.Should().BeEquivalentTo(new { ShowCaseType = false, ShowSubtitle = true });
        (await PutAsync(admin, community.Id, both, both.Version, showSubtitle: false)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, group.Id)).Should().BeEquivalentTo(new { ShowCaseType = false, ShowSubtitle = false });

        var audit = await _factory.CommunityAuditAsync(community.Id, Ct);
        audit.Where(e => e.Payload.Contains("ShowCaseType")).Should().ContainSingle().Which.Payload.Should().Contain("\"New\":\"Off\"");
        audit.Where(e => e.Payload.Contains("ShowSubtitle")).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Group_InheritOnOff_EffectiveInTheGroupDto_OwnInTheSettings_ModeratorMaySet_InvalidAnd409_Audited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "cfield-group");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[D1Role.Moderator], Domain.Communities.CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(group.Id, scene.Ids[D1Role.Moderator], Ct);

        var read = await GroupAsync(scene, group.Id);
        read.CaseFields.Should().BeEquivalentTo(new CaseFieldSettingsDto(new InheritedSwitchDto(null, true, true), new InheritedSwitchDto(null, true, true)));

        var set = await PutAsync(scene, D1Role.Moderator, group.Id, new { showCaseType = "off", showSubtitle = "on" });
        set.StatusCode.Should().Be(HttpStatusCode.OK, await set.Content.ReadAsStringAsync(Ct));
        var settings = (await set.Content.ReadFromJsonAsync<GroupSettingsDto>(JsonOptions, Ct))!;
        settings.CaseFields.Should().BeEquivalentTo(new CaseFieldSettingsDto(new InheritedSwitchDto(false, false, true), new InheritedSwitchDto(true, true, true)));
        var dto = await GroupAsync(scene, group.Id);
        dto.Should().BeEquivalentTo(new { ShowCaseType = false, ShowSubtitle = true, Version = settings.Version });

        // Community off, group on: the group's own value counts. Group back to inherit: the community's.
        var admin = scene.Clients[D1Role.SystemAdmin];
        var comm = await ReadAsync(admin, community.Id);
        (await PutAsync(admin, community.Id, comm, comm.Version, showSubtitle: false)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, group.Id)).Should().BeEquivalentTo(new { ShowSubtitle = true });
        (await PutAsync(scene, D1Role.Moderator, group.Id, new { showSubtitle = "inherit" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var inherited = await GroupAsync(scene, group.Id);
        inherited.ShowSubtitle.Should().BeFalse();
        inherited.CaseFields!.ShowSubtitle.Should().Be(new InheritedSwitchDto(null, false, false));

        var invalid = await PutAsync(scene, D1Role.Moderator, group.Id, new { description = "Must not be saved.", showCaseType = "maybe" });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await invalid.ProblemCodeAsync(Ct)).Should().Be("Settings.CaseFieldInvalid");
        (await GroupAsync(scene, group.Id)).Description.Should().BeNull("a refused request saves nothing");

        var stale = await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/groups/{group.Id}/settings", new { version = inherited.Version - 1, showCaseType = "on" }, Ct);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == DomainEventMappings.GroupObjectType && e.ObjectId == group.Id.ToString() && e.Action == "CaseFieldChanged").ToListAsync(Ct));
        audit.Should().HaveCount(3).And.OnlyContain(e => e.Payload.Contains("Old") && e.Payload.Contains("New"));
    }

    // Hidden fields are only hidden in the forms: a client that sends a case type and a subtitle anyway (mobile app, API) is not refused and nothing is rewritten; creating without
    // a case type works (the server stores none).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CreateAndEdit_WithBothFieldsOff_AValueThatIsSentIsAcceptedAsIs_NoneSentIsNone_TheCaseDtoSaysWhatIsShown()
    {
        var s = await SceneAsync("cf-case");
        await _factory.SaveAsync(db =>
        {
            var group = db.Groups.Single(g => g.Id == s.Group);
            group.SetShowCaseType(false, _factory.Time.GetUtcNow());
            group.SetShowSubtitle(false, _factory.Time.GetUtcNow());
        }, Ct);

        var with = await s.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title = "With values", subtitle = "A subtitle", caseType = "biopsy", bodySiteCode = "C92.0" }, Ct);
        with.StatusCode.Should().Be(HttpStatusCode.Created, await with.Content.ReadAsStringAsync(Ct));
        var createdId = (await with.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(JsonOptions, Ct))!["id"]!.GetValue<Guid>();
        var created = (await s.Client.GetFromJsonAsync<CaseDto>($"/api/cases/{createdId}", JsonOptions, Ct))!;
        created.Should().BeEquivalentTo(new { Subtitle = "A subtitle", CaseType = "biopsy", ShowCaseType = false, ShowSubtitle = false });

        var edited = await s.Client.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title = "Edited", caseType = "cytology", subtitle = "Another" }, Ct);
        edited.StatusCode.Should().Be(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync(Ct));
        var shown = (await s.Client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;
        shown.Should().BeEquivalentTo(new { Title = "Edited", Subtitle = "Another", CaseType = "cytology" }, "saved values stay and the case view still returns them");

        var without = await s.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title = "Without values", bodySiteCode = "C92.0" }, Ct);
        without.StatusCode.Should().Be(HttpStatusCode.Created, await without.Content.ReadAsStringAsync(Ct));
        var withoutId = (await without.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(JsonOptions, Ct))!["id"]!.GetValue<Guid>();
        (await s.Client.GetFromJsonAsync<CaseDto>($"/api/cases/{withoutId}", JsonOptions, Ct))!.Should().BeEquivalentTo(new { Subtitle = (string?)null, CaseType = (string?)null });
    }

    // NOTIF2: a person's case-type filter ("cytology") does not pass a case without a case type while the group shows the case type; once the group hides it there is nothing to
    // filter on, so the case passes (bell row and mail). The body-site filter is untouched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCase_TheCaseTypeFilterLetsEveryCasePass_WhereTheCaseTypeIsHidden()
    {
        var s = await SceneAsync("cf-notif");
        var (client, person) = await _factory.SignedInClientAsync("cf-notif-member", Ct);
        await _factory.AddGroupMemberAsync(s.Group, person.Id, Ct);
        (await client.PutAsJsonAsync("/api/users/me/notification-settings", new { caseTypes = new[] { "cytology" }, emailNewCases = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await PublishAsync(s, "Shown");
        (await CountsAsync(person)).Should().Be((0, 0), "the filter needs a case type and the case has none");

        await _factory.SaveAsync(db => db.Groups.Single(g => g.Id == s.Group).SetShowCaseType(false, _factory.Time.GetUtcNow()), Ct);
        await PublishAsync(s, "Hidden");
        (await CountsAsync(person)).Should().Be((1, 1), "the group hides the case type, so the case-type filter lets the case pass");
    }

    private async Task<(int Bell, int Mail)> CountsAsync(TestAccount person) =>
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.OwnerId == person.Id, Ct)),
         await _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().CountAsync(m => m.TemplateName == NewCaseMail.Name && m.Recipient == person.Email, Ct)));

    private async Task PublishAsync(Scene s, string title)
    {
        var created = await s.Client.PostAsJsonAsync($"/api/groups/{s.Group}/cases", new { title, bodySiteCode = "C92.0" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var body = (await created.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>(JsonOptions, Ct))!;
        var published = await s.Client.PostAsJsonAsync($"/api/cases/{body["id"]!.GetValue<Guid>()}/publish", new { version = body["version"]!.GetValue<int>() }, Ct);
        published.StatusCode.Should().Be(HttpStatusCode.OK, await published.Content.ReadAsStringAsync(Ct));
    }

    private sealed record Scene(Guid Group, HttpClient Client);

    private async Task<Scene> SceneAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync(prefix + "-pub", Ct);
        await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        return new Scene(group.Id, client);
    }

    private async Task<HttpResponseMessage> PutAsync(D1Scene scene, D1Role role, Guid group, object body)
    {
        var version = (await GroupAsync(scene, group)).Version;
        var node = System.Text.Json.JsonSerializer.SerializeToNode(body)!.AsObject();
        node["version"] = version;
        return await scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/settings", node, Ct);
    }

    private async Task<GroupDto> GroupAsync(D1Scene scene, Guid group) =>
        (await scene.Clients[D1Role.SystemAdmin].GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;

    private static async Task<CommunityDto> ReadAsync(HttpClient client, Guid community) =>
        (await client.GetFromJsonAsync<CommunityDto>($"/api/communities/{community}", JsonOptions, Ct))!;

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid community, CommunityDto read, int version, bool? showCaseType = null, bool? showSubtitle = null) =>
        client.PutAsJsonAsync(
            $"/api/communities/{community}",
            new
            {
                version,
                name = read.Name,
                description = read.Description,
                slug = read.Slug,
                portalText = read.PortalText,
                acceptsRegistrations = read.AcceptsRegistrations,
                commentGraceMinutes = read.CommentGraceMinutes,
                storageProfile = read.StorageProfile,
                showCaseType,
                showSubtitle,
            },
            Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseFieldSettingsTests(SqliteApiFactory factory) : CaseFieldSettingsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseFieldSettingsTests(PostgresApiFactory factory) : CaseFieldSettingsTests(factory), IClassFixture<PostgresApiFactory>;
