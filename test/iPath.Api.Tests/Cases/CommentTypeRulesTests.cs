using System.Net;
using System.Net.Http.Json;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// K1a, rule table P of the K1a report (project archive): who may write which comment type, on the case and on an image. Every row of the
// table runs on both databases; the oracle below is written from the table, not from the code.
public abstract class CommentTypeRulesTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The table: the roles first (404 whatever the type), then the placement (400), then the entitlement (403), else 201.
    private static HttpStatusCode Expected(K1Role role, CommentType type, bool onImage)
    {
        if (role is K1Role.Outsider or K1Role.OtherCommunityAdmin)
        {
            return HttpStatusCode.NotFound;
        }

        if ((type == CommentType.Note) != onImage)
        {
            return HttpStatusCode.BadRequest;
        }

        var allowed = type switch
        {
            CommentType.FinalAssessment => role is K1Role.Moderator or K1Role.Consultant or K1Role.CommunityAdmin or K1Role.SystemAdmin,
            CommentType.FollowUp => role is K1Role.Sender or K1Role.CommunityAdmin or K1Role.SystemAdmin,
            _ => true,
        };
        return allowed ? HttpStatusCode.Created : HttpStatusCode.Forbidden;
    }

    public static TheoryData<K1Role, CommentType, bool> Rows()
    {
        var data = new TheoryData<K1Role, CommentType, bool>();
        foreach (var role in Enum.GetValues<K1Role>())
        {
            foreach (var type in Enum.GetValues<CommentType>())
            {
                foreach (var onImage in new[] { false, true })
                {
                    data.Add(role, type, onImage);
                }
            }
        }

        return data;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rows))]
    public async Task PostComment_ByRoleTypeAndPlacement_AnswersAsTheTableSays(K1Role role, CommentType type, bool onImage)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);

        var response = await scene.PostAsync(role, caseId, "A text.", type.ToString(), onImage ? image.Id : null, Ct);

        var expected = Expected(role, type, onImage);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var stored = await scene.CommentsAsync(_factory, caseId, Ct);
        stored.Select(c => c.Type).Should().Equal(expected == HttpStatusCode.Created ? [type] : []);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(GroupMembershipMode.Own)]
    [InlineData(GroupMembershipMode.InheritDelta)]
    public async Task PostFinalAssessment_ConsultantRowInOwnAndDeltaGroups_Allowed_AMemberWithoutTheRowNot(GroupMembershipMode mode)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, mode, true, Ct);

        var consultant = await scene.PostAsync(K1Role.Consultant, caseId, "Assessment.", "FinalAssessment", null, Ct);
        var member = await scene.PostAsync(K1Role.Member, caseId, "Assessment.", "FinalAssessment", null, Ct);

        (consultant.StatusCode, member.StatusCode).Should().Be((HttpStatusCode.Created, HttpStatusCode.Forbidden));
    }

    // The row flag must be this group's (rule: GroupMember.Consultant of this group; the opt-in alone and a flag in a sibling group decide nothing).
    // The ConsultantElsewhere and ModeratorElsewhere rows of the main table say the same; this one names the three ways in one place.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostFinalAssessment_OptInWithoutThisGroupsFlag_FlagInASiblingGroup_ModeratorOfASiblingGroup_AllForbidden()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetConsultantRowAsync(_factory, group, scene.Ids[K1Role.Consultant], Ct, consultant: false);
        try
        {
            var optInOnly = await scene.PostAsync(K1Role.Consultant, caseId, "Assessment.", "FinalAssessment", null, Ct);
            var elsewhere = await scene.PostAsync(K1Role.ConsultantElsewhere, caseId, "Assessment.", "FinalAssessment", null, Ct);
            var moderatorElsewhere = await scene.PostAsync(K1Role.ModeratorElsewhere, caseId, "Assessment.", "FinalAssessment", null, Ct);

            (optInOnly.StatusCode, elsewhere.StatusCode, moderatorElsewhere.StatusCode).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
            (await scene.DetailsAsync(K1Role.Consultant, caseId, Ct)).WritableCommentTypes.Should().Equal(CommentType.Comment);
        }
        finally
        {
            await K1Scene.SetConsultantRowAsync(_factory, group, scene.Ids[K1Role.Consultant], Ct);
        }
    }

    // A "stale" row: a Member row with the flag in an Inherit group, as it can exist from before M1 (M1 refuses to create one now). It still counts.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostFinalAssessment_StaleConsultantRowInAnInheritGroup_StillCounts()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Inherit, true, Ct);

        var response = await scene.PostAsync(K1Role.Consultant, caseId, "Assessment.", "FinalAssessment", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostFinalAssessment_ConsultantWhoSwitchedTheOptInOffLater_Forbidden_TheRowFlagAloneIsNotEnough()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await SetOptInAsync(scene.Ids[K1Role.Consultant], false);
        try
        {
            var response = await scene.PostAsync(K1Role.Consultant, caseId, "Assessment.", "FinalAssessment", null, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await _factory.WithDbContextAsync(db => db.GroupMembers.AsNoTracking().SingleAsync(m => m.GroupId == group && m.UserId == scene.Ids[K1Role.Consultant], Ct)))
                .Consultant.Should().BeTrue("the opt-in is not copied to the row");
        }
        finally
        {
            await SetOptInAsync(scene.Ids[K1Role.Consultant], true);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostFinalAssessment_ConsultantBannedFromTheGroupOrTheCommunity_NotFound()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await _factory.SaveAsync(
            db => db.GroupMembers.Single(m => m.GroupId == group && m.UserId == scene.Ids[K1Role.Consultant]).Change(GroupRole.Banned, false, "Test ban", _factory.Time.GetUtcNow()),
            Ct);

        var response = await scene.PostAsync(K1Role.Consultant, caseId, "Assessment.", "FinalAssessment", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostFollowUp_SenderWhoLeftTheGroup_NotFound()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (group, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group && m.UserId == scene.Ids[K1Role.Sender])), Ct);

        var response = await scene.PostAsync(K1Role.Sender, caseId, "Follow up.", "FollowUp", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // Inactive types: everyone who is entitled gets 409 (admins too); someone not entitled gets 403 as before, so the setting is not probed.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(K1Role.Moderator, CommentType.FinalAssessment, HttpStatusCode.Conflict)]
    [InlineData(K1Role.Consultant, CommentType.FinalAssessment, HttpStatusCode.Conflict)]
    [InlineData(K1Role.CommunityAdmin, CommentType.FinalAssessment, HttpStatusCode.Conflict)]
    [InlineData(K1Role.SystemAdmin, CommentType.FinalAssessment, HttpStatusCode.Conflict)]
    [InlineData(K1Role.Member, CommentType.FinalAssessment, HttpStatusCode.Forbidden)]
    [InlineData(K1Role.Sender, CommentType.FollowUp, HttpStatusCode.Conflict)]
    [InlineData(K1Role.CommunityAdmin, CommentType.FollowUp, HttpStatusCode.Conflict)]
    [InlineData(K1Role.SystemAdmin, CommentType.FollowUp, HttpStatusCode.Conflict)]
    [InlineData(K1Role.Moderator, CommentType.FollowUp, HttpStatusCode.Forbidden)]
    public async Task PostComment_TypeNotActiveByDefault_EntitledGet409TheOthers403(K1Role role, CommentType type, HttpStatusCode status)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);

        var response = await scene.PostAsync(role, caseId, "A text.", type.ToString(), null, Ct);

        response.StatusCode.Should().Be(status);
        if (status == HttpStatusCode.Conflict)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentTypeNotActive.Code);
        }

        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
    }

    // Settings inheritance: group value wins, then the community's, then the default (Comment on, the other two off).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null, null, false)]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task PostFinalAssessment_CommunityFlagAndGroupOverride_TheGroupWinsThenTheCommunity(bool? community, bool? group, bool written)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var communityId = (await _factory.WithDbContextAsync(db => db.Groups.AsNoTracking().SingleAsync(g => g.Id == groupId, Ct))).CommunityId;
        await K1Scene.SetCommunityActiveAsync(_factory, communityId, CommentType.FinalAssessment, community, Ct);
        await K1Scene.SetActiveAsync(_factory, groupId, CommentType.FinalAssessment, group, Ct);
        try
        {
            var response = await scene.PostAsync(K1Role.Moderator, caseId, "Assessment.", "FinalAssessment", null, Ct);

            response.StatusCode.Should().Be(written ? HttpStatusCode.Created : HttpStatusCode.Conflict);
            var writable = (await scene.DetailsAsync(K1Role.Moderator, caseId, Ct)).WritableCommentTypes!;
            writable.Contains(CommentType.FinalAssessment).Should().Be(written);
        }
        finally
        {
            await K1Scene.SetCommunityActiveAsync(_factory, communityId, CommentType.FinalAssessment, null, Ct);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_CommentSwitchedOffInTheGroup_409ForEveryoneAndNoteStillWorks()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        await K1Scene.SetActiveAsync(_factory, groupId, CommentType.Comment, false, Ct);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);

        var comment = await scene.PostAsync(K1Role.SystemAdmin, caseId, "A comment.", null, null, Ct);
        var note = await scene.PostAsync(K1Role.Member, caseId, "A note.", null, image.Id, Ct);

        (comment.StatusCode, note.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.Created));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_NoTypeGiven_CommentOnTheCaseNoteOnAnImage()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, false, Ct);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);

        await scene.PostAsync(K1Role.Member, caseId, "On the case.", null, null, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        await scene.PostAsync(K1Role.Member, caseId, "On the image.", null, image.Id, Ct);

        (await scene.CommentsAsync(_factory, caseId, Ct)).Select(c => c.Type).Should().Equal(CommentType.Comment, CommentType.Note);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Bogus")]
    [InlineData("")]
    [InlineData("1")]
    public async Task PostComment_UnknownType_400BeforeAnyRightCheck(string type)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);

        var response = await scene.PostAsync(K1Role.Member, caseId, "A text.", type, null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentUnknownType.Code);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_PerRole_ListsTheTypesTheViewerMayWriteAndThatAreOn()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);

        var writable = new Dictionary<K1Role, IReadOnlyList<CommentType>?>();
        foreach (var role in new[] { K1Role.Member, K1Role.Sender, K1Role.Moderator, K1Role.Consultant, K1Role.ConsultantOptInOff, K1Role.CommunityAdmin, K1Role.SystemAdmin })
        {
            writable[role] = (await scene.DetailsAsync(role, caseId, Ct)).WritableCommentTypes;
        }

        foreach (var role in new[] { K1Role.ConsultantElsewhere, K1Role.ModeratorElsewhere })
        {
            writable[role] = (await scene.DetailsAsync(role, caseId, Ct)).WritableCommentTypes;
        }

        writable[K1Role.ConsultantElsewhere].Should().Equal(CommentType.Comment);
        writable[K1Role.ModeratorElsewhere].Should().Equal(CommentType.Comment);
        writable[K1Role.Member].Should().Equal(CommentType.Comment);
        writable[K1Role.ConsultantOptInOff].Should().Equal(CommentType.Comment);
        writable[K1Role.Sender].Should().Equal(CommentType.Comment, CommentType.FollowUp);
        writable[K1Role.Moderator].Should().Equal(CommentType.Comment, CommentType.FinalAssessment);
        writable[K1Role.Consultant].Should().Equal(CommentType.Comment, CommentType.FinalAssessment);
        writable[K1Role.CommunityAdmin].Should().Equal(CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp);
        writable[K1Role.SystemAdmin].Should().Equal(CommentType.Comment, CommentType.FinalAssessment, CommentType.FollowUp);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_TypeOfAnExistingCommentStaysVisibleWhenTheTypeIsSwitchedOff()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        (await scene.PostAsync(K1Role.Moderator, caseId, "Assessment.", "FinalAssessment", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        await K1Scene.SetActiveAsync(_factory, groupId, CommentType.FinalAssessment, false, Ct);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: published, so the member sees it

        var details = await scene.DetailsAsync(K1Role.Member, caseId, Ct);

        details.Comments.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Type = (CommentType?)CommentType.FinalAssessment, Text = "Assessment." });
        details.WritableCommentTypes.Should().Equal(CommentType.Comment);
    }

    // Rule table E: the type never changes by an edit, and an edit or delete does not re-check the type rights (the consultant lost the flag).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_BodyNamesAnotherType_TheTypeStays_AlsoAfterTheAuthorLostTheRight()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var posted = await scene.Clients[K1Role.Moderator].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "Assessment.", type = "FinalAssessment" }, Ct);
        var comment = (await posted.Content.ReadFromJsonAsync<CommentDto>(K1Scene.JsonOptions, Ct))!;
        await K1Scene.SetActiveAsync(_factory, groupId, CommentType.FinalAssessment, false, Ct);
        await _factory.SaveAsync(db => db.GroupMembers.Single(m => m.GroupId == groupId && m.UserId == scene.Ids[K1Role.Moderator]).Change(GroupRole.Member, false, null, _factory.Time.GetUtcNow()), Ct);

        var edit = await scene.Clients[K1Role.Moderator].PutAsJsonAsync($"/api/cases/{caseId}/comments/{comment.Id}", new { text = "Edited assessment.", type = "Comment" }, Ct);

        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync(Ct));
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Type = CommentType.FinalAssessment, Text = "Edited assessment." });
    }

    // Blind cases: the type adds no channel (X4), and the type rules are the same as on a normal case.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(K1Role.Moderator, "FinalAssessment")]
    [InlineData(K1Role.Sender, "FollowUp")]
    [InlineData(K1Role.SystemAdmin, "FinalAssessment")]
    public async Task PostComment_AnyTypeOnABlindCase_NotifiesNobody_AndTheRightsAreTheSame(K1Role role, string type)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);

        var plain = await scene.PostAsync(K1Role.Member, caseId, "Not allowed.", type, null, Ct);
        var allowed = await scene.PostAsync(role, caseId, "Allowed.", type, null, Ct);

        plain.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        allowed.StatusCode.Should().Be(HttpStatusCode.Created, await allowed.Content.ReadAsStringAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId).CountAsync(Ct))).Should().Be(0);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task PostComment_AccountThatCannotAct_RefusedForEveryType(UnableToAct state)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var (client, account) = await _factory.SignedInClientAsync("k1unable", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, iPath.Domain.Communities.CommunityRole.Member, Ct);
        await _factory.MakeUnableToActAsync(account.Id, state);

        var response = await client.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A text.", type = "Comment" }, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Unpublished)]
    [InlineData(CaseState.Removed)]
    public async Task PostComment_CaseNotPublished_409ForEveryTypeTheManagerTriesAndNothingIsWritten(CaseState state)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var @case = await _factory.CreateCaseAsync(groupId, scene.Ids[K1Role.Sender], state, Ct);

        foreach (var type in new[] { "Comment", "FinalAssessment", "FollowUp" })
        {
            var response = await scene.PostAsync(K1Role.SystemAdmin, @case.Id, "A text.", type, null, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotPublished.Code);
        }

        (await scene.CommentsAsync(_factory, @case.Id, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_Anonymous_401()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "A text.", type = "Comment" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private Task SetOptInAsync(Guid userId, bool on) =>
        _factory.SaveAsync(
            db =>
            {
                var profile = db.UserProfiles.Single(p => p.Id == userId);
                profile.Update(profile.ToValues() with { IsConsultant = on });
            },
            Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentTypeRulesTests(SqliteApiFactory factory) : CommentTypeRulesTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentTypeRulesTests(PostgresApiFactory factory) : CommentTypeRulesTests(factory), IClassFixture<PostgresApiFactory>;
