using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ImageMagick;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// D1 item 5 (rule table in the D1 report (project archive)): the owner of a Published case VIEWS it whether they left the group, were removed
// or were banned in the group or the community; every write, the group's lists, neighbours and rooms stay refused as for any non-member.
public abstract class OwnerViewTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(HttpClient Owner, Guid OwnerId, Guid OtherId, Guid Group, Guid OwnCase, Guid SecondOwnCase, Guid ImageId, Guid OthersCase);

    private async Task<Scene> SceneAsync(string how, bool blind = false)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "OwnerView");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (client, account) = await _factory.SignedInClientAsync("ownerview", Ct);
        var (_, other) = await _factory.SignedInClientAsync("ownerviewother", Ct);
        foreach (var id in new[] { account.Id, other.Id })
        {
            await _factory.AddMembershipAsync(community.Id, id, CommunityRole.Member, Ct);
            await _factory.AddGroupMemberAsync(group.Id, id, Ct);
        }

        var own = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var second = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var others = await _factory.CreateCaseAsync(group.Id, other.Id, CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(own.Id, 0, "own.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        await _factory.AddCommentAsync(own.Id, other.Id, "An opinion of a member.", _factory.Time.GetUtcNow().AddYears(-1), Ct);
        if (blind)
        {
            await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == own.Id)).Property(c => c.CommentsHiddenUntilOwnComment).CurrentValue = true, Ct);
        }

        switch (how)
        {
            case "left":
                await _factory.SaveAsync(db => db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id && m.UserId == account.Id)), Ct);
                break;
            case "bannedGroup":
                await _factory.BanGroupMemberAsync(group.Id, account.Id, "Test ban", Ct);
                break;
            default:
                await _factory.SaveAsync(
                    db =>
                    {
                        db.CommunityMemberships.RemoveRange(db.CommunityMemberships.Where(m => m.UserId == account.Id));
                        db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), community.Id, account.Id, CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()).Value);
                    },
                    Ct);
                break;
        }

        return new Scene(client, account.Id, other.Id, group.Id, own.Id, second.Id, image.Id, others.Id);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("left")]
    [InlineData("bannedGroup")]
    [InlineData("bannedCommunity")]
    public async Task Owner_NotAMember_ViewsTheCaseItsCommentsImagesAndFiles(string how)
    {
        var s = await SceneAsync(how);

        var details = await s.Owner.GetAsync($"/api/cases/{s.OwnCase}", Ct);
        var original = await s.Owner.GetAsync($"/api/images/{s.ImageId}", Ct);
        var thumbnail = await s.Owner.GetAsync($"/api/images/{s.ImageId}/thumbnails/small", Ct);
        var responses = await s.Owner.GetAsync($"/api/cases/{s.OwnCase}/responses", Ct);

        details.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await details.Content.ReadAsStringAsync(Ct))!;
        body["comments"]!.AsArray().Should().ContainSingle();
        body["canComment"]!.GetValue<bool>().Should().BeFalse();
        body["writableCommentTypes"]!.AsArray().Should().BeEmpty();
        body["can"]!["edit"]!.GetValue<bool>().Should().BeFalse();
        body["can"]!["addImages"]!.GetValue<bool>().Should().BeFalse();
        original.StatusCode.Should().Be(HttpStatusCode.OK);
        thumbnail.StatusCode.Should().Be(HttpStatusCode.OK);
        responses.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("left")]
    [InlineData("bannedGroup")]
    [InlineData("bannedCommunity")]
    public async Task Owner_NotAMember_CannotCommentUploadUnpublishOrOpenARoom(string how)
    {
        var s = await SceneAsync(how);

        var comment = await s.Owner.PostAsJsonAsync($"/api/cases/{s.OwnCase}/comments", new { text = "Late comment" }, Ct);
        var unpublish = await s.Owner.PostAsJsonAsync($"/api/cases/{s.OwnCase}/unpublish", new { version = 1 }, Ct);
        using var upload = new MultipartFormDataContent { { new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png)), "file", "late.png" } };
        var image = await s.Owner.PostAsync($"/api/cases/{s.OwnCase}/images", upload, Ct);
        var room = await s.Owner.PostAsJsonAsync("/api/rooms", new { caseId = s.OwnCase }, Ct);

        new[] { comment, unpublish, image, room }.Select(r => r.StatusCode).Should().OnlyContain(c => c == HttpStatusCode.NotFound || c == HttpStatusCode.Forbidden);
        (await _factory.WithDbContextAsync(db => db.Comments.CountAsync(c => c.CaseId == s.OwnCase, Ct))).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().SingleAsync(c => c.Id == s.OwnCase, Ct))).State.Should().Be(CaseState.Published);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("left")]
    [InlineData("bannedGroup")]
    [InlineData("bannedCommunity")]
    public async Task Owner_NotAMember_SeesNoOtherCaseOfTheGroup_NoNeighboursNoListNoGroup(string how)
    {
        var s = await SceneAsync(how);

        var others = await s.Owner.GetAsync($"/api/cases/{s.OthersCase}", Ct);
        var neighbours = await s.Owner.GetAsync($"/api/groups/{s.Group}/cases/{s.OwnCase}/neighbours", Ct);
        var list = await s.Owner.GetAsync($"/api/groups/{s.Group}/cases", Ct);
        var group = await s.Owner.GetAsync($"/api/groups/{s.Group}", Ct);
        var mine = await s.Owner.GetFromJsonAsync<JsonNode>("/api/cases?mine=true&pageSize=100", Ct);

        new[] { others, neighbours, list, group }.Select(r => r.StatusCode).Should().OnlyContain(c => c == HttpStatusCode.NotFound);
        var items = mine!["items"]!.AsArray();
        items.Select(i => i!["id"]!.GetValue<Guid>()).Should().BeEquivalentTo([s.OwnCase, s.SecondOwnCase]);
        items.Should().OnlyContain(i => i!["canOpen"]!.GetValue<bool>());
        (await s.Owner.GetAsync($"/api/cases/{s.SecondOwnCase}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Owner_NotAMember_OfARemovedCase_OrAnotherUsersDraft_StillNothing()
    {
        var s = await SceneAsync("left");
        var removed = await _factory.CreateCaseAsync(s.Group, s.OwnerId, CaseState.Removed, Ct);
        var strangerDraft = await _factory.CreateCaseAsync(s.Group, s.OtherId, CaseState.Draft, Ct);

        (await s.Owner.GetAsync($"/api/cases/{removed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await s.Owner.GetAsync($"/api/cases/{strangerDraft.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Owner_NotAMember_BlindOpinions_StayHiddenAsForMembers()
    {
        var s = await SceneAsync("left", blind: true);

        var body = JsonNode.Parse(await (await s.Owner.GetAsync($"/api/cases/{s.OwnCase}", Ct)).Content.ReadAsStringAsync(Ct))!;

        body["comments"]!.AsArray().Should().BeEmpty("the member's opinion stays hidden until the viewer has a locked opinion of their own");
        body["blindOpinions"]!.GetValue<bool>().Should().BeTrue();
        body["commentsHidden"]!.GetValue<bool>().Should().BeTrue();
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteOwnerViewTests(SqliteApiFactory factory) : OwnerViewTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresOwnerViewTests(PostgresApiFactory factory) : OwnerViewTests(factory), IClassFixture<PostgresApiFactory>;
