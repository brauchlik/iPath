using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// K1c, rule table P and E of the K1c report (project archive): the code of a comment is allowed when the type's morphology field is on, the code is well
// formed and, when the effective value set is loaded, a member of it. The synthetic fixture folder is loaded by every test host.
public abstract class CommentMorphologyTests(ApiFactory factory)
{
    private const string Code = ValueSetFixture.CodeA;
    private const string Other = ValueSetFixture.CodeB;
    private const string Outside = ValueSetFixture.CodeNotInSet;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static K1Role WriterOf(CommentType type) => type switch
    {
        CommentType.FinalAssessment => K1Role.Moderator,
        CommentType.FollowUp => K1Role.Sender,
        _ => K1Role.Member,
    };

    public static TheoryData<CommentType> Types() => new(CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp);

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Types))]
    public async Task PostComment_FieldOnAndCodeInTheValueSet_StoredAndShown(CommentType type)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, type, true, Ct);

        var response = await scene.PostCodedAsync(WriterOf(type), caseId, "A text.", type.ToString(), $" {Code} ", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().MorphologyCode.Should().Be(Code);
        (await scene.DetailsAsync(WriterOf(type), caseId, Ct)).Comments.Single().MorphologyCode.Should().Be(Code);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Outside)]
    [InlineData("9901/0")]
    [InlineData("99011/3")]
    public async Task PostComment_CodeOutsideTheValueSet_400AndNothingStored(string code)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);

        var response = await scene.PostCodedAsync(K1Role.Member, caseId, "A text.", "Comment", code, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.MorphologyNotAllowed.Code);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
    }

    // Unset and an explicit off both mean: no morphology field, so any code is refused (the toggle is ignored if this fails).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostComment_FieldOffOrUnset_AnyCodeRefused_NoCodeAccepted(bool explicitOff)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        if (explicitOff)
        {
            await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, false, Ct);
        }

        var coded = await scene.PostCodedAsync(K1Role.Member, caseId, "A text.", "Comment", Code, Ct);
        var plain = await scene.PostCodedAsync(K1Role.Member, caseId, "A text.", "Comment", null, Ct);

        (coded.StatusCode, plain.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.Created));
        (await coded.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.MorphologyNotAllowed.Code);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().MorphologyCode.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostNote_AnyCode_400_ANoteNeverCarriesOne()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        foreach (var type in K1Types)
        {
            await K1Scene.SetMorphologyAsync(_factory, group, type, true, Ct);
        }

        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);
        var response = await scene.Clients[K1Role.Member].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A note.", type = "Note", documentId = image.Id, morphologyCode = Code }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.MorphologyNotAllowed.Code);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
    }

    private static readonly CommentType[] K1Types = [CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp];

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("abc")]
    [InlineData("9901")]
    [InlineData("9901/4")]
    [InlineData("990/3")]
    [InlineData("9901/33")]
    [InlineData("9901/3\0")]
    [InlineData("<b>9901/3</b>")]
    [InlineData("M9901/3")]
    [InlineData("990-990")]
    public async Task PostComment_MalformedCode_400Invalid(string code)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);

        var response = await scene.PostCodedAsync(K1Role.Member, caseId, "A text.", "Comment", code, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.MorphologyInvalid.Code);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
    }

    // Order: the entitlement (403) and the active flag (409) come before the code, so the field is not probed through a write.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_NotEntitledOrInactive_403And409BeforeTheCode_Outsider404()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.FinalAssessment, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.FollowUp, true, Ct);
        await K1Scene.SetActiveAsync(_factory, group, CommentType.FollowUp, true, Ct);

        var notEntitled = await scene.PostCodedAsync(K1Role.Member, caseId, "A text.", "FollowUp", "9999/9", Ct);
        var inactive = await scene.PostCodedAsync(K1Role.Moderator, caseId, "A text.", "FinalAssessment", "9999/9", Ct);
        var outsider = await scene.PostCodedAsync(K1Role.Outsider, caseId, "A text.", "Comment", "9999/9", Ct);

        (notEntitled.StatusCode, inactive.StatusCode, outsider.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Conflict, HttpStatusCode.NotFound));
    }

    // The group's toggle wins when set (also off), null inherits the community's (a group override that is ignored fails this).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_CommunityOnInherited_GroupOffWins_GroupOnWinsOverCommunityOff()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetCommunityMorphologyAsync(_factory, scene.Home, CommentType.Comment, true, Ct);
        try
        {
            var inherited = await scene.PostCodedAsync(K1Role.Member, caseId, "One.", "Comment", Code, Ct);
            await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, false, Ct);
            var off = await scene.PostCodedAsync(K1Role.Member, caseId, "Two.", "Comment", Code, Ct);
            await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, null, Ct);
            var inheritedAgain = await scene.PostCodedAsync(K1Role.Member, caseId, "Three.", "Comment", Code, Ct);
            await K1Scene.SetCommunityMorphologyAsync(_factory, scene.Home, CommentType.Comment, false, Ct);
            var communityOff = await scene.PostCodedAsync(K1Role.Member, caseId, "Four.", "Comment", Code, Ct);
            await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
            var groupOn = await scene.PostCodedAsync(K1Role.Member, caseId, "Five.", "Comment", Code, Ct);

            new[] { inherited, off, inheritedAgain, communityOff, groupOn }.Select(r => r.StatusCode)
                .Should().Equal(HttpStatusCode.Created, HttpStatusCode.BadRequest, HttpStatusCode.Created, HttpStatusCode.BadRequest, HttpStatusCode.Created);
        }
        finally
        {
            await K1Scene.SetCommunityMorphologyAsync(_factory, scene.Home, CommentType.Comment, null, Ct);
        }
    }

    // The value set decides the membership: the group's own set wins over the community's, null inherits it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_MembershipFollowsTheEffectiveValueSet_GroupOverrideWins()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        await K1Scene.SetCommunityValueSetAsync(_factory, scene.Home, ValueSetKind.Morphology, ValueSetFixture.MorphologyFive, Ct);
        try
        {
            var communitySet = await scene.PostCodedAsync(K1Role.Member, caseId, "One.", "Comment", "99011/3", Ct);
            var communitySetOld = await scene.PostCodedAsync(K1Role.Member, caseId, "Two.", "Comment", Code, Ct);
            await K1Scene.SetValueSetAsync(_factory, group, ValueSetKind.Morphology, ValueSetFixture.Morphology, Ct);
            var groupSet = await scene.PostCodedAsync(K1Role.Member, caseId, "Three.", "Comment", Code, Ct);
            var groupSetFive = await scene.PostCodedAsync(K1Role.Member, caseId, "Four.", "Comment", "99011/3", Ct);

            new[] { communitySet, communitySetOld, groupSet, groupSetFive }.Select(r => r.StatusCode)
                .Should().Equal(HttpStatusCode.Created, HttpStatusCode.BadRequest, HttpStatusCode.Created, HttpStatusCode.BadRequest);
        }
        finally
        {
            await K1Scene.SetCommunityValueSetAsync(_factory, scene.Home, ValueSetKind.Morphology, null, Ct);
        }
    }

    // D5: an effective set that is not loaded (the file is gone) cannot be checked: the pattern is all that counts.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_EffectiveSetNotLoaded_AWellFormedCodeIsAccepted_TheFieldStillNeedsToBeOn()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetValueSetAsync(_factory, group, ValueSetKind.Morphology, "removed-later", Ct);

        var fieldOff = await scene.PostCodedAsync(K1Role.Member, caseId, "One.", "Comment", Outside, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var accepted = await scene.PostCodedAsync(K1Role.Member, caseId, "Two.", "Comment", Outside, Ct);
        var malformed = await scene.PostCodedAsync(K1Role.Member, caseId, "Three.", "Comment", "nope", Ct);

        (fieldOff.StatusCode, accepted.StatusCode, malformed.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.Created, HttpStatusCode.BadRequest));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_CommentMorphology_ListsTheWritableTypesWithTheFieldOn_AndTheEffectiveValueSetIds()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.FinalAssessment, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.FollowUp, false, Ct);
        await K1Scene.SetValueSetAsync(_factory, group, ValueSetKind.Topography, ValueSetFixture.TopographyBones, Ct);

        var member = await scene.DetailsAsync(K1Role.Member, caseId, Ct);
        var moderator = await scene.DetailsAsync(K1Role.Moderator, caseId, Ct);

        member.CommentMorphology.Should().Equal(CommentType.Comment);
        moderator.CommentMorphology.Should().Equal(CommentType.Comment, CommentType.FinalAssessment);
        member.ValueSets.Should().BeEquivalentTo(new { EffectiveMorphology = ValueSetFixture.Morphology, EffectiveTopography = ValueSetFixture.TopographyBones });
    }

    // E: the edit rights decide the code too; a changed code must pass the write rule, an unchanged one stays valid when the field or set moved on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_AuthorWithinGraceTime_ChangesClearsAndKeepsTheCode()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);

        var changed = await EditAsync(scene, K1Role.Member, caseId, id, "Same text.", Other);
        var storedChanged = await CodeAsync(scene, caseId);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, false, Ct);
        var untouched = await EditAsync(scene, K1Role.Member, caseId, id, "Edited text.", null);
        var storedKept = await CodeAsync(scene, caseId);
        var cleared = await EditAsync(scene, K1Role.Member, caseId, id, "Edited text.", string.Empty);
        var storedCleared = await CodeAsync(scene, caseId);

        new[] { changed, untouched, cleared }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        (storedChanged, storedKept, storedCleared).Should().Be((Other, Other, null));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_CodeOutsideTheSetOrMalformedOrFieldOff_400AndTheTextIsNotChangedEither()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);

        var outside = await EditAsync(scene, K1Role.Member, caseId, id, "New text.", Outside);
        var malformed = await EditAsync(scene, K1Role.Member, caseId, id, "New text.", "nope");
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, false, Ct);
        var fieldOff = await EditAsync(scene, K1Role.Member, caseId, id, "New text.", Other);

        new[] { outside, malformed, fieldOff }.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.BadRequest);
        var stored = (await scene.CommentsAsync(_factory, caseId, Ct)).Single();
        (stored.Text, stored.MorphologyCode).Should().Be(("Coded.", Code));
    }

    // The comparison with the stored code is made after trimming, so an unchanged code stays valid when the value set has moved on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_UnchangedCodeWithWhiteSpace_StaysValidAfterTheValueSetMovedOn()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);
        await K1Scene.SetValueSetAsync(_factory, group, ValueSetKind.Morphology, ValueSetFixture.MorphologyFive, Ct);

        var response = await EditAsync(scene, K1Role.Member, caseId, id, "New text.", $" {Code} ");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await CodeAsync(scene, caseId)).Should().Be(Code);
    }

    // A Note never carries a code, also by an edit, whatever the Comment type's field says.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditNote_WithAValidCode_400NotAllowed()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);
        var note = await scene.Clients[K1Role.Member].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A note.", type = "Note", documentId = image.Id }, Ct);
        var id = (await note.Content.ReadFromJsonAsync<CommentDto>(K1Scene.JsonOptions, Ct))!.Id;

        var response = await EditAsync(scene, K1Role.Member, caseId, id, "A note.", Code);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.MorphologyNotAllowed.Code);
        (await CodeAsync(scene, caseId)).Should().BeNull();
    }

    // After the grace time only a manager edits; the author and the others are refused before the code is looked at.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(K1Role.Member, HttpStatusCode.Conflict)]
    [InlineData(K1Role.Sender, HttpStatusCode.Forbidden)]
    [InlineData(K1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(K1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(K1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(K1Role.Outsider, HttpStatusCode.NotFound)]
    [InlineData(K1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task EditComment_AfterTheGraceTime_OnlyManagersChangeTheCode_AuditedWithoutContent(K1Role role, HttpStatusCode status)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        var response = await EditAsync(scene, role, caseId, id, "Coded.", Other);

        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        (await CodeAsync(scene, caseId)).Should().Be(status == HttpStatusCode.OK ? Other : Code);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == caseId.ToString() && e.Action == "CommentEdited").ToListAsync(Ct));
        if (status == HttpStatusCode.OK)
        {
            var payload = audit.Should().ContainSingle().Which.Payload;
            payload.Should().Contain("Morphology").And.NotContain("Text").And.NotContain("Coded.");
            CarriesCode(payload, Other).Should().BeFalse(payload);
        }
        else
        {
            audit.Should().BeEmpty();
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_RemovesTheCode_TheTombstoneAndTheAuditCarryNone()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: published, so the moderator sees it

        var response = await scene.Clients[K1Role.Moderator].DeleteAsync($"/api/cases/{caseId}/comments/{id}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await CodeAsync(scene, caseId)).Should().BeNull();
        var details = await scene.DetailsAsync(K1Role.Sender, caseId, Ct);
        details.Comments.Single().Should().BeEquivalentTo(new { Removed = true, MorphologyCode = (string?)null });
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == caseId.ToString()).Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().NotContain(p => CarriesCode(p, Code), "no audit payload may carry the code");
    }

    // Blind: a hidden opinion's code is in no read path of anyone who may not see the opinion; it appears with the opinion.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_CodeOfAHiddenOpinionIsInNoRead_AppearsWhenTheViewerHasLockedTheirOwn_NoNotification()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        await K1Scene.SetMorphologyAsync(_factory, group, CommentType.Comment, true, Ct);
        var id = await PostIdAsync(scene, K1Role.Member, caseId, Code);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        var hidden = await scene.Clients[K1Role.Sender].GetStringAsync($"/api/cases/{caseId}", Ct);
        var own = await scene.Clients[K1Role.Member].GetStringAsync($"/api/cases/{caseId}", Ct);
        (await scene.PostCodedAsync(K1Role.Sender, caseId, "Mine.", "Comment", null, Ct)).EnsureSuccessStatusCode();
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        var revealed = await scene.Clients[K1Role.Sender].GetStringAsync($"/api/cases/{caseId}", Ct);

        hidden.Should().NotContain(id.ToString()).And.NotContain("\"morphologyCode\":\"");
        own.Should().Contain("\"morphologyCode\":\"" + Code);
        revealed.Should().Contain("\"morphologyCode\":\"" + Code);
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().AnyAsync(n => n.CaseId == caseId, Ct))).Should().BeFalse();
    }

    private async Task<Guid> PostIdAsync(K1Scene scene, K1Role role, Guid caseId, string? code)
    {
        var response = await scene.PostCodedAsync(role, caseId, "Coded.", "Comment", code, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(K1Scene.JsonOptions, Ct))!.Id;
    }

    private Task<HttpResponseMessage> EditAsync(K1Scene scene, K1Role role, Guid caseId, Guid commentId, string text, string? code) =>
        scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/comments/{commentId}", new { text, morphologyCode = code }, Ct);

    // True when a JSON string value of the payload is the code, its number part, or contains the whole code. A plain substring check on the raw JSON would
    // also match four digits inside a random id, so the values are compared, not the text.
    private static bool CarriesCode(string payload, string code)
    {
        var number = code.Split('/')[0];
        using var doc = System.Text.Json.JsonDocument.Parse(payload);
        return Strings(doc.RootElement).Any(v => v == number || v.Contains(code, StringComparison.Ordinal));

        static IEnumerable<string> Strings(System.Text.Json.JsonElement e) => e.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => [e.GetString()!],
            System.Text.Json.JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value)),
            System.Text.Json.JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings),
            _ => [],
        };
    }

    private async Task<string?> CodeAsync(K1Scene scene, Guid caseId) => (await scene.CommentsAsync(_factory, caseId, Ct)).Single().MorphologyCode;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentMorphologyTests(SqliteApiFactory factory) : CommentMorphologyTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentMorphologyTests(PostgresApiFactory factory) : CommentMorphologyTests(factory), IClassFixture<PostgresApiFactory>;
