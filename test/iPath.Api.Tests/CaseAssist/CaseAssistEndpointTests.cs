using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Application.Accounts;
using iPath.Application.CaseAssist;
using iPath.Application.Groups;
using iPath.Domain.Audit;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using iPath.Infrastructure.CaseAssist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.CaseAssist;

// Two providers of Kind fake: "local" (inside the network, the default) and "cloud" (External). No network is ever touched.
public sealed class SqliteCaseAssistApiFactory : ApiFactory
{
    public SqliteCaseAssistApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraSettings = AssistScene.Providers(new Dictionary<string, string>());
}

// The daily cap of this host is two model calls.
public sealed class SqliteCaseAssistCapApiFactory : ApiFactory
{
    public SqliteCaseAssistCapApiFactory()
        : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true) =>
        ExtraSettings = AssistScene.Providers(new Dictionary<string, string> { ["Ai:DailyCalls"] = "2" });
}

internal sealed record AssistScene(Guid Community, Guid Group, HttpClient Owner, Guid OwnerId, HttpClient Other, Guid OtherId, HttpClient Admin, Guid FormId, Guid FormVersionId)
{
    public const string Fhir = """
        {"resourceType":"Questionnaire","id":"assist-skin","title":"Skin","item":[
          {"linkId":"size","text":"Size in mm","type":"integer"},
          {"linkId":"type","text":"Lesion type","type":"choice","answerOption":[{"valueCoding":{"system":"urn:x","code":"benign","display":"Benign"}},{"valueCoding":{"system":"urn:x","code":"malignant","display":"Malignant"}}]}
        ]}
        """;

    public static Dictionary<string, string> Providers(Dictionary<string, string> more)
    {
        more["Ai:Providers:local:Kind"] = "fake";
        more["Ai:Providers:local:Model"] = "local-model";
        more["Ai:Providers:local:External"] = "false";
        more["Ai:Providers:local:Vision"] = "true";
        more["Ai:Providers:cloud:Kind"] = "fake";
        more["Ai:Providers:cloud:Model"] = "cloud-model";
        more["Ai:Providers:cloud:External"] = "true";
        more["Ai:Providers:cloud:TimeoutSeconds"] = "30";
        more["Ai:Providers:broken:Kind"] = "openai";
        more["Ai:Providers:broken:Model"] = "broken-model";
        more["Ai:Providers:broken:BaseUrl"] = "http://10.1.2.3:4000/v1";
        more["Ai:DefaultProvider"] = "local";
        return more;
    }

    public static async Task<AssistScene> CreateAsync(ApiFactory factory, bool linkedAtCommunity = false)
    {
        var ct = CancellationToken.None;
        var community = await factory.CreateCommunityAsync(ct, "Assist");
        var group = await factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, ct);
        var (owner, ownerAccount) = await factory.SignedInClientAsync("assistowner", ct);
        var (other, otherAccount) = await factory.SignedInClientAsync("assistother", ct);
        var (admin, _) = await factory.SignedInClientAsync("assistadmin", ct, Roles.Admin);
        await factory.AddMembershipAsync(community.Id, ownerAccount.Id, CommunityRole.Member, ct);
        await factory.AddMembershipAsync(community.Id, otherAccount.Id, CommunityRole.Member, ct);

        var file = FhirQuestionnaireFile.Parse(Encoding.UTF8.GetBytes(linkedAtCommunity ? Fhir.Replace("assist-skin", "assist-skin-community") : Fhir), 1024 * 1024).Value;
        var created = Questionnaire.Create(Guid.CreateVersion7(), Guid.CreateVersion7(), file, null, null, QuestionnaireUsage.CaseDescription, "assist.json", factory.Time.GetUtcNow()).Value;
        await factory.SaveAsync(
            db =>
            {
                db.Questionnaires.Add(created.Questionnaire);
                db.QuestionnaireVersions.Add(created.Version);
            },
            ct);
        await factory.SaveAsync(
            db => db.Questionnaires.Single(q => q.Id == created.Questionnaire.Id)
                .ChangeSettings(created.Questionnaire.Revision, "Skin form", QuestionnaireUsage.CaseDescription, ["C92"], QuestionnaireTextMode.AnswerList, [], factory.Time.GetUtcNow(), 0),
            ct);
        if (linkedAtCommunity)
        {
            await TestQuestionnaires.LinkToCommunityAsync(factory, community.Id, created.Questionnaire.Id, QuestionnaireUsage.CaseDescription, ct, bodySiteFilter: ["C92"]);
        }
        else
        {
            await TestQuestionnaires.LinkToGroupAsync(factory, group.Id, created.Questionnaire.Id, QuestionnaireUsage.CaseDescription, ct);
        }

