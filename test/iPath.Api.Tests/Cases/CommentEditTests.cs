using System.Net;
using System.Net.Http.Json;
using iPath.Application.Cases;
using iPath.Domain.Cases;

namespace iPath.Api.Tests.Cases;

// D1, comment grace time: authors edit their own comment for the grace time (system default, community override); after
// that only the group's moderators, the home community's admins and the system admin. The API says per comment whether
// the caller may edit it, and until when.
public abstract class CommentEditTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Within the grace time only the author edits; a manager's edit waits for the lock (the end of the grace time).
    [Theory(Timeout = TestTimeouts.Flow)]
    // CGRACE1: inside the grace time the comment is a draft only its author sees, so everybody else gets 404 (not 403).
    [InlineData(D1Role.Member, HttpStatusCode.OK)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.Owner, HttpStatusCode.NotFound)]
    [InlineData(D1Role.Moderator, HttpStatusCode.NotFound)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.NotFound)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.NotFound)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task EditComment_WithinGraceTime_OnlyTheAuthor(D1Role role, HttpStatusCode status)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, comment) = await CommentAsync(scene);

        var response = await EditAsync(scene, role, caseId, comment.Id, "Fixed a typo.");

        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        (await TextAsync(scene, caseId, comment.Id)).Should().Be(status == HttpStatusCode.OK ? "Fixed a typo." : "First version.");
    }

    // Break check: an author edit after the grace time turns the Member row red.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Member, HttpStatusCode.Conflict)]
    [InlineData(D1Role.SecondMember, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.Owner, HttpStatusCode.Forbidden)]
    [InlineData(D1Role.Moderator, HttpStatusCode.OK)]
    [InlineData(D1Role.CommunityAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.SystemAdmin, HttpStatusCode.OK)]
    [InlineData(D1Role.NonMember, HttpStatusCode.NotFound)]
    [InlineData(D1Role.OtherCommunityAdmin, HttpStatusCode.NotFound)]
    public async Task EditComment_AfterGraceTime_OnlyManagers(D1Role role, HttpStatusCode status)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, comment) = await CommentAsync(scene);
        _factory.Time.Advance(CommentSettings.DefaultGraceTime);

        var response = await EditAsync(scene, role, caseId, comment.Id, "Edited later.");

        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync(Ct));
        if (status == HttpStatusCode.Conflict)
        {
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.CommentLocked.Code);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_OwnComment_SaysUntilWhenItMayBeEdited()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var now = _factory.Time.GetUtcNow();
        var (caseId, comment) = await CommentAsync(scene);

        var mine = (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single(c => c.Id == comment.Id);

        mine.Should().BeEquivalentTo(new { CanEdit = true, EditableUntil = (DateTimeOffset?)(now + CommentSettings.DefaultGraceTime), CanLock = false, Locked = false });
        (await scene.DetailsAsync(D1Role.Moderator, caseId, Ct)).Comments.Should().BeEmpty("a draft is only its author's");
        (await scene.DetailsAsync(D1Role.SecondMember, caseId, Ct)).Comments.Should().BeEmpty("a draft is only its author's");

        _factory.Time.Advance(CommentSettings.DefaultGraceTime);
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single(c => c.Id == comment.Id)
            .Should().BeEquivalentTo(new { CanEdit = false, EditableUntil = (DateTimeOffset?)null, Locked = true });
        (await scene.DetailsAsync(D1Role.Moderator, caseId, Ct)).Comments.Single(c => c.Id == comment.Id)
            .Should().BeEquivalentTo(new { CanEdit = true, EditableUntil = (DateTimeOffset?)null });
    }

    // The community override (system admin only), for comments posted after it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetCommentGraceTime_CommunityOverride_NewCommentsTakeIt()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var community = await _factory.CreateCommunityAsync(Ct, "Grace");
        var group = await _factory.CreateGroupAsync(community.Id, Domain.Groups.GroupMembershipMode.Inherit, Ct);
        await _factory.AddMembershipAsync(community.Id, scene.Ids[D1Role.Member], Domain.Communities.CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, scene.Ids[D1Role.Member], CaseState.Published, Ct);
        var refused = await scene.Clients[D1Role.CommunityAdmin].PutAsJsonAsync($"/api/admin/settings/communities/{community.Id}/comment-grace-time", new { minutes = 60 }, Ct);
        var set = await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/admin/settings/communities/{community.Id}/comment-grace-time", new { minutes = 60 }, Ct);
        var now = _factory.Time.GetUtcNow();

        var posted = await scene.Clients[D1Role.Member].PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "Under the override." }, Ct);

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        (await posted.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.EditableUntil.Should().Be(now + TimeSpan.FromMinutes(60));
        (await _factory.FindCommunityAsync(community.Id, Ct)).CommentGraceMinutes.Should().Be(60);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1)]
    [InlineData(7 * 24 * 60 + 1)]
    public async Task SetCommentGraceTime_OutOfRange_400(int minutes)
    {
        var scene = await D1Scene.OfAsync(_factory);

        var response = await scene.Clients[D1Role.SystemAdmin].PutAsJsonAsync($"/api/admin/settings/communities/{scene.Home}/comment-grace-time", new { minutes }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Community.InvalidCommentGrace");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EditComment_EmptyText_400AndUnchanged()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (caseId, comment) = await CommentAsync(scene);

        var response = await EditAsync(scene, D1Role.Member, caseId, comment.Id, "   ");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await TextAsync(scene, caseId, comment.Id)).Should().Be("First version.");
    }

    private async Task<(Guid CaseId, CommentDto Comment)> CommentAsync(D1Scene scene)
    {
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var response = await scene.Clients[D1Role.Member].PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "First version." }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (@case.Id, (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!);
    }

    private static Task<HttpResponseMessage> EditAsync(D1Scene scene, D1Role role, Guid caseId, Guid commentId, string text) =>
        scene.Clients[role].PutAsJsonAsync($"/api/cases/{caseId}/comments/{commentId}", new { text }, Ct);

    private static async Task<string> TextAsync(D1Scene scene, Guid caseId, Guid commentId) =>
        (await scene.DetailsAsync(D1Role.Member, caseId, Ct)).Comments.Single(c => c.Id == commentId).Text;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCommentEditTests(SqliteApiFactory factory) : CommentEditTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCommentEditTests(PostgresApiFactory factory) : CommentEditTests(factory), IClassFixture<PostgresApiFactory>;
