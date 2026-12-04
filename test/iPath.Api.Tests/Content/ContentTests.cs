using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Content;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Content;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Content;

// CT1, driven from the rule table in the CT1 report (project archive): V (who sees which news), W (writes), P (page names), M1 (the server
// stores Markdown as typed and renders nothing), D4 (terms). The matrix rows are news.* and pages.*. Each test names its own items.
public abstract class ContentTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Hostile =
    [
        "<script>alert(1)</script>",
        "<img src=x onerror=alert(1)>",
        "[click](javascript:alert(1))",
        "[click](JaVaScRiPt:alert(1))",
        "[click](java\tscript:alert(1))",
        "[x](data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==)",
        "![pixel](https://tracker.example/p.gif)",
        "<a href=\"javascript:alert(1)\" onclick=\"x()\">a</a>",
        "<iframe src=\"https://evil.example\"></iframe>",
        "[1]: javascript:alert(1)\n\n[ref][1]",
        "<javascript:alert(1)>",
        "> > > > > > > > > > [[[[[[[[[[ ((((((((((",
    ];

    // ---- V: the audience filter ----

    private sealed record Scene(
        Community A,
        Community B,
        string Mark,
        Guid Public,
        Guid SignedIn,
        Guid CommunityA,
        Guid CommunityB,
        Guid PublicWithCommunityA);

    private async Task<Scene> SceneAsync(string prefix)
    {
        var a = await _factory.CreateCommunityAsync(Ct, "News A");
        var b = await _factory.CreateCommunityAsync(Ct, "News B");
        var mark = $"{prefix}-{Guid.NewGuid():N}";
        var pub = await SeedAsync($"{mark} public", NewsAudience.Public, null);
        var signedIn = await SeedAsync($"{mark} signedin", NewsAudience.SignedIn, null);
        var comA = await SeedAsync($"{mark} comA", NewsAudience.SignedIn, a.Id);
        var comB = await SeedAsync($"{mark} comB", NewsAudience.SignedIn, b.Id);

        // Refused on write (D3); forced here to prove that the filter does not trust the audience when a community is set.
        var hack = await SeedAsync($"{mark} hack", NewsAudience.SignedIn, a.Id);
        await _factory.SaveAsync(db => db.Entry(db.News.Single(n => n.Id == hack)).Property(n => n.Audience).CurrentValue = NewsAudience.Public, Ct);
        return new Scene(a, b, mark, pub, signedIn, comA, comB, hack);
    }

    private async Task<Guid> SeedAsync(string title, NewsAudience audience, Guid? communityId, bool pinned = false)
    {
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var valid = News.Validate(new NewsValues(title, "Text", audience, communityId, pinned)).Value;
        var news = News.Create(Guid.CreateVersion7(), valid, null, _factory.Time.GetUtcNow());
        await _factory.SaveAsync(db => db.News.Add(news), Ct);
        return news.Id;
    }

    private async Task<List<string>> VisibleTitlesAsync(HttpClient client, string mark)
    {
        var titles = new List<string>();
        for (var page = 1; ; page++)
        {
            var response = await client.GetAsync($"/api/news?page={page}&pageSize=50", Ct);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var node = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
            var items = node["items"]!.AsArray();
            titles.AddRange(items.Select(i => i!["title"]!.GetValue<string>()).Where(t => t.StartsWith(mark, StringComparison.Ordinal)));
            if (items.Count < 50)
            {
                return titles;
            }
        }
    }

    private static string[] Titles(Scene scene, params string[] kinds) => [.. kinds.Select(k => $"{scene.Mark} {k}")];

    public enum Viewer
    {
        Anonymous,
        SignedInNonMember,
        MemberOfA,
        BannedInA,
        AdminOfA,
        AdminOfB,
        SystemAdmin,
        LockedMemberOfA,
        TermsPendingMemberOfA,
    }

    private async Task<HttpClient> ClientAsync(Viewer viewer, Scene scene)
    {
        if (viewer == Viewer.Anonymous)
        {
            return _factory.CreateBrowser();
        }

        var (client, account) = await _factory.SignedInClientAsync($"ct-{viewer}".ToLowerInvariant(), Ct, viewer == Viewer.SystemAdmin ? [Roles.Admin] : []);
        switch (viewer)
        {
            case Viewer.MemberOfA:
            case Viewer.LockedMemberOfA:
            case Viewer.TermsPendingMemberOfA:
                await _factory.AddMembershipAsync(scene.A.Id, account.Id, CommunityRole.Member, Ct);
                break;
            case Viewer.AdminOfA:
                await _factory.AddMembershipAsync(scene.A.Id, account.Id, CommunityRole.Admin, Ct);
                break;
            case Viewer.AdminOfB:
                await _factory.AddMembershipAsync(scene.B.Id, account.Id, CommunityRole.Admin, Ct);
                break;
            case Viewer.BannedInA:
                await _factory.SaveAsync(db => db.CommunityMemberships.Add(CommunityMembership.Create(Guid.CreateVersion7(), scene.A.Id, account.Id, CommunityRole.Banned, "Test ban", _factory.Time.GetUtcNow()).Value), Ct);
                break;
        }

        if (viewer == Viewer.TermsPendingMemberOfA)
        {
            // The terms gate holds this account back (a new version, or never accepted): it reads news as an anonymous viewer.
            await _factory.SaveAsync(db =>
            {
                if (!db.TermsVersions.Any(t => t.ScopeKey == TermsVersion.GeneralScope))
                {
                    db.TermsVersions.Add(TermsVersion.Create(Guid.CreateVersion7(), null, 1, "Terms", _factory.Time.GetUtcNow()).Value);
                }

                db.Entry(db.Users.Single(u => u.Id == account.Id)).Property(u => u.MustAcceptTerms).CurrentValue = true;
            }, Ct);
        }

        if (viewer == Viewer.LockedMemberOfA)
        {
            await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);
        }

        return client;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.Anonymous, new[] { "public" })]
    [InlineData(Viewer.SignedInNonMember, new[] { "public", "signedin" })]
    [InlineData(Viewer.MemberOfA, new[] { "public", "signedin", "comA", "hack" })]
    [InlineData(Viewer.BannedInA, new[] { "public", "signedin" })]
    [InlineData(Viewer.AdminOfA, new[] { "public", "signedin", "comA", "hack" })]
    [InlineData(Viewer.AdminOfB, new[] { "public", "signedin", "comB" })]
    [InlineData(Viewer.SystemAdmin, new[] { "public", "signedin", "comA", "comB", "hack" })]
    [InlineData(Viewer.LockedMemberOfA, new[] { "public" })]
    [InlineData(Viewer.TermsPendingMemberOfA, new[] { "public" })]
    public async Task List_PerViewer_ShowsExactlyTheVisibleItems(Viewer viewer, string[] kinds)
    {
        var scene = await SceneAsync("v1");
        var client = await ClientAsync(viewer, scene);

        var titles = await VisibleTitlesAsync(client, scene.Mark);

        titles.Should().BeEquivalentTo(Titles(scene, kinds));
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Viewer.Anonymous)]
    [InlineData(Viewer.SignedInNonMember)]
    [InlineData(Viewer.MemberOfA)]
    [InlineData(Viewer.BannedInA)]
    [InlineData(Viewer.AdminOfA)]
    [InlineData(Viewer.AdminOfB)]
    [InlineData(Viewer.SystemAdmin)]
    [InlineData(Viewer.LockedMemberOfA)]
    [InlineData(Viewer.TermsPendingMemberOfA)]
    public async Task Item_PerViewer_HiddenIsTheSame404AsMissing(Viewer viewer)
    {
        var scene = await SceneAsync("v2");
        var client = await ClientAsync(viewer, scene);
        var visible = (await VisibleTitlesAsync(client, scene.Mark)).Select(t => t[(scene.Mark.Length + 1)..]).ToHashSet();
        var ids = new Dictionary<string, Guid>
        {
            ["public"] = scene.Public,
            ["signedin"] = scene.SignedIn,
            ["comA"] = scene.CommunityA,
            ["comB"] = scene.CommunityB,
            ["hack"] = scene.PublicWithCommunityA,
        };

        var missing = await client.GetAsync($"/api/news/{Guid.NewGuid()}", Ct);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var missingBody = await ProblemShapeAsync(missing);

        foreach (var (kind, id) in ids)
        {
            var response = await client.GetAsync($"/api/news/{id}", Ct);
            if (visible.Contains(kind))
            {
                response.StatusCode.Should().Be(HttpStatusCode.OK, kind);
                continue;
            }

            response.StatusCode.Should().Be(HttpStatusCode.NotFound, kind);
            (await ProblemShapeAsync(response)).Should().Be(missingBody, "a hidden item is indistinguishable from a missing one");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_TotalCount_NeverCountsHiddenItems()
    {
        var scene = await SceneAsync("v3");
        var anonymous = _factory.CreateBrowser();
        var admin = await ClientAsync(Viewer.SystemAdmin, scene);

        var anonymousTotal = (await (await anonymous.GetAsync("/api/news?pageSize=1", Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!["totalCount"]!.GetValue<int>();
        var adminTotal = (await (await admin.GetAsync("/api/news?pageSize=1", Ct)).Content.ReadFromJsonAsync<JsonObject>(Ct))!["totalCount"]!.GetValue<int>();

        (adminTotal - anonymousTotal).Should().BeGreaterThanOrEqualTo(4, "the four hidden items of the scene are not in the anonymous count");
        var rows = await _factory.WithDbContextAsync(db => db.News.CountAsync(Ct));
        adminTotal.Should().Be(rows);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Order_PinnedFirstThenNewest()
    {
        var mark = $"v4-{Guid.NewGuid():N}";
        await SeedAsync($"{mark} old", NewsAudience.Public, null);
        await SeedAsync($"{mark} pinned-old", NewsAudience.Public, null, pinned: true);
        await SeedAsync($"{mark} new", NewsAudience.Public, null);
        await SeedAsync($"{mark} pinned-new", NewsAudience.Public, null, pinned: true);

        var titles = await VisibleTitlesAsync(_factory.CreateBrowser(), mark);

        titles.Should().Equal($"{mark} pinned-new", $"{mark} pinned-old", $"{mark} new", $"{mark} old");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=51")]
    [InlineData("page=2147483647&pageSize=50")]
    [InlineData("page=100001")]
    public async Task List_BadPaging_400(string query)
    {
        (await _factory.CreateBrowser().GetAsync($"/api/news?{query}", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PublicItem_NeverCarriesTheAuthor()
    {
        var (admin, account) = await _factory.SignedInClientAsync("ct-author", Ct, Roles.Admin);
        var created = await CreateAsync(admin, "Author", "Text", "Public");
        var id = created["id"]!.GetValue<string>();
        var anonymous = _factory.CreateBrowser();

        var item = await anonymous.GetStringAsync($"/api/news/{id}", Ct);
        var list = await anonymous.GetStringAsync("/api/news?pageSize=50", Ct);

        foreach (var text in new[] { item, list })
        {
            text.Should().NotContainEquivalentOf(account.UserName).And.NotContainEquivalentOf(account.Id.ToString());
        }

        JsonNode.Parse(item)!["authorName"].Should().BeNull();
        foreach (var row in JsonNode.Parse(list)!["items"]!.AsArray())
        {
            row!["authorName"].Should().BeNull();
        }

        (await Parse(await admin.GetAsync("/api/admin/news?search=Author", Ct)))["items"]!.AsArray()
            .Should().Contain(i => i!["authorName"]!.GetValue<string>() == account.UserName);
    }

    // Everything of a problem answer but the trace id.
    private static async Task<string> ProblemShapeAsync(HttpResponseMessage response)
    {
        var node = (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
        node.Remove("traceId");
        return $"{(int)response.StatusCode} {node.ToJsonString()}";
    }

    // ---- W: writes ----

    private static async Task<JsonObject> Parse(HttpResponseMessage response)
    {
        ((int)response.StatusCode).Should().BeInRange(200, 299, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!;
    }

    private async Task<JsonObject> CreateAsync(HttpClient admin, string title, string body, string audience, Guid? communityId = null, bool pinned = false) =>
        await Parse(await admin.PostAsJsonAsync("/api/admin/news", new { title, body, audience, communityId, pinned }, Ct));

    private static object SaveBody(JsonObject current, string? title = null, string? body = null, bool? pinned = null) => new
    {
        version = current["version"]!.GetValue<string>(),
        title = title ?? current["title"]!.GetValue<string>(),
        body = body ?? current["body"]!.GetValue<string>(),
        audience = current["audience"]!.GetValue<string>(),
        communityId = current["communityId"]?.GetValue<Guid>(),
        pinned = pinned ?? current["pinned"]!.GetValue<bool>(),
    };

    public enum Writer
    {
        Anonymous,
        User,
        Member,
        CommunityAdmin,
        Developer,
        SystemAdmin,
    }

    private async Task<HttpClient> WriterAsync(Writer writer, Guid communityId)
    {
        if (writer == Writer.Anonymous)
        {
            return _factory.CreateBrowser();
        }

        var (client, account) = await _factory.SignedInClientAsync($"ct-w-{writer}".ToLowerInvariant(), Ct, writer switch
        {
            Writer.Developer => [Roles.Developer],
            Writer.SystemAdmin => [Roles.Admin],
            _ => [],
        });
        if (writer is Writer.Member or Writer.CommunityAdmin)
        {
            await _factory.AddMembershipAsync(communityId, account.Id, writer == Writer.Member ? CommunityRole.Member : CommunityRole.Admin, Ct);
        }

        return client;
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(Writer.Anonymous, HttpStatusCode.Unauthorized)]
    [InlineData(Writer.User, HttpStatusCode.Forbidden)]
    [InlineData(Writer.Member, HttpStatusCode.Forbidden)]
    [InlineData(Writer.CommunityAdmin, HttpStatusCode.Forbidden)]
    [InlineData(Writer.Developer, HttpStatusCode.Forbidden)]
    [InlineData(Writer.SystemAdmin, HttpStatusCode.OK)]
    public async Task Write_PerActor_OnlySystemAdminsWrite(Writer writer, HttpStatusCode expected)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "News W");
        var existing = await SeedAsync($"w-{Guid.NewGuid():N}", NewsAudience.Public, null);
        var client = await WriterAsync(writer, community.Id);
        var body = new { version = "0", title = "T", body = "B", audience = "Public", communityId = (Guid?)null, pinned = false };
        var page = $"w-{Guid.NewGuid():N}"[..20];
        await _factory.SaveAsync(db => db.Pages.Add(Page.Create(Guid.CreateVersion7(), page, "Title", "Body", _factory.Time.GetUtcNow())), Ct);
        var before = await _factory.WithDbContextAsync(db => db.News.CountAsync(Ct));

        var create = await client.PostAsJsonAsync("/api/admin/news", body, Ct);
        var edit = await client.PutAsJsonAsync($"/api/admin/news/{existing}", body, Ct);
        var missing = await client.PutAsJsonAsync($"/api/admin/news/{Guid.NewGuid()}", body, Ct);
        var list = await client.GetAsync("/api/admin/news", Ct);
        var counts = await client.GetAsync("/api/admin/news/counts", Ct);
        var pages = await client.GetAsync("/api/admin/pages", Ct);
        var createPage = await client.PostAsJsonAsync("/api/admin/pages", new { name = $"w-{Guid.NewGuid():N}"[..20], title = "T", body = "B" }, Ct);
        var delete = await client.DeleteAsync($"/api/admin/news/{existing}", Ct);
        var editPage = await client.PutAsJsonAsync($"/api/admin/pages/{page}", new { version = "0", title = "T", body = "B" }, Ct);
        var deletePage = await client.DeleteAsync($"/api/admin/pages/{page}", Ct);

        if (writer == Writer.SystemAdmin)
        {
            create.StatusCode.Should().Be(HttpStatusCode.Created);
            edit.StatusCode.Should().Be(HttpStatusCode.Conflict, "version 0 is stale");
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
            list.StatusCode.Should().Be(expected);
            counts.StatusCode.Should().Be(expected);
            pages.StatusCode.Should().Be(expected);
            createPage.StatusCode.Should().Be(HttpStatusCode.Created);
            delete.StatusCode.Should().Be(HttpStatusCode.NoContent);
            editPage.StatusCode.Should().Be(HttpStatusCode.Conflict, "version 0 is stale");
            deletePage.StatusCode.Should().Be(HttpStatusCode.NoContent);
            return;
        }

        foreach (var response in new[] { create, edit, missing, list, counts, pages, createPage, delete, editPage, deletePage })
        {
            response.StatusCode.Should().Be(expected, "the refusal comes before any lookup: the same for an existing and a missing target");
        }

        (await _factory.WithDbContextAsync(db => db.News.CountAsync(Ct))).Should().Be(before);
        (await _factory.WithDbContextAsync(db => db.News.AnyAsync(n => n.Id == existing, Ct))).Should().BeTrue("a refused delete removes nothing");
        (await _factory.WithDbContextAsync(db => db.Pages.AnyAsync(p => p.Name == page, Ct))).Should().BeTrue("a refused page delete removes nothing");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_ByAdmin_StoresAuthorDateAndAudits()
    {
        var (admin, account) = await _factory.SignedInClientAsync("ct-create", Ct, Roles.Admin);
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var created = await CreateAsync(admin, "  Maintenance  ", "Some **text**", "SignedIn", pinned: true);

        created["title"]!.GetValue<string>().Should().Be("Maintenance");
        created["pinned"]!.GetValue<bool>().Should().BeTrue();
        var id = created["id"]!.GetValue<Guid>();
        var row = await _factory.WithDbContextAsync(db => db.News.AsNoTracking().SingleAsync(n => n.Id == id, Ct));
        row.AuthorId.Should().Be(account.Id);
        row.PublishedOn.Should().Be(_factory.Time.GetUtcNow());
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "News" && e.ObjectId == id.ToString()).ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Action.Should().Be("Created");
        audit[0].Payload.Should().NotContain("Some **text**", "an audit entry never holds a text");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("", "Text", "Public", "News.TitleRequired")]
    [InlineData("T", "", "Public", "News.BodyRequired")]
    [InlineData("T", "Text", "Everyone", "News.AudienceUnknown")]
    [InlineData("T", "Text", null, "News.AudienceUnknown")]
    [InlineData("nul\0", "Text", "Public", "News.TitleInvalid")]
    [InlineData("T", "nul\0", "Public", "News.BodyInvalid")]
    [InlineData("TITLE-LONG", "Text", "Public", "News.TitleLength")]
    [InlineData("T", "BODY-LONG", "Public", "News.TextLength")]
    public async Task Create_Invalid_400WithCodeAndNothingStored(string title, string body, string? audience, string code)
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-invalid", Ct, Roles.Admin);
        title = title == "TITLE-LONG" ? new string('t', News.TitleMaxLength + 1) : title;
        body = body == "BODY-LONG" ? new string('b', News.BodyMaxLength + 1) : body;
        var before = await _factory.WithDbContextAsync(db => db.News.CountAsync(Ct));

        var response = await admin.PostAsJsonAsync("/api/admin/news", new { title, body, audience, pinned = false }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["code"]!.GetValue<string>().Should().Be(code);
        (await _factory.WithDbContextAsync(db => db.News.CountAsync(Ct))).Should().Be(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_PublicWithCommunity_400()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-pubcom", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "News C");

        var response = await admin.PostAsJsonAsync("/api/admin/news", new { title = "T", body = "B", audience = "Public", communityId = community.Id, pinned = false }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["code"]!.GetValue<string>().Should().Be("News.CommunityNeedsSignedIn");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_UnknownCommunity_404()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-nocom", Ct, Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/admin/news", new { title = "T", body = "B", audience = "SignedIn", communityId = Guid.NewGuid(), pinned = false }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Title_WithBidiAndControlCharacters_IsCleanedLikeDisplayText()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-bidi", Ct, Roles.Admin);

        var created = await CreateAsync(admin, "Safe‮title​\u0007 end", "B", "Public");

        created["title"]!.GetValue<string>().Should().Be("Safetitle end");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_PinAndStaleVersions_AtomicAndTokened()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-edit", Ct, Roles.Admin);
        var created = await CreateAsync(admin, "Original", "Body", "Public");
        var id = created["id"]!.GetValue<string>();
        _factory.Time.Advance(TimeSpan.FromSeconds(5));

        var pinned = await Parse(await admin.PutAsJsonAsync($"/api/admin/news/{id}", SaveBody(created, pinned: true), Ct));
        pinned["pinned"]!.GetValue<bool>().Should().BeTrue();
        pinned["version"]!.GetValue<string>().Should().NotBe(created["version"]!.GetValue<string>());

        var stale = await admin.PutAsJsonAsync($"/api/admin/news/{id}", SaveBody(created, title: "Stale write"), Ct);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.Content.ReadFromJsonAsync<JsonObject>(Ct))!["code"]!.GetValue<string>().Should().Be("Conflict.Concurrency");
        (await _factory.WithDbContextAsync(db => db.News.AsNoTracking().SingleAsync(n => n.Id == Guid.Parse(id), Ct))).Title.Should().Be("Original");

        var noVersion = await admin.PutAsJsonAsync($"/api/admin/news/{id}", new { title = "T", body = "B", audience = "Public", pinned = false }, Ct);
        noVersion.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var unchanged = await Parse(await admin.PutAsJsonAsync($"/api/admin/news/{id}", SaveBody(pinned), Ct));
        unchanged["version"]!.GetValue<string>().Should().Be(pinned["version"]!.GetValue<string>(), "a request that changes nothing leaves the version");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Edit_Invalid_RefusedWholeAndNothingChanges()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-edit-bad", Ct, Roles.Admin);
        var created = await CreateAsync(admin, "Original", "Body", "Public");
        var id = created["id"]!.GetValue<string>();

        var response = await admin.PutAsJsonAsync($"/api/admin/news/{id}", SaveBody(created, title: "New title", body: "bad\0body"), Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _factory.WithDbContextAsync(db => db.News.AsNoTracking().SingleAsync(n => n.Id == Guid.Parse(id), Ct))).Title.Should().Be("Original");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_ByAdmin_RemovesAndAudits_ThenIs404()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-delete", Ct, Roles.Admin);
        var created = await CreateAsync(admin, "To delete", "B", "Public");
        var id = created["id"]!.GetValue<Guid>();

        (await admin.DeleteAsync($"/api/admin/news/{id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.CreateBrowser().GetAsync($"/api/news/{id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.DeleteAsync($"/api/admin/news/{id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var actions = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "News" && e.ObjectId == id.ToString()).Select(e => e.Action).ToListAsync(Ct));
        actions.Should().BeEquivalentTo("Created", "Deleted");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AdminList_ChipsSearchAndCounts()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-grid", Ct, Roles.Admin);
        var community = await _factory.CreateCommunityAsync(Ct, "News Grid");
        var mark = $"grid{Guid.NewGuid():N}";
        await CreateAsync(admin, $"{mark} a", "B", "Public", pinned: true);
        await CreateAsync(admin, $"{mark} b", "B", "SignedIn");
        await CreateAsync(admin, $"{mark} c", "B", "SignedIn", community.Id);

        async Task<int> TotalAsync(string chip) => (await Parse(await admin.GetAsync($"/api/admin/news?search={mark}&filter={chip}", Ct)))["totalCount"]!.GetValue<int>();

        (await TotalAsync("all")).Should().Be(3);
        (await TotalAsync("pinned")).Should().Be(1);
        (await TotalAsync("public")).Should().Be(1);
        (await TotalAsync("signedIn")).Should().Be(1);
        (await TotalAsync("community")).Should().Be(1);
        var counts = await Parse(await admin.GetAsync($"/api/admin/news/counts?search={mark}", Ct));
        counts["all"]!.GetValue<int>().Should().Be(3);
        (await admin.GetAsync("/api/admin/news?filter=nope", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.GetAsync("/api/admin/news?sort=nope", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ---- M1: Markdown is stored as typed ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task HostileMarkdown_IsStoredAndReturnedUnchanged_ForNewsAndPages()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-hostile", Ct, Roles.Admin);
        var anonymous = _factory.CreateBrowser();

        for (var i = 0; i < Hostile.Length; i++)
        {
            var created = await CreateAsync(admin, $"Hostile {i}", Hostile[i], "Public");
            var read = await Parse(await anonymous.GetAsync($"/api/news/{created["id"]!.GetValue<string>()}", Ct));
            read["body"]!.GetValue<string>().Should().Be(Hostile[i], "the server renders nothing and keeps the text as typed");

            var name = $"hostile-{i}-{Guid.NewGuid():N}"[..30];
            await Parse(await admin.PostAsJsonAsync("/api/admin/pages", new { name, title = "Hostile", body = Hostile[i] }, Ct));
            (await Parse(await anonymous.GetAsync($"/api/pages/{name}", Ct)))["body"]!.GetValue<string>().Should().Be(Hostile[i]);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Body_ControlAndFormatCharacters_AreRemovedButMarkdownLayoutIsKept()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-layout", Ct, Roles.Admin);
        var text = "# Head\r\n\r\n- item\r\n\t- nested‮ hidden​\u0007\r\n\r\n    code";

        var created = await CreateAsync(admin, "Layout", text, "Public");

        created["body"]!.GetValue<string>().Should().Be("# Head\r\n\r\n- item\r\n\t- nested hidden\r\n\r\n    code");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Body_AtTheCap_IsAcceptedAndOneOverIsRefused()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-cap", Ct, Roles.Admin);

        (await admin.PostAsJsonAsync("/api/admin/news", new { title = "Cap", body = new string('x', News.BodyMaxLength), audience = "Public", pinned = false }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.PostAsJsonAsync("/api/admin/news", new { title = "Cap", body = new string('x', News.BodyMaxLength + 1), audience = "Public", pinned = false }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Body_VeryLargeRequest_IsRefusedBeforeItIsRead()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-huge", Ct, Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/admin/news", new { title = "Huge", body = new string('x', 400 * 1024), audience = "Public", pinned = false }, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.BadRequest);
    }

    // ---- P: pages ----

    private static string NewName() => $"p{Guid.NewGuid():N}"[..20];

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("imprint", true)]
    [InlineData("about-us", true)]
    [InlineData("a1-b2-c3", true)]
    [InlineData("IMPRINT-UP", true)]
    [InlineData("  trimmed  ", true)]
    [InlineData("with space", false)]
    [InlineData("under_score", false)]
    [InlineData("-leading", false)]
    [InlineData("trailing-", false)]
    [InlineData("double--hyphen", false)]
    [InlineData("a/b", false)]
    [InlineData("..", false)]
    [InlineData("a.b", false)]
    [InlineData("a%2Fb", false)]
    [InlineData("ünï", false)]
    [InlineData("", false)]
    [InlineData("name-that-is-much-too-long-for-the-limit-of-forty", false)]
    public async Task Create_NameRules_SafeCharsetOnly(string name, bool ok)
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-name", Ct, Roles.Admin);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var trimmed = name.Trim();
        var unique = ok ? name.Replace(trimmed, $"{trimmed}-{suffix}", StringComparison.Ordinal) : name;
        var expected = ok ? $"{trimmed}-{suffix}".ToLowerInvariant() : null;

        var response = await admin.PostAsJsonAsync("/api/admin/pages", new { name = unique, title = "T", body = "B" }, Ct);

        response.StatusCode.Should().Be(ok ? HttpStatusCode.Created : HttpStatusCode.BadRequest, unique);
        if (ok)
        {
            (await Parse(response))["name"]!.GetValue<string>().Should().Be(expected);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("front")]
    [InlineData("FRONT")]
    [InlineData("new")]
    [InlineData("edit")]
    [InlineData("admin")]
    [InlineData("api")]
    [InlineData("login")]
    [InlineData("news")]
    [InlineData("p")]
    public async Task Create_ReservedName_400(string name)
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-reserved", Ct, Roles.Admin);

        var response = await admin.PostAsJsonAsync("/api/admin/pages", new { name, title = "T", body = "B" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonObject>(Ct))!["code"]!.GetValue<string>().Should().Be("Page.Reserved");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_DuplicateNameInAnyCase_409AndTheFirstStays()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-dup", Ct, Roles.Admin);
        var name = NewName();
        await Parse(await admin.PostAsJsonAsync("/api/admin/pages", new { name, title = "First", body = "B" }, Ct));

        var second = await admin.PostAsJsonAsync("/api/admin/pages", new { name = name.ToUpperInvariant(), title = "Second", body = "B" }, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await second.Content.ReadFromJsonAsync<JsonObject>(Ct))!["code"]!.GetValue<string>().Should().Be("Page.NameTaken");
        (await Parse(await _factory.CreateBrowser().GetAsync($"/api/pages/{name}", Ct)))["title"]!.GetValue<string>().Should().Be("First");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Page_Read_IsPublicAndInvalidAndMissingNamesAreTheSame404()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-pageread", Ct, Roles.Admin);
        var name = NewName();
        await Parse(await admin.PostAsJsonAsync("/api/admin/pages", new { name, title = "Imprint", body = "**Basel**" }, Ct));
        var anonymous = _factory.CreateBrowser();

        var found = await Parse(await anonymous.GetAsync($"/api/pages/{name.ToUpperInvariant()}", Ct));
        found["title"]!.GetValue<string>().Should().Be("Imprint");
        found.Select(p => p.Key).Should().BeEquivalentTo("name", "title", "body", "version");

        var missing = await anonymous.GetAsync("/api/pages/does-not-exist", Ct);
        var invalid = await anonymous.GetAsync("/api/pages/a%20b", Ct);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        invalid.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ProblemShapeAsync(invalid)).Should().Be(await ProblemShapeAsync(missing));
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Front_FirstSaveCreatesItWithVersion0_ThenEditsAndCannotBeDeleted()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-front", Ct, Roles.Admin);
        await _factory.SaveAsync(db => db.Pages.RemoveRange(db.Pages.Where(p => p.Name == "front")), Ct);

        var first = await Parse(await admin.PutAsJsonAsync("/api/admin/pages/front", new { version = "0", title = "Headline", body = "Intro" }, Ct));
        first["name"]!.GetValue<string>().Should().Be("front");
        (await Parse(await _factory.CreateBrowser().GetAsync("/api/pages/front", Ct)))["title"]!.GetValue<string>().Should().Be("Headline");

        (await admin.PutAsJsonAsync("/api/admin/pages/front", new { version = "0", title = "Again", body = "Intro" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        _factory.Time.Advance(TimeSpan.FromSeconds(5));
        var second = await Parse(await admin.PutAsJsonAsync("/api/admin/pages/front", new { version = first["version"]!.GetValue<string>(), title = "Headline 2", body = "Intro" }, Ct));
        second["title"]!.GetValue<string>().Should().Be("Headline 2");

        var delete = await admin.DeleteAsync("/api/admin/pages/front", Ct);
        delete.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Page_EditDelete_StaleMissingAndUnknownNames()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-pageedit", Ct, Roles.Admin);
        var name = NewName();
        var created = await Parse(await admin.PostAsJsonAsync("/api/admin/pages", new { name, title = "T", body = "B" }, Ct));
        _factory.Time.Advance(TimeSpan.FromSeconds(5));

        var saved = await Parse(await admin.PutAsJsonAsync($"/api/admin/pages/{name}", new { version = created["version"]!.GetValue<string>(), title = "T2", body = "B2" }, Ct));
        saved["version"]!.GetValue<string>().Should().NotBe(created["version"]!.GetValue<string>());
        (await admin.PutAsJsonAsync($"/api/admin/pages/{name}", new { version = created["version"]!.GetValue<string>(), title = "Stale", body = "B" }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await admin.PutAsJsonAsync($"/api/admin/pages/{name}", new { title = "NoVersion", body = "B" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PutAsJsonAsync("/api/admin/pages/not-there", new { version = "0", title = "T", body = "B" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.DeleteAsync("/api/admin/pages/not-there", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await admin.DeleteAsync($"/api/admin/pages/{name}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.CreateBrowser().GetAsync($"/api/pages/{name}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var actions = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Page" && e.Payload.Contains(name)).Select(e => e.Action).ToListAsync(Ct));
        actions.Should().BeEquivalentTo("Created", "Edited", "Deleted");
    }

    // ---- D4: terms keep their semantics ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Terms_List_CarriesAcceptedByAndLeavesAcceptancesAlone()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-terms", Ct, Roles.Admin);
        var first = await admin.PutAsJsonAsync("/api/terms", new { text = $"Terms {Guid.NewGuid():N}" }, Ct);
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        var version = (await first.Content.ReadFromJsonAsync<JsonObject>(Ct))!["version"]!.GetValue<int>();
        var (_, user) = await _factory.SignedInClientAsync("ct-terms-user", Ct);
        var current = await _factory.WithDbContextAsync(db => db.TermsVersions.AsNoTracking().SingleAsync(t => t.ScopeKey == TermsVersion.GeneralScope && t.Version == version, Ct));
        await _factory.SaveAsync(db => db.TermsAcceptances.Add(TermsAcceptance.Record(Guid.CreateVersion7(), user.Id, current, _factory.Time.GetUtcNow())), Ct);
        var acceptancesBefore = await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(Ct));

        var list = (await admin.GetFromJsonAsync<JsonArray>("/api/terms", Ct))!;
        list.Single(v => v!["version"]!.GetValue<int>() == version)!["acceptedBy"]!.GetValue<int>().Should().Be(1);

        (await admin.PutAsJsonAsync("/api/terms", new { text = $"Newer {Guid.NewGuid():N}" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(Ct))).Should().Be(acceptancesBefore, "a new version leaves the acceptances of the old one");
        var after = (await admin.GetFromJsonAsync<JsonArray>("/api/terms", Ct))!;
        after[0]!["acceptedBy"]!.GetValue<int>().Should().Be(0, "nobody has accepted the new version yet");
    }

    // ---- read-only mode (S1 R3): writes are refused for non-admins, reads work ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadOnlySite_ContentReadsWork_AndANonAdminWriteIs503()
    {
        var (admin, _) = await _factory.SignedInClientAsync("ct-ro-admin", Ct, Roles.Admin);
        var (user, _) = await _factory.SignedInClientAsync("ct-ro-user", Ct);
        var settings = await Parse(await admin.GetAsync("/api/admin/settings", Ct));
        settings["readOnly"] = true;
        try
        {
            await Parse(await admin.PutAsJsonAsync("/api/admin/settings", settings, Ct));

            (await _factory.CreateBrowser().GetAsync("/api/news", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await user.PostAsJsonAsync("/api/admin/news", new { title = "T", body = "B", audience = "Public", pinned = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await admin.PostAsJsonAsync("/api/admin/news", new { title = "RO", body = "B", audience = "Public", pinned = false }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created, "a system admin is exempt");
        }
        finally
        {
            var current = await Parse(await admin.GetAsync("/api/admin/settings", Ct));
            current["readOnly"] = false;
            await Parse(await admin.PutAsJsonAsync("/api/admin/settings", current, Ct));
        }
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteContentTests(SqliteApiFactory factory) : ContentTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresContentTests(PostgresApiFactory factory) : ContentTests(factory), IClassFixture<PostgresApiFactory>;
