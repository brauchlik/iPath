using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// W1, rules R1 to R9 of the W1 report (project archive), through HTTP. The expectations below are written from that table (not from
// ContentAccess): one Expected function per rule, every test reads from it.
public abstract class CaseResponseTests(ApiFactory factory)
{
    private const string Marker = "ZZ-ANSWER-MARKER-7431";

    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private static readonly JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // R1. The roles of the scene's Inherit group: Owner, Member, Moderator and CommunityAdminHome are effective members.
    public static bool CanRead(CaseState state, ContentRole role) => state switch
    {
        CaseState.Draft => role == ContentRole.Owner,
        CaseState.Published => role is ContentRole.Owner or ContentRole.Member or ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin,
        CaseState.Unpublished => role is ContentRole.Owner or ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin,
        _ => role is ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin,
    };

    // R2: who may write where they can read; a draft only its sender; a removed case nobody (409 for the editors).
    public static bool IsEditor(CaseState state, ContentRole role) => state == CaseState.Draft
        ? role == ContentRole.Owner
        : role is ContentRole.Owner or ContentRole.Moderator or ContentRole.CommunityAdminHome or ContentRole.SystemAdmin;

    public static HttpStatusCode ExpectedWrite(CaseState state, ContentRole role) =>
        !CanRead(state, role) ? HttpStatusCode.NotFound
        : !IsEditor(state, role) ? HttpStatusCode.Forbidden
        : state == CaseState.Removed ? HttpStatusCode.Conflict
        : HttpStatusCode.OK;

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task Get_ByStateAndRole_FollowsTheCaseReadRule(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await CaseWithResponseAsync(scene, state);

        var response = await scene.Clients[role].GetAsync($"/api/cases/{created.Id}/responses", Ct);

        response.StatusCode.Should().Be(CanRead(state, role) ? HttpStatusCode.OK : HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync(Ct));
        if (CanRead(state, role))
        {
            var rows = (await response.Content.ReadFromJsonAsync<List<CaseResponseDto>>(JsonOptions, Ct))!;
            rows.Should().ContainSingle().Which.Should().BeEquivalentTo(new { QuestionnaireId = scene.Form, VersionId = scene.FormVersion, VersionNumber = 1 });
        }
        else
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task Put_ByStateAndRole_FollowsTheWriteRule(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await PutAsync(scene.Clients[role], created.Id, scene.Form, created.Version, Answer("hello"));

        var expected = ExpectedWrite(state, role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await ResponsesAsync(created.Id);
        stored.Should().HaveCount(expected == HttpStatusCode.OK ? 1 : 0);
        (await CaseVersionAsync(created.Id)).Should().Be(created.Version + (expected == HttpStatusCode.OK ? 1 : 0));
        if (expected == HttpStatusCode.OK)
        {
            stored.Single().Should().BeEquivalentTo(new { QuestionnaireId = scene.Form, VersionId = scene.FormVersion });
            (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Version.Should().Be(created.Version + 1);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Draft_ModeratorAdminAndSystemAdmin_NeitherReadNorWrite()
    {
        var scene = await SceneAsync();
        var created = await CaseWithResponseAsync(scene, CaseState.Draft);

        foreach (var role in new[] { ContentRole.Moderator, ContentRole.CommunityAdminHome, ContentRole.SystemAdmin })
        {
            (await scene.Clients[role].GetAsync($"/api/cases/{created.Id}/responses", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, role.ToString());
            (await PutAsync(scene.Clients[role], created.Id, scene.Form, created.Version, Answer("x"))).StatusCode.Should().Be(HttpStatusCode.NotFound, role.ToString());
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TrashedDraft_NobodyNotEvenTheSender()
    {
        var scene = await SceneAsync();
        var created = await CaseWithResponseAsync(scene, CaseState.Draft);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == created.Id).MoveToTrash(0, _factory.Time.GetUtcNow()), Ct);

        foreach (var role in Enum.GetValues<ContentRole>())
        {
            (await scene.Clients[role].GetAsync($"/api/cases/{created.Id}/responses", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, role.ToString());
            (await PutAsync(scene.Clients[role], created.Id, scene.Form, created.Version + 1, Answer("x"))).StatusCode.Should().Be(HttpStatusCode.NotFound, role.ToString());
        }
    }

    // R1 and R2 for an owner who left the group: a draft and an unpublished case stay readable (403 on write), a published case is still viewable since D1 (200), its write stays 404.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Draft, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData(CaseState.Unpublished, HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData(CaseState.Published, HttpStatusCode.OK, HttpStatusCode.NotFound)]
    public async Task ExMemberOwner_ReadsAsTheCaseDoes_NeverWrites(CaseState state, HttpStatusCode read, HttpStatusCode write)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("leaver", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(scene.Group, account.Id, state, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, scene.Form, scene.FormVersion, Answer("kept"))), Ct);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id)), Ct);

        (await client.GetAsync($"/api/cases/{created.Id}/responses", Ct)).StatusCode.Should().Be(read);
        (await PutAsync(client, created.Id, scene.Form, created.Version, Answer("late"))).StatusCode.Should().Be(write);
        (await ResponsesAsync(created.Id)).Single().Json.Should().Contain("kept");
    }

    // W1 review S3: a sender banned in the community or in the group is no effective member: the own draft stays readable (403 on write),
    // a published case is still readable since D1 (200), its write is 404.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("community")]
    [InlineData("group")]
    public async Task BannedSender_DraftAndPublishedReadableNeverWritable(string kind)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("banned" + kind, Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var draft = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Draft, Ct);
        var published = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Published, Ct);
        foreach (var id in new[] { draft.Id, published.Id })
        {
            await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), id, scene.Form, scene.FormVersion, Answer("kept"))), Ct);
        }

        if (kind == "community")
        {
            await _factory.SaveAsync(
                db =>
                {
                    db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id));
                    db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), scene.Home, account.Id, CommunityRole.Banned, "Spam", _factory.Time.GetUtcNow()).Value);
                },
                Ct);
        }
        else
        {
            await _factory.BanGroupMemberAsync(scene.Group, account.Id, "Spam", Ct);
        }

        (await client.GetAsync($"/api/cases/{draft.Id}/responses", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(client, draft.Id, scene.Form, draft.Version, Answer("late"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync($"/api/cases/{published.Id}/responses", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PutAsync(client, published.Id, scene.Form, published.Version, Answer("late"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ResponsesAsync(draft.Id)).Single().Json.Should().Contain("kept");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Banned)]
    public async Task SenderWhoCannotAct_BothRefused403(UnableToAct state)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("stuck", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var created = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Draft, Ct);
        await _factory.MakeUnableToActAsync(account.Id, state);

        (await client.GetAsync($"/api/cases/{created.Id}/responses", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PutAsync(client, created.Id, scene.Form, created.Version, Answer("x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_StaleCaseVersion_409AndNothingStored()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var response = await PutAsync(scene.Clients[ContentRole.Owner], created.Id, scene.Form, created.Version + 3, Answer("x"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.VersionConflict");
        (await ResponsesAsync(created.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_Twice_ReplacesTheOneRowAndEachSaveMovesTheCaseVersion()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        var first = (await (await PutAsync(owner, created.Id, scene.Form, created.Version, Answer("one"))).Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;

        var second = await PutAsync(owner, created.Id, scene.Form, first.Version, Answer("two"));

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = await ResponsesAsync(created.Id);
        rows.Should().ContainSingle().Which.Json.Should().Contain("two").And.NotContain("one");
        (await CaseVersionAsync(created.Id)).Should().Be(created.Version + 2);
    }

    // R4
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_QuestionnaireThatIsNotTheCasesForm_409()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        foreach (var other in new[] { scene.OtherForm, Guid.NewGuid() })
        {
            var response = await PutAsync(scene.Clients[ContentRole.Owner], created.Id, other, created.Version, Answer("x"));

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCaseForm");
        }

        (await ResponsesAsync(created.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_FormOfAnotherCommunity_409()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var response = await PutAsync(scene.Clients[ContentRole.Owner], created.Id, scene.ElsewhereForm, created.Version, Answer("x"));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCaseForm");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_FormDeactivated_NoNewResponseButTheExistingOneStaysEditable()
    {
        var scene = await SceneAsync();
        var home = await _factory.CreateCommunityAsync(Ct, "Dormant");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("dormant", Ct);
        await _factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, Ct);
        var form = await SeedFormAsync("dormant");
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(form.Id, _factory.Time.GetUtcNow()), Ct);
        var withResponse = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct);
        var without = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), withResponse.Id, form.Id, form.VersionId, Answer("old"))), Ct);
        await _factory.SaveAsync(db => db.Questionnaires.Single(q => q.Id == form.Id).SetActive(false, _factory.Time.GetUtcNow()), Ct);

        var fresh = await PutAsync(client, without.Id, form.Id, without.Version, Answer("new"));
        var existing = await PutAsync(client, withResponse.Id, form.Id, withResponse.Version, Answer("edited"));

        fresh.StatusCode.Should().Be(HttpStatusCode.Conflict);
        existing.StatusCode.Should().Be(HttpStatusCode.OK);
        scene.Should().NotBeNull();
    }

    // R5
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_VersionRules_ActiveOrTheOneTheResponseIsOn()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var home = await _factory.CreateCommunityAsync(Ct, "Versions");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("versioner", Ct);
        await _factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, Ct);
        var form = await SeedFormAsync("versions");
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(form.Id, _factory.Time.GetUtcNow()), Ct);
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct);
        var v1 = form.VersionId;
        var version = created.Version;

        var onV1 = await PutAsync(client, created.Id, form.Id, version, Answer("on v1"), v1);
        version++;
        var v2 = await AddVersionAsync(form.Id);
        var keepV1 = await PutAsync(client, created.Id, form.Id, version, Answer("still v1"), v1);
        version++;
        var upgrade = await PutAsync(client, created.Id, form.Id, version, Answer("on v2"));
        version++;
        var backToRetired = await PutAsync(client, created.Id, form.Id, version, Answer("back"), v1);
        var foreignVersion = await PutAsync(client, created.Id, form.Id, version, Answer("foreign"), scene.FormVersion);
        var unknown = await PutAsync(client, created.Id, form.Id, version, Answer("unknown"), Guid.NewGuid());

        new[] { onV1, keepV1, upgrade }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        foreach (var refused in new[] { backToRetired, foreignVersion, unknown })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await refused.ProblemCodeAsync(Ct)).Should().Be("Response.VersionNotAllowed");
        }

        (await ResponsesAsync(created.Id)).Single().Should().BeEquivalentTo(new { VersionId = v2 });
        owner.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_RetiredVersionWithoutAResponseOnIt_409()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "Retired");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("retired", Ct);
        await _factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, Ct);
        var form = await SeedFormAsync("retired");
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(form.Id, _factory.Time.GetUtcNow()), Ct);
        await AddVersionAsync(form.Id);
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Draft, Ct);

        var response = await PutAsync(client, created.Id, form.Id, created.Version, Answer("x"), form.VersionId);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Response.VersionNotAllowed");
    }

    // R6
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Get_AfterANewVersion_ReturnsTheFormTheAnswersWereMadeOn()
    {
        var home = await _factory.CreateCommunityAsync(Ct, "Readable");
        var group = await _factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("readable", Ct);
        await _factory.AddMembershipAsync(home.Id, account.Id, CommunityRole.Member, Ct);
        var form = await SeedFormAsync("readable");
        await _factory.SaveAsync(db => db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(form.Id, _factory.Time.GetUtcNow()), Ct);
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, form.Id, form.VersionId, Answer("then"))), Ct);
        var v1Json = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.Id == form.VersionId).Select(v => v.Json).SingleAsync(Ct));
        await AddVersionAsync(form.Id, items: 5);

        var rows = (await client.GetFromJsonAsync<List<CaseResponseDto>>($"/api/cases/{created.Id}/responses", JsonOptions, Ct))!;

        var row = rows.Should().ContainSingle().Subject;
        row.VersionId.Should().Be(form.VersionId);
        row.VersionNumber.Should().Be(1);
        row.VersionStatus.Should().Be(QuestionnaireVersionStatus.Retired);
        row.Questionnaire.Should().Be(v1Json);
    }

    // R7
    public static TheoryData<string, string> BadBodies() => new()
    {
        { "missing", "{\"version\":{V}}" },
        { "null", "{\"version\":{V},\"response\":null}" },
        { "string", "{\"version\":{V},\"response\":\"QuestionnaireResponse\"}" },
        { "array", "{\"version\":{V},\"response\":[]}" },
        { "other resource", "{\"version\":{V},\"response\":{\"resourceType\":\"Patient\"}}" },
        { "no resource type", "{\"version\":{V},\"response\":{\"status\":\"in-progress\"}}" },
        { "resource type not a string", "{\"version\":{V},\"response\":{\"resourceType\":7}}" },
        { "too big", "{\"version\":{V},\"response\":{\"resourceType\":\"QuestionnaireResponse\",\"pad\":\"" + new string('a', 262_200) + "\"}}" },
        { "too deep", "{\"version\":{V},\"response\":{\"resourceType\":\"QuestionnaireResponse\",\"x\":" + string.Concat(Enumerable.Repeat("{\"a\":", 40)) + "1" + new string('}', 40) + "}}" },
        { "far too deep", "{\"version\":{V},\"response\":{\"resourceType\":\"QuestionnaireResponse\",\"x\":" + string.Concat(Enumerable.Repeat("[", 500)) + new string(']', 500) + "}}" },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(BadBodies))]
    public async Task Put_BadResponse_400AndNothingStored(string name, string body)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        using var content = new StringContent(body.Replace("{V}", created.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), System.Text.Encoding.UTF8, "application/json");

        var response = await scene.Clients[ContentRole.Owner].PutAsync($"/api/cases/{created.Id}/responses/{scene.Form}", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, name);
        (await ResponsesAsync(created.Id)).Should().BeEmpty();
    }

    // R8
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Discard_RemovesTheResponses_PublishAndUnpublishKeepThem()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var kept = await CaseWithResponseAsync(scene, CaseState.Draft);
        var discarded = await CaseWithResponseAsync(scene, CaseState.Draft);

        var publish = await owner.PostAsJsonAsync($"/api/cases/{kept.Id}/publish", new { version = (await CaseVersionAsync(kept.Id)) }, Ct);
        var unpublish = await owner.PostAsync($"/api/cases/{kept.Id}/unpublish", null, Ct);
        var discard = await owner.DeleteAsync($"/api/cases/{discarded.Id}", Ct);

        (publish.StatusCode, unpublish.StatusCode, discard.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NoContent));
        (await ResponsesAsync(kept.Id)).Should().HaveCount(1);
        (await ResponsesAsync(discarded.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Purge_OfATrashedDraft_RemovesItsResponses()
    {
        var scene = await SceneAsync();
        var draft = await CaseWithResponseAsync(scene, CaseState.Draft);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == draft.Id).MoveToTrash(0, _factory.Time.GetUtcNow()), Ct);
        var (admin, _) = await _factory.SignedInClientAsync("purger", Ct, Application.Accounts.Roles.Admin);

        var purge = await admin.DeleteAsync($"/api/admin/trash/{draft.Id}", Ct);

        purge.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ResponsesAsync(draft.Id)).Should().BeEmpty();
    }

    // R9: the answers are in the response text and the table only.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Answers_NeverReachTheAuditLogTheLogsOrAProblemBody()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        var logsBefore = _factory.Logs.Events.Count;
        var bodies = new List<string>();

        var ok = await PutAsync(owner, created.Id, scene.Form, created.Version, Answer(Marker));
        bodies.Add(await ok.Content.ReadAsStringAsync(Ct));
        var stale = await PutAsync(owner, created.Id, scene.Form, created.Version, Answer(Marker));
        bodies.Add(await stale.Content.ReadAsStringAsync(Ct));
        var wrongForm = await PutAsync(owner, created.Id, scene.OtherForm, created.Version + 1, Answer(Marker));
        bodies.Add(await wrongForm.Content.ReadAsStringAsync(Ct));
        var published = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        var forbidden = await PutAsync(scene.Clients[ContentRole.Member], published.Id, scene.Form, published.Version, Answer(Marker));
        bodies.Add(await forbidden.Content.ReadAsStringAsync(Ct));
        var wrongType = await PutAsync(owner, created.Id, scene.Form, created.Version + 1, $"{{\"resourceType\":\"Patient\",\"note\":\"{Marker}\"}}");
        bodies.Add(await wrongType.Content.ReadAsStringAsync(Ct));
        var deep = await owner.PutAsync(
            $"/api/cases/{created.Id}/responses/{scene.Form}",
            new StringContent("{\"version\":2,\"response\":{\"resourceType\":\"QuestionnaireResponse\",\"note\":\"" + Marker + "\",\"x\":" + new string('[', 500) + new string(']', 500) + "}}", System.Text.Encoding.UTF8, "application/json"),
            Ct);
        bodies.Add(await deep.Content.ReadAsStringAsync(Ct));
        var discard = await owner.DeleteAsync($"/api/cases/{created.Id}", Ct);

        new[] { ok, stale, wrongForm, forbidden, wrongType, deep, discard }.Select(r => (int)r.StatusCode)
            .Should().Equal(200, 409, 409, 403, 400, 400, 204);
        bodies.Should().NotContain(b => b.Contains(Marker, StringComparison.Ordinal));
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == created.Id.ToString()).ToListAsync(Ct));
        audit.Should().NotBeEmpty();
        audit.Select(a => a.Payload).Should().NotContain(p => p.Contains(Marker, StringComparison.Ordinal));
        audit.Should().Contain(a => a.Action == "ResponseSaved").Which.Payload.Should().Contain(scene.Form.ToString());
        _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
    }

    // R9, the path through Wolverine's failure log: a save that throws after the answers were read logs the type name only (MessagePayloadRedactor).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Put_SaveThrows_500AndTheLogsCarryNoAnswerContent()
    {
        var scene = await SceneAsync();
        var owner = scene.Clients[ContentRole.Owner];
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        var logsBefore = _factory.Logs.Events.Count;
        _factory.Faults.BeforeCaseSave(created.Id, () => throw new InvalidOperationException("Simulated save failure"));

        var response = await PutAsync(owner, created.Id, scene.Form, created.Version, Answer(Marker));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(Marker);
        var logs = _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).ToList();
        logs.Should().Contain(t => t.Contains("Simulated save failure", StringComparison.Ordinal), "the failure itself is logged");
        logs.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
        (await ResponsesAsync(created.Id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_OfAnImportedCase_HasNoResponseAndNoCaseTypeOnlyTheLegacyOne()
    {
        var scene = await SceneAsync();
        var imported = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == imported.Id)).ComplexProperty(c => c.Content).Property(c => c.CaseType).CurrentValue = null, Ct);

        var details = (await scene.Clients[ContentRole.Member].GetFromJsonAsync<CaseDto>($"/api/cases/{imported.Id}", JsonOptions, Ct))!;
        var responses = (await scene.Clients[ContentRole.Member].GetFromJsonAsync<List<CaseResponseDto>>($"/api/cases/{imported.Id}/responses", JsonOptions, Ct))!;

        details.CaseType.Should().BeNull();
        responses.Should().BeEmpty();
    }

    private static string Answer(string text) =>
        $"{{\"resourceType\":\"QuestionnaireResponse\",\"status\":\"in-progress\",\"item\":[{{\"linkId\":\"g0.q\",\"answer\":[{{\"valueString\":\"{text}\"}}]}}]}}";

    private async Task<HttpResponseMessage> PutAsync(HttpClient client, Guid caseId, Guid questionnaireId, int version, string response, Guid? versionId = null)
    {
        using var content = new StringContent(
            $"{{\"version\":{version},{(versionId is { } id ? $"\"versionId\":\"{id}\"," : string.Empty)}\"response\":{response}}}",
            System.Text.Encoding.UTF8,
            "application/json");
        return await client.PutAsync($"/api/cases/{caseId}/responses/{questionnaireId}", content, Ct);
    }

    private async Task<Case> CaseWithResponseAsync(Scene scene, CaseState state)
    {
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, scene.Form, scene.FormVersion, Answer("seeded"))), Ct);
        return created;
    }

    private Task<List<QuestionnaireResponse>> ResponsesAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.QuestionnaireResponses.AsNoTracking().Where(r => r.CaseId == caseId).ToListAsync(Ct));

    private Task<int> CaseVersionAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.Version).SingleAsync(Ct));

    private Task<SeededForm> SeedFormAsync(string prefix) => SeedFormAsync(_factory, prefix);

    private static async Task<SeededForm> SeedFormAsync(ApiFactory factory, string prefix)
    {
        var id = await TestQuestionnaires.SeedAsync(factory, TestQuestionnaires.NewId(prefix), CancellationToken.None);
        var versionId = await factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.QuestionnaireId == id).Select(v => v.Id).SingleAsync(CancellationToken.None));
        return new SeededForm(id, versionId);
    }

    private async Task<Guid> AddVersionAsync(Guid questionnaireId, int items = 3)
    {
        Guid added = default;
        await _factory.SaveAsync(
            db =>
            {
                var questionnaire = db.Questionnaires.Single(q => q.Id == questionnaireId);
                var current = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == questionnaireId && v.Status == QuestionnaireVersionStatus.Active);
                var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(questionnaire.FhirId, items: items), 1024 * 1024).Value;
                var version = questionnaire.AddVersion(Guid.CreateVersion7(), current, file, false, "next.json", _factory.Time.GetUtcNow()).Value;
                db.QuestionnaireVersions.Add(version);
                added = version.Id;
            },
            Ct);
        return added;
    }

    private sealed record SeededForm(Guid Id, Guid VersionId);

    private sealed record Scene(
        Dictionary<ContentRole, HttpClient> Clients,
        Dictionary<ContentRole, Guid> Ids,
        Guid Home,
        Guid Group,
        Guid Form,
        Guid FormVersion,
        Guid OtherForm,
        Guid ElsewhereForm);

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Responses");
        var other = await factory.CreateCommunityAsync(ct, "Elsewhere");
        var group = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        var sibling = await factory.CreateGroupAsync(home.Id, GroupMembershipMode.Inherit, ct);
        await factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, ct);
        var clients = new Dictionary<ContentRole, HttpClient>();
        var ids = new Dictionary<ContentRole, Guid>();
        foreach (var role in Enum.GetValues<ContentRole>())
        {
            var roles = role switch
            {
                ContentRole.SystemAdmin => [Application.Accounts.Roles.Admin],
                ContentRole.DeveloperOnly => [Application.Accounts.Roles.Developer],
                _ => Array.Empty<string>(),
            };
            var (client, account) = await factory.SignedInClientAsync($"resp{role}".ToLowerInvariant(), ct, roles);
            clients[role] = client;
            ids[role] = account.Id;
        }

        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Owner], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Member], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.Moderator], CommunityRole.Member, ct);
        await factory.AddMembershipAsync(home.Id, ids[ContentRole.CommunityAdminHome], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.CommunityAdminOther], CommunityRole.Admin, ct);
        await factory.AddMembershipAsync(other.Id, ids[ContentRole.MemberOtherCommunity], CommunityRole.Member, ct);
        await factory.AssignModeratorAsync(sibling.Id, ids[ContentRole.ModeratorOtherGroup], ct);
        await factory.AssignModeratorAsync(group.Id, ids[ContentRole.Moderator], ct);
        var form = await SeedFormAsync(factory, "resp");
        var otherForm = await SeedFormAsync(factory, "unlinked");
        var elsewhere = await SeedFormAsync(factory, "elsewhere");
        await factory.SaveAsync(db => db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(form.Id, factory.Time.GetUtcNow()), ct);
        await factory.SaveAsync(db => db.Communities.Single(c => c.Id == other.Id).SetGeneralForm(elsewhere.Id, factory.Time.GetUtcNow()), ct);
        return new Scene(clients, ids, home.Id, group.Id, form.Id, form.VersionId, otherForm.Id, elsewhere.Id);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseResponseTests(SqliteApiFactory factory) : CaseResponseTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseResponseTests(PostgresApiFactory factory) : CaseResponseTests(factory), IClassFixture<PostgresApiFactory>;
