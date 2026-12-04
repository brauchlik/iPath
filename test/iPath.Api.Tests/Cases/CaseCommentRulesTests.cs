using System.Net;
using System.Net.Http.Json;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Cases;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.Cases;

// P1d: "blind opinions" (legacy option_hidecomments) and comments on one document of a case. The D1 rule itself (an
// opinion counts once locked) is tested in BlindOpinionTests.
public abstract class CaseCommentRulesTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    public enum Role
    {
        Member,
        MemberWithOwnComment,
        MemberWithCommentElsewhere,
        Owner,
        Moderator,
        CommunityAdmin,
        SystemAdmin,
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Role.Member)]
    [InlineData(Role.Owner)]
    public async Task CaseDetails_OptionOff_EveryoneSeesTheComments(Role role)
    {
        var world = await WorldAsync(blind: false);

        var details = await DetailsAsync(world.Clients[role], world.CaseId);

        (details.CommentsHidden, details.Comments.Count).Should().Be((false, world.CommentCount));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_OnADocumentOfTheCase_201WithTheDocument()
    {
        var world = await WorldAsync(blind: false);
        var image = await _factory.AddImageAsync(world.CaseId, 0, "a.png", "image/png", null, Ct);

        var response = await world.Clients[Role.Member].PostAsJsonAsync($"/api/cases/{world.CaseId}/comments", new { text = "On this image.", documentId = image.Id }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!.DocumentId.Should().Be(image.Id);
        var details = await DetailsAsync(world.Clients[Role.Member], world.CaseId);
        details.Comments.Single(c => c.Text == "On this image.").DocumentId.Should().Be(image.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_DocumentOfAnotherCaseOrUnknown_404DocumentNotFound()
    {
        var world = await WorldAsync(blind: false);
        var other = await _factory.CreateCaseAsync(world.GroupId, world.OwnerId, CaseState.Published, Ct);
        var foreign = await _factory.AddImageAsync(other.Id, 0, "b.png", "image/png", null, Ct);
        var member = world.Clients[Role.Member];

        foreach (var documentId in new[] { foreign.Id, Guid.NewGuid() })
        {
            var response = await member.PostAsJsonAsync($"/api/cases/{world.CaseId}/comments", new { text = "Wrong place.", documentId }, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await response.ProblemCodeAsync(Ct)).Should().Be(CaseErrors.DocumentNotFound.Code);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_OwnLockedCommentOnADocument_Unlocks()
    {
        var world = await WorldAsync(blind: true);
        var image = await _factory.AddImageAsync(world.CaseId, 0, "a.png", "image/png", null, Ct);
        var member = world.Clients[Role.Member];

        var posted = await member.PostAsJsonAsync($"/api/cases/{world.CaseId}/comments", new { text = "On the image.", documentId = image.Id }, Ct);
        var comment = (await posted.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        (await member.PostAsync($"/api/cases/{world.CaseId}/comments/{comment.Id}/lock", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        posted.StatusCode.Should().Be(HttpStatusCode.Created);
        var details = await DetailsAsync(member, world.CaseId);
        (details.CommentsHidden, details.Comments.Count).Should().Be((false, world.CommentCount + 1));
    }

    // Switched on after people commented: who commented still sees everything, the others no longer.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_FlagSwitchedOnAfterCommenting_CommentersStillSeeOthersNot()
    {
        var world = await WorldAsync(blind: false);
        await SetBlindAsync(world.CaseId);

        var commenter = await DetailsAsync(world.Clients[Role.MemberWithOwnComment], world.CaseId);
        var other = await DetailsAsync(world.Clients[Role.Member], world.CaseId);

        (commenter.CommentsHidden, commenter.Comments.Count).Should().Be((false, world.CommentCount));
        (other.CommentsHidden, other.Comments.Count).Should().Be((true, 0));
    }

    private Task SetBlindAsync(Guid caseId) =>
        _factory.SaveAsync(
            db =>
            {
                var row = db.Cases.Single(c => c.Id == caseId);
                db.Entry(row).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true;
            },
            Ct);

    private async Task<CaseDto> DetailsAsync(HttpClient client, Guid caseId) =>
        (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{caseId}", JsonOptions, Ct))!;

    private sealed record World(Guid GroupId, Guid CaseId, Guid OwnerId, int CommentCount, Dictionary<Role, HttpClient> Clients);

    // One Inherit group in a fresh community, one published case by the owner with two comments by one member, and a
    // second case of the same group with a comment by another member.
    private async Task<World> WorldAsync(bool blind)
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var clients = new Dictionary<Role, HttpClient>();
        var ids = new Dictionary<Role, Guid>();
        foreach (var role in Enum.GetValues<Role>())
        {
            var (client, account) = await _factory.SignedInClientAsync(role.ToString().ToLowerInvariant(), Ct, role == Role.SystemAdmin ? [Roles.Admin] : []);
            (clients[role], ids[role]) = (client, account.Id);
            if (role != Role.SystemAdmin)
            {
                await _factory.AddMembershipAsync(community.Id, account.Id, role == Role.CommunityAdmin ? CommunityRole.Admin : CommunityRole.Member, Ct);
            }
        }

        await _factory.AssignModeratorAsync(group.Id, ids[Role.Moderator], Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, ids[Role.Owner], CaseState.Published, Ct);
        var elsewhere = await _factory.CreateCaseAsync(group.Id, ids[Role.Owner], CaseState.Published, Ct);
        if (blind)
        {
            await SetBlindAsync(@case.Id);
        }

        var now = _factory.Time.GetUtcNow();
        await _factory.AddCommentAsync(@case.Id, ids[Role.MemberWithOwnComment], "First opinion.", now, Ct);
        await _factory.AddCommentAsync(@case.Id, ids[Role.MemberWithOwnComment], "Second opinion.", now, Ct);
        await _factory.AddCommentAsync(elsewhere.Id, ids[Role.MemberWithCommentElsewhere], "On the other case.", now, Ct);
        return new World(group.Id, @case.Id, ids[Role.Owner], 2, clients);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseCommentRulesTests(SqliteApiFactory factory) : CaseCommentRulesTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseCommentRulesTests(PostgresApiFactory factory) : CaseCommentRulesTests(factory), IClassFixture<PostgresApiFactory>;
