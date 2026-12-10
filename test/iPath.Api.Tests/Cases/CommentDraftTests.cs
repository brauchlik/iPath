using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Notifications;
using iPath.Domain.TaskAssignments;
using iPath.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Cases;

// CGRACE1: a comment is a draft during its grace time (only its author sees it, nobody is told) and is published by itself at the end of it (visible to
// everybody, the bell rows and the task completion made once by the job). The fake clock decides; the minute timer is left out of the test host and the job
// is run by hand.
public abstract class CommentDraftTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TimeSpan Grace => CommentSettings.DefaultGraceTime;

    // Nobody but the author sees a draft: not in the case, its counts, the list, the reveal, nor by id (404 for an edit or a delete); at the end of the
    // grace time everybody does. Break check: leave the filter out of VisibleComments and every other role turns red.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.SecondMember)]
    [InlineData(D1Role.Owner)]
    [InlineData(D1Role.Moderator)]
    [InlineData(D1Role.CommunityAdmin)]
    [InlineData(D1Role.SystemAdmin)]
    public async Task Draft_OnlyItsAuthorSeesIt_ThenEverybodyDoes(D1Role reader)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = (await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id;
        var draft = await PostAsync(scene, D1Role.Member, caseId, "Not final.");
        var now = _factory.Time.GetUtcNow();

        draft.IsDraft.Should().BeTrue();
        draft.PublishAt.Should().Be(now + Grace);
        var mine = await scene.DetailsAsync(D1Role.Member, caseId, Ct);
        mine.Comments.Should().ContainSingle(c => c.Id == draft.Id).Which.Should().BeEquivalentTo(new { IsDraft = true, CanEdit = true, CanDelete = true, PublishAt = (DateTimeOffset?)(now + Grace) });
        mine.CommentCount.Should().Be(1);

        var seen = await scene.DetailsAsync(reader, caseId, Ct);
        seen.Comments.Should().BeEmpty();
        seen.CommentCount.Should().Be(0);
        (await ListedCountAsync(scene, reader, group, caseId)).Should().Be(0);
        (await scene.Clients[reader].PutAsJsonAsync($"/api/cases/{caseId}/comments/{draft.Id}", new { text = "x" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await scene.Clients[reader].DeleteAsync($"/api/cases/{caseId}/comments/{draft.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        _factory.Time.Advance(Grace);

        var later = await scene.DetailsAsync(reader, caseId, Ct);
        later.Comments.Should().ContainSingle(c => c.Id == draft.Id).Which.IsDraft.Should().BeFalse();
        later.CommentCount.Should().Be(1);
        (await ListedCountAsync(scene, reader, group, caseId)).Should().Be(1);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single().Should().BeEquivalentTo(new { IsDraft = false, PublishAt = (DateTimeOffset?)null, Locked = true });
    }

    // The job: nothing before the end, then exactly one row for the owner, the marker set; a second run does nothing; an edit did not move the time.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_NotifiesOnlyAfterTheGraceTime_Once_AndAnEditDoesNotMoveIt()
    {
        var (scene, caseId) = await NewCaseAsync();
        var draft = await PostAsync(scene, D1Role.Member, caseId, "First.");
        (await RowsAsync(caseId)).Should().BeEmpty("saving a draft tells nobody");

        _factory.Time.Advance(Grace - TimeSpan.FromMinutes(5));
        (await scene.Clients[D1Role.Member].PutAsJsonAsync($"/api/cases/{caseId}/comments/{draft.Id}", new { text = "Edited." }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await RunJobAsync();
        (await NotifiedOnAsync(draft.Id)).Should().BeNull("not before the end of the grace time");
        (await RowsAsync(caseId)).Should().BeEmpty();

        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        (await RunJobAsync()).Should().BeGreaterThanOrEqualTo(1);
        (await RowsAsync(caseId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { OwnerId = scene.Ids[D1Role.Owner], ActorId = scene.Ids[D1Role.Member], Kind = NotificationKind.CaseComment });
        var marked = await NotifiedOnAsync(draft.Id);
        marked.Should().NotBeNull();

        await RunJobAsync();
        await RunJobAsync(fresh: true);
        (await RowsAsync(caseId)).Should().HaveCount(1, "a second run does nothing twice");
        (await NotifiedOnAsync(draft.Id)).Should().Be(marked);
    }

    // Two writers: the marker is the guard, so the second save of the same comment fails and nobody is told twice.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_TwoWriters_OnlyOneSaves()
    {
        var (scene, caseId) = await NewCaseAsync();
        var draft = await PostAsync(scene, D1Role.Member, caseId, "Race.");
        _factory.Time.Advance(Grace);
        var now = _factory.Time.GetUtcNow();
        await using var first = _factory.Services.CreateAsyncScope();
        await using var second = _factory.Services.CreateAsyncScope();
        var a = first.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
        var b = second.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
        var usersA = first.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<iPath.Application.Accounts.User>>();
        var usersB = second.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<iPath.Application.Accounts.User>>();
        (await CommentPublication.RunAsync(a, usersA, first.ServiceProvider.GetRequiredService<iPath.Application.TaskAssignments.TaskMailer>(), first.ServiceProvider.GetRequiredService<iPath.Application.Notifications.CommentMailer>(), draft.Id, now, Ct)).Should().BeTrue();
        (await CommentPublication.RunAsync(b, usersB, second.ServiceProvider.GetRequiredService<iPath.Application.TaskAssignments.TaskMailer>(), second.ServiceProvider.GetRequiredService<iPath.Application.Notifications.CommentMailer>(), draft.Id, now, Ct)).Should().BeTrue();

        await a.SaveChangesAsync(Ct);
        var act = () => b.SaveChangesAsync(Ct);

        await act.Should().ThrowAsync<DbUpdateConcurrencyException>();
        (await RowsAsync(caseId)).Should().HaveCount(1);
    }

    // A draft its author deletes never notifies and never appears, not even as a tombstone, whoever looks and whenever.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task DeletedDraft_NeverNotifies_NeverAppears()
    {
        var (scene, caseId) = await NewCaseAsync();
        var draft = await PostAsync(scene, D1Role.Member, caseId, "Oops.");
        (await scene.Clients[D1Role.Member].DeleteAsync($"/api/cases/{caseId}/comments/{draft.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        _factory.Time.Advance(Grace + TimeSpan.FromMinutes(1));

        await RunJobAsync();
        (await NotifiedOnAsync(draft.Id)).Should().BeNull("a deleted draft is never published");
        (await RowsAsync(caseId)).Should().BeEmpty();
        foreach (var role in new[] { D1Role.Owner, D1Role.Member, D1Role.Moderator, D1Role.SystemAdmin })
        {
            (await scene.DetailsAsync(role, caseId, Ct)).Comments.Should().BeEmpty($"{role} sees no tombstone of a draft");
        }
    }

    // A community with grace time 0 has no draft phase: visible and told at once, in the post itself.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GraceTimeZero_PublishesAtOnce()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "Grace zero");
        var group = await _factory.CreateGroupAsync(community.Id, Domain.Groups.GroupMembershipMode.Inherit, Ct);
        foreach (var role in new[] { D1Role.Owner, D1Role.Member })
        {
            await _factory.AddMembershipAsync(community.Id, scene.Ids[role], Domain.Communities.CommunityRole.Member, Ct);
        }

        var caseId = (await _factory.CreateCaseAsync(group.Id, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id;
        (await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/admin/settings/communities/{community.Id}/comment-grace-time", new { minutes = 0 }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var posted = await PostAsync(scene, D1Role.Member, caseId, "At once.");

        posted.IsDraft.Should().BeFalse();
        (await scene.DetailsAsync(D1Role.Owner, caseId, Ct)).Comments.Should().ContainSingle(c => c.Id == posted.Id);
        (await RowsAsync(caseId)).Should().ContainSingle();
        (await NotifiedOnAsync(posted.Id)).Should().NotBeNull("the post marked it, there is nothing for the job");
    }

    // The task completion happens at publication, not when the draft is saved (a draft that is deleted must not complete a task).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FinalAssessment_CompletesTheTask_AtPublication()
    {
        var scene = await K1Scene.OfAsync(_factory);
        var (_, caseId) = await scene.NewCaseAsync(_factory, Domain.Groups.GroupMembershipMode.Own, allOn: true, Ct);
        var task = TaskAssignment.Propose(Guid.CreateVersion7(), caseId, TaskType.DiagnosticReview, scene.Ids[K1Role.Moderator], scene.Ids[K1Role.Moderator], null, null, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.TaskAssignments.Add(task), Ct);

        var response = await scene.PostAsync(K1Role.Moderator, caseId, "Final.", "FinalAssessment", null, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await StateAsync(task.Id)).Should().Be(TaskState.Proposed, "still a draft");

        _factory.Time.Advance(Grace);
        (await RunJobAsync()).Should().BeGreaterThanOrEqualTo(1);

        (await StateAsync(task.Id)).Should().Be(TaskState.Completed);
    }

    // Recipients are decided at publication: an owner banned between the post and the job is told nothing; a blind case tells nobody; an imported comment never.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_BannedOwnerBetweenPostAndPublication_IsNotTold()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (_, owner) = await _factory.SignedInClientAsync($"cg1banned{Guid.NewGuid():N}"[..20], Ct);
        await _factory.AddMembershipAsync(scene.Home, owner.Id, Domain.Communities.CommunityRole.Member, Ct);
        var group = await scene.NewGroupAsync(_factory, Ct);
        var caseId = (await _factory.CreateCaseAsync(group, owner.Id, CaseState.Published, Ct)).Id;
        await PostAsync(scene, D1Role.Member, caseId, "Hello.");
        await _factory.MakeUnableToActAsync(owner.Id, UnableToAct.Banned);
        _factory.Time.Advance(Grace);

        await RunJobAsync();

        (await RowsAsync(caseId)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_BlindCase_NotifiesNobody()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = (await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id;
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var blind = await PostAsync(scene, D1Role.Member, caseId, "Blind.");
        _factory.Time.Advance(Grace);

        await RunJobAsync();

        (await NotifiedOnAsync(blind.Id)).Should().NotBeNull("published and marked, but nobody is told");
        (await RowsAsync(caseId)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Job_ImportedComment_IsNeverFound()
    {
        var (scene, caseId) = await NewCaseAsync();
        var now = _factory.Time.GetUtcNow();
        var imported = Comment.Import(Guid.CreateVersion7(), caseId, null, scene.Ids[D1Role.Member], "From the old system.", now.AddYears(-3), null, 1, 940_001 + Random.Shared.Next(1000), now).Value;
        await _factory.SaveAsync(db => db.Comments.Add(imported), Ct);
        _factory.Time.Advance(Grace);

        await RunJobAsync();

        (await RowsAsync(caseId)).Should().BeEmpty();
        (await scene.DetailsAsync(D1Role.Owner, caseId, Ct)).Comments.Should().ContainSingle(c => c.Id == imported.Id);
    }

    // Blind: the author's draft counts as having given an opinion (they see the others' published ones); "Lock my opinion" publishes at once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BlindCase_OwnDraftCounts_AndLockPublishes()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var caseId = (await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id;
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == caseId)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        var theirs = await PostAsync(scene, D1Role.SecondMember, caseId, "Their opinion.");
        _factory.Time.Advance(Grace);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Should().BeEmpty("no opinion of their own yet");

        var mine = await PostAsync(scene, D1Role.Member, caseId, "My opinion.");

        var seen = await scene.DetailsAsync(D1Role.Member, caseId, Ct);
        seen.Comments.Select(c => c.Id).Should().BeEquivalentTo([theirs.Id, mine.Id], "a draft counts as given");
        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Select(c => c.Id).Should().BeEquivalentTo([theirs.Id], "mine is still a draft");

        (await scene.Clients[D1Role.Member].PostAsync($"/api/cases/{caseId}/comments/{mine.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Select(c => c.Id).Should().BeEquivalentTo([theirs.Id, mine.Id], "the lock ended the grace time");
    }

    private async Task<(D1Scene Scene, Guid CaseId)> NewCaseAsync()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var group = await scene.NewGroupAsync(_factory, Ct);
        return (scene, (await _factory.CreateCaseAsync(group, scene.Ids[D1Role.Owner], CaseState.Published, Ct)).Id);
    }

    private async Task<CommentDto> PostAsync(D1Scene scene, D1Role role, Guid caseId, string text)
    {
        var response = await scene.Clients[role].PostAsJsonAsync($"/api/cases/{caseId}/comments", new { text }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
    }

    private async Task<int> ListedCountAsync(D1Scene scene, D1Role role, Guid group, Guid caseId)
    {
        var page = await scene.Clients[role].GetFromJsonAsync<CaseListPageDto>($"/api/groups/{group}/cases?pageSize=100", JsonOptions, Ct);
        return page!.Items.Single(i => i.Id == caseId).CommentCount;
    }

    private Task<List<Notification>> RowsAsync(Guid caseId) =>
        _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().Where(n => n.CaseId == caseId && n.Kind == NotificationKind.CaseComment).ToListAsync(Ct));

    private async Task<DateTimeOffset?> NotifiedOnAsync(Guid commentId) =>
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.Id == commentId, Ct))).NotifiedOn;

    private async Task<TaskState> StateAsync(Guid taskId) =>
        (await _factory.WithDbContextAsync(db => db.TaskAssignments.AsNoTracking().SingleAsync(t => t.Id == taskId, Ct))).State;

    // One run of the job (the singleton, or a new object as after a restart).
    private Task<int> RunJobAsync(bool fresh = false)
    {
        var job = fresh
            ? new CommentPublicationJob(_factory.Services.GetRequiredService<IServiceScopeFactory>(), _factory.Time, _factory.Services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<CommentPublicationJob>>())
            : _factory.Services.GetRequiredService<CommentPublicationJob>();
        return job.RunOnceAsync(Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentDraftTests(SqliteApiFactory factory) : CommentDraftTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentDraftTests(PostgresApiFactory factory) : CommentDraftTests(factory), IClassFixture<PostgresApiFactory>;
