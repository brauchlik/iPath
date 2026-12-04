using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.LegacyImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// K1a, rule table D and E of the K1a report (project archive): deleting a comment leaves a tombstone.
public abstract class CommentDeleteTests(ApiFactory factory)
{
    private const string Secret = "Medical secret text";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpStatusCode Expected(K1Role role, bool locked) => role switch
    {
        K1Role.Member => locked ? HttpStatusCode.Conflict : HttpStatusCode.OK,

        // CGRACE1: inside the grace time the comment is a draft only its author sees: anybody else gets 404.
        _ when !locked => HttpStatusCode.NotFound,
        K1Role.Outsider or K1Role.OtherCommunityAdmin => HttpStatusCode.NotFound,
        K1Role.Moderator or K1Role.CommunityAdmin or K1Role.SystemAdmin => HttpStatusCode.OK,
        _ => HttpStatusCode.Forbidden,
    };

    public static TheoryData<K1Role, bool> Rows()
    {
        var data = new TheoryData<K1Role, bool>();
        foreach (var role in Enum.GetValues<K1Role>())
        {
            data.Add(role, false);
            data.Add(role, true);
        }

        return data;
    }

    // The comment is the Member's. Unlocked: inside the grace time; locked: the grace time has ended.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rows))]
    public async Task DeleteComment_ByRoleAndLockState_AnswersAsTheTableSays(K1Role role, bool locked)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var comment = await PostAsync(scene, K1Role.Member, caseId, Secret);
        if (locked)
        {
            _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        }

        var response = await DeleteAsync(scene, role, caseId, comment.Id);

