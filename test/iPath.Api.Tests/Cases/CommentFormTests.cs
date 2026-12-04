using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Application.Questionnaires;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using iPath.Domain.Questionnaires;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// K1b, rule table P (form rows), E, F of the K1b report (project archive): the calculated comment forms and their stored answers.
public abstract class CommentFormTests(ApiFactory factory)
{
    private const string Secret = "SECRET-ANSWER";

    private static readonly string Answers = $$"""{"resourceType":"QuestionnaireResponse","status":"completed","item":[{"linkId":"g0.q","answer":[{"valueString":"{{Secret}}"}]}]}""";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DateTimeOffset Now => _factory.Time.GetUtcNow();

    // The writer of each type in the K1 scene: a member writes Comment, a moderator a FinalAssessment, the sender a FollowUp.
    public static TheoryData<CommentType> Types() => new(CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp);

    private static K1Role WriterOf(CommentType type) => type switch
    {
        CommentType.FinalAssessment => K1Role.Moderator,
        CommentType.FollowUp => K1Role.Sender,
        _ => K1Role.Member,
    };

    private static QuestionnaireUsage UsageOf(CommentType type) => type switch
    {
        CommentType.FinalAssessment => QuestionnaireUsage.FinalAssessment,
        CommentType.FollowUp => QuestionnaireUsage.FollowUp,
        _ => QuestionnaireUsage.Annotation,
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Types))]
    public async Task PostComment_FormOfTheTypesUsageForTheBodySite_AnswersStoredOnTheActiveVersion_TextOptional(CommentType type)
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], UsageOf(type));

        var response = await PostFormAsync(scene, WriterOf(type), caseId, type, form, text: "");

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var stored = await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(Ct));
        var active = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().SingleAsync(v => v.QuestionnaireId == form && v.Status == QuestionnaireVersionStatus.Active, Ct));
        (stored.QuestionnaireId, stored.VersionId, stored.Json).Should().Be((form, active.Id, Answers));
        var dto = (await scene.DetailsAsync(WriterOf(type), caseId, Ct));
        dto.Comments.Single().Form.Should().BeEquivalentTo(new { QuestionnaireId = form, VersionId = active.Id, Response = Answers });
        dto.CommentForms.Should().ContainSingle().Which.Should().BeEquivalentTo(new { VersionId = active.Id, QuestionnaireId = form, VersionNumber = 1 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_FormTogetherWithText_Created_TheTextIsTheFurtherComments()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);

        var response = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "Further comments.");

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().Text.Should().Be("Further comments.");
    }

    // The wrong form for the comment: never stored, whatever else is right.
    public static TheoryData<string> WrongForms() => new("usage", "farther level", "no body sites", "inactive", "case description", "another site");

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(WrongForms))]
    public async Task PostComment_FormNotMatchingUsageSiteOrState_409NotTheCommentFormAndNothingStored(string kind)
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var wrong = kind switch
        {
            "usage" => await SeedFormAsync("Assessment form", ["C44.6"], QuestionnaireUsage.FinalAssessment),
            "farther level" => await SeedWithNearerAsync(),
            "no body sites" => await SeedFormAsync("No sites", [], QuestionnaireUsage.Annotation),
            "inactive" => await SeedFormAsync("Inactive", ["C44.6"], QuestionnaireUsage.Annotation, active: false),
            "case description" => await SeedFormAsync("Description", ["C44.6"], QuestionnaireUsage.CaseDescription),
            _ => await SeedFormAsync("Elsewhere", ["C50"], QuestionnaireUsage.Annotation),
        };

        var response = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, wrong, text: "x");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ResponseNotTheCommentForm.Code);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(Ct))).Should().Be(0);

        // The case has a nearer level (C44.6) form, the C44 one is the farther level.
        async Task<Guid> SeedWithNearerAsync()
        {
            await SeedFormAsync("Nearer", ["C44.6"], QuestionnaireUsage.Annotation);
            return await SeedFormAsync("Farther", ["C44"], QuestionnaireUsage.Annotation);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_CaseWithoutBodySite_NoFormIsOffered_409()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Any", ["C44", "C44.6"], QuestionnaireUsage.Annotation);
        await _factory.SaveAsync(db => db.Cases.Single(c => c.Id == caseId).SetBodySite(null, Now), Ct);

        var response = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "x");
        var offered = await scene.Clients[K1Role.Member].GetFromJsonAsync<GroupFormsDto>($"/api/cases/{caseId}/comment-forms?type=Comment", K1Scene.JsonOptions, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        offered!.Forms.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_NoteWithAForm_409_RetiredOrForeignVersion_409_BadAnswers_400_NoTextNoForm_400()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var other = await SeedFormAsync("Other", ["C50"], QuestionnaireUsage.Annotation);
        var retired = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().SingleAsync(v => v.QuestionnaireId == form, Ct));
        var current = await AddVersionAsync(form);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);
        var foreign = await _factory.WithDbContextAsync(db => db.QuestionnaireVersions.AsNoTracking().SingleAsync(v => v.QuestionnaireId == other, Ct));

        var note = await scene.Clients[K1Role.Member].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "n", type = "Note", documentId = image.Id, form = new { questionnaireId = form, response = Answers } }, Ct);
        var old = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, "x", versionId: retired.Id);
        var other1 = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, "x", versionId: foreign.Id);
        var bad = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, "x", response: "{\"resourceType\":\"Other\"}");
        var blank = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, "x", response: "not json");
        var empty = await scene.Clients[K1Role.Member].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "", type = "Comment" }, Ct);
        var ok = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, "x", versionId: current);

        new[] { note, old, other1, bad, blank, empty, ok }.Select(r => r.StatusCode).Should().Equal(
            HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Created);
        (await old.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ResponseVersionNotAllowed.Code);
        (await bad.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ResponseInvalid.Code);
        (await empty.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentRequired.Code);
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(Ct))).Should().Be(1);
    }

    // F: the forms offered for a type, nearest level first; whoever sees the case.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CommentForms_OfferedByUsageAndNearestLevel_AdminOrder_OutsiderAnonymousAndBadTypeRefused()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await SeedFormAsync("Farther", ["C44"], QuestionnaireUsage.Annotation);
        var second = await SeedFormAsync("Second", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 2);
        var first = await SeedFormAsync("First", ["C44.6"], QuestionnaireUsage.Annotation, sortOrder: 1);
        var assessment = await SeedFormAsync("Assessment", ["C44"], QuestionnaireUsage.FinalAssessment);
        using var anonymous = _factory.CreateBrowser();
        var url = (string type) => $"/api/cases/{caseId}/comment-forms?type={type}";

        var comment = await scene.Clients[K1Role.Member].GetFromJsonAsync<GroupFormsDto>(url("Comment"), K1Scene.JsonOptions, Ct);
        var final = await scene.Clients[K1Role.Member].GetFromJsonAsync<GroupFormsDto>(url("FinalAssessment"), K1Scene.JsonOptions, Ct);
        var followUp = await scene.Clients[K1Role.Member].GetFromJsonAsync<GroupFormsDto>(url("FollowUp"), K1Scene.JsonOptions, Ct);
        var outsider = await scene.Clients[K1Role.Outsider].GetAsync(url("Comment"), Ct);
        var note = await scene.Clients[K1Role.Member].GetAsync(url("Note"), Ct);
        var unknown = await scene.Clients[K1Role.Member].GetAsync(url("Bogus"), Ct);
        var anonymousResponse = await anonymous.GetAsync(url("Comment"), Ct);

        comment!.MatchedAt.Should().Be("C44.6");
        comment.Forms.Select(f => f.QuestionnaireId).Should().Equal(first, second);
        (final!.MatchedAt, final.Forms.Select(f => f.QuestionnaireId)).Should().BeEquivalentTo(("C44", new[] { assessment }));
        followUp!.Forms.Should().BeEmpty();
        (outsider.StatusCode, note.StatusCode, unknown.StatusCode, anonymousResponse.StatusCode)
            .Should().Be((HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized));
    }

    // E: the edit rights decide the answers too; no form can be added or removed by an edit; the audit names the field, never the content.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_AuthorReplacesTheAnswers_AuditedWithoutContent_NoFormToReplace409_BadAnswers400_TextMayBeEmpty()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var withForm = await PostIdAsync(await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: ""));
        var plain = await PostIdAsync(await scene.PostAsync(K1Role.Member, caseId, "Plain.", "Comment", null, Ct));
        var changed = Answers.Replace(Secret, "OTHER-ANSWER", StringComparison.Ordinal);

        var ok = await EditAsync(scene, K1Role.Member, caseId, withForm, "", changed);
        var noForm = await EditAsync(scene, K1Role.Member, caseId, plain, "Plain.", changed);
        var bad = await EditAsync(scene, K1Role.Member, caseId, withForm, "", "{}");
        var emptyPlain = await EditAsync(scene, K1Role.Member, caseId, plain, "", null);

        (ok.StatusCode, noForm.StatusCode, bad.StatusCode, emptyPlain.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(Ct))).Json.Should().Be(changed);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == caseId.ToString() && e.Action == "CommentEdited").Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Should().Contain("Answers").And.NotContain("ANSWER").And.NotContain("Text");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(K1Role.Member, HttpStatusCode.Conflict)]
    [InlineData(K1Role.Sender, HttpStatusCode.Forbidden)]
    [InlineData(K1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(K1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(K1Role.Outsider, HttpStatusCode.NotFound)]
    public async Task EditComment_AnswersAfterTheGraceTime_OnlyManagers(K1Role role, HttpStatusCode status)
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var id = await PostIdAsync(await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: ""));
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        var changed = Answers.Replace(Secret, "OTHER-ANSWER", StringComparison.Ordinal);

        var response = await EditAsync(scene, role, caseId, id, "", changed);

        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(Ct))).Json.Should().Be(status == HttpStatusCode.OK ? changed : Answers);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_RemovesTheResponse_TheTombstoneAndEveryReadCarryNoAnswers()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var id = await PostIdAsync(await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: ""));
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: published, so the moderator sees it

        var response = await scene.Clients[K1Role.Moderator].DeleteAsync($"/api/cases/{caseId}/comments/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(Secret);
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(Ct))).Should().Be(0);
        var read = await scene.Clients[K1Role.Sender].GetStringAsync($"/api/cases/{caseId}", Ct);
        read.Should().NotContain(Secret);
        var details = await scene.DetailsAsync(K1Role.Sender, caseId, Ct);
        details.Comments.Single().Form.Should().BeNull();
        details.CommentForms.Should().BeEmpty();
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().NotContain(p => p.Contains(Secret));
    }

    // K1b fix round m1: "absent leaves it" holds for the text too when the comment has a form.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_AnswersOnlyWithoutText_TheFurtherCommentsStay()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var id = await PostIdAsync(await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "Further comments."));
        var changed = Answers.Replace(Secret, "OTHER-ANSWER", StringComparison.Ordinal);

        var response = await scene.Clients[K1Role.Member].PutAsJsonAsync($"/api/cases/{caseId}/comments/{id}", new { response = changed }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().Text.Should().Be("Further comments.");
        (await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(Ct))).Json.Should().Be(changed);
    }

    // m2: no text and no answer is an empty comment: refused on a post and on an edit that empties the text.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Comment_NoTextAndNoAnswer_400TextRequired_OnPostAndOnAnEditThatEmptiesTheText()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        const string noAnswers = """{"resourceType":"QuestionnaireResponse","status":"completed","item":[{"linkId":"g0.q","answer":[]}]}""";
        var empty = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: " ", response: noAnswers);
        var bare = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "", response: """{"resourceType":"QuestionnaireResponse"}""");
        var withText = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "Words.", response: noAnswers);
        var id = await PostIdAsync(withText);

        var emptied = await EditAsync(scene, K1Role.Member, caseId, id, "", null);
        var emptiedAndCleared = await EditAsync(scene, K1Role.Member, caseId, id, "", noAnswers);
        var emptiedWithAnswers = await EditAsync(scene, K1Role.Member, caseId, id, "", Answers);

        (empty.StatusCode, bare.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await empty.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentRequired.Code);
        (emptied.StatusCode, emptiedAndCleared.StatusCode, emptiedWithAnswers.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.OK));
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().ContainSingle().Which.Text.Should().BeEmpty();
    }

    // m5: comment forms are short; the case read carries every visible one. m3: one response per comment, enforced by the database.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Response_OverTheCommentCap_400_AndTheDatabaseHoldsOneResponsePerComment()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var padding = new string('a', CommentResponse.MaxBytes);
        var big = Answers.Replace(Secret, padding, StringComparison.Ordinal);
        var small = Answers.Replace(Secret, new string('a', CommentResponse.MaxBytes / 2), StringComparison.Ordinal);

        var tooBig = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "x", response: big);
        var fits = await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "x", response: small);
        var id = await PostIdAsync(fits);
        var editBig = await EditAsync(scene, K1Role.Member, caseId, id, "x", big);
        var existing = await _factory.WithDbContextAsync(db => db.CommentResponses.AsNoTracking().SingleAsync(Ct));
        var second = () => _factory.SaveAsync(db => db.CommentResponses.Add(CommentResponse.Create(Guid.CreateVersion7(), id, existing.QuestionnaireId, existing.VersionId, Answers)), Ct);

        (tooBig.StatusCode, editBig.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await tooBig.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.ResponseInvalid.Code);
        await second.Should().ThrowAsync<Exception>();
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(Ct))).Should().Be(1);
    }

    // m6b: the author's own delete before the lock removes the response row too.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_ByItsAuthorBeforeTheLock_RemovesTheResponseRow()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        var id = await PostIdAsync(await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: ""));

        var response = await scene.Clients[K1Role.Member].DeleteAsync($"/api/cases/{caseId}/comments/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.CommentResponses.CountAsync(Ct))).Should().Be(0);
    }

    // Blind: hidden answers are in no read of anyone who may not see the opinion, appear with it, and nothing is mailed or notified.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_AnswersOfAHiddenOpinionAreInNoRead_AppearOnceTheViewerLockedTheirOwn_NoNotification_RevealCarriesTheForm()
    {
        var scene = await K1Scene.OfAsync(_factory);
        await ResetAsync();
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        var form = await SeedFormAsync("Form", ["C44"], QuestionnaireUsage.Annotation);
        (await PostFormAsync(scene, K1Role.Member, caseId, CommentType.Comment, form, text: "")).EnsureSuccessStatusCode();
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        var hidden = await scene.Clients[K1Role.Sender].GetStringAsync($"/api/cases/{caseId}", Ct);
        var own = await scene.Clients[K1Role.Member].GetStringAsync($"/api/cases/{caseId}", Ct);
        var moderatorBefore = await scene.Clients[K1Role.Moderator].GetStringAsync($"/api/cases/{caseId}", Ct);
        var reveal = await scene.Clients[K1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct);
        (await scene.PostAsync(K1Role.Sender, caseId, "Mine.", "Comment", null, Ct)).EnsureSuccessStatusCode();
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        var revealed = await scene.Clients[K1Role.Sender].GetStringAsync($"/api/cases/{caseId}", Ct);

        hidden.Should().NotContain(Secret).And.NotContain("commentForms\":[{");
        moderatorBefore.Should().NotContain(Secret);
        own.Should().Contain(Secret);
        reveal.StatusCode.Should().Be(HttpStatusCode.OK);
        (await reveal.Content.ReadAsStringAsync(Ct)).Should().Contain(Secret).And.Contain("commentForms");
        revealed.Should().Contain(Secret);
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().AnyAsync(n => n.CaseId == caseId, Ct))).Should().BeFalse();
    }

    private async Task<HttpResponseMessage> PostFormAsync(K1Scene scene, K1Role role, Guid caseId, CommentType type, Guid questionnaireId, string text, Guid? versionId = null, string? response = null) =>
        await scene.Clients[role].PostAsJsonAsync(
            $"/api/cases/{caseId}/comments",
            new { text, type = type.ToString(), form = new { questionnaireId, versionId, response = response ?? Answers } },
            Ct);

    private Task<HttpResponseMessage> EditAsync(K1Scene scene, K1Role role, Guid caseId, Guid commentId, string text, string? response) =>
        scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/comments/{commentId}", new { text, response }, Ct);

    private static async Task<Guid> PostIdAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(K1Scene.JsonOptions, Ct))!.Id;
    }

    // The questionnaires are global to the database: every test starts without the forms and answers of the others.
    private Task ResetAsync() => _factory.SaveAsync(
        db =>
        {
            db.CommentResponses.RemoveRange(db.CommentResponses);
            foreach (var questionnaire in db.Questionnaires.Where(q => q.Active))
            {
                questionnaire.SetActive(false, Now);
            }
        },
        Ct);

    private async Task<Guid> SeedFormAsync(string name, string[] sites, QuestionnaireUsage usage, int sortOrder = 0, bool active = true)
    {
        var id = await TestQuestionnaires.SeedAsync(_factory, TestQuestionnaires.NewId("k1b"), Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Questionnaires.Single(q => q.Id == id);
                row.ChangeSettings(row.Revision, name, usage, sites, QuestionnaireTextMode.AnswerList, [], Now, sortOrder).Value.Should().Be(Domain.Common.Unit.Value);
                row.SetActive(active, Now);
            },
            Ct);
        await TestQuestionnaires.LinkToCommunityAsync(_factory, (await K1Scene.OfAsync(_factory)).Home, id, usage, Ct, priority: sortOrder);
        return id;
    }

    // A new active version (the earlier one is retired).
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

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentFormTests(SqliteApiFactory factory) : CommentFormTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentFormTests(PostgresApiFactory factory) : CommentFormTests(factory), IClassFixture<PostgresApiFactory>;
