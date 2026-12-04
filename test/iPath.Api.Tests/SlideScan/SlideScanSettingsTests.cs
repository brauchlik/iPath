using System.Net;
using System.Net.Http.Json;
using iPath.Application.Audit;
using iPath.Application.Communities;
using iPath.Application.Groups;
using iPath.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.SlideScan;

// WSI1: who may switch Slide Scan upload, and how. The community's value is On or Off (default Off); the group's is Inherit, On or Off (default Inherit). System admins and the community's admins set the
// community's; a group's moderators may only take it away from the group (Inherit or Off, never On, never a change that raises the effective value), the community's admins and system admins set all three.
// Both ride on the settings request that carries the version (409 for a stale page). The upload gate itself is SlideScanUploadTests.
public abstract class SlideScanSettingsTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Community_DefaultOff_AdminsSwitchIt_TheVersionMoves_AStalePageIs409_OthersAre403_Audited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var fresh = await _factory.CreateCommunityAsync(Ct, "wsi-settings");
        await _factory.AddMembershipAsync(fresh.Id, scene.Ids[D1Role.CommunityAdmin], Domain.Communities.CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(fresh.Id, scene.Ids[D1Role.Member], Domain.Communities.CommunityRole.Member, Ct);
        var admin = scene.Clients[D1Role.CommunityAdmin];
        var before = await ReadAsync(admin, fresh.Id);
        before.SlideScanUpload.Should().Be(false, "a new community starts off (an absent property reads as off)");

        foreach (var role in new[] { D1Role.Member, D1Role.OtherCommunityAdmin })
        {
            var refused = await PutAsync(scene.Clients[role], fresh.Id, before, before.Version, slideScan: true);
            refused.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        }

        (await ReadAsync(admin, fresh.Id)).SlideScanUpload.Should().Be(false);

        var on = await PutAsync(admin, fresh.Id, before, before.Version, slideScan: true);
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        var answer = (await on.Content.ReadFromJsonAsync<CommunityDto>(JsonOptions, Ct))!;
        answer.SlideScanUpload.Should().Be(true);
        answer.Version.Should().Be(before.Version + 1, "the version moves like any settings save");

        var stale = await PutAsync(scene.Clients[D1Role.SystemAdmin], fresh.Id, before, before.Version, slideScan: false);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync(Ct));
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
        (await ReadAsync(admin, fresh.Id)).SlideScanUpload.Should().Be(true);

        var current = await ReadAsync(admin, fresh.Id);
        (await PutAsync(admin, fresh.Id, current, current.Version, slideScan: null)).StatusCode.Should().Be(HttpStatusCode.OK, "a request that leaves the field out does not touch it");
        (await ReadAsync(admin, fresh.Id)).SlideScanUpload.Should().Be(true);
        var off = await PutAsync(scene.Clients[D1Role.SystemAdmin], fresh.Id, current, current.Version, slideScan: false);
        off.StatusCode.Should().Be(HttpStatusCode.OK, await off.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(admin, fresh.Id)).SlideScanUpload.Should().Be(false);

        var audit = await _factory.CommunityAuditAsync(fresh.Id, Ct);
        audit.Where(e => e.Payload.Contains("SlideScanUpload")).Should().HaveCount(2).And.Contain(e => e.Payload.Contains("\"New\":\"On\"")).And.Contain(e => e.Payload.Contains("\"New\":\"Off\""));
        var member = await scene.Clients[D1Role.Member].GetFromJsonAsync<CommunityDto>($"/api/communities/{fresh.Id}", JsonOptions, Ct);
        member!.SlideScanUpload.Should().BeNull("the switch is shown to those who may set it");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Group_ModeratorsMayOnlyTakeItAway_AdminsOptIn_ARefusalSavesNothing_InvalidAnd409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "wsi-group");
        var group = await _factory.CreateGroupAsync(community.Id, Domain.Groups.GroupMembershipMode.Inherit, Ct);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[D1Role.CommunityAdmin], Domain.Communities.CommunityRole.Admin, Ct);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[D1Role.Moderator], Domain.Communities.CommunityRole.Member, Ct);
        await _factory.AssignModeratorAsync(group.Id, scene.Ids[D1Role.Moderator], Ct);
        var moderator = D1Role.Moderator;
        var admin = D1Role.CommunityAdmin;
        var read = await GroupAsync(scene, group.Id);
        read.SlideScan.Should().Be(new SlideScanSettingDto(null, false, false), "a group inherits, a new community is off");

        // A moderator cannot switch it on, and a refused request saves nothing (the description rides along).
        var versionBefore = read.Version;
        var refused = await PutAsync(scene, moderator, group.Id, new { description = "Must not be saved.", slideScan = "on" });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync(Ct));
        (await GroupAsync(scene, group.Id)).Should().BeEquivalentTo(new { Description = (string?)null, Version = versionBefore });

        (await PutAsync(scene, moderator, group.Id, new { slideScan = "off" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, group.Id)).SlideScan.Should().Be(new SlideScanSettingDto(false, false, false));
        (await PutAsync(scene, moderator, group.Id, new { slideScan = "inherit" })).StatusCode.Should().Be(HttpStatusCode.OK, "off to inherit with the community off does not raise the value");

        // The community's admin opts the group in, the community being off: the effective value is on.
        (await PutAsync(scene, admin, group.Id, new { slideScan = "on" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, group.Id)).SlideScan.Should().Be(new SlideScanSettingDto(true, true, false));
        (await PutAsync(scene, moderator, group.Id, new { slideScan = "on" })).StatusCode.Should().Be(HttpStatusCode.OK, "an unchanged value is no change");
        (await PutAsync(scene, moderator, group.Id, new { slideScan = "inherit" })).StatusCode.Should().Be(HttpStatusCode.OK, "a moderator may take it away");
        (await GroupAsync(scene, group.Id)).SlideScan.Should().Be(new SlideScanSettingDto(null, false, false));

        // The community is on and an admin set the group off: a moderator may not undo that (inherit would raise it), may repeat it.
        await _factory.SetSlideScanAsync(community.Id, true, Ct);
        (await PutAsync(scene, admin, group.Id, new { slideScan = "off" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var versionOff = (await GroupAsync(scene, group.Id)).Version;
        (await PutAsync(scene, moderator, group.Id, new { slideScan = "inherit" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PutAsync(scene, moderator, group.Id, new { slideScan = "off" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await GroupAsync(scene, group.Id)).Should().BeEquivalentTo(new { SlideScan = new SlideScanSettingDto(false, false, true), Version = versionOff });

        var invalid = await PutAsync(scene, admin, group.Id, new { slideScan = "maybe" });
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await invalid.ProblemCodeAsync(Ct)).Should().Be("Settings.SlideScanInvalid");

        var stale = await scene.Clients[admin].PutAsJsonAsync($"/api/groups/{group.Id}/settings", new { version = versionOff - 1, slideScan = "on" }, Ct);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == DomainEventMappings.GroupObjectType && e.ObjectId == group.Id.ToString() && e.Action == "SlideScanChanged").ToListAsync(Ct));
        audit.Should().NotBeEmpty().And.OnlyContain(e => e.Payload.Contains("Old") && e.Payload.Contains("New"));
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

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid community, CommunityDto read, int version, bool? slideScan) =>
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
                slideScanUpload = slideScan,
            },
            Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteSlideScanSettingsTests(SqliteApiFactory factory) : SlideScanSettingsTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresSlideScanSettingsTests(PostgresApiFactory factory) : SlideScanSettingsTests(factory), IClassFixture<PostgresApiFactory>;
