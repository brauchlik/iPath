using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.UserFeedback;
using iPath.Domain.Accounts;
using iPath.Domain.UserFeedback;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Api.Tests.UserFeedback;

// FB1, driven from the rule table in the FB1 report (project archive): S (sending, the context allow-list), R (reading), X (export and the zip),
// D (delete). Access by actor and role is also in the authorization matrix (rows feedback.*). Each test makes its own accounts.
public abstract class FeedbackTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = D1Scene.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] AllowedRoot = ["page", "version", "commit", "browser", "window", "time", "userId", "failedCalls", "errors"];

    // ---- S: sending ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Anonymous_401AndNothingStored()
    {
        var before = await CountRowsAsync();
        using var anonymous = _factory.CreateBrowser();

        (await anonymous.PostAsJsonAsync("/api/feedback", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await CountRowsAsync()).Should().Be(before);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    [InlineData(UnableToAct.Unconfirmed)]
    public async Task Send_CannotAct_403AndNothingStored(UnableToAct state)
    {
        var (client, id) = await SignedAsync("fb-cannot");
        await _factory.MakeUnableToActAsync(id, state);

        (await client.PostAsJsonAsync("/api/feedback", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await RowsOfAsync(id)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Send_AnyAccountThatCanAct_204AndOneRowOfTheCaller(bool admin, bool developer)
    {
        var roles = new List<string>();
        if (admin) roles.Add(Roles.Admin);
        if (developer) roles.Add(Roles.Developer);
        var (client, id) = await SignedAsync("fb-send", [.. roles]);

        var response = await client.PostAsJsonAsync("/api/feedback", new { text = "The grey box" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var rows = await RowsOfAsync(id);
        rows.Should().ContainSingle().Which.Text.Should().Be("The grey box");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("   ​\u0007  ")]
    [InlineData(null)]
    [InlineData("nul")]
    [InlineData("4001")]
    public async Task Send_BadText_400AndNothingStored(string? text)
    {
        var (client, id) = await SignedAsync("fb-bad");
        var body = text switch
        {
            "nul" => "before\u0000after",
            "4001" => new string('x', Feedback.TextMaxLength + 1),
            _ => text,
        };

        var response = await client.PostAsJsonAsync("/api/feedback", new { text = body }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be(text == "4001" ? "Feedback.TextLength" : "Feedback.TextRequired");
        (await RowsOfAsync(id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Text_StoredAsPlainText_ControlCharactersOutLineBreaksKept_ExactlyAtTheCap()
    {
        var (client, id) = await SignedAsync("fb-plain");
        var max = new string('y', Feedback.TextMaxLength);

        (await client.PostAsJsonAsync("/api/feedback", new { text = "<b>bold</b>‮\r\nline <script>x()</script>" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync("/api/feedback", new { text = max }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RowsOfAsync(id)).Select(r => r.Text).Should().BeEquivalentTo(["<b>bold</b>\nline <script>x()</script>", max]);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_NoContext_StoresTheCallersIdOnly()
    {
        var (client, id) = await SignedAsync("fb-noctx");

        (await client.PostAsJsonAsync("/api/feedback", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var context = JsonNode.Parse((await RowsOfAsync(id)).Single().Context)!.AsObject();
        context["userId"]!.GetValue<string>().Should().Be(id.ToString("D"));
        context["failedCalls"]!.AsArray().Should().BeEmpty();
        context["errors"]!.AsArray().Should().BeEmpty();
        context.Select(p => p.Key).Should().BeEquivalentTo(["userId", "failedCalls", "errors"]);
    }

    // S5, S6: unknown fields at any depth are dropped, the user id is the caller's, a wrong type drops the field.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Context_UnknownFieldsDropped_UserIdIsTheCallers()
    {
        var (client, id) = await SignedAsync("fb-allow");
        const string Marker = "marker-fb1-secret-text";
        var body = new JsonObject
        {
            ["text"] = "Hello",
            ["context"] = new JsonObject
            {
                ["page"] = new JsonObject { ["route"] = "/cases/:caseId", ["path"] = $"/cases/{Guid.NewGuid()}", ["title"] = Marker },
                ["version"] = "1.4.0",
                ["commit"] = "2ed1698",
                ["browser"] = "Chrome 131 · Windows",
                ["window"] = new JsonObject { ["width"] = 1440, ["height"] = 900, ["dpi"] = 2 },
                ["time"] = "2026-11-06T18:42:00+01:00",
                ["userId"] = Guid.NewGuid().ToString(),
                ["caseTitle"] = Marker,
                ["caseText"] = Marker,
                ["comment"] = Marker,
                ["search"] = Marker,
                ["screenshot"] = "data:image/png;base64,AAAA",
                ["failedCalls"] = new JsonArray(new JsonObject { ["method"] = "GET", ["path"] = $"/api/files/{Guid.NewGuid()}/tiles", ["status"] = 404, ["body"] = Marker }),
                ["errors"] = new JsonArray(new JsonObject { ["message"] = "TypeError: x is undefined", ["stack"] = Marker }),
            },
        };

        (await client.PostAsJsonAsync("/api/feedback", body, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stored = (await RowsOfAsync(id)).Single().Context;
        stored.Should().NotContain(Marker).And.NotContain("data:image").And.NotContain("dpi");
        var context = JsonNode.Parse(stored)!.AsObject();
        context.Select(p => p.Key).Should().BeSubsetOf(AllowedRoot);
        context["userId"]!.GetValue<string>().Should().Be(id.ToString("D"));
        context["version"]!.GetValue<string>().Should().Be("1.4.0");
        context["commit"]!.GetValue<string>().Should().Be("2ed1698");
        context["window"]!["width"]!.GetValue<int>().Should().Be(1440);
        context["time"]!.GetValue<string>().Should().Be("2026-11-06T17:42:00.0000000+00:00");
        context["failedCalls"]!.AsArray().Single()!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(["method", "path", "status"]);
        context["errors"]!.AsArray().Single()!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(["message"]);
    }

    // S6, S7: a page and an API path keep GUIDs and fixed words only; a title, a file name and a query string become ":x" or vanish.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Context_PathsKeepIdsOnly_NoQueryNoTitleNoFileName()
    {
        var (client, id) = await SignedAsync("fb-paths");
        var guid = Guid.NewGuid();
        var body = new
        {
            text = "Hello",
            context = new
            {
                page = new { route = "/cases/:caseId/images/:imageId", path = $"/cases/{guid}/Breast core biopsy?q=melanoma#frag" },
                browser = "Chrome",
                failedCalls = new object[]
                {
                    new { method = "get", path = $"/api/cases/{guid}/comments?search=lobular+carcinoma", status = 500 },
                    new { method = "POST", path = "/api/groups/Consultations B26-04711/cases", status = 404 },
                    new { method = "TRACE", path = "/api/x", status = 404 },
                    new { method = "GET", path = "/api/x", status = 700 },
                    new { method = "GET", path = "/api/files/slide 1.svs", status = 0 },
                },
                errors = Enumerable.Range(0, 14).Select(i => new { message = new string('m', 300) + i }).ToArray(),
            },
        };

        (await client.PostAsJsonAsync("/api/feedback", body, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stored = (await RowsOfAsync(id)).Single().Context;
        stored.Should().NotContain("melanoma").And.NotContain("lobular").And.NotContain("Breast").And.NotContain("Consultations").And.NotContain("slide").And.NotContain("frag");
        var context = JsonNode.Parse(stored)!.AsObject();
        context["page"]!["route"]!.GetValue<string>().Should().Be("/cases/:caseId/images/:imageId");
        context["page"]!["path"]!.GetValue<string>().Should().Be($"/cases/{guid:D}/:x");
        context["failedCalls"]!.AsArray().Select(c => (c!["method"]!.GetValue<string>(), c["path"]!.GetValue<string>(), c["status"]!.GetValue<int>())).Should().Equal(
            ("GET", $"/api/cases/{guid:D}/comments", 500),
            ("POST", "/api/groups/:x/cases", 404),
            ("GET", "/api/files/:x", 0));
        var errors = context["errors"]!.AsArray();
        errors.Should().HaveCount(10);
        errors.Select(e => e!["message"]!.GetValue<string>().Length).Should().OnlyContain(n => n == 200);
    }

    // S1: the stored context always fits its column (varchar 16384 on Postgres, so this runs on both providers) and is readable, not \uXXXX.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_ContextWithTheMostEscapableContent_StoredWithinTheColumn_Readable()
    {
        var (client, id) = await SignedAsync("fb-fit");
        var guid = Guid.NewGuid();
        var body = new
        {
            text = "Hello",
            context = new
            {
                browser = new string('ü', 100),
                failedCalls = Enumerable.Range(0, 10).Select(_ => new { method = "GET", path = $"/api/{guid}/{guid}/{guid}/{guid}/{guid}/{guid}/{guid}/{guid}", status = 500 }).ToArray(),
                errors = Enumerable.Range(0, 10).Select(_ => new { message = new string('ü', 150) }).ToArray(),
            },
        };

        (await client.PostAsJsonAsync("/api/feedback", body, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stored = (await RowsOfAsync(id)).Single().Context;
        stored.Length.Should().BeLessThanOrEqualTo(Feedback.ContextMaxLength);
        stored.Should().Contain(new string('ü', 100)).And.NotContain("\\u00FC");
    }

    // S2: an error message never carries a value; every quoted span goes, and what follows a quote left open.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("Unexpected token 'M', \"Melanoma l\"... is not valid JSON", "Unexpected token \"…\", \"…\"... is not valid JSON")]
    [InlineData("'Melanoma lobular' is not a valid selector", "\"…\" is not a valid selector")]
    [InlineData("Bad input `Dr. Meier` here", "Bad input \"…\" here")]
    [InlineData("Unexpected token 'M', \"Melanoma l", "Unexpected token \"…\",")]
    [InlineData("Cannot read properties of undefined (reading 'title')", "Cannot read properties of undefined (reading \"…\")")]
    public async Task Send_ErrorMessages_QuotedValuesNeverReachTheContext(string message, string expected)
    {
        var (client, id) = await SignedAsync("fb-quote");

        (await client.PostAsJsonAsync("/api/feedback", new { text = "Hello", context = new { errors = new[] { new { message } } } }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var stored = (await RowsOfAsync(id)).Single().Context;
        stored.Should().NotContain("Melanoma").And.NotContain("Meier").And.NotContain("title");
        JsonNode.Parse(stored)!["errors"]!.AsArray().Single()!["message"]!.GetValue<string>().Should().Be(expected);
    }

    // The four allow-list guards no other test pinned: cleaning of strings, the segment cap, the commit's hex check, the window bounds.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_Context_StringsCleaned_SegmentsCapped_CommitHex_WindowBounded()
    {
        var (client, id) = await SignedAsync("fb-guards");
        var body = new
        {
            text = "Hello",
            context = new
            {
                browser = "Chrome‮ 131\u0007 Windows",
                commit = "zzz",
                version = "1.4.0",
                window = new { width = -5, height = 900 },
                page = new { route = "/" + string.Join('/', Enumerable.Repeat("a", 20)), path = "/" + string.Join('/', Enumerable.Repeat("b", 20)) },
                errors = new[] { new { message = "Boom‮ bang\u0007 done" } },
            },
        };

        (await client.PostAsJsonAsync("/api/feedback", body, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var context = JsonNode.Parse((await RowsOfAsync(id)).Single().Context)!.AsObject();
        context["browser"]!.GetValue<string>().Should().Be("Chrome 131 Windows");
        context["errors"]!.AsArray().Single()!["message"]!.GetValue<string>().Should().Be("Boom bang done");
        context.ContainsKey("commit").Should().BeFalse("commit must be hex");
        context["version"]!.GetValue<string>().Should().Be("1.4.0");
        context.ContainsKey("window").Should().BeFalse("a window outside its bounds is dropped");
        context["page"]!["route"]!.GetValue<string>().Split('/', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(12);
        context["page"]!["path"]!.GetValue<string>().Split('/', StringSplitOptions.RemoveEmptyEntries).Should().HaveCount(12);
    }

    // N1: the send endpoint carries a request-size limit (TestServer does not enforce it, so the metadata is pinned).
    [Fact(Timeout = TestTimeouts.Flow)]
    public void Send_Endpoint_CarriesARequestSizeLimit()
    {
        var endpoint = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText is "/api/feedback" or "/feedback");

        endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().BeGreaterThan(16 * 1024);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_ContextOverTheSizeCap_400AndNothingStored()
    {
        var (client, id) = await SignedAsync("fb-big");
        var body = new { text = "Hello", context = new { browser = new string('b', Feedback.RawContextMaxLength) } };

        var response = await client.PostAsJsonAsync("/api/feedback", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Feedback.ContextTooLarge");
        (await RowsOfAsync(id)).Should().BeEmpty();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("\"a string\"")]
    [InlineData("[1,2]")]
    [InlineData("42")]
    public async Task Send_ContextNotAnObject_400AndNothingStored(string context)
    {
        var (client, id) = await SignedAsync("fb-notobj");
        using var content = new StringContent($$"""{"text":"Hello","context":{{context}}}""", Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/feedback", content, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.ProblemCodeAsync(Ct)).Should().Be("Feedback.ContextInvalid");
        (await RowsOfAsync(id)).Should().BeEmpty();
    }

    // S9: the text and a failing save reach no log line, audit entry or problem body.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Text_NeverInLogsAuditOrProblems()
    {
        var (client, id) = await SignedAsync("fb-logs");
        const string Marker = "marker-fb1-9c4d";
        var skip = _factory.Logs.Events.Count;
        var auditBefore = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct));

        var answers = new[]
        {
            await client.PostAsJsonAsync("/api/feedback", new { text = Marker, context = new { browser = Marker } }, Ct),
            await client.PostAsJsonAsync("/api/feedback", new { text = Marker + new string('z', Feedback.TextMaxLength) }, Ct),
            await client.PostAsJsonAsync("/api/feedback", new { text = Marker, context = new { browser = Marker + new string('z', Feedback.RawContextMaxLength) } }, Ct),
        };

        answers.Select(a => a.StatusCode).Should().Equal(HttpStatusCode.NoContent, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest);
        foreach (var answer in answers)
        {
            (await answer.Content.ReadAsStringAsync(Ct)).Should().NotContain(Marker);
        }

        _factory.Logs.Events.Skip(skip).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(Ct))).Should().Be(auditBefore, "feedback writes no audit entry");
        (await RowsOfAsync(id)).Should().ContainSingle();
    }

    // ---- R: reading ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_SystemAdmin_NewestFirst_WithFromAndText_NoContext()
    {
        var (admin, _) = await SignedAsync("fb-list-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-list-sender");
        var now = _factory.Time.GetUtcNow();
        var tag = Guid.NewGuid().ToString("N");
        var older = await AddAsync(sender, $"older {tag}", now);
        var tieA = await AddAsync(sender, $"tie a {tag}", now.AddMinutes(1));
        var tieB = await AddAsync(sender, $"tie b {tag}", now.AddMinutes(1));
        var newest = await AddAsync(sender, $"newest {tag}", now.AddMinutes(2));

        var page = await SearchAsync(admin, tag);

        page.TotalCount.Should().Be(4);
        page.Items.Select(i => i.Id).Should().Equal(newest, new[] { tieA, tieB }.Min(), new[] { tieA, tieB }.Max(), older);
        page.Items.First().Text.Should().Be($"newest {tag}");
        page.Items.First().ExportedOn.Should().BeNull();
        var raw = await (await admin.PostAsJsonAsync("/api/admin/feedback/search", new { text = tag }, Ct)).Content.ReadAsStringAsync(Ct);
        raw.Should().NotContainEquivalentOf("context").And.NotContain("userId");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_Search_MatchesTextOrUserName_AnyCase_AndPages()
    {
        var (admin, _) = await SignedAsync("fb-search-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-search-sender");
        var (_, other) = await SignedAsync("fb-search-other");
        var tag = Guid.NewGuid().ToString("N");
        var now = _factory.Time.GetUtcNow();
        await AddAsync(sender, $"Grey Box {tag}", now);
        await AddAsync(other, "something else", now);
        for (var i = 0; i < 3; i++)
        {
            await AddAsync(sender, $"filler {tag} {i}", now.AddSeconds(i + 1));
        }

        (await SearchAsync(admin, $"grey box {tag.ToUpperInvariant()}")).TotalCount.Should().Be(1);
        var senderName = (await _factory.FindUserAsync(sender, Ct)).UserName!;
        (await SearchAsync(admin, senderName.ToUpperInvariant())).Items.Should().OnlyContain(i => i.From == senderName).And.HaveCountGreaterThanOrEqualTo(4);
        var paged = await SearchAsync(admin, tag, pageSize: 2, page: 2);
        paged.TotalCount.Should().Be(4);
        paged.Items.Should().HaveCount(2);
        (await admin.PostAsJsonAsync("/api/admin/feedback/search", new { page = 0 }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.PostAsJsonAsync("/api/admin/feedback/search", new { pageSize = 101 }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // R2 (the architect, 7 Nov: system admin or developer): everyone else reads, counts, exports and deletes nothing: the sender, a community admin, a moderator.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OthersThanAdminsAndDevelopers_ReadNothing_Not_TheSenderEither()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "FB1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var (sender, senderId) = await SignedAsync("fb-deny-sender");
        var (communityAdmin, communityAdminId) = await SignedAsync("fb-deny-cadmin");
        var (moderator, moderatorId) = await SignedAsync("fb-deny-mod");
        await _factory.AddMembershipAsync(community.Id, communityAdminId, CommunityRole.Admin, Ct);
        await _factory.AssignModeratorAsync(group.Id, moderatorId, Ct);
        await AddAsync(senderId, "Private feedback", _factory.Time.GetUtcNow());

        foreach (var client in new[] { sender, communityAdmin, moderator })
        {
            (await client.PostAsJsonAsync("/api/admin/feedback/search", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.GetAsync("/api/admin/feedback/new-count", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsJsonAsync("/api/admin/feedback/export", new { ids = (Guid[]?)null }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await client.PostAsJsonAsync("/api/admin/feedback/delete", new { ids = new[] { Guid.NewGuid() } }, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        (await RowsOfAsync(senderId)).Should().ContainSingle().Which.ExportedOn.Should().BeNull();
    }

    // R2: a developer who is not a system admin reads, counts, exports and deletes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Developer_NotAnAdmin_ListsCountsExportsAndDeletes()
    {
        var (developer, _) = await SignedAsync("fb-dev", Roles.Developer);
        var (_, sender) = await SignedAsync("fb-dev-sender");
        var tag = Guid.NewGuid().ToString("N");
        var row = await AddAsync(sender, $"for the developer {tag}", _factory.Time.GetUtcNow());
        var other = await AddAsync(sender, $"second {tag}", _factory.Time.GetUtcNow());
        var before = await NewCountAsync(developer);

        (await SearchAsync(developer, tag)).Items.Select(i => i.Id).Should().BeEquivalentTo([row, other]);
        before.Should().BeGreaterThanOrEqualTo(2);
        var export = await ExportAsync(developer, [row]);
        (await ReadZipAsync(export)).Keys.Should().BeEquivalentTo(Names(row));
        (await NewCountAsync(developer)).Should().Be(before - 1);
        (await DeleteAsync(developer, [row, other])).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowsOfAsync(sender)).Should().BeEmpty();
    }

    // The role hangs on an account that can act: a banned or locked developer is a 403, an account awaiting takeover a 401.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned, HttpStatusCode.Forbidden)]
    [InlineData(UnableToAct.Locked, HttpStatusCode.Forbidden)]
    [InlineData(UnableToAct.AwaitingTakeover, HttpStatusCode.Unauthorized)]
    public async Task Developer_CannotAct_NoAccess(UnableToAct state, HttpStatusCode expected)
    {
        var (developer, id) = await SignedAsync("fb-dev-cannot", Roles.Developer);
        await _factory.MakeUnableToActAsync(id, state);

        (await developer.PostAsJsonAsync("/api/admin/feedback/search", new { }, Ct)).StatusCode.Should().Be(expected);
        (await developer.GetAsync("/api/admin/feedback/new-count", Ct)).StatusCode.Should().Be(expected);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_AwaitingTakeover_401AndNothingStored()
    {
        var (client, id) = await SignedAsync("fb-takeover");
        await _factory.MakeUnableToActAsync(id, UnableToAct.AwaitingTakeover);

        (await client.PostAsJsonAsync("/api/feedback", new { text = "Hello" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await RowsOfAsync(id)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task NewCount_IsTheRowsNotYetExported()
    {
        var (admin, _) = await SignedAsync("fb-count-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-count-sender");
        var before = await NewCountAsync(admin);
        var now = _factory.Time.GetUtcNow();
        var a = await AddAsync(sender, "one", now);
        await AddAsync(sender, "two", now);
        await AddAsync(sender, "three", now);
        (await NewCountAsync(admin)).Should().Be(before + 3);

        (await ExportAsync(admin, [a])).StatusCode.Should().Be(HttpStatusCode.OK);

        (await NewCountAsync(admin)).Should().Be(before + 2);
    }

    // ---- X: export and the zip ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ExportAll_TakesTheRowsNotYetExported_MarksThem_AndSkipsThemNextTime()
    {
        var (admin, _) = await SignedAsync("fb-exp-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-exp-sender");
        await ClearAsync();
        var past = _factory.Time.GetUtcNow().AddDays(-3);
        var done = await AddAsync(sender, "already exported", past, exportedOn: past);
        var first = await AddAsync(sender, "first", past);
        var second = await AddAsync(sender, "second", past.AddMinutes(1));

        var response = await ExportAsync(admin, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Content.Headers.ContentDisposition!.FileName.Should().MatchRegex(@"^feedback-\d{4}-\d{2}-\d{2}\.zip$");
        var zip = await ReadZipAsync(response);
        zip.Keys.Should().BeEquivalentTo(Names(first).Concat(Names(second)));
        var rows = await RowsOfAsync(sender);
        rows.Single(r => r.Id == first).ExportedOn.Should().NotBeNull();
        rows.Single(r => r.Id == second).ExportedOn.Should().NotBeNull();
        rows.Single(r => r.Id == done).ExportedOn.Should().Be(past, "an exported row is untouched by export-all");

        var again = await ExportAsync(admin, null);

        again.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await again.ProblemCodeAsync(Ct)).Should().Be("Feedback.NothingToExport");
    }

    // S3: export-all is bounded: the oldest 500, the rest stays for the next click.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ExportAll_MoreThanTheCap_TakesTheOldest500_AndTheCountShowsTheRest()
    {
        var (admin, _) = await SignedAsync("fb-cap-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-cap-sender");
        await ClearAsync();
        var start = _factory.Time.GetUtcNow().AddDays(-1);
        var rows = Enumerable.Range(0, Feedback.MaxExportAll + 1).Select(i => Feedback.Create(Guid.CreateVersion7(start.AddSeconds(i)), sender, $"row {i}", "{}", start.AddSeconds(i))).ToList();
        await _factory.SaveAsync(db => db.Feedback.AddRange(rows), Ct);

        var zip = await ReadZipAsync(await ExportAsync(admin, null));

        zip.Keys.Should().HaveCount(Feedback.MaxExportAll * 2);
        zip.Keys.Should().NotContain(Names(rows[^1].Id)[0], "the newest row waits for the next export");
        (await NewCountAsync(admin)).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ExportSelected_TakesOnlyThose_IgnoresUnknownIds_KeepsTheFirstExportDate()
    {
        var (admin, _) = await SignedAsync("fb-sel-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-sel-sender");
        var past = _factory.Time.GetUtcNow().AddDays(-3);
        var again = await AddAsync(sender, "exported before", past, exportedOn: past);
        var picked = await AddAsync(sender, "picked", past);
        var left = await AddAsync(sender, "left alone", past);

        var response = await ExportAsync(admin, [again, picked, Guid.CreateVersion7(), Guid.CreateVersion7()]);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadZipAsync(response)).Keys.Should().BeEquivalentTo(Names(again).Concat(Names(picked)));
        var rows = await RowsOfAsync(sender);
        rows.Single(r => r.Id == picked).ExportedOn.Should().NotBeNull();
        rows.Single(r => r.Id == again).ExportedOn.Should().Be(past, "the first export date stays");
        rows.Single(r => r.Id == left).ExportedOn.Should().BeNull("a row not selected is untouched");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Export_OnlyUnknownIdsOrNoIds_404AndNothingChanges_AndTooManyIds400()
    {
        var (admin, _) = await SignedAsync("fb-none-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-none-sender");
        await AddAsync(sender, "untouched", _factory.Time.GetUtcNow());

        (await ExportAsync(admin, [Guid.CreateVersion7()])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ExportAsync(admin, [])).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var many = await ExportAsync(admin, [.. Enumerable.Range(0, Feedback.MaxIds + 1).Select(_ => Guid.CreateVersion7())]);
        many.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await many.ProblemCodeAsync(Ct)).Should().Be("Feedback.TooManyIds");

        (await RowsOfAsync(sender)).Should().ContainSingle().Which.ExportedOn.Should().BeNull();
    }

    // X4: a text full of path tricks, NUL-free (a NUL is refused at Send, so it can never be stored), through Send and the real export:
    // entry names are the id only, and the whole text sits inside text.md.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Zip_EntryNamesFromIdsOnly_HostileTextStaysInsideTextMd()
    {
        var (admin, _) = await SignedAsync("fb-zip-admin", Roles.Admin);
        var (client, sender) = await SignedAsync("fb-zip-sender");
        var hostile = string.Join('\n', "../../evil.txt", "..\\..\\evil.txt", "C:\\Windows\\win.ini", "/etc/passwd", "text.md/../../x", new string('l', Feedback.TextMaxLength - 80));
        (await client.PostAsJsonAsync("/api/feedback", new { text = hostile, context = new { browser = "..\\..\\x/../y" } }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var id = (await RowsOfAsync(sender)).Single().Id;

        var response = await ExportAsync(admin, [id]);

        var zip = await ReadZipAsync(response);
        zip.Keys.Should().BeEquivalentTo([$"{id:N}/text.md", $"{id:N}/context.json"]);
        zip.Keys.Should().OnlyContain(k => System.Text.RegularExpressions.Regex.IsMatch(k, "^[0-9a-f]{32}/(text\\.md|context\\.json)$"));
        Encoding.UTF8.GetString(zip[$"{id:N}/text.md"]).Should().Be(hostile);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Zip_Files_HoldExactlyWhatWasStored_Utf8WithoutBom()
    {
        var (admin, _) = await SignedAsync("fb-exact-admin", Roles.Admin);
        var (client, sender) = await SignedAsync("fb-exact-sender");
        var text = "Grüße, 日本語 and <b>tags</b>\nsecond line  with  spaces\n\n";
        (await client.PostAsJsonAsync("/api/feedback", new { text = text + "end", context = new { version = "1.4.0", browser = "Chrome 131 · Windows" } }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var stored = (await RowsOfAsync(sender)).Single();

        var zip = await ReadZipAsync(await ExportAsync(admin, [stored.Id]));

        zip[$"{stored.Id:N}/text.md"].Should().Equal(Encoding.UTF8.GetBytes(stored.Text));
        zip[$"{stored.Id:N}/context.json"].Should().Equal(Encoding.UTF8.GetBytes(stored.Context));
        zip[$"{stored.Id:N}/text.md"].Take(3).Should().NotEqual([0xEF, 0xBB, 0xBF]);
        JsonNode.Parse(Encoding.UTF8.GetString(zip[$"{stored.Id:N}/context.json"]))!["version"]!.GetValue<string>().Should().Be("1.4.0");
    }

    // ---- D: deleting ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_RemovesTheRowsNamed_IgnoresUnknownIds_AndNoIdsDeletesNothing()
    {
        var (admin, _) = await SignedAsync("fb-del-admin", Roles.Admin);
        var (_, sender) = await SignedAsync("fb-del-sender");
        var now = _factory.Time.GetUtcNow();
        var a = await AddAsync(sender, "a", now);
        var b = await AddAsync(sender, "b", now);
        var keep = await AddAsync(sender, "keep", now);

        (await DeleteAsync(admin, null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await DeleteAsync(admin, [])).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await RowsOfAsync(sender)).Should().HaveCount(3, "no ids never means all");

        (await DeleteAsync(admin, [a, b, Guid.CreateVersion7()])).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RowsOfAsync(sender)).Select(r => r.Id).Should().Equal(keep);
        var many = await DeleteAsync(admin, [.. Enumerable.Range(0, Feedback.MaxIds + 1).Select(_ => Guid.CreateVersion7())]);
        many.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // D3: a removed account takes its feedback along.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Delete_TheAccount_TakesItsFeedbackAlong()
    {
        var (_, sender) = await SignedAsync("fb-cascade");
        await AddAsync(sender, "gone with the account", _factory.Time.GetUtcNow());

        await _factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(DeleteUserSql(sender), Ct));

        (await RowsOfAsync(sender)).Should().BeEmpty();
    }

    // ---- helpers ----

    private string DeleteUserSql(Guid id) => _factory.Backend.Database.Provider == DatabaseProvider.Sqlite
        ? $"PRAGMA foreign_keys = ON; DELETE FROM \"Users\" WHERE \"Id\" = '{id.ToString().ToUpperInvariant()}'"
        : $"DELETE FROM users WHERE id = '{id}'";

    private async Task<(HttpClient Client, Guid Id)> SignedAsync(string prefix, params string[] roles)
    {
        var (client, account) = await _factory.SignedInClientAsync(prefix, Ct, roles);
        return (client, account.Id);
    }

    private async Task<Guid> AddAsync(Guid userId, string text, DateTimeOffset at, DateTimeOffset? exportedOn = null)
    {
        var row = Feedback.Create(Guid.CreateVersion7(at), userId, text, "{}", at);
        if (exportedOn is { } on)
        {
            row.MarkExported(on);
        }

        await _factory.SaveAsync(db => db.Feedback.Add(row), Ct);
        return row.Id;
    }

    private Task ClearAsync() => _factory.WithDbContextAsync(db => db.Feedback.ExecuteDeleteAsync(Ct));

    private Task<int> CountRowsAsync() => _factory.WithDbContextAsync(db => db.Feedback.CountAsync(Ct));

    private Task<List<Feedback>> RowsOfAsync(Guid userId) =>
        _factory.WithDbContextAsync(db => db.Feedback.AsNoTracking().Where(f => f.UserId == userId).OrderBy(f => f.CreatedOn).ThenBy(f => f.Id).ToListAsync(Ct));

    private static async Task<PagedResult<FeedbackItemDto>> SearchAsync(HttpClient admin, string text, int page = 1, int pageSize = 25)
    {
        var response = await admin.PostAsJsonAsync("/api/admin/feedback/search", new { text, page, pageSize }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<PagedResult<FeedbackItemDto>>(JsonOptions, Ct))!;
    }

    private static async Task<int> NewCountAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<NewFeedbackCountDto>("/api/admin/feedback/new-count", JsonOptions, Ct))!.Count;

    private static Task<HttpResponseMessage> ExportAsync(HttpClient admin, Guid[]? ids) =>
        admin.PostAsJsonAsync("/api/admin/feedback/export", new { ids }, Ct);

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient admin, Guid[]? ids) =>
        admin.PostAsJsonAsync("/api/admin/feedback/delete", new { ids }, Ct);

    private static string[] Names(Guid id) => [$"{id:N}/text.md", $"{id:N}/context.json"];

    private static async Task<Dictionary<string, byte[]>> ReadZipAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        using var archive = new ZipArchive(await response.Content.ReadAsStreamAsync(Ct), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>();
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, Ct);
            files[entry.FullName] = memory.ToArray();
        }

        return files;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteFeedbackTests(SqliteApiFactory factory) : FeedbackTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresFeedbackTests(PostgresApiFactory factory) : FeedbackTests(factory), IClassFixture<PostgresApiFactory>;

// S8: the rate limit per user, on a host of its own with a small limit.
public sealed class FeedbackRateLimitTests(FeedbackRateLimitTests.LimitedApiFactory factory) : IClassFixture<FeedbackRateLimitTests.LimitedApiFactory>
{
    private const int Permits = 3;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_MoreThanTheLimitByOneUser_429ForThatUserOnly()
    {
        factory.SkipIfUnavailable();
        var (first, firstAccount) = await factory.SignedInClientAsync("fbrl-first", Ct);
        var (second, _) = await factory.SignedInClientAsync("fbrl-second", Ct);

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i <= Permits; i++)
        {
            answers.Add((await first.PostAsJsonAsync("/api/feedback", new { text = "Hi" }, Ct)).StatusCode);
        }

        var other = await second.PostAsJsonAsync("/api/feedback", new { text = "Hi" }, Ct);

        answers.Should().Equal([.. Enumerable.Repeat(HttpStatusCode.NoContent, Permits), HttpStatusCode.TooManyRequests]);
        other.StatusCode.Should().Be(HttpStatusCode.NoContent, "another user has a budget of their own");
        (await factory.WithDbContextAsync(db => db.Feedback.CountAsync(f => f.UserId == firstAccount.Id, Ct))).Should().Be(Permits);
    }

    public sealed class LimitedApiFactory : ApiFactory
    {
        public LimitedApiFactory()
            : base(new TestBackend(new SqliteTestDatabase()), ownsBackend: true)
        {
            FeedbackPermits = Permits;
        }
    }
}
