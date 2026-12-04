using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// D1, blind opinions (consensus): in a blind case an opinion counts only when locked (its author locked it, or its grace
// time ended). A viewer sees another's opinion only when that one is locked and the viewer has a locked opinion of
// their own; their own always. No exception for the sender; managers see the case like a member and reveal on demand,
// audited each time.
public abstract class BlindOpinionTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    public enum Viewer
    {
        MemberWithoutOpinion,
        MemberWithUnlockedOpinion,
        MemberWithLockedOpinion,
        SenderWithoutOpinion,
        SenderWithLockedOpinion,
        ModeratorWithoutOpinion,
        CommunityAdminWithoutOpinion,
        SystemAdminWithoutOpinion,
        ModeratorWithLockedOpinion,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan Grace => CommentSettings.DefaultGraceTime;

    // The visibility table. Break checks: the sender exempt again turns SenderWithoutOpinion red; dropping "locked" from
    // the others' side turns the MemberWithLockedOpinion/unlocked row red; dropping the viewer's own lock turns
    // MemberWithUnlockedOpinion red; a manager exempt again turns the *WithoutOpinion manager rows red.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.MemberWithoutOpinion, false, false, 0)]
    [InlineData(Viewer.MemberWithoutOpinion, true, false, 1)]
    [InlineData(Viewer.MemberWithUnlockedOpinion, false, false, 0)]
    [InlineData(Viewer.MemberWithUnlockedOpinion, true, true, 0)] // CGRACE1: a draft counts as an opinion given
    [InlineData(Viewer.MemberWithLockedOpinion, false, false, 0)]
    [InlineData(Viewer.MemberWithLockedOpinion, true, true, 0)]
    [InlineData(Viewer.SenderWithoutOpinion, false, false, 0)]
    [InlineData(Viewer.SenderWithoutOpinion, true, false, 1)]
    [InlineData(Viewer.SenderWithLockedOpinion, false, false, 0)]
    [InlineData(Viewer.SenderWithLockedOpinion, true, true, 0)]
    [InlineData(Viewer.ModeratorWithoutOpinion, false, false, 0)]
    [InlineData(Viewer.ModeratorWithoutOpinion, true, false, 1)]
    [InlineData(Viewer.CommunityAdminWithoutOpinion, true, false, 1)]
    [InlineData(Viewer.SystemAdminWithoutOpinion, true, false, 1)]
    [InlineData(Viewer.ModeratorWithLockedOpinion, false, false, 0)]
    [InlineData(Viewer.ModeratorWithLockedOpinion, true, true, 0)]
    public async Task CaseDetails_BlindCase_OthersOpinionShownOnlyWhenBothLocked(Viewer viewer, bool othersLocked, bool seesIt, int hiddenCount)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var others = await PostAsync(scene, D1Role.Member, caseId, "The other's opinion.");
        if (othersLocked)
        {
            await LockAsync(scene, D1Role.Member, caseId, others.Id);
        }

        var role = RoleOf(viewer);
        var own = viewer.ToString().EndsWith("WithoutOpinion", StringComparison.Ordinal) ? null : await PostAsync(scene, role, caseId, "My opinion.");
        if (own is not null && viewer.ToString().EndsWith("WithLockedOpinion", StringComparison.Ordinal))
        {
            await LockAsync(scene, role, caseId, own.Id);
        }

        var details = await scene.DetailsAsync(role, caseId, Ct);

        details.Comments.Any(c => c.Id == others.Id).Should().Be(seesIt);
        details.Comments.Select(c => c.Id).Should().BeEquivalentTo(own is null ? (seesIt ? [others.Id] : []) : (seesIt ? new[] { own.Id, others.Id } : [own.Id]));
        details.CommentCount.Should().Be(details.Comments.Count, "the count tells no more than the list");
        details.HiddenOpinionCount.Should().Be(hiddenCount);
        details.BlindOpinions.Should().BeTrue();
        details.CanRevealOpinions.Should().Be(D1Scene.Manages(role) && hiddenCount > 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_Author_AlwaysSeesTheirOwnUnlockedOpinion()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var mine = await PostAsync(scene, D1Role.Member, caseId, "Still thinking.");

        var details = await scene.DetailsAsync(D1Role.Member, caseId, Ct);

        details.Comments.Should().ContainSingle().Which.Should().BeEquivalentTo(new { mine.Id, Locked = false, CanLock = true, CanEdit = true });
        details.CommentsHidden.Should().BeFalse("CGRACE1: the caller's draft counts as an opinion given");
    }

    // Auto-lock: the grace time ends on the clock, no job runs.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_GraceTimeEnds_OpinionLocksAndShowsToTheLockedOthers()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var mine = await PostAsync(scene, D1Role.SecondMember, caseId, "Mine.");
        await LockAsync(scene, D1Role.SecondMember, caseId, mine.Id);
        var theirs = await PostAsync(scene, D1Role.Member, caseId, "Theirs.");
        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Should().NotContain(c => c.Id == theirs.Id);

        _factory.Time.Advance(Grace - TimeSpan.FromSeconds(1));
        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Should().NotContain(c => c.Id == theirs.Id);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));

        var details = await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct);
        details.Comments.Should().ContainSingle(c => c.Id == theirs.Id).Which.Locked.Should().BeTrue();
        var author = await scene.DetailsAsync(D1Role.Member, caseId, Ct);
        author.Comments.Select(c => c.Id).Should().BeEquivalentTo([mine.Id, theirs.Id], "the author's own opinion locked by grace counts too");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_ImportedOpinions_CountAsLocked()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var old = await _factory.AddCommentAsync(caseId, scene.Ids[D1Role.Member], "Old opinion.", _factory.Time.GetUtcNow().AddYears(-3), Ct);
        var mine = await PostAsync(scene, D1Role.SecondMember, caseId, "Mine.");
        await LockAsync(scene, D1Role.SecondMember, caseId, mine.Id);

        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Should().Contain(c => c.Id == old.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_OpinionOnAnImage_FollowsTheSameRule()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", null, Ct);
        var response = await scene.Clients[D1Role.Member].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text = "On the image.", documentId = image.Id }, Ct);
        var onImage = (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        await LockAsync(scene, D1Role.Member, caseId, onImage.Id);

        var details = await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct);

        (details.Comments.Count, details.HiddenOpinionCount).Should().Be((0, 1));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task RevealHiddenOpinions_Manager_GetsTheLockedOnesAndAnAuditEntryEachTime(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var locked = await PostAsync(scene, D1Role.Member, caseId, "Locked.");
        await LockAsync(scene, D1Role.Member, caseId, locked.Id);
        var unlocked = await PostAsync(scene, D1Role.SecondMember, caseId, "Unlocked.");

        var first = await RevealAsync(scene, role, caseId);
        var second = await RevealAsync(scene, role, caseId);

        first.Comments.Select(c => c.Id).Should().BeEquivalentTo([locked.Id], "unlocked opinions of others stay hidden");
        second.Comments.Select(c => c.Id).Should().BeEquivalentTo([locked.Id]);
        var audit = await CaseAuditAsync(caseId, "HiddenOpinionsRevealed");
        audit.Should().HaveCount(2);
        audit.Should().AllSatisfy(e => e.Should().BeEquivalentTo(new { UserId = scene.Ids[role].ToString(), Payload = "{\"Count\":1}" }));
        (await scene.DetailsAsync(role, caseId, Ct)).Comments.Should().NotContain(c => c.Id == locked.Id || c.Id == unlocked.Id, "the reveal holds for its request only");
    }

    // E1 rule K1 (the maintainer, 8 Nov: blind opinions are online only): opinions, locks and a manager's reveal produce no mail at all, not a
    // per-comment mail, not a digest line. The digest runs on purpose, with every participant otherwise eligible.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_OpinionsLocksAndReveal_SendNoMailToAnyone()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var participants = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().Where(u => scene.Ids.Values.Contains(u.Id)).Select(u => u.Email!).ToListAsync(Ct));
        var rowsBefore = await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => participants.Contains(m.Recipient), Ct));

        var caseId = await BlindCaseAsync(scene);
        var owner = await PostAsync(scene, D1Role.Owner, caseId, "Owner's opinion.");
        var first = await PostAsync(scene, D1Role.Member, caseId, "First opinion.");
        var second = await PostAsync(scene, D1Role.SecondMember, caseId, "Second opinion.");
        await LockAsync(scene, D1Role.Owner, caseId, owner.Id);
        await LockAsync(scene, D1Role.Member, caseId, first.Id);
        await LockAsync(scene, D1Role.SecondMember, caseId, second.Id);
        await RevealAsync(scene, D1Role.Moderator, caseId);
        await RevealAsync(scene, D1Role.CommunityAdmin, caseId);
        await RevealAsync(scene, D1Role.SystemAdmin, caseId);
        // Whatever else the case produced in the bell (a comment or new-case row of an older build, say) is no reason for a mail either.
        await _factory.SaveAsync(
            db =>
            {
                foreach (var id in scene.Ids.Values)
                {
                    db.Notifications.Add(Domain.Notifications.Notification.CaseComment(Guid.CreateVersion7(), id, scene.Ids[D1Role.Owner], caseId, _factory.Time.GetUtcNow()));
                }
            },
            Ct);
        var digest = _factory.Services.GetServices<iPath.Infrastructure.Jobs.IDailyCleanup>().Single(c => c.Name == "UnreadDigest");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await digest.RunAsync(scope.ServiceProvider, Ct);
        }

        _factory.Time.Advance(TimeSpan.FromHours(3));
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => participants.Contains(m.Recipient), Ct))).Should().Be(rowsBefore);
        foreach (var address in participants)
        {
            (await _factory.Mailpit.MessagesToAsync(address, Ct)).Should().BeEmpty();
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.Member, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task RevealHiddenOpinions_NoManager_RefusedAndNotAudited(D1Role role, HttpStatusCode status)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var locked = await PostAsync(scene, D1Role.SecondMember, caseId, "Locked.");
        await LockAsync(scene, D1Role.SecondMember, caseId, locked.Id);

        var response = await scene.Clients[role].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct);

        response.StatusCode.Should().Be(status);
        (await CaseAuditAsync(caseId, "HiddenOpinionsRevealed")).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RevealHiddenOpinions_CaseNotBlind_409()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);

        var response = await scene.Clients[D1Role.Moderator].PostAsync($"/api/cases/{@case.Id}/hidden-opinions", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotBlind.Code);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.Moderator, HttpStatusCode.NotFound)]
    public async Task LockComment_AnotherOnesUnlockedOpinion_404AsIfItDidNotExist(D1Role role, HttpStatusCode status)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var theirs = await PostAsync(scene, D1Role.Member, caseId, "Theirs.");

        var response = await scene.Clients[role].PostAsync($"/api/cases/{caseId}/comments/{theirs.Id}/lock", null, Ct);

        response.StatusCode.Should().Be(status);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentNotFound.Code);
    }

    // Fix round R3 (provisional for the maintainer): a manager reaches a hidden (locked) opinion of someone else only after revealing
    // the hidden opinions of that case; before, edit and lock answer 404 as for a comment that does not exist.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task EditOrLock_HiddenOpinionByManager_404UntilRevealed(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var theirs = await PostAsync(scene, D1Role.Member, caseId, "Locked and hidden.");
        await LockAsync(scene, D1Role.Member, caseId, theirs.Id);
        var client = scene.Clients[role];

        var editBefore = await client.PutAsJsonAsync($"/api/cases/{caseId}/comments/{theirs.Id}", new { text = "Changed." }, Ct);
        var lockBefore = await client.PostAsync($"/api/cases/{caseId}/comments/{theirs.Id}/lock", null, Ct);
        await RevealAsync(scene, role, caseId);
        var lockAfter = await client.PostAsync($"/api/cases/{caseId}/comments/{theirs.Id}/lock", null, Ct);
        var editAfter = await client.PutAsJsonAsync($"/api/cases/{caseId}/comments/{theirs.Id}", new { text = "Changed by a manager." }, Ct);

        (editBefore.StatusCode, await editBefore.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.NotFound, CaseErrors.CommentNotFound.Code));
        (lockBefore.StatusCode, await lockBefore.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.NotFound, CaseErrors.CommentNotFound.Code));
        lockAfter.StatusCode.Should().Be(HttpStatusCode.Forbidden, "only the author locks");
        editAfter.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // A reveal by another manager does not open the opinions for this one.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_RevealedByAnotherManager_Still404()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var theirs = await PostAsync(scene, D1Role.Member, caseId, "Locked and hidden.");
        await LockAsync(scene, D1Role.Member, caseId, theirs.Id);
        await RevealAsync(scene, D1Role.SystemAdmin, caseId);

        var edit = await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/cases/{caseId}/comments/{theirs.Id}", new { text = "Changed." }, Ct);

        edit.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LockComment_Twice_409Locked()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var mine = await PostAsync(scene, D1Role.Member, caseId, "Mine.");
        await LockAsync(scene, D1Role.Member, caseId, mine.Id);

        var again = await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{mine.Id}/lock", null, Ct);

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await again.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentLocked.Code);
        var stored = await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(m => m.Id == mine.Id, Ct));
        stored.LockedAt.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task LockComment_NormalCase_409NotAnOpinionAndNoLockButton()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var mine = await PostAsync(scene, D1Role.Member, @case.Id, "A normal comment.");

        var response = await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{@case.Id}/comments/{mine.Id}/lock", null, Ct);

        mine.CanLock.Should().BeFalse();
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentNotAnOpinion.Code);
        (await scene.DetailsAsync(D1Role.SecondMember, @case.Id, Ct)).Comments.Should().BeEmpty("CGRACE1: a draft is only its author's");
        _factory.Time.Advance(Grace);
        var other = await scene.DetailsAsync(D1Role.SecondMember, @case.Id, Ct);
        (other.Comments.Count, other.HiddenOpinionCount, other.BlindOpinions).Should().Be((1, 0, false), "normal comments show to everybody once published");
    }

    // X4 (H1 rule B, the maintainer 8 Nov): a blind case's opinions never leave the app. Post, lock, grace expiry, republish, a manager's reveal
    // and a manager's edit after the lock create no notification for anyone (the owner has a locked opinion, so would see them).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_EveryCommentPath_NotifiesNobody()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var owners = await PostAsync(scene, D1Role.Owner, caseId, "The sender's opinion.");
        await LockAsync(scene, D1Role.Owner, caseId, owners.Id);
        var locked = await PostAsync(scene, D1Role.Member, caseId, "Locked by its author.");
        await LockAsync(scene, D1Role.Member, caseId, locked.Id);
        await PostAsync(scene, D1Role.SecondMember, caseId, "Locked by the grace time.");
        _factory.Time.Advance(Grace + TimeSpan.FromSeconds(1));
        (await scene.DetailsAsync(D1Role.Owner, caseId, Ct)).Comments.Should().HaveCount(3, "every opinion is locked and the sender has one");
        var owner = scene.Clients[D1Role.Owner];
        (await owner.PostAsync($"/api/cases/{caseId}/unpublish", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.PostAsJsonAsync($"/api/cases/{caseId}/publish", new { version = await VersionAsync(caseId) }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await RevealAsync(scene, D1Role.Moderator, caseId);
        (await scene.Clients[D1Role.Moderator].PutAsJsonAsync($"/api/cases/{caseId}/comments/{locked.Id}", new { text = "Edited by the moderator." }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await NotificationsAboutAsync(caseId)).Should().BeEmpty();
    }

    // X4 concept (1): the sender and the managers reveal to everyone by switching blind opinions off; every viewer then sees every
    // opinion, and nobody is notified.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Owner)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task BlindCase_SwitchedOffBySenderOrManager_EveryViewerSeesEveryOpinion_NotifiesNobody(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var unlocked = await PostAsync(scene, D1Role.Member, caseId, "Unlocked.");
        var locked = await PostAsync(scene, D1Role.SecondMember, caseId, "Locked.");
        await LockAsync(scene, D1Role.SecondMember, caseId, locked.Id);
        _factory.Time.Advance(Grace); // CGRACE1: the other one's draft is published at the end of its grace time

        var response = await SwitchOffAsync(scene, role, caseId);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        foreach (var viewer in new[] { D1Role.Owner, D1Role.Member, D1Role.SecondMember, D1Role.Moderator })
        {
            var details = await scene.DetailsAsync(viewer, caseId, Ct);
            details.Comments.Select(c => c.Id).Should().BeEquivalentTo([unlocked.Id, locked.Id], viewer.ToString());
            (details.BlindOpinions, details.HiddenOpinionCount).Should().Be((false, 0));
        }

        (await NotificationsAboutAsync(caseId)).Should().BeEmpty();
    }

    // Fix round N12: positive control. Once blind opinions are off, a new comment notifies the owner as on any case; the opinions posted
    // while blind never do, not even afterwards.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_AfterTheSwitchOff_ANewCommentNotifiesTheOwner()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        await PostAsync(scene, D1Role.Member, caseId, "While blind.");
        await _factory.PublishCommentsAsync(Ct); // CGRACE1: published while blind: it never notifies
        (await SwitchOffAsync(scene, D1Role.Moderator, caseId)).StatusCode.Should().Be(HttpStatusCode.OK);

        await PostAsync(scene, D1Role.SecondMember, caseId, "After the switch-off.");
        await _factory.PublishCommentsAsync(Ct);

        (await NotificationsAboutAsync(caseId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { OwnerId = scene.Ids[D1Role.Owner], ActorId = (Guid?)scene.Ids[D1Role.SecondMember] });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_SwitchOffByAPlainMember_403AndStillBlind()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        await PostAsync(scene, D1Role.Member, caseId, "Mine.");

        var response = await SwitchOffAsync(scene, D1Role.Member, caseId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, Ct))).CommentsHiddenUntilOwnComment.Should().BeTrue();
    }

    // X4 (a): a manager may edit any comment after the lock, on a blind and a normal case; every such edit is audited with the editor's
    // id and the comment's id, never the text. (Deleting a comment has no route at all: see the guard test below.)
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Moderator, true)]
    [InlineData(D1Role.CommunityAdmin, true)]
    [InlineData(D1Role.SystemAdmin, true)]
    [InlineData(D1Role.Moderator, false)]
    [InlineData(D1Role.CommunityAdmin, false)]
    [InlineData(D1Role.SystemAdmin, false)]
    public async Task EditComment_ManagerAfterTheLock_AllowedAndAuditedWithoutText(D1Role role, bool blind)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = blind ? await BlindCaseAsync(scene) : (await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id;
        var theirs = await PostAsync(scene, D1Role.Member, caseId, "The author's words.");
        if (blind)
        {
            await LockAsync(scene, D1Role.Member, caseId, theirs.Id);
            await RevealAsync(scene, role, caseId);
        }
        else
        {
            _factory.Time.Advance(Grace + TimeSpan.FromSeconds(1));
        }

        var edit = await scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/comments/{theirs.Id}", new { text = "Corrected by a manager." }, Ct);

        edit.StatusCode.Should().Be(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync(Ct));
        var audit = await CaseAuditAsync(caseId, "CommentEdited");
        audit.Should().ContainSingle().Which.Should().BeEquivalentTo(new { UserId = scene.Ids[role].ToString(), Payload = $$"""{"CommentId":"{{theirs.Id}}","Fields":["Text"]}""" });
        if (blind)
        {
            (await NotificationsAboutAsync(caseId)).Should().BeEmpty();
        }
    }

    // X4 guard of the existing rule (write once): after their lock an author can neither edit nor delete their opinion; before it they
    // see no other opinion.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Opinion_AuthorAfterTheLock_NoEditNoDelete_BeforeTheLockSeesNoOther()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = await BlindCaseAsync(scene);
        var theirs = await PostAsync(scene, D1Role.SecondMember, caseId, "Theirs.");
        await LockAsync(scene, D1Role.SecondMember, caseId, theirs.Id);
        var mine = await PostAsync(scene, D1Role.Member, caseId, "Mine.");
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Select(c => c.Id).Should().BeEquivalentTo([mine.Id, theirs.Id], "CGRACE1: their draft counts as an opinion given");
        await LockAsync(scene, D1Role.Member, caseId, mine.Id);
        var member = scene.Clients[D1Role.Member];

        var edit = await member.PutAsJsonAsync($"/api/cases/{caseId}/comments/{mine.Id}", new { text = "Changed my mind." }, Ct);
        var delete = await member.DeleteAsync($"/api/cases/{caseId}/comments/{mine.Id}", Ct);

        (edit.StatusCode, await edit.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.Conflict, CaseErrors.CommentLocked.Code));
        delete.IsSuccessStatusCode.Should().BeFalse("no route deletes a comment");
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Select(c => c.Id).Should().BeEquivalentTo([mine.Id, theirs.Id]);
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(m => m.Id == mine.Id, Ct))).Text.Should().Be("Mine.");
    }

    private async Task<HttpResponseMessage> SwitchOffAsync(D1Scene scene, D1Role role, Guid caseId)
    {
        var stored = await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, Ct));
        return await scene.Clients[role].PutAsJsonAsync(
            $"/api/cases/{caseId}",
            new { version = stored.Version, title = stored.Title, accessionNo = stored.AccessionNo, caseType = stored.CaseType, description = stored.Description, blindOpinions = false },
            Ct);
    }

    private Task<int> VersionAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Cases.Where(c => c.Id == caseId).Select(c => c.Version).SingleAsync(Ct));

    private Task<List<Domain.Notifications.Notification>> NotificationsAboutAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId).ToListAsync(Ct));

    private static D1Role RoleOf(Viewer viewer) => viewer switch
    {
        Viewer.SenderWithoutOpinion or Viewer.SenderWithLockedOpinion => D1Role.Owner,
        Viewer.ModeratorWithoutOpinion or Viewer.ModeratorWithLockedOpinion => D1Role.Moderator,
        Viewer.CommunityAdminWithoutOpinion => D1Role.CommunityAdmin,
        Viewer.SystemAdminWithoutOpinion => D1Role.SystemAdmin,
        _ => D1Role.SecondMember,
    };

    private async Task<Guid> BlindCaseAsync(D1Scene scene, Guid? group = null)
    {
        var @case = await _factory.CreateCaseAsync(group ?? scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        await _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.Id == @case.Id);
                db.Entry(row).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true;
            },
            Ct);
        return @case.Id;
    }

    private static async Task<CommentDto> PostAsync(D1Scene scene, D1Role role, Guid caseId, string text)
    {
        var response = await scene.Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
    }

    private static async Task LockAsync(D1Scene scene, D1Role role, Guid caseId, Guid commentId)
    {
        var response = await scene.Clients[role].PostAsync($"/api/cases/{caseId}/comments/{commentId}/lock", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { Locked = true, CanLock = false });
    }

    private static async Task<RevealedOpinionsDto> RevealAsync(D1Scene scene, D1Role role, Guid caseId)
    {
        var response = await scene.Clients[role].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RevealedOpinionsDto>(JsonOptions, Ct))!;
    }

    private Task<List<Domain.Audit.AuditLogEntry>> CaseAuditAsync(Guid caseId, string action) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == caseId.ToString() && e.Action == action)
            .ToListAsync(Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteBlindOpinionTests(SqliteApiFactory factory) : BlindOpinionTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresBlindOpinionTests(PostgresApiFactory factory) : BlindOpinionTests(factory), IClassFixture<PostgresApiFactory>;