        return new AssistScene(community.Id, group.Id, owner, ownerAccount.Id, other, otherAccount.Id, admin, created.Questionnaire.Id, created.Version.Id);
    }
}

// AI1a: POST /api/cases/{id}/assist and its settings, through the host with the fake provider.
public sealed class SqliteCaseAssistEndpointTests(SqliteCaseAssistApiFactory factory) : IClassFixture<SqliteCaseAssistApiFactory>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ApiFactory, Task<AssistScene>> Scenes = new();

    private const string Text = "Pigmented lesion on the left forearm, 8 mm, growing since 2023.";

    private static readonly JsonSerializerOptions Json = iPath.Api.Tests.Cases.CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);


    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeCaseAssistScript Script => _factory.Services.GetRequiredService<FakeCaseAssistScript>();

    // ---- helpers

    private Task<AssistScene> SceneAsync() => Scenes.GetOrAdd(_factory, f => AssistScene.CreateAsync(f));

    private async Task SwitchOnAsync(AssistScene scene, string? groupModel = null, bool allowExternal = false)
    {
        (await SaveSystemAsync(scene.Admin, s =>
        {
            s["caseAssistEnabled"] = true;
            s["allowExternalAi"] = allowExternal;
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        var version = (await scene.Admin.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct))!.Version;
        var saved = await scene.Admin.PutAsJsonAsync($"/api/groups/{scene.Group}/settings", new { version, caseAssist = true, caseAssistModel = groupModel ?? string.Empty }, Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
    }

    private async Task<HttpResponseMessage> SaveSystemAsync(HttpClient admin, Action<JsonObject> change)
    {
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        change(current);
        return await admin.PutAsJsonAsync("/api/admin/settings", current, Ct);
    }

    private async Task<Case> DraftAsync(AssistScene scene, Guid? owner = null, string? text = Text, string? title = "Forearm lesion", string? site = "C92")
    {
        var created = await _factory.CreateCaseAsync(scene.Group, owner ?? scene.OwnerId, CaseState.Draft, Ct, description: text, title: title, subtitle: "excision planned");
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == created.Id)).ComplexProperty(c => c.Content).Property(c => c.BodySiteCode).CurrentValue = site, Ct);
        return created;
    }

    private Task<HttpResponseMessage> AssistAsync(HttpClient client, Guid caseId, object? body = null) =>
        client.PostAsJsonAsync($"/api/cases/{caseId}/assist", body ?? new { }, Ct);

    private static ModelAnswer Ok(string json) => new(ModelOutcome.Ok, JsonNode.Parse(json), 120, 15, "fake-9", TimeSpan.FromMilliseconds(30));

    private void Scripted()
    {
        Script.Reset();
        Script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal)
            ? Ok("""{"bodySite":{"code":"C92.1","confidence":0.95,"evidence":"left forearm"},"questionnaireId":null}""")
            : Ok("""{"q1":{"value":8,"confidence":0.9,"evidence":"8 mm"},"q2":{"value":"malignant","confidence":0.5,"evidence":"growing since 2023"}}""");
    }

    // The fake clock does not move, so the entries of one request have the same time and no fixed order: they are found by their step or outcome.
    private Task<List<AuditLogEntry>> AssistAuditAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.Action == "CaseAssist" && e.ObjectId == caseId.ToString()).ToListAsync(Ct));

    private static JsonNode Entry(IEnumerable<AuditLogEntry> entries, string key, string value) =>
        JsonNode.Parse(entries.Single(e => JsonNode.Parse(e.Payload)![key]?.GetValue<string>() == value).Payload)!;

    // ---- tests

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_Off_409_ThenOnForTheGroup_SuggestionsAreReturned_AndNothingIsStored()
    {
        var scene = await SceneAsync();
        (await SaveSystemAsync(scene.Admin, s => s["caseAssistEnabled"] = false)).StatusCode.Should().Be(HttpStatusCode.OK);
        Scripted();
        var draft = await DraftAsync(scene);

        var off = await AssistAsync(scene.Owner, draft.Id);
        var groupOff = await scene.Owner.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct);
        await SwitchOnAsync(scene);
        var on = await AssistAsync(scene.Owner, draft.Id);
        var groupOn = await scene.Owner.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct);

        off.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await off.ProblemCodeAsync(Ct)).Should().Be("Assist.Off");
        groupOff!.CaseAssist.Should().BeFalse();
        groupOn!.CaseAssist.Should().BeTrue();
        groupOn.CaseAssistSetting.Should().Be(new CaseAssistSettingDto(true, null));
        on.StatusCode.Should().Be(HttpStatusCode.OK, await on.Content.ReadAsStringAsync(Ct));
        var body = (await on.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        body["source"]!.GetValue<string>().Should().Be("local");
        body["bodySite"]!["code"]!.GetValue<string>().Should().Be("C92.1");
        body["form"]!["questionnaireId"]!.GetValue<Guid>().Should().Be(scene.FormId);
        body["form"]!["versionId"]!.GetValue<Guid>().Should().Be(scene.FormVersionId);
        var items = body["response"]!["item"]!.AsArray();
        items.Should().ContainSingle("the answer with confidence 0.5 is dropped");
        items[0]!["linkId"]!.GetValue<string>().Should().Be("size");
        items[0]!["answer"]![0]!["valueInteger"]!.GetValue<int>().Should().Be(8);
        body["imagesUsed"]!.GetValue<int>().Should().Be(0);
        var after = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == draft.Id, Ct));
        after.Should().BeEquivalentTo(new { after.BodySiteCode, after.Version }, o => o.WithStrictOrdering());
        after.BodySiteCode.Should().Be("C92");
        after.Version.Should().Be(draft.Version);
        (await _factory.WithDbContextAsync(db => db.QuestionnaireResponses.CountAsync(r => r.CaseId == draft.Id, Ct))).Should().Be(0);
    }

    // AI1b fix c: the form is linked for the group code (C92) at the community, with a body site filter; the model names the sub-site C92.1. The
    // form is the one the wizard's own site-to-form read offers for C92.1.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_SubSiteOfALinkedGroupCode_ReturnsTheFormTheWizardOffersForThatSite()
    {
        var scene = await AssistScene.CreateAsync(_factory, linkedAtCommunity: true);
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene, site: null);

        var offered = await scene.Owner.GetFromJsonAsync<JsonObject>($"/api/groups/{scene.Group}/forms?site=C92.1", Ct);
        var response = await AssistAsync(scene.Owner, draft.Id);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        body["bodySite"]!["code"]!.GetValue<string>().Should().Be("C92.1");
        offered!["matchedAt"]!.GetValue<string>().Should().Be("C92");
        body["form"]!["questionnaireId"]!.GetValue<Guid>().Should().Be(offered["forms"]![0]!["questionnaireId"]!.GetValue<Guid>()).And.Be(scene.FormId);
        body["response"]!["item"]!.AsArray().Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_SendsTitleSubtitleCaseTypeAndText_NeverNamesOrIds()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene);

        (await AssistAsync(scene.Owner, draft.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var sent = string.Join("\n", Script.Asks.Select(a => a.Instructions + "\n" + a.Prompt));
        sent.Should().Contain("Forearm lesion").And.Contain("excision planned").And.Contain("Histology").And.Contain(Text);
        sent.Should().NotContain(draft.Id.ToString()).And.NotContain(scene.OwnerId.ToString()).And.NotContain(scene.Group.ToString()).And.NotContain("assistowner");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_AuditEntries_HaveNoContent_AndCarryPromptVersionModelAndTokens()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene);

        (await AssistAsync(scene.Owner, draft.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var audit = await AssistAuditAsync(draft.Id);
        audit.Should().HaveCount(2);
        audit.Should().OnlyContain(e => e.ObjectType == "Case" && e.UserId == scene.OwnerId.ToString());
        var classify = Entry(audit, "step", "classify");
        classify["step"]!.GetValue<string>().Should().Be("classify");
        classify["promptVersion"]!.GetValue<string>().Should().Be("v4");
        classify["provider"]!.GetValue<string>().Should().Be("local");
        classify["model"]!.GetValue<string>().Should().Be("local-model");
        classify["modelVersion"]!.GetValue<string>().Should().Be("fake-9");
        classify["inputTokens"]!.GetValue<int>().Should().Be(120);
        classify["outputTokens"]!.GetValue<int>().Should().Be(15);
        classify["outcome"]!.GetValue<string>().Should().Be("Ok");
        classify["kept"]!["site"]!.GetValue<bool>().Should().BeTrue();
        var fill = Entry(audit, "step", "fill");
        fill["step"]!.GetValue<string>().Should().Be("fill");
        fill["kept"]!["answers"]!.GetValue<int>().Should().Be(1);
        fill["dropped"]!.GetValue<int>().Should().Be(1);
        foreach (var entry in audit)
        {
            entry.Payload.Should().NotContain("lesion").And.NotContain("forearm").And.NotContain("C92").And.NotContain("malignant").And.NotContain("8 mm").And.NotContain("excision");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_OtherUsersDraft_PublishedCase_AndUnknownId_AreAll404()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene);
        var published = await _factory.CreateCaseAsync(scene.Group, scene.OwnerId, CaseState.Published, Ct, description: Text);

        var others = await AssistAsync(scene.Other, draft.Id);
        var admins = await AssistAsync(scene.Admin, draft.Id);
        var publishedOwn = await AssistAsync(scene.Owner, published.Id);
        var unknown = await AssistAsync(scene.Owner, Guid.NewGuid());
        var anonymous = await _factory.CreateBrowser().PostAsJsonAsync($"/api/cases/{draft.Id}/assist", new { }, Ct);

        new[] { others, admins, publishedOwn, unknown }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.NotFound);
        (await others.ProblemCodeAsync(Ct)).Should().Be("Case.NotFound");
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Script.Asks.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_LeakInTheText_422_NoModelCall_AndTheAuditCountsPatternsOnly()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene, text: "Skin lesion, contact hans.muster@example.org or Herr Muster.");

        var response = await AssistAsync(scene.Owner, draft.Id);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Assist.LeakCheck");
        Script.Asks.Should().BeEmpty();
        var audit = (await AssistAuditAsync(draft.Id)).Should().ContainSingle().Subject;
        var payload = JsonNode.Parse(audit.Payload)!;
        payload["outcome"]!.GetValue<string>().Should().Be("LeakCheck");
        payload["leakHits"]!.ToJsonString().Should().Be("""{"email":1,"salutation":1}""");
        audit.Payload.Should().NotContain("muster").And.NotContain("Muster");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_ExternalProvider_RefusedWhileTheSettingIsOff_AllowedWhenOn()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene, groupModel: "cloud", allowExternal: false);
        Scripted();
        var draft = await DraftAsync(scene);

        var refused = await AssistAsync(scene.Owner, draft.Id);
        var groupOff = await scene.Owner.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct);
        var askedWhileOff = Script.Asks.Count;
        (await SaveSystemAsync(scene.Admin, s => s["allowExternalAi"] = true)).StatusCode.Should().Be(HttpStatusCode.OK);
        var allowed = await AssistAsync(scene.Owner, draft.Id);
        var groupOn = await scene.Owner.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        askedWhileOff.Should().Be(0);
        groupOff!.CaseAssist.Should().BeFalse();
        var entries = await AssistAuditAsync(draft.Id);
        Entry(entries, "outcome", "ExternalNotAllowed")["external"]!.GetValue<bool>().Should().BeTrue();
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await allowed.Content.ReadFromJsonAsync<JsonObject>(Ct))!["source"]!.GetValue<string>().Should().Be("cloud");
        groupOn!.CaseAssist.Should().BeTrue();
        Script.Asks.Should().NotBeEmpty();
    }

    // AI1b fix b: the default budget of a request is Ai:TimeoutSeconds (60); a provider's own TimeoutSeconds ("cloud": 30) replaces it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_TimeBudget_IsTheGlobalDefault_OrTheProvidersOwn()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene, groupModel: "local");
        Scripted();
        var draft = await DraftAsync(scene);
        (await AssistAsync(scene.Owner, draft.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var local = Script.Asks.Select(a => a.Timeout).ToList();

        await SwitchOnAsync(scene, groupModel: "cloud", allowExternal: true);
        Scripted();
        (await AssistAsync(scene.Owner, draft.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        var cloud = Script.Asks.Select(a => a.Timeout).ToList();

        local.Should().NotBeEmpty().And.OnlyContain(t => t == TimeSpan.FromSeconds(60));
        cloud.Should().NotBeEmpty().And.OnlyContain(t => t == TimeSpan.FromSeconds(30));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_ModelFailure_503_AndTheAuditSaysWhy()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Script.Reset();
        Script.Respond = _ => ModelAnswer.Failed(ModelOutcome.Timeout, TimeSpan.FromSeconds(20));
        var draft = await DraftAsync(scene);

        var response = await AssistAsync(scene.Owner, draft.Id);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Assist.Unavailable");
        JsonNode.Parse((await AssistAuditAsync(draft.Id)).Single().Payload)!["outcome"]!.GetValue<string>().Should().Be("Timeout");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_Images_OfTheCaseOnly_AtMostTheLimit_AndTheModelGetsAStrippedJpeg()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene);
        var other = await DraftAsync(scene);
        using var source = new MagickImage(new MagickColor("#3b5f8e"), 1600, 1200);
        source.SetAttribute("exif:Artist", "Somebody");
        var picture = await _factory.AddImageAsync(draft.Id, 0, "p.jpg", "image/jpeg", source.ToByteArray(MagickFormat.Jpeg), Ct);
        var foreign = await _factory.AddImageAsync(other.Id, 0, "q.jpg", "image/jpeg", TestContent.ImageBytes(MagickFormat.Jpeg), Ct);
        var second = await _factory.AddImageAsync(draft.Id, 1, "r.jpg", "image/jpeg", TestContent.ImageBytes(MagickFormat.Jpeg), Ct);

        var notOfCase = await AssistAsync(scene.Owner, draft.Id, new { imageIds = new[] { foreign.Id } });
        var tooMany = await AssistAsync(scene.Owner, draft.Id, new { imageIds = new[] { picture.Id, second.Id } });
        var asksBefore = Script.Asks.Count;
        var withImage = await AssistAsync(scene.Owner, draft.Id, new { imageIds = new[] { picture.Id } });

        (await notOfCase.ProblemCodeAsync(Ct)).Should().Be("Assist.ImageNotOfCase");
        (await tooMany.ProblemCodeAsync(Ct)).Should().Be("Assist.TooManyImages");
        asksBefore.Should().Be(0);
        withImage.StatusCode.Should().Be(HttpStatusCode.OK, await withImage.Content.ReadAsStringAsync(Ct));
        (await withImage.Content.ReadFromJsonAsync<JsonObject>(Ct))!["imagesUsed"]!.GetValue<int>().Should().Be(1);
        var sent = Script.Asks[0].Jpegs.Should().ContainSingle().Subject;
        using var seen = new MagickImage(sent.ToArray());
        (seen.Format, Math.Max(seen.Width, seen.Height)).Should().Be((MagickFormat.Jpeg, 768u));
        seen.GetAttribute("exif:Artist").Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_QuestionnaireIdParameter_FillsThatFormOnly_OrIsRefused()
    {
        var scene = await SceneAsync();
        await SwitchOnAsync(scene);
        Scripted();
        var draft = await DraftAsync(scene);

        var forced = await scene.Owner.PostAsJsonAsync($"/api/cases/{draft.Id}/assist?questionnaireId={scene.FormId}", new { }, Ct);
        var asks = Script.Asks.Count;
        var refused = await scene.Owner.PostAsJsonAsync($"/api/cases/{draft.Id}/assist?questionnaireId={Guid.NewGuid()}", new { }, Ct);

        forced.StatusCode.Should().Be(HttpStatusCode.OK, await forced.Content.ReadAsStringAsync(Ct));
        asks.Should().Be(1, "the classify step is skipped");
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Assist.FormNotOffered");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_OnlyASystemAdminSwitchesAGroupOn_OnlyUsableModelsAreAccepted()
    {
        var scene = await SceneAsync();
        var version = (await scene.Admin.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", Json, Ct))!.Version;

        var member = await scene.Owner.PutAsJsonAsync($"/api/groups/{scene.Group}/settings", new { version, caseAssist = true }, Ct);
        var unknown = await scene.Admin.PutAsJsonAsync($"/api/groups/{scene.Group}/settings", new { version, caseAssistModel = "nothing" }, Ct);
        var system = await SaveSystemAsync(scene.Admin, s => s["caseAssistModel"] = "nothing");
        var settingsText = await scene.Admin.GetStringAsync("/api/admin/settings", Ct);
        var settings = JsonNode.Parse(settingsText)!;

        settingsText.Should().NotContain("10.1.2.3", "no address is ever shown");
        member.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        unknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        system.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        settings["caseAssistModels"]!.AsArray().Select(m => (m!["name"]!.GetValue<string>(), m["model"]!.GetValue<string>(), m["external"]!.GetValue<bool>()))
            .Should().BeEquivalentTo([("local", "local-model", false), ("cloud", "cloud-model", true)]);
        settings["caseAssistProviders"]!.AsArray().Select(m => (m!["name"]!.GetValue<string>(), m["kind"]!.GetValue<string>(), m["usable"]!.GetValue<bool>(), m["unencrypted"]!.GetValue<bool>(), m["problem"]?.GetValue<string>()))
            .Should().BeEquivalentTo([("local", "fake", true, false, (string?)null), ("cloud", "fake", true, false, (string?)null), ("broken", "openai", false, false, (string?)"BaseUrl uses http to a private network; set Ai__AllowPrivateHttp=true to allow it, or use https")]);
        settings["caseAssistDefaultModel"]!.GetValue<string>().Should().Be("local");
        settings["caseAssistToday"]!["maxCalls"]!.GetValue<int>().Should().BeGreaterThan(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_OlderSettingsPage_WithoutTheNewFields_KeepsThem()
    {
        var scene = await SceneAsync();
        (await SaveSystemAsync(scene.Admin, s =>
        {
            s["caseAssistEnabled"] = true;
            s["caseAssistModel"] = "cloud";
            s["allowExternalAi"] = true;
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var older = await SaveSystemAsync(scene.Admin, s =>
        {
            s.Remove("caseAssistEnabled");
            s.Remove("caseAssistModel");
            s.Remove("allowExternalAi");
            s["contactAddress"] = "help@example.org";
        });

        older.StatusCode.Should().Be(HttpStatusCode.OK, await older.Content.ReadAsStringAsync(Ct));
        var kept = JsonNode.Parse(await scene.Admin.GetStringAsync("/api/admin/settings", Ct))!;
        (kept["caseAssistEnabled"]!.GetValue<bool>(), kept["caseAssistModel"]!.GetValue<string>(), kept["allowExternalAi"]!.GetValue<bool>()).Should().Be((true, "cloud", true));
        (await SaveSystemAsync(scene.Admin, s =>
        {
            s["caseAssistEnabled"] = false;
            s["caseAssistModel"] = string.Empty;
            s["allowExternalAi"] = false;
        })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

// The cap of two calls a day: one request that makes two calls uses it up; the next is refused without a call.
public sealed class SqliteCaseAssistCapTests(SqliteCaseAssistCapApiFactory factory) : IClassFixture<SqliteCaseAssistCapApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Assist_DailyCapReached_503_WithoutAModelCall()
    {
        factory.SkipIfUnavailable();
        var script = factory.Services.GetRequiredService<FakeCaseAssistScript>();
        script.Respond = ask => new ModelAnswer(
            ModelOutcome.Ok,
            JsonNode.Parse(ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal) ? """{"bodySite":null,"questionnaireId":null}""" : """{"q1":null,"q2":null}"""),
            10,
            5,
            null,
            TimeSpan.Zero);
        var scene = await AssistScene.CreateAsync(factory);
        (await SaveAsync(scene.Admin, s => s["caseAssistEnabled"] = true)).StatusCode.Should().Be(HttpStatusCode.OK);
        var version = (await scene.Admin.GetFromJsonAsync<GroupDto>($"/api/groups/{scene.Group}", iPath.Api.Tests.Cases.CaseAccessTests.JsonOptions, Ct))!.Version;
        (await scene.Admin.PutAsJsonAsync($"/api/groups/{scene.Group}/settings", new { version, caseAssist = true }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = await factory.CreateCaseAsync(scene.Group, scene.OwnerId, CaseState.Draft, Ct, description: "Pigmented lesion on the left forearm.");
        await factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == first.Id)).ComplexProperty(c => c.Content).Property(c => c.BodySiteCode).CurrentValue = "C92", Ct);

        var used = await scene.Owner.PostAsJsonAsync($"/api/cases/{first.Id}/assist", new { }, Ct);
        var callsMade = script.Asks.Count;
        var capped = await scene.Owner.PostAsJsonAsync($"/api/cases/{first.Id}/assist", new { }, Ct);

        used.StatusCode.Should().Be(HttpStatusCode.OK, await used.Content.ReadAsStringAsync(Ct));
        callsMade.Should().Be(2);
        capped.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await capped.ProblemCodeAsync(Ct)).Should().Be("Assist.Unavailable");
        script.Asks.Should().HaveCount(2);
    }

    private static async Task<HttpResponseMessage> SaveAsync(HttpClient admin, Action<JsonObject> change)
    {
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        change(current);
        return await admin.PutAsJsonAsync("/api/admin/settings", current, Ct);
    }
}
