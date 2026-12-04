using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Application.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// W2, the rule table of the W2 report (project archive) (B, M, R4', R11, T, K, W), through HTTP. The access expectations are W1's written table
// (CaseResponseTests.ExpectedWrite), since the body site and the response removal follow the case edit. Questionnaires are global, so each
// test that seeds forms uses body-site codes no other test of the class uses.
public abstract class FormsWizardTests(ApiFactory factory)
{
    private const string Template = "Patient:\nQuestion:";

    private static readonly ConcurrentDictionary<ApiFactory, Task<Scene>> Scenes = new();

    private static readonly JsonSerializerOptions JsonOptions = CaseAccessTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    // B1, B2: the case edit's rule for every state and role.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task BodySite_ByStateAndRole_FollowsTheCaseEditRule(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);

        var response = await scene.Clients[role].PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = created.Version, code = "C77.3" }, Ct);

        var expected = CaseResponseTests.ExpectedWrite(state, role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await CaseAsync(created.Id);
        stored.BodySiteCode.Should().Be(expected == HttpStatusCode.OK ? "C77.3" : "C44.6");
        stored.Version.Should().Be(created.Version + (expected == HttpStatusCode.OK ? 1 : 0));
    }

    // B3
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(" c77.3 ", "C77.3")]
    [InlineData("C42", "C42")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task BodySite_TopographyCode_StoredCleanedBlankClears(string? code, string? stored)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var response = await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = created.Version, code }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await CaseAsync(created.Id)).BodySiteCode.Should().Be(stored);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("C7")]
    [InlineData("C77.33")]
    [InlineData("C40.2.31")]
    [InlineData("C40.2.3100")]
    [InlineData("X12")]
    [InlineData("C77,3")]
    [InlineData("C77.3\u0000")]
    [InlineData("<b>C77</b>")]
    public async Task BodySite_NotATopographyCode_400AndNothingChanges(string code)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var response = await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = created.Version, code }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.BodySiteInvalid");
        (await CaseAsync(created.Id)).Should().BeEquivalentTo(new { BodySiteCode = "C44.6", created.Version });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BodySite_StaleVersion_409AndNothingChanges()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var response = await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = created.Version + 1, code = "C77" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.VersionConflict");
        (await CaseAsync(created.Id)).BodySiteCode.Should().Be("C44.6");
    }

    // B1 for a draft in the trash and for a sender who left the group (the case edit's rule: 404 and 403).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BodySite_TrashedDraft404_SenderWhoLeft403()
    {
        var scene = await SceneAsync();
        var trashed = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == trashed.Id).MoveToTrash(0, Now), Ct);
        var (leaver, account) = await _factory.SignedInClientAsync("w2leaver", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var draft = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id)), Ct);

        var gone = await scene.Owner.PutAsJsonAsync($"/api/cases/{trashed.Id}/body-site", new { version = trashed.Version + 1, code = "C77" }, Ct);
        var left = await leaver.PutAsJsonAsync($"/api/cases/{draft.Id}/body-site", new { version = draft.Version, code = "C77" }, Ct);

        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        left.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CaseAsync(draft.Id)).BodySiteCode.Should().Be("C44.6");
    }

    // B4: the audit names the field, nothing else.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BodySite_AuditNamesTheFieldOnly()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = created.Version, code = "C73" }, Ct);

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == created.Id.ToString() && a.Action == "Edited").ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Payload.Should().Contain("BodySiteCode").And.NotContain("C73");
    }

    // B3 on the first save of the draft (page 1 creates it).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("c50", HttpStatusCode.Created, "C50")]
    [InlineData(null, HttpStatusCode.Created, null)]
    [InlineData("C5", HttpStatusCode.BadRequest, null)]
    public async Task StartCase_BodySite_StoredOrRefused(string? code, HttpStatusCode status, string? stored)
    {
        var scene = await SceneAsync();
        var before = await DraftCountAsync(scene.Group);

        var response = await scene.Owner.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { bodySiteCode = code }, Ct);

        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        if (status == HttpStatusCode.Created)
        {
            var created = (await response.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
            (await CaseAsync(created.Id)).BodySiteCode.Should().Be(stored);
        }
        else
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Case.BodySiteInvalid");
            (await DraftCountAsync(scene.Group)).Should().Be(before);
        }
    }

    // M2: the site's own level first, then its three-character parent; nothing below the site, nothing for a site no level names.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_NearestLevelWins_ThenTheParent_ElseNone()
    {
        var scene = await SceneAsync();
        var exact = await SeedFormAsync("Exact C11.1", ["C11.1"]);
        var parent = await SeedFormAsync("Parent C11", ["C11", "C12.4"]);

        var onExact = await FormsAsync(scene.Member, scene.Group, "C11.1");
        var onSibling = await FormsAsync(scene.Member, scene.Group, "C11.2");
        var onParent = await FormsAsync(scene.Member, scene.Group, "C11");
        var onOther = await FormsAsync(scene.Member, scene.Group, "C12");

        onExact.Should().BeEquivalentTo(new { Site = "C11.1", MatchedAt = "C11.1" });
        onExact.Forms.Select(f => f.QuestionnaireId).Should().Equal(exact);
        onSibling.Should().BeEquivalentTo(new { MatchedAt = "C11" });
        onSibling.Forms.Select(f => f.QuestionnaireId).Should().Equal(parent);
        onParent.Forms.Select(f => f.QuestionnaireId).Should().Equal(parent);
        onOther.MatchedAt.Should().BeNull("C12.4 is below C12; a level never matches downwards");
        onOther.Forms.Select(f => f.QuestionnaireId).Should().Equal([scene.GeneralForm], "no match: the community's General form (WIZ3)");
    }

    // M4: sort order, then name; the first is the default.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_SeveralAtOneLevel_InAdminOrderThenByName()
    {
        var scene = await SceneAsync();
        var alpha = await SeedFormAsync("Alpha", ["C13"], sortOrder: 2);
        var zulu = await SeedFormAsync("Zulu", ["C13"], sortOrder: 1);
        var mike = await SeedFormAsync("Mike", ["C13"], sortOrder: 1);

        var forms = await FormsAsync(scene.Member, scene.Group, "C13.0");

        forms.Forms.Select(f => f.QuestionnaireId).Should().Equal(mike, zulu, alpha);
    }

    // M1, M3: active case-description questionnaires that name the site; never an inactive one, another usage, or one without body sites.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_OnlyActiveCaseDescriptionFormsThatNameTheSite()
    {
        var scene = await SceneAsync();
        var usable = await SeedFormAsync("Usable", ["C14"]);
        await SeedFormAsync("Inactive", ["C14"], active: false);
        await SeedFormAsync("Annotation", ["C14"], usage: QuestionnaireUsage.Annotation);
        await SeedFormAsync("All sites", []);

        var forms = await FormsAsync(scene.Member, scene.Group, "C14");
        var unnamed = await FormsAsync(scene.Member, scene.Group, "C15");

        forms.Forms.Select(f => f.QuestionnaireId).Should().Equal(usable);
        unnamed.Forms.Select(f => f.QuestionnaireId).Should().Equal([scene.GeneralForm], "a form without body sites is not a body-site form (M3); only the General form is left");
    }

    // M1: the active version is served, never a retired one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_ServeTheActiveVersion()
    {
        var scene = await SceneAsync();
        var form = await SeedFormAsync("Versioned", ["C16"]);
        var v2 = await AddVersionAsync(form);

        var forms = await FormsAsync(scene.Member, scene.Group, "C16");

        forms.Forms.Should().ContainSingle().Which.Should().BeEquivalentTo(new { QuestionnaireId = form, VersionId = v2, VersionNumber = 2 });
    }

    // M5, M6
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_BlankSiteNone_BadSite400_OutsiderOf404()
    {
        var scene = await SceneAsync();

        var blank = await scene.Member.GetAsync($"/api/groups/{scene.Group}/forms", Ct);
        var bad = await scene.Member.GetAsync($"/api/groups/{scene.Group}/forms?site=C1", Ct);
        var outsider = await scene.Clients[ContentRole.MemberOtherCommunity].GetAsync($"/api/groups/{scene.Group}/forms?site=C77", Ct);

        blank.StatusCode.Should().Be(HttpStatusCode.OK);
        (await blank.Content.ReadFromJsonAsync<GroupFormsDto>(JsonOptions, Ct))!.Forms.Select(f => f.QuestionnaireId).Should().Equal(scene.GeneralForm);
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bad.ProblemCodeAsync(Ct)).Should().Be("Case.BodySiteInvalid");
        outsider.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // WIZ3, WIZ4 (every group): with no body-site form (no site, or none matches) a group whose community has a General form offers it; a group
    // without one offers nothing; a site that matches keeps its own forms only.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("C97")]
    public async Task Forms_NoBodySiteForm_GroupWithAGeneralFormOffersIt(string site)
    {
        var scene = await SceneAsync();

        var forms = await FormsAsync(scene.Member, scene.Group, site);

        forms.Forms.Select(f => f.QuestionnaireId).Should().Equal(scene.GeneralForm);
        forms.MatchedAt.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_GroupWithoutAGeneralForm_OffersNothingWithoutAMatch()
    {
        var scene = await SceneAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "No general form");
        var group = (await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct)).Id;

        var forms = await FormsAsync(scene.Clients[ContentRole.SystemAdmin], group, "");

        forms.Forms.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Forms_GroupWithAMatch_OffersTheMatchOnly()
    {
        var scene = await SceneAsync();
        var matched = await SeedFormAsync("Matched beside the general form", ["C96"]);

        var forms = await FormsAsync(scene.Member, scene.Group, "C96");

        forms.Forms.Select(f => f.QuestionnaireId).Should().Equal(matched);
        forms.MatchedAt.Should().Be("C96");
    }

    // R4' (WIZ3, WIZ4: every group): a form matched for the case's stored site, or the home community's General form; no other form.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Response_Group_OnlyAFormMatchedForTheCasesSiteOrTheGeneralForm()
    {
        var scene = await SceneAsync();
        var matched = await SeedFormAsync("Matched", ["C17"]);
        var elsewhere = await SeedFormAsync("Elsewhere", ["C18"]);
        var created = await DraftAsync(scene.Group, "C17.2");
        var noSite = await DraftAsync(scene.Group, null);

        var other = await PutResponseAsync(scene.Owner, created.Id, elsewhere, created.Version);
        var withoutSite = await PutResponseAsync(scene.Owner, noSite.Id, matched, noSite.Version);
        var ok = await PutResponseAsync(scene.Owner, created.Id, matched, created.Version);
        var general = await PutResponseAsync(scene.Owner, created.Id, scene.GeneralForm, created.Version + 1);

        foreach (var refused in new[] { other, withoutSite })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await refused.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCaseForm");
        }

        ok.StatusCode.Should().Be(HttpStatusCode.OK);
        general.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ResponsesAsync(created.Id)).Select(r => r.QuestionnaireId).Should().BeEquivalentTo([matched, scene.GeneralForm]);
        (await ResponsesAsync(noSite.Id)).Should().BeEmpty();
    }

    // R4' (review S1): only the nearest level's case-description forms; neither a farther level's form nor a form of another usage that
    // names the site.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Response_Group_NotAFartherLevelNorAnotherUsage()
    {
        var scene = await SceneAsync();
        var exact = await SeedFormAsync("Exact C24.1", ["C24.1"]);
        var parent = await SeedFormAsync("Parent C24", ["C24"]);
        var annotation = await SeedFormAsync("Annotation C24.1", ["C24.1"], usage: QuestionnaireUsage.Annotation);
        var created = await DraftAsync(scene.Group, "C24.1");

        var farther = await PutResponseAsync(scene.Owner, created.Id, parent, created.Version);
        var otherUsage = await PutResponseAsync(scene.Owner, created.Id, annotation, created.Version);
        var nearest = await PutResponseAsync(scene.Owner, created.Id, exact, created.Version);

        foreach (var refused in new[] { farther, otherUsage })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await refused.ProblemCodeAsync(Ct)).Should().Be("Response.NotTheCaseForm");
        }

        nearest.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ResponsesAsync(created.Id)).Should().ContainSingle().Which.QuestionnaireId.Should().Be(exact);
    }

    // R4' keeps W1's exception: a response the case already has stays writable after the site changed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Response_Group_ExistingResponseStaysWritableAfterTheSiteChanged()
    {
        var scene = await SceneAsync();
        var form = await SeedFormAsync("Was matched", ["C19"]);
        var created = await DraftAsync(scene.Group, "C19");
        var first = (await (await PutResponseAsync(scene.Owner, created.Id, form, created.Version)).Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        var moved = (await (await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}/body-site", new { version = first.Version, code = "C20" }, Ct)).Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;

        var again = await PutResponseAsync(scene.Owner, created.Id, form, moved.Version);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // R11 for every state and role: the write rule of the responses.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(StateRoleRows.Representative), MemberType = typeof(StateRoleRows))]
    public async Task RemoveResponse_ByStateAndRole_FollowsTheWriteRule(CaseState state, ContentRole role)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], state, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, scene.GeneralForm, scene.GeneralFormVersion, Answer("kept"))), Ct);

        var response = await scene.Clients[role].DeleteAsync($"/api/cases/{created.Id}/responses/{scene.GeneralForm}?version={created.Version}", Ct);

        var expected = CaseResponseTests.ExpectedWrite(state, role);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        (await ResponsesAsync(created.Id)).Should().HaveCount(expected == HttpStatusCode.OK ? 0 : 1);
        (await CaseAsync(created.Id)).Version.Should().Be(created.Version + (expected == HttpStatusCode.OK ? 1 : 0));
    }

    // R11 (review S2): a sender who left the group or was banned is no editor: the own draft's answers stay (403), a published case is gone (404).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("left")]
    [InlineData("community")]
    [InlineData("group")]
    public async Task RemoveResponse_SenderWhoLeftOrWasBanned_Draft403Published404(string kind)
    {
        var scene = await SceneAsync();
        var (client, account) = await _factory.SignedInClientAsync("w2remove" + kind, Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var draft = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Draft, Ct);
        var published = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Published, Ct);
        foreach (var id in new[] { draft.Id, published.Id })
        {
            await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), id, scene.GeneralForm, scene.GeneralFormVersion, Answer("kept"))), Ct);
        }

        if (kind == "group")
        {
            await _factory.BanGroupMemberAsync(scene.Group, account.Id, "Spam", Ct);
        }
        else
        {
            await _factory.SaveAsync(
                db =>
                {
                    db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id));
                    if (kind == "community")
                    {
                        db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), scene.Home, account.Id, CommunityRole.Banned, "Spam", Now).Value);
                    }
                },
                Ct);
        }

        var onDraft = await client.DeleteAsync($"/api/cases/{draft.Id}/responses/{scene.GeneralForm}?version={draft.Version}", Ct);
        var onPublished = await client.DeleteAsync($"/api/cases/{published.Id}/responses/{scene.GeneralForm}?version={published.Version}", Ct);

        onDraft.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        onPublished.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ResponsesAsync(draft.Id)).Should().ContainSingle();
        (await ResponsesAsync(published.Id)).Should().ContainSingle();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RemoveResponse_Stale409KeepsIt_NoRowChangesNothing()
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        var empty = await _factory.CreateCaseAsync(scene.Group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, scene.GeneralForm, scene.GeneralFormVersion, Answer("kept"))), Ct);

        var stale = await scene.Owner.DeleteAsync($"/api/cases/{created.Id}/responses/{scene.GeneralForm}?version={created.Version + 2}", Ct);
        var none = await scene.Owner.DeleteAsync($"/api/cases/{empty.Id}/responses/{scene.GeneralForm}?version={empty.Version}", Ct);

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ResponsesAsync(created.Id)).Should().ContainSingle();
        none.StatusCode.Should().Be(HttpStatusCode.OK);
        (await none.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Version.Should().Be(empty.Version);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == empty.Id.ToString() && a.Action == "ResponseRemoved").CountAsync(Ct));
        audit.Should().Be(0);
    }

    // WIZ3, the publish rule: the first publication of a draft needs a title, free text that is more than the group's template, or a
    // questionnaire with an answer. This is the old T1/T2 key table, now for a draft without a title.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Template, Template, false)]
    [InlineData(Template, "  patient :\r\n\r\n QUESTION:   ", false)]
    [InlineData(Template, "Patient:\nQuestion:.!?", false)]
    [InlineData(Template, "Patient:​\nQuestion:", false)]
    [InlineData(Template, null, false)]
    [InlineData(Template, "Patient: 34\nQuestion:", true)]
    [InlineData(Template, "Patient: x\nQuestion:", true)]
    [InlineData(Template, "Question:", true)]
    [InlineData(null, null, false)]
    [InlineData(null, " ... \n-", false)]
    [InlineData(null, "a", true)]
    [InlineData(Template, "Пациент: шестьдесят\nВопрос: реактивный?", true)]
    [InlineData(Template, "患者：六十歳", true)]
    [InlineData("Пациент:\nВопрос:", "  пациент :\n ВОПРОС: ", false)]
    [InlineData("Patient: fine\nQuestion:", "Patient: ﬁne\nQuestion:", false)]
    [InlineData(Template, "Ｐａｔｉｅｎｔ:\nＱｕｅｓｔｉｏｎ:", false)]
    [InlineData(Template, "Patient: ３\nQuestion:", true)]
    [InlineData(Template, "Patient: ½\nQuestion:", true)]
    public async Task Publish_WithoutATitle_NeedsTheTextChanged(string? template, string? text, bool accepted)
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(template);
        var created = await UntitledDraftAsync(group, text);

        var response = await PublishAsync(scene.Owner, created);

        response.StatusCode.Should().Be(accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await CaseAsync(created.Id)).State.Should().Be(accepted ? CaseState.Published : CaseState.Draft);
        if (!accepted)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Case.ContentRequired");
        }
    }

    // A title alone is enough, with or without text, template or form.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Only a title", null)]
    [InlineData("Title and the template", Template)]
    public async Task Publish_TitleOnly_Accepted(string title, string? text)
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(Template);
        var created = await UntitledDraftAsync(group, text);
        var edited = await scene.Owner.PutAsJsonAsync($"/api/cases/{created.Id}", new { version = created.Version, title, description = text }, Ct);
        edited.StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await PublishAsync(scene.Owner, await CaseAsync(created.Id));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    // A blank title does not count as one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_BlankTitle_Refused()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null);
        var created = await scene.Owner.PostAsJsonAsync($"/api/groups/{group}/cases", new { title = "   " }, Ct);
        var draft = (await created.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;

        var response = await PublishAsync(scene.Owner, await CaseAsync(draft.Id));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.ContentRequired");
    }

    // A questionnaire counts only with an answer; a stored but empty response does not (the wizard saves answers only).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Publish_WithoutATitle_QuestionnaireNeedsAnAnswer(bool withAnswer, bool accepted)
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(Template);
        var created = await UntitledDraftAsync(group, Template);
        var json = withAnswer ? Answer("fine") : "{\"resourceType\":\"QuestionnaireResponse\",\"status\":\"in-progress\"}";
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), created.Id, scene.GeneralForm, scene.GeneralFormVersion, json)), Ct);

        var response = await PublishAsync(scene.Owner, created);

        response.StatusCode.Should().Be(accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest);
    }

    // Drafts are never refused for lack of content (the wizard creates and saves them before anything is typed); a republication is not checked.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Draft_SavesWithoutContent_AndRepublishIsNotChecked()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(Template);
        var draft = await UntitledDraftAsync(group, null);
        var unpublished = await _factory.CreateCaseAsync(group, scene.Ids[ContentRole.Owner], CaseState.Unpublished, Ct, description: null);

        var saved = await scene.Owner.PutAsJsonAsync($"/api/cases/{draft.Id}", new { version = draft.Version, title = (string?)null, description = (string?)null }, Ct);

        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        (await PublishAsync(scene.Owner, unpublished)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The refusal carries no text: neither the problem body nor the audit nor the log.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Publish_Refused_TheTextReachesNoProblemAuditOrLog()
    {
        const string Marker = "ZZ-CLINICAL-MARKER-5512";
        var scene = await SceneAsync();
        var group = await GroupAsync(Marker);
        var created = await UntitledDraftAsync(group, Marker);
        var logsBefore = _factory.Logs.Events.Count;

        var response = await PublishAsync(scene.Owner, created);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(Marker);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(a => a.ObjectId == created.Id.ToString()).Select(a => a.Payload).ToListAsync(Ct));
        audit.Should().NotContain(p => p.Contains(Marker, StringComparison.Ordinal));
        _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
    }

    // Review N5: a settings save without sortOrder keeps the order; one with it sets it; out of range is refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task QuestionnaireSettings_WithoutSortOrder_KeepTheOrder()
    {
        var scene = await SceneAsync();
        var form = await SeedFormAsync("Ordered", ["C25"], sortOrder: 7);
        var admin = scene.Clients[ContentRole.SystemAdmin];
        var revision = await _factory.WithDbContextAsync(db => db.Questionnaires.Where(q => q.Id == form).Select(q => q.Revision).SingleAsync(Ct));
        var url = $"/api/admin/questionnaires/{form}/settings";

        var without = await admin.PutAsJsonAsync(url, new { revision, name = "Ordered renamed", usage = "CaseDescription", bodySites = new[] { "C25" }, textMode = "AnswerList", templates = Array.Empty<object>() }, Ct);
        var order = await _factory.WithDbContextAsync(db => db.Questionnaires.AsNoTracking().SingleAsync(q => q.Id == form, Ct));
        var outOfRange = await admin.PutAsJsonAsync(url, new { revision = order.Revision, name = "Ordered", usage = "CaseDescription", bodySites = new[] { "C25" }, textMode = "AnswerList", templates = Array.Empty<object>(), sortOrder = 10000 }, Ct);

        without.StatusCode.Should().Be(HttpStatusCode.OK);
        order.Should().BeEquivalentTo(new { Name = "Ordered renamed", SortOrder = 7 });
        (await outOfRange.ProblemCodeAsync(Ct)).Should().Be("Questionnaire.SortOrderInvalid");
    }

    // K1, K2
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTypes_SetByTheGroupsEditorsOnly()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null);
        await _factory.AssignModeratorAsync(group, scene.Ids[ContentRole.Moderator], Ct);
        var url = $"/api/groups/{group}/case-types";

        var answers = new[]
        {
            await scene.Clients[ContentRole.Moderator].PutAsJsonAsync(url, new { caseTypes = new[] { "By moderator" } }, Ct),
            await scene.Clients[ContentRole.CommunityAdminHome].PutAsJsonAsync(url, new { caseTypes = new[] { "By admin" } }, Ct),
            await scene.Clients[ContentRole.SystemAdmin].PutAsJsonAsync(url, new { caseTypes = new[] { "By system admin" } }, Ct),
            await scene.Member.PutAsJsonAsync(url, new { caseTypes = new[] { "By member" } }, Ct),
            await scene.Clients[ContentRole.MemberOtherCommunity].PutAsJsonAsync(url, new { caseTypes = new[] { "By outsider" } }, Ct),
        };

        answers.Select(a => a.StatusCode).Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await StoredGroupAsync(group)).CaseTypes.Should().Equal("By system admin");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseTypes_CleanedOrderKept_BadValuesRefused_EmptyClears()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null);
        var url = $"/api/groups/{group}/case-types";
        var admin = scene.Clients[ContentRole.CommunityAdminHome];

        var cleaned = await admin.PutAsJsonAsync(url, new { caseTypes = new[] { " FNA ", "", "Core\u0007 biopsy", "Excision" } }, Ct);
        var stored = (await StoredGroupAsync(group)).CaseTypes.ToList();
        var twice = await admin.PutAsJsonAsync(url, new { caseTypes = new[] { "FNA", "fna" } }, Ct);
        var tooLong = await admin.PutAsJsonAsync(url, new { caseTypes = new[] { new string('a', Case.CaseTypeMaxLength + 1) } }, Ct);
        var tooMany = await admin.PutAsJsonAsync(url, new { caseTypes = Enumerable.Range(0, Group.MaxCaseTypes + 1).Select(i => $"Type {i}").ToArray() }, Ct);
        var unchanged = (await StoredGroupAsync(group)).CaseTypes.ToList();
        var clear = await admin.PutAsJsonAsync(url, new { caseTypes = Array.Empty<string>() }, Ct);

        cleaned.StatusCode.Should().Be(HttpStatusCode.OK);
        stored.Should().Equal("FNA", "Core biopsy", "Excision");
        (await twice.ProblemCodeAsync(Ct)).Should().Be("Group.CaseTypeInvalid");
        (await tooLong.ProblemCodeAsync(Ct)).Should().Be("Group.CaseTypeInvalid");
        (await tooMany.ProblemCodeAsync(Ct)).Should().Be("Group.TooManyCaseTypes");
        unchanged.Should().Equal(stored);
        clear.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredGroupAsync(group)).CaseTypes.Should().BeEmpty();
    }

    // K3 on the first save.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Core biopsy", HttpStatusCode.Created)]
    [InlineData(" Core biopsy ", HttpStatusCode.Created)]
    [InlineData(null, HttpStatusCode.Created)]
    [InlineData("core biopsy", HttpStatusCode.BadRequest)]
    [InlineData("biopsy", HttpStatusCode.BadRequest)]
    public async Task CaseType_StartInAGroupWithAList_OneOfTheListOrNone(string? caseType, HttpStatusCode status)
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null, "Core biopsy", "FNA");

        var response = await scene.Owner.PostAsJsonAsync($"/api/groups/{group}/cases", new { caseType }, Ct);

        response.StatusCode.Should().Be(status);
        if (status == HttpStatusCode.BadRequest)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be("Case.CaseTypeNotInList");
        }
    }

    // K3, K4 on an edit: only a change is checked, so a type set before the list never blocks another edit.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseType_EditChecksAChangeOnly()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null, "Core biopsy");
        var created = await _factory.CreateCaseAsync(group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        var keep = await EditAsync(scene.Owner, created.Id, created.Version, "Histology");
        var refused = await EditAsync(scene.Owner, created.Id, created.Version + 1, "Other");
        var fromList = await EditAsync(scene.Owner, created.Id, created.Version + 1, "Core biopsy");
        var none = await EditAsync(scene.Owner, created.Id, created.Version + 2, null);

        keep.StatusCode.Should().Be(HttpStatusCode.OK, "Histology is unchanged (set before the list)");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.ProblemCodeAsync(Ct)).Should().Be("Case.CaseTypeNotInList");
        fromList.StatusCode.Should().Be(HttpStatusCode.OK);
        none.StatusCode.Should().Be(HttpStatusCode.OK);
        (await CaseAsync(created.Id)).CaseType.Should().BeNull();
    }

    // K4: not checked with a form (the form owns the type) or with an empty list.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseType_NotCheckedWithAFormOrWithoutAList()
    {
        var scene = await SceneAsync();
        var forms = await GroupAsync(null, "Core biopsy");
        var empty = await GroupAsync(null);
        var withForm = await _factory.CreateCaseAsync(forms, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.QuestionnaireResponses.Add(QuestionnaireResponse.Create(Guid.CreateVersion7(), withForm.Id, scene.GeneralForm, scene.GeneralFormVersion, Answer("x"))), Ct);
        var inEmpty = await _factory.CreateCaseAsync(empty, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);

        (await EditAsync(scene.Owner, withForm.Id, withForm.Version, "excision-from-form")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await EditAsync(scene.Owner, inEmpty.Id, inEmpty.Version, "biopsy")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // WIZ4: the setting is gone; its endpoint is gone, and a client that still sends the property in the settings save is not refused.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task WizardKind_EndpointGone_SettingsSaveIgnoresTheOldProperty()
    {
        var scene = await SceneAsync();
        var group = await GroupAsync(null);
        var admin = scene.Clients[ContentRole.CommunityAdminHome];
        var version = (await admin.GetFromJsonAsync<GroupDto>($"/api/groups/{group}", JsonOptions, Ct))!.Version;

        var put = await admin.PutAsJsonAsync($"/api/groups/{group}/wizard-kind", new { kind = "Forms" }, Ct);
        var save = await admin.PutAsJsonAsync($"/api/groups/{group}/settings", new { version, description = "Kept", wizardKind = "Forms" }, Ct);

        put.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        save.StatusCode.Should().Be(HttpStatusCode.OK, await save.Content.ReadAsStringAsync(Ct));
        (await StoredGroupAsync(group)).Description.Should().Be("Kept");
    }

    // the import owner: an imported-shaped case (null body site, null case type, LegacyType set) goes through the no-site path:
    // no body-site form (only the community's General form is offered), the chips (here the group's list), the changed text, publish. The wizard opens drafts only (CE1), so the case is a draft.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportedShape_NoSitePathToPublish(bool withList)
    {
        var scene = await SceneAsync();
        var group = withList ? await GroupAsync(Template, "Core biopsy") : await GroupAsync(Template);
        var created = await UntitledDraftAsync(group, Template);
        await _factory.SaveAsync(
            db =>
            {
                var entry = db.Entry(db.Cases.Single(c => c.Id == created.Id));
                entry.ComplexProperty(c => c.Content).Property(c => c.BodySiteCode).CurrentValue = null;
                entry.ComplexProperty(c => c.Content).Property(c => c.CaseType).CurrentValue = null;
                entry.ComplexProperty(c => c.Content).Property(c => c.LegacyType).CurrentValue = "Session 12";
            },
            Ct);

        var forms = (await scene.Owner.GetFromJsonAsync<GroupFormsDto>($"/api/groups/{group}/forms", JsonOptions, Ct))!;
        var published = await PublishAsync(scene.Owner, created);
        var edited = await scene.Owner.PutAsJsonAsync(
            $"/api/cases/{created.Id}",
            new { version = created.Version, title = "Imported shape", caseType = withList ? "Core biopsy" : "biopsy", description = "Patient: 61 y\nQuestion: reactive?" },
            Ct);
        var after = (await edited.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!;
        var publishedAfter = await PublishAsync(scene.Owner, await CaseAsync(created.Id));

        forms.Forms.Select(f => f.QuestionnaireId).Should().Equal(scene.GeneralForm);
        published.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the template unchanged");
        edited.StatusCode.Should().Be(HttpStatusCode.OK);
        after.Version.Should().Be(created.Version + 1);
        publishedAfter.StatusCode.Should().Be(HttpStatusCode.OK);
        (await CaseAsync(created.Id)).Should().BeEquivalentTo(new { State = CaseState.Published, LegacyType = "Session 12", BodySiteCode = (string?)null });
    }

    private static string Answer(string text) =>
        $"{{\"resourceType\":\"QuestionnaireResponse\",\"status\":\"in-progress\",\"item\":[{{\"linkId\":\"g0.q\",\"answer\":[{{\"valueString\":\"{text}\"}}]}}]}}";

    private async Task<HttpResponseMessage> PutResponseAsync(HttpClient client, Guid caseId, Guid questionnaireId, int version)
    {
        using var content = new StringContent($"{{\"version\":{version},\"response\":{Answer("w2")}}}", System.Text.Encoding.UTF8, "application/json");
        return await client.PutAsync($"/api/cases/{caseId}/responses/{questionnaireId}", content, Ct);
    }

    private Task<HttpResponseMessage> PublishAsync(HttpClient client, Case @case) =>
        client.PostAsJsonAsync($"/api/cases/{@case.Id}/publish", new { version = @case.Version }, Ct);

    private Task<HttpResponseMessage> EditAsync(HttpClient client, Guid caseId, int version, string? caseType) =>
        client.PutAsJsonAsync($"/api/cases/{caseId}", new { version, title = "Edited", caseType, description = "Text" }, Ct);

    private async Task<GroupFormsDto> FormsAsync(HttpClient client, Guid group, string site) =>
        (await client.GetFromJsonAsync<GroupFormsDto>($"/api/groups/{group}/forms?site={Uri.EscapeDataString(site)}", JsonOptions, Ct))!;

    private async Task<Case> UntitledDraftAsync(Guid group, string? description)
    {
        var scene = await SceneAsync();
        var started = await scene.Owner.PostAsJsonAsync($"/api/groups/{group}/cases", new { description }, Ct);
        started.StatusCode.Should().Be(HttpStatusCode.Created, await started.Content.ReadAsStringAsync(Ct));
        return await CaseAsync((await started.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Id);
    }

    private async Task<Case> DraftAsync(Guid group, string? site)
    {
        var scene = await SceneAsync();
        var created = await _factory.CreateCaseAsync(group, scene.Ids[ContentRole.Owner], CaseState.Draft, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == created.Id)).ComplexProperty(c => c.Content).Property(c => c.BodySiteCode).CurrentValue = site, Ct);
        return await CaseAsync(created.Id);
    }

    // An Inherit group of the home community, so the scene's owner is a member.
    private async Task<Guid> GroupAsync(string? template, params string[] caseTypes)
    {
        var scene = await SceneAsync();
        var group = (await _factory.CreateGroupAsync(scene.Home, GroupMembershipMode.Inherit, Ct)).Id;
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Groups.Single(g => g.Id == group);
                row.SetCaseTemplate(template, Now);
                row.SetCaseTypes(caseTypes, Now);
            },
            Ct);
        return group;
    }

    private async Task<Guid> SeedFormAsync(string name, string[] sites, int sortOrder = 0, bool active = true, QuestionnaireUsage usage = QuestionnaireUsage.CaseDescription)
    {
        var id = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("w2"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Questionnaires.Single(q => q.Id == id);
                row.ChangeSettings(row.Revision, name, usage, sites, QuestionnaireTextMode.AnswerList, [], Now, sortOrder).Value.Should().Be(Domain.Common.Unit.Value);
                row.SetActive(active, Now);
            },
            Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, (await SceneAsync()).Home, id, usage, Ct, priority: sortOrder);
        return id;
    }

    private async Task<Guid> AddVersionAsync(Guid questionnaireId)
    {
        Guid added = default;
        await _factory.SaveAsync(
            db =>
            {
                var questionnaire = db.Questionnaires.Single(q => q.Id == questionnaireId);
                var current = db.QuestionnaireVersions.Single(v => v.QuestionnaireId == questionnaireId && v.Status == QuestionnaireVersionStatus.Active);
                var file = FhirQuestionnaireFile.Parse(TestQuestionnaires.Fhir(questionnaire.FhirId), 1024 * 1024).Value;
                var version = questionnaire.AddVersion(Guid.CreateVersion7(), current, file, false, "next.json", Now).Value;
                db.QuestionnaireVersions.Add(version);
                added = version.Id;
            },
            Ct);
        return added;
    }

    private Task<Case> CaseAsync(Guid id) => _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == id, Ct));

    private Task<Group> StoredGroupAsync(Guid id) => _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == id, Ct));

    private Task<int> DraftCountAsync(Guid group) => _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.GroupId == group, Ct));

    private Task<List<QuestionnaireResponse>> ResponsesAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.QuestionnaireResponses.AsNoTracking().Where(r => r.CaseId == caseId).ToListAsync(Ct));

    // Group: a group of the home community. GeneralForm: the home community's General form (no body sites).
    private sealed record Scene(
        Dictionary<ContentRole, HttpClient> Clients,
        Dictionary<ContentRole, Guid> Ids,
        Guid Home,
        Guid Group,
        Guid GeneralForm,
        Guid GeneralFormVersion)
    {
        public HttpClient Owner => Clients[ContentRole.Owner];

        public HttpClient Member => Clients[ContentRole.Member];
    }

    private Task<Scene> SceneAsync() => Scenes.GetOrAdd(_factory, f => CreateSceneAsync(f));

    private static async Task<Scene> CreateSceneAsync(ApiFactory factory)
    {
        var ct = CancellationToken.None;
        var home = await factory.CreateCommunityAsync(ct, "Forms wizard");
        var other = await factory.CreateCommunityAsync(ct, "Forms elsewhere");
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
            var (client, account) = await factory.SignedInClientAsync($"w2{role}".ToLowerInvariant(), ct, roles);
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
        var general = await TestQuestionnaires.SeedAsync(factory, TestQuestionnaires.NewId("w2general"), ct);
        var generalVersion = await factory.WithDbContextAsync(db => db.QuestionnaireVersions.Where(v => v.QuestionnaireId == general).Select(v => v.Id).SingleAsync(ct));
        await factory.SaveAsync(
            db =>
            {
                db.Communities.Single(c => c.Id == home.Id).SetGeneralForm(general, factory.Time.GetUtcNow());
            },
            ct);
        return new Scene(clients, ids, home.Id, group.Id, general, generalVersion);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteFormsWizardTests(SqliteApiFactory factory) : FormsWizardTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresFormsWizardTests(PostgresApiFactory factory) : FormsWizardTests(factory), IClassFixture<PostgresApiFactory>;
