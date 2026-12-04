using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.ApiTokens;
using iPath.Application.Devices;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.ApiTokens;

// TOKEN1: personal access tokens with scopes. The third scheme next to the cookie and the device token: what it takes to get in (the
// token row and the creator's account, judged from the database on every request), what it records, and what it can never do. Which
// endpoints carry which scope is ApiTokenScopeTests.
public abstract partial class ApiTokenTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Questionnaires = "/api/admin/questionnaires";

    // Create: only a system admin, the answer holds the secret once (no-store), the list and the audit never do, the creator is mailed; a token
    // can neither list nor create nor revoke tokens.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Create_ShownOnce_ListedByPrefixOnly_AuditedAndMailed_ForSystemAdminsAndNotForTokens()
    {
        var (admin, account) = await _factory.SignedInClientAsync("tok-create", Ct, Roles.Admin);
        var (plain, _) = await _factory.SignedInClientAsync("tok-plain", Ct);
        var body = new { name = "  Upload script  ", scopes = new[] { ApiScopes.QuestionnairesWrite, ApiScopes.QuestionnairesRead }, expiresInDays = 90 };

        (await plain.PostAsJsonAsync("/api/admin/api-tokens", body, Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a token is a system admin's credential");
        (await plain.GetAsync("/api/admin/api-tokens", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var response = await admin.PostAsJsonAsync("/api/admin/api-tokens", body, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var created = (await response.Content.ReadFromJsonAsync<ApiTokenCreatedDto>(Ct))!;
        created.Token.Should().MatchRegex(TokenPattern());
        created.DisplayPrefix.Should().Be(created.Token[..12]);
        created.Name.Should().Be("Upload script");
        created.Scopes.Should().Equal(ApiScopes.QuestionnairesRead, ApiScopes.QuestionnairesWrite);
        created.ExpiresOn.Should().Be(_factory.Time.GetUtcNow().AddDays(90));

        var list = await admin.GetStringAsync("/api/admin/api-tokens", Ct);
        list.Should().Contain(created.DisplayPrefix).And.Contain("Upload script").And.Contain("\"state\":\"Active\"").And.Contain(account.Id.ToString());
        list.Should().NotContain(created.Token).And.NotContain("\"token\"").And.NotContain(BearerTokens.Hash(created.Token));
        var scopes = await admin.GetFromJsonAsync<List<ApiScopeInfo>>("/api/admin/api-tokens/scopes", Ct);
        scopes.Should().BeEquivalentTo(ApiScopes.All);

        var entry = (await _factory.ApiTokenAuditAsync(created.Id, "Created", 1, Ct)).Should().ContainSingle().Subject;
        entry.UserId.Should().Be(account.Id.ToString());
        entry.Payload.Should().Contain("Upload script").And.Contain(created.DisplayPrefix).And.NotContain(created.Token).And.NotContain(BearerTokens.Hash(created.Token));
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, "An API token was created for your iPath account", Ct);
        mail.Text.Should().Contain("Upload script").And.Contain("https://ipath.example.test/admin/system/tokens");
        (mail.Text + mail.HTML).Should().NotContain(created.Token);

        foreach (var invalid in new object[]
        {
            new { name = "Bad expiry", scopes = new[] { ApiScopes.QuestionnairesRead }, expiresInDays = 7 },
            new { name = "No scope", scopes = Array.Empty<string>(), expiresInDays = 30 },
            new { name = "Unknown scope", scopes = new[] { "nothing:read" }, expiresInDays = 30 },
            new { name = " ", scopes = new[] { ApiScopes.QuestionnairesRead }, expiresInDays = 30 },
        })
        {
            (await admin.PostAsJsonAsync("/api/admin/api-tokens", invalid, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        await AccountTests.AssertProblemAsync(await admin.PostAsJsonAsync("/api/admin/api-tokens", body, Ct), HttpStatusCode.Conflict, "ApiToken.NameTaken");

        var token = new TestApiToken(created.Id, created.Token, _factory.CreateTokenClient(created.Token));
        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/admin/api-tokens", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await token.Client.PostAsJsonAsync("/api/admin/api-tokens", body, Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await token.Client.DeleteAsync($"/api/admin/api-tokens/{created.Id}", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
    }

    // Use: the scope decides, the creator's rights stay the ceiling, every request is audited with the token's name (the route pattern, never the
    // secret), a change made with a token carries the token in its own audit entry, and no cookie ever comes out.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Use_ScopeEnforced_EveryRequestAudited_ChangesCarryTheToken_NoCookie_NoSecretInLogs()
    {
        const string Wrong = "ipt_wrong-token-for-the-log-test";
        var before = _factory.Logs.Events.Count;
        var (admin, account) = await _factory.SignedInClientAsync("tok-use", Ct, Roles.Admin);
        var reader = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead]);
        var writer = await _factory.CreateApiTokenAsync(admin, Ct, [ApiScopes.QuestionnairesRead, ApiScopes.QuestionnairesWrite]);

        var list = await reader.Client.GetAsync(Questionnaires, Ct);
        var refused = await reader.Client.PostAsync(Questionnaires, Upload(), Ct);
        var notForTokens = await reader.Client.GetAsync("/api/admin/settings", Ct);
        var uploaded = await writer.Client.PostAsync(Questionnaires, Upload(), Ct);
        using var wrong = _factory.CreateTokenClient(Wrong);
        var wrongAnswer = await wrong.GetAsync(Questionnaires, Ct);

        list.StatusCode.Should().Be(HttpStatusCode.OK);
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "ApiToken.ScopeMissing");
        await AccountTests.AssertProblemAsync(notForTokens, HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created);
        wrongAnswer.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        foreach (var response in new[] { list, refused, notForTokens, uploaded, wrongAnswer })
        {
            response.Headers.Contains("Set-Cookie").Should().BeFalse("a token request never signs in");
        }

        // The token's account is the creator: the questionnaire is uploaded by the admin, and the entry names the token.
        var id = (await uploaded.Content.ReadFromJsonAsync<JsonNode>(Ct))!["id"]!.GetValue<Guid>();
        var created = await _factory.WithDbContextAsync(db => db.AuditLog.SingleAsync(e => e.ObjectType == "Questionnaire" && e.Action == "Created" && e.ObjectId == id.ToString(), Ct));
        created.UserId.Should().Be(account.Id.ToString());
        created.Payload.Should().Contain(writer.Id.ToString()).And.Contain("apiTokenName");

        // The refusal by the guard in front (not for tokens at all) never looks at the token: two entries, the two requests that were judged.
        var used = await _factory.ApiTokenAuditAsync(reader.Id, "Used", 2, Ct);
        used.Should().HaveCount(2);
        used.Select(e => e.UserId).Should().OnlyContain(u => u == account.Id.ToString());
        var answered = used.Select(e => JsonNode.Parse(e.Payload)!).OrderBy(p => p["Status"]!.GetValue<int>()).ToList();
        answered[0]["Route"]!.GetValue<string>().Should().Be(Questionnaires);
        answered[0]["Scope"]!.GetValue<string>().Should().Be(ApiScopes.QuestionnairesRead);
        answered[0]["Method"]!.GetValue<string>().Should().Be("GET");
        answered[0]["Status"]!.GetValue<int>().Should().Be(200);
        answered[0]["Name"]!.GetValue<string>().Should().StartWith("Script ");
        answered[1]["Status"]!.GetValue<int>().Should().Be(403);
        answered[1]["Scope"]!.GetValue<string>().Should().Be(ApiScopes.QuestionnairesWrite);

        var everything = string.Join('\n', (await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct)))
            .Concat(_factory.Logs.Events.Skip(before).Select(LogCapture.FullText)));
        everything.Should().NotContain(reader.Secret).And.NotContain(writer.Secret).And.NotContain(Wrong).And.NotContain(BearerTokens.Hash(writer.Secret));
    }

    // Everything that ends a token or pauses it: a refused token is the same 401 whatever the reason, the reason is in the audit.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("revoked")]
    [InlineData("account locked")]
    [InlineData("creator demoted")]
    [InlineData("reset by link")]
    [InlineData("break-glass reset")]
    [InlineData("account deleted")]
    public async Task Token_Stops_WhenRevokedPausedOrItsCreatorLosesTheRoleOrIsRecovered(string flow)
    {
        var (admin, account) = await _factory.SignedInClientAsync("tok-end", Ct, Roles.Admin);
        var (other, otherAccount) = await _factory.SignedInClientAsync("tok-end-other", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct);
        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        switch (flow)
        {
            case "revoked":
                (await other.DeleteAsync($"/api/admin/api-tokens/{token.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "any system admin may revoke any token");
                (await other.DeleteAsync($"/api/admin/api-tokens/{token.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "revoking twice changes nothing");
                break;
            case "account locked":
                await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Locked);
                (await other.GetStringAsync("/api/admin/api-tokens", Ct)).Should().Contain("\"state\":\"Dormant\"");
                break;
            case "creator demoted":
                (await other.DeleteAsync($"/api/admin/users/{account.Id}/roles/Admin", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            case "reset by link":
                string reset;
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
                    reset = await users.GeneratePasswordResetTokenAsync(await users.FindByIdAsync(account.Id.ToString()) ?? throw new InvalidOperationException());
                }

                using (var anonymous = _factory.CreateBrowser())
                {
                    (await anonymous.PostAsJsonAsync("/api/account/password/reset", new { userId = account.Id, token = reset, newPassword = TestAccounts.OtherPassword }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                }

                break;
            case "break-glass reset":
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var result = await scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Accounts.BreakGlass>().ResetPasswordAsync(account.Email, TestAccounts.OtherPassword, "ops", Ct);
                    result.Outcome.Should().Be(iPath.Infrastructure.Accounts.BreakGlassOutcome.Done);
                }

                break;
            default:
                await _factory.WithDbContextAsync(async db =>
                {
                    db.Users.Remove(await db.Users.SingleAsync(u => u.Id == account.Id, Ct));
                    await db.SaveChangesAsync(Ct);
                    return 0;
                });
                (await _factory.WithDbContextAsync(db => db.ApiTokens.CountAsync(t => t.Id == token.Id, Ct))).Should().Be(0, "the account takes its tokens along");
                break;
        }

        var answer = await token.Client.GetAsync(Questionnaires, Ct);
        await AccountTests.AssertProblemAsync(answer, HttpStatusCode.Unauthorized, "ApiToken.Refused");
        answer.Headers.WwwAuthenticate.Should().ContainSingle(h => h.Scheme == "Bearer");
        (await other.GetAsync("/api/admin/api-tokens", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        otherAccount.Id.Should().NotBeEmpty();

        switch (flow)
        {
            case "revoked":
                (await _factory.ApiTokenAuditAsync(token.Id, "Revoked", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("Admin");
                (await _factory.ApiTokenAuditAsync(token.Id, "Refused", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("Revoked");
                break;
            case "account locked":
                (await _factory.ApiTokenAuditAsync(token.Id, "Refused", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("AccountCannotAct");
                await _factory.WithDbContextAsync(async db =>
                {
                    var user = await db.Users.SingleAsync(u => u.Id == account.Id, Ct);
                    user.UnlockByAdmin(_factory.Time.GetUtcNow());
                    await db.SaveChangesAsync(Ct);
                    return 0;
                });
                (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "a paused token works again when the account does");
                break;
            case "creator demoted":
                (await other.PutAsync($"/api/admin/users/{account.Id}/roles/Admin", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                await AccountTests.AssertProblemAsync(await token.Client.GetAsync(Questionnaires, Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
                (await _factory.ApiTokenAuditAsync(token.Id, "Revoked", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("RoleRemoved");
                break;
            case "account deleted":
                break;
            default:
                (await _factory.ApiTokenAuditAsync(token.Id, "Revoked", 1, Ct)).Should().ContainSingle().Which.Payload.Should().Contain("Recovery");
                break;
        }
    }

    // The two schemes never mix: a token next to a cookie is not read (the cookie's account acts, nothing is recorded for the token), a token
    // reaches nothing of the account and the session, and anything that is not a well-formed ipt_ bearer value is judged as before.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Schemes_CookieAndTokenNeverMix_WrongSchemesAreRefused()
    {
        var (admin, _) = await _factory.SignedInClientAsync("tok-mix", Ct, Roles.Admin);
        var (plain, _) = await _factory.SignedInClientAsync("tok-mix-plain", Ct);
        var token = await _factory.CreateApiTokenAsync(admin, Ct);

        using var withBoth = new HttpRequestMessage(HttpMethod.Get, Questionnaires);
        withBoth.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Secret);
        var cookieWins = await plain.SendAsync(withBoth, Ct);
        var me = await token.Client.GetAsync("/api/account/me", Ct);
        var logout = await token.Client.PostAsJsonAsync("/api/account/logout", new { }, Ct);
        var lower = await Send(token.Client, $"bearer {token.Secret}");
        var basic = await Send(token.Client, "Basic dXNlcjpwYXNz");
        var other = await Send(token.Client, $"Token {token.Secret}");
        var malformed = await Send(token.Client, "Bearer ipt_x");
        var device = await Send(token.Client, "Bearer ipd_wrong");

        await AccountTests.AssertProblemAsync(cookieWins, HttpStatusCode.Forbidden, "Authorization.Forbidden");
        await AccountTests.AssertProblemAsync(me, HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(logout, HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        lower.StatusCode.Should().Be(HttpStatusCode.OK, "the scheme name is not case sensitive, as for devices");
        basic.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        other.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await AccountTests.AssertProblemAsync(malformed, HttpStatusCode.Unauthorized, "ApiToken.Refused");
        await AccountTests.AssertProblemAsync(device, HttpStatusCode.Forbidden, "Device.NotAllowed");
        foreach (var response in new[] { cookieWins, me, logout, lower, basic, other, malformed, device })
        {
            response.Headers.Contains("Set-Cookie").Should().BeFalse();
        }

        (await _factory.ApiTokenAuditAsync(token.Id, "Used", 1, Ct)).Should().ContainSingle("only the 'bearer' request with the right token was judged as a token request");

        static async Task<HttpResponseMessage> Send(HttpClient client, string authorization)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Questionnaires);
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            return await client.SendAsync(request, Ct);
        }
    }

    // CSRF and read-only: a script sends no Origin and passes; a browser page's Origin never does, not even the app's (no exemption for tokens);
    // and in read-only mode a token is not the admin at the keyboard: it writes nothing, while revoking stays open.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OriginAndReadOnly_ScriptsPass_BrowserOriginsAndWritesInReadOnlyModeDoNot_RevokeStaysOpen()
    {
        var (admin, _) = await _factory.SignedInClientAsync("tok-origin", Ct, Roles.Admin);
        var token = await _factory.CreateApiTokenAsync(admin, Ct);

        (await token.Client.PostAsync(Questionnaires, Upload(), Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        foreach (var origin in new[] { "https://other.example.org", TestDevices.AppOrigin })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Questionnaires) { Content = Upload() };
            request.Headers.Add("Origin", origin);
            await AccountTests.AssertProblemAsync(await token.Client.SendAsync(request, Ct), HttpStatusCode.Forbidden, "Request.CrossOrigin");
        }

        await SetReadOnlyAsync(true);
        try
        {
            await AccountTests.AssertProblemAsync(await token.Client.PostAsync(Questionnaires, Upload(), Ct), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await admin.DeleteAsync($"/api/admin/api-tokens/{token.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        finally
        {
            await SetReadOnlyAsync(false);
        }

        (await token.Client.GetAsync(Questionnaires, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private Task SetReadOnlyAsync(bool on) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on }, _factory.Time.GetUtcNow());
        },
        Ct);

    private static MultipartFormDataContent Upload() => TestQuestionnaires.Upload(TestQuestionnaires.Fhir(TestQuestionnaires.NewId()));

    [GeneratedRegex("^ipt_[A-Za-z0-9_-]{43}$")]
    private static partial Regex TokenPattern();

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteApiTokenTests(SqliteApiFactory factory) : ApiTokenTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresApiTokenTests(PostgresApiFactory factory) : ApiTokenTests(factory), IClassFixture<PostgresApiFactory>;