        var expected = Expected(role, locked);
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync(Ct));
        var row = (await scene.CommentsAsync(_factory, caseId, Ct)).Single();
        (row.IsRemoved, row.Text == string.Empty).Should().Be((expected == HttpStatusCode.OK, expected == HttpStatusCode.OK));
        if (expected == HttpStatusCode.Conflict)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentLocked.Code);
        }

        if (expected == HttpStatusCode.OK)
        {
            row.RemovedBy.Should().Be(role == K1Role.Member ? CommentRemover.Author : CommentRemover.Manager);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_TheTombstone_HasNoTextNoTypeKeepsTheThreadOrderAndIsNotCounted()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var first = await PostAsync(scene, K1Role.Member, caseId, "First text.");
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var second = await PostAsync(scene, K1Role.Consultant, caseId, Secret, "FinalAssessment");
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var third = await PostAsync(scene, K1Role.Sender, caseId, "Third text.");
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: published, so the manager sees them

        (await DeleteAsync(scene, K1Role.Moderator, caseId, second.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var role in new[] { K1Role.Member, K1Role.Sender, K1Role.Moderator, K1Role.SystemAdmin })
        {
            var details = await scene.DetailsAsync(role, caseId, Ct);
            details.Comments.Select(c => c.Id).Should().Equal(first.Id, second.Id, third.Id);
            details.Comments[1].Should().BeEquivalentTo(new { Text = string.Empty, Type = (CommentType?)null, Removed = true, RemovedBy = (CommentRemover?)CommentRemover.Manager, CanEdit = false, CanLock = false, CanDelete = false });
            details.CommentCount.Should().Be(2);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_TextGoneFromEveryStoreAndReadPath_AuditWithoutTextNoNotification()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var comment = await PostAsync(scene, K1Role.Member, caseId, Secret);
        var notificationsBefore = await NotificationCountAsync();
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        (await DeleteAsync(scene, K1Role.Moderator, caseId, comment.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await NotificationCountAsync()).Should().Be(notificationsBefore, "no notification, to nobody");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == caseId.ToString()).ToListAsync(Ct));
        var removed = audit.Should().ContainSingle(e => e.Action == "CommentRemoved").Which;
        removed.UserId.Should().Be(scene.Ids[K1Role.Moderator].ToString());
        audit.Select(e => e.Payload).Should().NotContain(d => d.Contains("secret", StringComparison.OrdinalIgnoreCase));
        removed.Payload.Should().Contain(comment.Id.ToString()).And.Contain("Manager");
        foreach (var role in new[] { K1Role.Member, K1Role.Moderator, K1Role.SystemAdmin })
        {
            (await scene.Clients[role].GetStringAsync($"/api/cases/{caseId}", Ct)).Should().NotContain("secret");
        }

        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().CountAsync(c => c.CaseId == caseId && c.Text.Contains("secret"), Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_TombstoneAgain_EditAndLockAndDelete409Removed()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var comment = await PostAsync(scene, K1Role.Member, caseId, Secret);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: a draft its author deletes never appears (so there is no tombstone to answer 409 for); a published one does
        (await DeleteAsync(scene, K1Role.Moderator, caseId, comment.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var responses = new[]
        {
            await DeleteAsync(scene, K1Role.Member, caseId, comment.Id),
            await DeleteAsync(scene, K1Role.Moderator, caseId, comment.Id),
            await scene.Clients[K1Role.Member].PutAsJsonAsync($"/api/cases/{caseId}/comments/{comment.Id}", new { text = "Back again." }, Ct),
            await scene.Clients[K1Role.Moderator].PutAsJsonAsync($"/api/cases/{caseId}/comments/{comment.Id}", new { text = "Back again." }, Ct),
            await scene.Clients[K1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{comment.Id}/lock", null, Ct),
        };

        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentRemoved.Code);
        }

        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().Text.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_ManagerDeletingTheirOwn_ByAuthorBeforeTheLockByManagerAfter()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var early = await PostAsync(scene, K1Role.Moderator, caseId, "Early.");
        var late = await PostAsync(scene, K1Role.Moderator, caseId, "Late.");
        (await DeleteAsync(scene, K1Role.Moderator, caseId, early.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        (await DeleteAsync(scene, K1Role.Moderator, caseId, late.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await scene.CommentsAsync(_factory, caseId, Ct)).Select(c => c.RemovedBy).Should().BeEquivalentTo([CommentRemover.Author, CommentRemover.Manager]);
    }

    // A banned or ex-member author's comment stays in the thread; managers delete it, the author cannot act any more.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_AuthorBannedFromTheGroup_ManagerDeletes_AuthorNotFound()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var comment = await PostAsync(scene, K1Role.Member, caseId, Secret);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        await _factory.SaveAsync(
            db => db.GroupMembers.Single(m => m.GroupId == groupId && m.UserId == scene.Ids[K1Role.Member]).Change(GroupRole.Banned, false, "Test ban", _factory.Time.GetUtcNow()),
            Ct);

        var byAuthor = await DeleteAsync(scene, K1Role.Member, caseId, comment.Id);
        var byManager = await DeleteAsync(scene, K1Role.Moderator, caseId, comment.Id);

        (byAuthor.StatusCode, byManager.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.OK));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Unpublished)]
    [InlineData(CaseState.Removed)]
    public async Task DeleteComment_CaseNotPublished_409AndTheTextStays(CaseState state)
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, _) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var @case = await _factory.CreateCaseAsync(groupId, scene.Ids[K1Role.Sender], CaseState.Published, Ct);
        var comment = await _factory.AddCommentAsync(@case.Id, scene.Ids[K1Role.Member], Secret, _factory.Time.GetUtcNow(), Ct);
        await _factory.SaveAsync(db => { var row = db.Cases.Single(c => c.Id == @case.Id); if (state == CaseState.Removed) { row.Remove("Test", _factory.Time.GetUtcNow()); } else { row.Unpublish(_factory.Time.GetUtcNow()); } }, Ct);

        var response = await DeleteAsync(scene, K1Role.SystemAdmin, @case.Id, comment.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.NotPublished.Code);
        (await scene.CommentsAsync(_factory, @case.Id, Ct)).Single().Text.Should().Be(Secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_AccountThatCannotActOrAnonymous_Refused()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var comment = await PostAsync(scene, K1Role.Member, caseId, Secret);
        using var anonymous = _factory.CreateBrowser();
        var (client, account) = await _factory.SignedInClientAsync("k1deleteunable", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, iPath.Domain.Communities.CommunityRole.Admin, Ct);
        await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);

        var unable = await client.DeleteAsync($"/api/cases/{caseId}/comments/{comment.Id}", Ct);
        var signedOut = await anonymous.DeleteAsync($"/api/cases/{caseId}/comments/{comment.Id}", Ct);

        signedOut.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        unable.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await scene.CommentsAsync(_factory, caseId, Ct)).Single().Text.Should().Be(Secret);
    }

    // Blind cases: write once (the author after the lock: 409), a manager reaches a hidden opinion only after a reveal, and the bonus stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_BlindCase_AuthorAfterTheLock409_ManagerOnlyAfterTheReveal_NobodyNotified()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        var opinion = await PostAsync(scene, K1Role.Member, caseId, Secret);
        (await scene.Clients[K1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{opinion.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var author = await DeleteAsync(scene, K1Role.Member, caseId, opinion.Id);
        var hidden = await DeleteAsync(scene, K1Role.Moderator, caseId, opinion.Id);
        (await scene.Clients[K1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var revealed = await DeleteAsync(scene, K1Role.Moderator, caseId, opinion.Id);

        (author.StatusCode, hidden.StatusCode, revealed.StatusCode).Should().Be((HttpStatusCode.Conflict, HttpStatusCode.NotFound, HttpStatusCode.OK));
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.CaseId == caseId, Ct))).Should().Be(0);
        var own = await scene.DetailsAsync(K1Role.Member, caseId, Ct);
        own.CommentsHidden.Should().BeFalse("the author's locked opinion still counts after a moderator removed it");
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == opinion.Id, Ct))).LockedAt.Should().NotBeNull();
    }

    // An imported comment: the delete records a LegacyRemoval of kind Comment (the row the import consults), as the document delete does.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteComment_ImportedComment_RecordsALegacyRemoval_OwnPostedOneDoesNot()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var legacyId = 880_000 + Random.Shared.Next(1, 90_000);
        var now = _factory.Time.GetUtcNow();
        var imported = Comment.Import(Guid.CreateVersion7(), caseId, null, scene.Ids[K1Role.Member], Secret, now, null, null, legacyId, now).Value;
        await _factory.SaveAsync(db => db.Comments.Add(imported), Ct);
        var own = await PostAsync(scene, K1Role.Member, caseId, "Posted here.");
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        (await DeleteAsync(scene, K1Role.Moderator, caseId, imported.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DeleteAsync(scene, K1Role.Moderator, caseId, own.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AsNoTracking().Where(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == legacyId).CountAsync(Ct))).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.LegacyRemovals.AsNoTracking().CountAsync(r => r.Kind == LegacyRemovalKind.Comment && r.LegacyId == 0, Ct))).Should().Be(0);
    }

    // IDOR: a comment id of another case, named through this case's address, is not found; the text stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeleteEditAndLock_CommentOfAnotherCase_404AndTheTextStays()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, caseA) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: false);
        var caseB = (await _factory.CreateCaseAsync(groupId, scene.Ids[K1Role.Sender], CaseState.Published, Ct)).Id;
        var onB = await PostAsync(scene, K1Role.Member, caseB, Secret);

        foreach (var role in new[] { K1Role.SystemAdmin, K1Role.Moderator, K1Role.Member })
        {
            var responses = new[]
            {
                await DeleteAsync(scene, role, caseA, onB.Id),
                await scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseA}/comments/{onB.Id}", new { text = "Changed." }, Ct),
                await scene.Clients[role].PostAsync($"/api/cases/{caseA}/comments/{onB.Id}/lock", null, Ct),
            };
            responses.Select(r => r.StatusCode).Should().OnlyContain(c => c == HttpStatusCode.NotFound);
        }

        (await scene.CommentsAsync(_factory, caseB, Ct)).Single().Should().BeEquivalentTo(new { Text = Secret, IsRemoved = false });
    }

    // Rule table E: a tombstone is not counted as new, does not move the list's activity order, and is not in the hidden-opinion or reveal counts.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tombstone_IsNotNewNotActivityNotHidden_NotCounted()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (groupId, older) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct);
        var now = _factory.Time.GetUtcNow();
        var newer = (await _factory.CreateCaseAsync(groupId, scene.Ids[K1Role.Sender], CaseState.Published, Ct, enteredOn: now.AddMinutes(-30))).Id;
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == older)).Property(c => c.EnteredOn).CurrentValue = now.AddHours(-1), Ct);
        var comment = await PostAsync(scene, K1Role.Member, older, "On the older case.");
        _factory.Time.Advance(CommentSettings.DefaultGraceTime); // CGRACE1: published, so it is new and counts as activity

        var before = await ListAsync(scene, groupId, "activity");
        before.Items.Select(i => i.Id).Should().Equal(older, newer);
        before.Items.Single(i => i.Id == older).NewComments.Should().Be(1);

        (await DeleteAsync(scene, K1Role.Moderator, older, comment.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await ListAsync(scene, groupId, "activity");
        after.Items.Select(i => i.Id).Should().Equal(newer, older);
        after.Items.Single(i => i.Id == older).NewComments.Should().Be(0);
        after.UnreadCount.Should().Be(before.UnreadCount - 1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Tombstone_OfALockedBlindOpinion_NotInTheHiddenOpinionCountNorTheRevealCount()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        var opinion = await PostAsync(scene, K1Role.Member, caseId, Secret);
        (await scene.Clients[K1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{opinion.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await scene.DetailsAsync(K1Role.Sender, caseId, Ct)).HiddenOpinionCount.Should().Be(1);
        (await scene.Clients[K1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DeleteAsync(scene, K1Role.Moderator, caseId, opinion.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(TimeSpan.FromSeconds(1));

        var hidden = (await scene.DetailsAsync(K1Role.Sender, caseId, Ct)).HiddenOpinionCount;
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await scene.Clients[K1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        hidden.Should().Be(0);
        var reveals = (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.ObjectId == caseId.ToString() && e.Action == "HiddenOpinionsRevealed").OrderBy(e => e.OccurredOn).ThenBy(e => e.Id).ToListAsync(Ct)))
            .Select(e => e.Payload).ToList();
        reveals.Should().HaveCount(2);
        reveals[0].Should().Contain("\"Count\":1");
        reveals[1].Should().Contain("\"Count\":0");
    }

    // S8 (the maintainer's rule: whoever wants the others' opinions gives their own first). An opinion its AUTHOR removed before the lock is not a given opinion:
    // after the grace time the others stay hidden; a normal opinion that waited out the grace time does unlock them (control).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_AuthorDeletesOwnOpinionBeforeTheLock_TheOthersStayHiddenAfterTheGraceTime_ControlUnlocks()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        var control = (await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true)).Case;
        foreach (var id in new[] { caseId, control })
        {
            var other = await PostAsync(scene, K1Role.Member, id, "The others' opinion.");
            (await scene.Clients[K1Role.Member].PostAsync($"/api/cases/{id}/comments/{other.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var placeholder = await PostAsync(scene, K1Role.Sender, caseId, "x");
        await PostAsync(scene, K1Role.Sender, control, "A real opinion.");
        (await DeleteAsync(scene, K1Role.Sender, caseId, placeholder.Id)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        var withheld = await scene.DetailsAsync(K1Role.Sender, caseId, Ct);
        var given = await scene.DetailsAsync(K1Role.Sender, control, Ct);

        (withheld.CommentsHidden, withheld.HiddenOpinionCount, withheld.Comments.Count(c => !c.Removed)).Should().Be((true, 1, 0));
        (given.CommentsHidden, given.Comments.Count(c => !c.Removed)).Should().Be((false, 2));
    }

    // A MANAGER's removal of a locked opinion keeps its author's bonus (decided earlier; LockedAt stays).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_ManagerRemovesALockedOpinion_TheAuthorStillSeesTheOthers()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, GroupMembershipMode.Own, true, Ct, blind: true);
        var other = await PostAsync(scene, K1Role.Member, caseId, "The others' opinion.");
        var own = await PostAsync(scene, K1Role.Sender, caseId, "My opinion.");
        foreach (var (role, id) in new[] { (K1Role.Member, other.Id), (K1Role.Sender, own.Id) })
        {
            (await scene.Clients[role].PostAsync($"/api/cases/{caseId}/comments/{id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await scene.Clients[K1Role.Moderator].PostAsync($"/api/cases/{caseId}/hidden-opinions", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DeleteAsync(scene, K1Role.Moderator, caseId, own.Id)).StatusCode.Should().Be(HttpStatusCode.OK);

        var details = await scene.DetailsAsync(K1Role.Sender, caseId, Ct);
        (details.CommentsHidden, details.HiddenOpinionCount, details.Comments.Count(c => !c.Removed)).Should().Be((false, 0, 1));
    }

    private async Task<iPath.Application.Cases.CaseListPageDto> ListAsync(K1Scene scene, Guid groupId, string sort) =>
        (await scene.Clients[K1Role.Sender].GetFromJsonAsync<iPath.Application.Cases.CaseListPageDto>($"/api/groups/{groupId}/cases?sort={sort}&pageSize=50", K1Scene.JsonOptions, Ct))!;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reimport_OnATombstoneMadeHere_LiftsItAndWritesTheLegacyText()
    {
        var now = _factory.Time.GetUtcNow();
        var imported = Comment.Import(Guid.CreateVersion7(), Guid.NewGuid(), null, Guid.NewGuid(), Secret, now, null, 1, 77, now).Value;
        imported.Remove(CommentRemover.Manager, now);

        var changed = imported.Reimport(imported.CaseId, null, imported.AuthorId, "Legacy text again.", now, "other", 2, now);

        (changed.IsSuccess, changed.Value, imported.Text, imported.IsRemoved, imported.RemovedBy).Should().Be((true, ReimportChange.Restored, "Legacy text again.", false, null));
        await Task.CompletedTask;
    }

    private async Task<int> NotificationCountAsync() => await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(Ct));

    private static async Task<CommentDto> PostAsync(K1Scene scene, K1Role role, Guid caseId, string text, string? type = null)
    {
        var response = await scene.PostAsync(role, caseId, text, type, null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(K1Scene.JsonOptions, Ct))!;
    }

    private static Task<HttpResponseMessage> DeleteAsync(K1Scene scene, K1Role role, Guid caseId, Guid commentId) =>
        scene.Clients[role].DeleteAsync($"/api/cases/{caseId}/comments/{commentId}", Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentDeleteTests(SqliteApiFactory factory) : CommentDeleteTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentDeleteTests(PostgresApiFactory factory) : CommentDeleteTests(factory), IClassFixture<PostgresApiFactory>;
