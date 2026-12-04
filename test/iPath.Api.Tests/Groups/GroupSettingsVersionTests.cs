using System.Net;
using System.Net.Http.Json;
using iPath.Application.Audit;
using iPath.Application.Groups;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Groups;

// X12, rules V1 and V5 to V8 of the S1 report (project archive): the group's one settings request carries the version the page was loaded
// with. Who may call it is the matrix row groups.settings; these tests cover what the call does.
public abstract class GroupSettingsVersionTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_EveryFieldInOneRequest_AreSavedTogetherAndTheVersionMoves()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var before = await GroupAsync(scene, group);

        var response = await PutAsync(scene, D1Role.Moderator, group, new
        {
            version = before.Version,
            name = $"Renamed {Guid.NewGuid():N}",
            description = "One request.",
            blindOpinions = "Default",
            caseTemplate = "Patient:",
            caseTypes = new[] { "Core biopsy", "FNA" },
            commentTypes = new Dictionary<string, string> { ["FinalAssessment"] = "on", ["FollowUp"] = "off" },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var answer = await response.Content.ReadFromJsonAsync<GroupSettingsDto>(JsonOptions, Ct);
        var after = await GroupAsync(scene, group);
        after.Should().BeEquivalentTo(new
        {
            answer!.Name,
            Description = "One request.",
            BlindOpinions = BlindOpinionsMode.Default,
            CaseTemplate = "Patient:",
            CaseTypes = new[] { "Core biopsy", "FNA" },
        });
        after.CommentTypes.Single(t => t.Type == Domain.Cases.CommentType.FinalAssessment).Own.Should().Be(true);
        after.CommentTypes.Single(t => t.Type == Domain.Cases.CommentType.FollowUp).Own.Should().Be(false);
        after.Version.Should().BeGreaterThan(before.Version).And.Be(answer.Version);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_TwoPagesOpenOnTheSameVersion_TheSecondGets409AndTheFirstSurvives()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var opened = (await GroupAsync(scene, group)).Version;

        var first = await PutAsync(scene, D1Role.Moderator, group, new { version = opened, description = "From the first page." });
        var second = await PutAsync(scene, D1Role.CommunityAdmin, group, new { version = opened, caseTemplate = "From the second page." });

        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Ct));
        await AssertConflictAsync(second);
        (await GroupAsync(scene, group)).Should().BeEquivalentTo(new { Description = "From the first page.", CaseTemplate = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_AfterAPerFieldSave_AStalePageGets409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var opened = (await GroupAsync(scene, group)).Version;
        (await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/groups/{group}/description", new { description = "Per field." }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var stale = await PutAsync(scene, D1Role.Moderator, group, new { version = opened, caseTemplate = "Stale." });

        await AssertConflictAsync(stale);
        (await GroupAsync(scene, group)).Should().BeEquivalentTo(new { Description = "Per field.", CaseTemplate = (string?)null });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_AfterARename_AStalePageGets409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var opened = await GroupAsync(scene, group);
        var renamed = $"Renamed {Guid.NewGuid():N}";
        (await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/groups/{group}/name", new { name = renamed }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var stale = await PutAsync(scene, D1Role.Moderator, group, new { version = opened.Version, description = "Stale." });

        await AssertConflictAsync(stale);
        (await GroupAsync(scene, group)).Should().BeEquivalentTo(new { Name = renamed, Description = (string?)null });
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("name")]
    [InlineData("caseTypes")]
    [InlineData("commentTypes")]
    [InlineData("blindOpinions")]
    public async Task Settings_OneFieldRefused_NothingElseIsSaved(string bad)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var before = await GroupAsync(scene, group);
        var auditBefore = await GroupAuditCountAsync(group);
        var body = new Dictionary<string, object?>
        {
            ["version"] = before.Version,
            ["description"] = "Would be saved.",
            ["caseTemplate"] = "Would be saved too.",
            [bad] = bad switch
            {
                "name" => "ab",
                "caseTypes" => new[] { "FNA", "fna" },
                "commentTypes" => new Dictionary<string, string> { ["Note"] = "on" },
                _ => "Sometimes",
            },
        };

        var response = await PutAsync(scene, D1Role.Moderator, group, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await GroupAsync(scene, group)).Should().BeEquivalentTo(new { Description = (string?)null, CaseTemplate = (string?)null, before.Version });
        (await GroupAuditCountAsync(group)).Should().Be(auditBefore, "a refused request records nothing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_NameTaken_RefusedAndNothingElseIsSaved()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var other = await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct);
        var before = await GroupAsync(scene, group);

        var response = await PutAsync(scene, D1Role.SystemAdmin, group, new { version = before.Version, name = other.Name, description = "Would be saved." });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NameTaken");
        (await GroupAsync(scene, group)).Should().BeEquivalentTo(new { Description = (string?)null, before.Version });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_VersionMissing_400()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);

        var response = await PutAsync(scene, D1Role.Moderator, group, new { description = "No version." });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Settings.VersionRequired");
        (await GroupAsync(scene, group)).Description.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_NothingChanged_TheVersionStaysAndNothingIsAudited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var before = await GroupAsync(scene, group);
        var auditBefore = await GroupAuditCountAsync(group);

        var response = await PutAsync(scene, D1Role.Moderator, group, new { version = before.Version, name = before.Name, blindOpinions = before.BlindOpinions.ToString() });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await GroupAsync(scene, group)).Version.Should().Be(before.Version);
        (await GroupAuditCountAsync(group)).Should().Be(auditBefore);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_TheSavedVersionIsTheNextPagesToken()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var opened = (await GroupAsync(scene, group)).Version;

        var first = await (await PutAsync(scene, D1Role.Moderator, group, new { version = opened, description = "One." })).Content.ReadFromJsonAsync<GroupSettingsDto>(JsonOptions, Ct);
        var second = await PutAsync(scene, D1Role.Moderator, group, new { version = first!.Version, description = "Two." });

        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync(Ct));
        (await GroupAsync(scene, group)).Description.Should().Be("Two.");
    }

    private Task<HttpResponseMessage> PutAsync(D1Scene scene, D1Role role, Guid group, object body) =>
        scene.Clients[role].PutAsJsonAsync($"/api/groups/{group}/settings", body, Ct);

    private static async Task AssertConflictAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be("Conflict.Concurrency");
    }

    private async Task<GroupDto> GroupAsync(D1Scene scene, Guid group) =>
        (await scene.Clients[D1Role.SystemAdmin].GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!;

    private Task<int> GroupAuditCountAsync(Guid group) =>
        _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectType == DomainEventMappings.GroupObjectType && e.ObjectId == group.ToString(), Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteGroupSettingsVersionTests(SqliteApiFactory factory) : GroupSettingsVersionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresGroupSettingsVersionTests(PostgresApiFactory factory) : GroupSettingsVersionTests(factory), IClassFixture<PostgresApiFactory>;
