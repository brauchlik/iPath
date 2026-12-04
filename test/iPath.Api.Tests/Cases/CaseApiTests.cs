using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Application.Cases;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Cases;

// The case list, the case details, the sanitising rule and comments, as a member of the group would use them.
public abstract class CaseApiTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = Admin.AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCases_Paged_NewestFirst()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var now = _factory.Time.GetUtcNow();
        var oldest = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, enteredOn: now.AddDays(-3));
        var newest = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, enteredOn: now.AddDays(-1));
        var middle = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, enteredOn: now.AddDays(-2));

        var first = await PageAsync(client, group.Id, "page=1&pageSize=2");
        var second = await PageAsync(client, group.Id, "page=2&pageSize=2");

        first.TotalCount.Should().Be(3);
        first.Items.Select(c => c.Id).Should().Equal(newest.Id, middle.Id);
        second.Items.Select(c => c.Id).Should().Equal(oldest.Id);
        first.Items[0].Should().BeEquivalentTo(new
        {
            IsNew = false,
            NewComments = 0,
            State = CaseState.Published,
            Owner = new { UserId = account.Id, UserName = account.UserName },
        });
    }

    // The total counts the cases the caller sees, not the group's rows.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCases_TotalCount_ExcludesCasesTheCallerDoesNotSee()
    {
        var (client, _, group) = await MemberOfNewGroupAsync();
        var owner = (await _factory.CreateAccountAsync("owner", Ct)).Id;
        var published = await _factory.CreateCaseAsync(group.Id, owner, CaseState.Published, Ct);
        foreach (var state in new[] { CaseState.Draft, CaseState.Unpublished, CaseState.Removed })
        {
            await _factory.CreateCaseAsync(group.Id, owner, state, Ct);
        }

        var page = await PageAsync(client, group.Id, "page=1&pageSize=10");

        page.TotalCount.Should().Be(1);
        page.Items.Select(c => c.Id).Should().Equal(published.Id);
    }

    // The authorizer refuses an account that cannot act on every content call, before the target is looked at.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(RefusedCallers))]
    public async Task ContentCall_CallerWhoCannotAct_403WithTheRefusal(UnableToAct state, string call, string code)
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var image = await _factory.AddImageAsync(created.Id, 0, "slide.png", "image/png", TestContent.ImageBytes(MagickFormat.Png), Ct);
        await _factory.MakeUnableToActAsync(account.Id, state);

        var response = call switch
        {
            "groups" => await client.GetAsync("/api/groups", Ct),
            "list" => await client.GetAsync($"/api/groups/{group.Id}/cases", Ct),
            "details" => await client.GetAsync($"/api/cases/{created.Id}", Ct),
            "original" => await client.GetAsync($"/api/images/{image.Id}", Ct),
            "thumbnail" => await client.GetAsync($"/api/images/{image.Id}/thumbnails/small", Ct),
            _ => await client.PostAsJsonAsync($"/api/cases/{created.Id}/comments", new { text = "Refused" }, Ct),
        };

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.ProblemCodeAsync(Ct)).Should().Be(code);
    }

    public static TheoryData<UnableToAct, string, string> RefusedCallers()
    {
        var data = new TheoryData<UnableToAct, string, string>();
        var refusals = new[]
        {
            (UnableToAct.Banned, "Account.Banned"),
            (UnableToAct.Locked, "Account.LockedByAdmin"),
            (UnableToAct.Unconfirmed, "Account.EmailNotConfirmed"),
        };
        foreach (var (state, code) in refusals)
        {
            foreach (var call in new[] { "groups", "list", "details", "original", "thumbnail", "comment" })
            {
                data.Add(state, call, code);
            }
        }

        return data;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    public async Task GroupCases_InvalidPage_400(string paging)
    {
        var (client, _, group) = await MemberOfNewGroupAsync();

        var response = await client.GetAsync($"/api/groups/{group.Id}/cases?{paging}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.InvalidPage");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task GroupCases_UnknownGroup_404GroupNotFound()
    {
        var (client, _) = await _factory.SignedInClientAsync("sysadmin", Ct, Roles.Admin);

        var response = await client.GetAsync($"/api/groups/{Guid.CreateVersion7()}/cases", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Group.NotFound");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_ImagesInOrderCoverFirstAndCommentsOldestFirst()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var now = _factory.Time.GetUtcNow();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, description: "Plain <b>text</b>");
        var third = await _factory.AddImageAsync(created.Id, 2, "c.png", "image/png", null, Ct);
        var first = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", null, Ct);
        var second = await _factory.AddImageAsync(created.Id, 1, "b.png", "image/png", null, Ct);
        await _factory.AddCommentAsync(created.Id, account.Id, "Later", now.AddHours(2), Ct);
        await _factory.AddCommentAsync(created.Id, account.Id, "Earlier", now.AddHours(1), Ct);

        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;

        details.Images.Select(i => (i.Id, i.Position)).Should().Equal((first.Id, 1), (second.Id, 2), (third.Id, 3));
        details.Images[0].Original.Should().Be($"{ApiFactory.PublicBaseUrl}api/images/{first.Id}");
        details.Images[0].Thumbnails!.Large.Should().Be($"{ApiFactory.PublicBaseUrl}api/images/{first.Id}/thumbnails/large");
        details.Comments.Select(c => (c.Text, c.PostedOn)).Should().Equal(("Earlier", now.AddHours(1)), ("Later", now.AddHours(2)));
        details.Comments[0].Author.UserName.Should().Be(account.UserName);
        details.Should().BeEquivalentTo(new
        {
            GroupId = group.Id,
            Description = "Plain <b>text</b>",
            DescriptionFormat = DescriptionFormat.Plain,
            CanComment = true,
            EnteredOn = now,
            PublishedOn = (DateTimeOffset?)now,
        });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_DocumentTree_TreeAndImagesDepthFirstAndTheCoverAtTheRoot()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var folder = await _factory.AddFolderAsync(created.Id, 0, "Levels", Ct);
        var subfolder = await _factory.AddFolderAsync(created.Id, 1, "Stains", Ct, folder);
        var inFolder = await _factory.AddImageAsync(created.Id, 0, "a.png", "image/png", null, Ct, folder);
        var inSubfolder = await _factory.AddImageAsync(created.Id, 0, "b.png", "image/png", null, Ct, subfolder);
        var atRoot = await _factory.AddImageAsync(created.Id, 1, "c.png", "image/png", null, Ct);

        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;

        details.Images.Select(i => (i.Id, i.Position)).Should().Equal((inFolder.Id, 1), (inSubfolder.Id, 2), (atRoot.Id, 3));
        details.CoverImageId.Should().Be(atRoot.Id);
        details.Documents.Should().HaveCount(2);
        details.Documents[0].Should().BeEquivalentTo(new { folder.Id, Kind = CaseDocumentKind.Folder, Title = "Levels", Description = "About Levels", Image = (CaseImageDto?)null });
        details.Documents[0].Children.Select(c => (c.Id, c.Kind)).Should().Equal((inFolder.Id, CaseDocumentKind.Image), (subfolder.Id, CaseDocumentKind.Folder));
        details.Documents[0].Children[0].Image.Should().BeEquivalentTo(details.Images[0]);
        details.Documents[0].Children[1].Children.Single().Image!.Id.Should().Be(inSubfolder.Id);
        details.Documents[1].Image.Should().BeEquivalentTo(details.Images[2]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CaseDetails_NoImageAtTheRoot_CoverIsTheFirstImageDepthFirst()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        var first = await _factory.AddFolderAsync(created.Id, 0, "First", Ct);
        var nested = await _factory.AddFolderAsync(created.Id, 0, "Nested", Ct, first);
        var deep = await _factory.AddImageAsync(created.Id, 0, "deep.png", "image/png", null, Ct, nested);
        await _factory.AddImageAsync(created.Id, 1, "shallow.png", "image/png", null, Ct, first);

        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;

        details.CoverImageId.Should().Be(deep.Id);
    }

    // LegacyHtml is sanitised on the server with an allow-list (P1d: paragraphs, line breaks, bold, italic, underline,
    // lists, http(s) links with target, rel and title set by the sanitiser); the UI renders what it gets as HTML.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("<p>kept</p><script>alert(1)</script>", "<p>kept</p>")]
    [InlineData("<p>kept</p><img src=x onerror=\"alert(1)\">", "<p>kept</p>")]
    [InlineData("<p onclick=\"alert(1)\" style=\"color:red\">kept</p>", "<p>kept</p>")]
    [InlineData("<a href=\"javascript:alert(1)\">x</a>", "x")]
    [InlineData("<a href=\" JaVaScRiPt:alert(1)\" target=\"_self\">x</a>", "x")]
    [InlineData("<a href=\"data:text/html,x\">x</a><a href=\"mailto:a@example.org\">m</a><a href=\"/relative\">r</a>", "xmr")]
    [InlineData("<a href=\"www.example.org\">w</a>", "w")]
    [InlineData("<a href=\"https://slides.example.org/view?id=1&amp;z=2\" target=\"_self\" rel=\"opener\" title=\"trust me\" onclick=\"x()\">slide</a>",
        "<a href=\"https://slides.example.org/view?id=1&amp;z=2\" target=\"_blank\" rel=\"noopener noreferrer\" title=\"slides.example.org\">slide</a>")]
    [InlineData("<p>see <a href=\"http://example.com:8080/a\">here</a></p>",
        "<p>see <a href=\"http://example.com:8080/a\" target=\"_blank\" rel=\"noopener noreferrer\" title=\"example.com\">here</a></p>")]
    [InlineData("<div>one</div><div>two<br>three</div><span style=\"x\">s</span><u>u</u><em>e</em><ol><li>l</li></ol>",
        "<div>one</div><div>two<br>three</div>s<u>u</u><em>e</em><ol><li>l</li></ol>")]
    [InlineData("<table><tr><td>cell</td></tr></table><h2>head</h2><sub>2</sub>", "cellhead2")]
    [InlineData("<p>x</p><img src=\"https://images.example.org/a.png\">", "<p>x</p>")]
    [InlineData("<iframe src=\"https://example.test\"></iframe><b>kept</b>", "<b>kept</b>")]
    [InlineData("<font color=red>Diagnosis</font>", "Diagnosis")]
    [InlineData("<center><i>Note</i></center>", "<i>Note</i>")]
    [InlineData("<font><script>alert(1)</script>text</font>", "text")]
    [InlineData("<p>kept</p><style>p { color: red }</style>", "<p>kept</p>")]
    [InlineData("<object data=\"x\"><param name=\"a\"><embed src=\"y\">fallback</object><b>kept</b>", "<b>kept</b>")]
    public async Task CaseDetails_LegacyHtml_SanitisedOnTheServer(string stored, string served)
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct, stored, DescriptionFormat.LegacyHtml);

        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;

        details.DescriptionFormat.Should().Be(DescriptionFormat.LegacyHtml);
        details.Description.Should().Be(served);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PostComment_PublishedCase_201ListedWithTheCaseAndAudited()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, (await _factory.CreateAccountAsync("owner", Ct)).Id, CaseState.Published, Ct);
        var now = _factory.Time.GetUtcNow();

        var response = await client.PostAsJsonAsync($"/api/cases/{created.Id}/comments", new { text = "  Looks reactive.  " }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        var comment = (await response.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        comment.Should().BeEquivalentTo(new { Text = "Looks reactive.", PostedOn = now, Author = new { UserId = account.Id } });
        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{created.Id}", JsonOptions, Ct))!;
        details.Comments.Should().ContainSingle(c => c.Id == comment.Id);
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == created.Id.ToString() && e.Action == "CommentPosted")
            .ToListAsync(Ct));
        audit.Should().ContainSingle().Which.UserId.Should().Be(account.Id.ToString());
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task RemoveCase_Audit_RecordsThatAReasonWasGivenNotTheReason()
    {
        var (_, account, group) = await MemberOfNewGroupAsync();

        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Removed, Ct);

        var audit = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.CaseObjectType && e.ObjectId == created.Id.ToString() && e.Action == "StateChanged")
            .ToListAsync(Ct));
        var payload = audit.Should().ContainSingle().Which.Payload;
        payload.Should().NotContain("Test removal");
        payload.Should().ContainEquivalentOf("\"ReasonGiven\":true");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(CaseState.Draft)]
    [InlineData(CaseState.Unpublished)]
    public async Task PostComment_OwnersUnpublishedCase_409NotPublished(CaseState state)
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, state, Ct);

        var response = await client.PostAsJsonAsync($"/api/cases/{created.Id}/comments", new { text = "Hello" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Case.NotPublished");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task PostComment_NoText_400TextRequired(string? text)
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);

        var response = await client.PostAsJsonAsync($"/api/cases/{created.Id}/comments", new { text }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Comment.TextRequired");
    }

    // The UI flow of mockups 06 → 01 → 02, driven only by what the API answers: my groups, the group's cases, the case,
    // its cover thumbnail by the address the case gave, then a comment.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Flow_GroupsToCaseToThumbnailToComment_DrivenByApiAnswersOnly()
    {
        var (client, account, group) = await MemberOfNewGroupAsync();
        var created = await _factory.CreateCaseAsync(group.Id, account.Id, CaseState.Published, Ct);
        await _factory.AddImageAsync(created.Id, 0, "cover.jpg", "image/jpeg", TestContent.ImageBytes(MagickFormat.Jpeg), Ct);

        var groups = (await client.GetFromJsonAsync<IReadOnlyList<GroupListItemDto>>("/api/groups", JsonOptions, Ct))!;
        var groupId = groups.Single().Id;
        var list = (await client.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{groupId}/cases", JsonOptions, Ct))!;
        var item = list.Items.Single();
        var details = (await client.GetFromJsonAsync<CaseDto>($"/api/cases/{item.Id}", JsonOptions, Ct))!;
        var thumbnail = await client.GetAsync(new Uri(details.Images[0].Thumbnails!.Small).PathAndQuery, Ct);
        var comment = await client.PostAsJsonAsync($"/api/cases/{details.Id}/comments", new { text = "Flow comment" }, Ct);

        thumbnail.StatusCode.Should().Be(HttpStatusCode.OK);
        thumbnail.Content.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        comment.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // A fresh member of a fresh community with one Inherit group, so "my groups" holds exactly that group.
    private async Task<(HttpClient Client, TestAccount Account, Group Group)> MemberOfNewGroupAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (client, account) = await _factory.SignedInClientAsync("member", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Member, Ct);
        return (client, account, group);
    }

    private async Task<CaseListPageDto> PageAsync(HttpClient client, Guid groupId, string paging) =>
        (await client.GetFromJsonAsync<CaseListPageDto>($"/api/groups/{groupId}/cases?{paging}", JsonOptions, Ct))!;

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteCaseApiTests(SqliteApiFactory factory) : CaseApiTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresCaseApiTests(PostgresApiFactory factory) : CaseApiTests(factory), IClassFixture<PostgresApiFactory>;
