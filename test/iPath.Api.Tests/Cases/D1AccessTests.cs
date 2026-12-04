using System.Net;
using System.Net.Http.Json;
using ImageMagick;
using iPath.Application.Cases;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;

namespace iPath.Api.Tests.Cases;

// D1 items 1, 2 and 4 on the case side: whoever may edit a case publishes, unpublishes and republishes it at any time
// (no moderator lock); images are added by the case's sender and its managers only (LegacyAllowAdd has no effect); a
// banned user does none of it, even on a live session.
public abstract class D1AccessTests(ApiFactory factory)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static HttpStatusCode EditorAnswer(D1Role role, HttpStatusCode success) => role switch
    {
        D1Role.Owner or D1Role.Moderator or D1Role.CommunityAdmin or D1Role.SystemAdmin => success,
        D1Role.Member or D1Role.SecondMember => HttpStatusCode.Forbidden,
        _ => HttpStatusCode.NotFound,
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(D1Scene.Roles), MemberType = typeof(D1Scene))]
    public async Task UnpublishThenRepublish_ByRole_EveryEditorAnyTime(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var client = scene.Clients[role];

        var unpublished = await client.PostAsync($"/api/cases/{@case.Id}/unpublish", null, Ct);
        var expected = EditorAnswer(role, HttpStatusCode.OK);
        unpublished.StatusCode.Should().Be(expected);
        if (expected != HttpStatusCode.OK)
        {
            return;
        }

        var version = (await unpublished.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Version;
        var republished = await client.PostAsJsonAsync($"/api/cases/{@case.Id}/publish", new { version }, Ct);
        republished.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // No "unpublished by a moderator" lock: the sender republishes what a moderator unpublished, and the other way round.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(D1Role.Moderator, D1Role.Owner)]
    [InlineData(D1Role.CommunityAdmin, D1Role.Owner)]
    [InlineData(D1Role.SystemAdmin, D1Role.Owner)]
    [InlineData(D1Role.Owner, D1Role.Moderator)]
    public async Task Republish_UnpublishedBySomeoneElse_Allowed(D1Role unpublisher, D1Role republisher)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        var unpublished = await scene.Clients[unpublisher].PostAsync($"/api/cases/{@case.Id}/unpublish", null, Ct);
        var version = (await unpublished.Content.ReadFromJsonAsync<CaseVersionDto>(JsonOptions, Ct))!.Version;
        (await scene.DetailsAsync(republisher, @case.Id, Ct)).Can.Publish.Should().BeTrue();

        var republished = await scene.Clients[republisher].PostAsJsonAsync($"/api/cases/{@case.Id}/publish", new { version }, Ct);

        republished.StatusCode.Should().Be(HttpStatusCode.OK, await republished.Content.ReadAsStringAsync(Ct));
    }

    // Item 4: own case only, plus the group's moderators, the community admins and the system admin. The old per-case
    // option (LegacyAllowAdd) stays stored and changes nothing.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(D1Scene.Roles), MemberType = typeof(D1Scene))]
    public async Task UploadImage_ByRole_LegacyAllowAddHasNoEffect(D1Role role)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var @case = await _factory.CreateCaseAsync(scene.Group, scene.Ids[D1Role.Owner], CaseState.Published, Ct);
        await _factory.SaveAsync(db => db.Entry(db.Cases.Single(c => c.Id == @case.Id)).Property(c => c.LegacyAllowAdd).CurrentValue = true, Ct);

        var response = await UploadAsync(scene.Clients[role], @case.Id);

        response.StatusCode.Should().Be(EditorAnswer(role, HttpStatusCode.Created), await response.Content.ReadAsStringAsync(Ct));
        (await scene.DetailsAsync(D1Role.Owner, @case.Id, Ct)).Can.AddImages.Should().BeTrue();
        if (role is D1Role.Member or D1Role.SecondMember)
        {
            (await scene.DetailsAsync(role, @case.Id, Ct)).Can.AddImages.Should().BeFalse();
        }
    }

    // Item 2: a ban refuses every write of a live session at once (the authorizer reads the account on every request),
    // before the cookie is revalidated. Break check: skipping the ban in the authorizer turns every row red.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("publish")]
    [InlineData("unpublish")]
    [InlineData("edit")]
    [InlineData("comment")]
    [InlineData("edit-comment")]
    [InlineData("upload")]
    [InlineData("start")]
    [InlineData("read")]
    public async Task BannedUser_LiveSession_EveryRequestRefused(string action)
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (session, account) = await _factory.SignedInClientAsync("d1banned", Ct);
        await _factory.AddMembershipAsync(scene.Home, account.Id, CommunityRole.Member, Ct);
        var published = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Published, Ct);
        var unpublished = await _factory.CreateCaseAsync(scene.Group, account.Id, CaseState.Unpublished, Ct);
        var posted = await session.PostAsJsonAsync($"/api/cases/{published.Id}/comments", new { text = "Before the ban." }, Ct);
        var comment = (await posted.Content.ReadFromJsonAsync<CommentDto>(JsonOptions, Ct))!;
        await scene.Clients[D1Role.SystemAdmin].PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { reason = (string?)null }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        var response = action switch
        {
            "publish" => await session.PostAsJsonAsync($"/api/cases/{unpublished.Id}/publish", new { version = unpublished.Version }, Ct),
            "unpublish" => await session.PostAsync($"/api/cases/{published.Id}/unpublish", null, Ct),
            "edit" => await session.PutAsJsonAsync($"/api/cases/{published.Id}", new { version = published.Version, title = "Changed" }, Ct),
            "comment" => await session.PostAsJsonAsync($"/api/cases/{published.Id}/comments", new { text = "After the ban." }, Ct),
            "edit-comment" => await session.PutAsJsonAsync($"/api/cases/{published.Id}/comments/{comment.Id}", new { text = "Changed." }, Ct),
            "upload" => await UploadAsync(session, published.Id),
            "start" => await session.PostAsJsonAsync($"/api/groups/{scene.Group}/cases", new { title = "New" }, Ct),
            _ => await session.GetAsync($"/api/cases/{published.Id}", Ct),
        };

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.ProblemCodeAsync(Ct)).Should().Be(AccountErrors.Banned.Code);
        (await _factory.WithDbContextAsync(db => Task.FromResult(db.Cases.Single(c => c.Id == published.Id).State))).Should().Be(CaseState.Published);
    }

    // A ban is reported only after the right password; a wrong one gets the uniform 401.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedUser_WrongPassword_Uniform401RightPassword403Banned()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var account = await _factory.CreateAccountAsync("d1login", Ct);
        await scene.Clients[D1Role.SystemAdmin].PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        using var browser = _factory.CreateBrowser();

        var wrong = await browser.LoginAsync(account.Email, "Wrong-password-9", Ct);
        var right = await browser.LoginAsync(account.Email, account.Password, Ct);

        (wrong.StatusCode, await wrong.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.Unauthorized, AccountErrors.InvalidCredentials.Code));
        (right.StatusCode, await right.ProblemCodeAsync(Ct)).Should().Be((HttpStatusCode.Forbidden, AccountErrors.Banned.Code));
    }

    // The ban also ends the session: the next cookie revalidation refuses the renewed security stamp.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task BannedUser_AfterTheRevalidationInterval_SessionEnded()
    {
        var scene = await D1Scene.OfAsync(_factory);
        var (session, account) = await _factory.SignedInClientAsync("d1session", Ct);
        await scene.Clients[D1Role.SystemAdmin].PostAsJsonAsync($"/api/admin/users/{account.Id}/ban", new { }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);
        await scene.Clients[D1Role.SystemAdmin].PostAsJsonAsync($"/api/admin/users/{account.Id}/unban", new { }, Ct).ShouldBeAsync(HttpStatusCode.NoContent);

        _factory.Time.Advance(TimeSpan.FromMinutes(3));

        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the stamp changed with the ban, even though it was lifted since");
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid caseId)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(TestContent.ImageBytes(MagickFormat.Png, 16, 16)), "file", "d1.png");
        return await client.PostAsync($"/api/cases/{caseId}/images", form, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteD1AccessTests(SqliteApiFactory factory) : D1AccessTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresD1AccessTests(PostgresApiFactory factory) : D1AccessTests(factory), IClassFixture<PostgresApiFactory>;
