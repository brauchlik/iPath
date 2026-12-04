using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.ApiTokens;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.ApiTokens;

// ACCT1: "My API tokens" on the Security page: a person lists and revokes the tokens that act as them, and nothing else.
public abstract class OwnApiTokenTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_ShowsTheTokensThatActAsTheCaller_NeverASecretOrAHash_AndNotOthers()
    {
        var (admin, adminAccount) = await _factory.SignedInClientAsync("own-tok-admin", Ct, Roles.Admin);
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-list", Ct);
        var (_, other) = await _factory.SignedInClientAsync("own-tok-other", Ct);
        var mine = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        var revoked = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        var theirs = await _factory.SeedApiTokenAsync(other.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        (await admin.DeleteAsync($"/api/admin/api-tokens/{revoked.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await browser.GetAsync("/api/account/api-tokens", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.Should().NotContain(mine.Secret).And.NotContain(theirs.Secret).And.NotContain("tokenHash");
        var list = (await response.Content.ReadFromJsonAsync<List<OwnApiTokenDto>>(Ct))!;
        var row = list.Should().ContainSingle().Subject;
        row.Id.Should().Be(mine.Id);
        row.Scopes.Should().Equal(ApiScopes.CasesRead);
        row.DisplayPrefix.Should().Be(mine.Secret[..ApiTokenFormat.DisplayPrefixLength]);
        row.State.Should().Be(ApiTokenStates.Active);
        row.LastUsedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Revoke_OwnToken_EndsItAndIsAudited_AnotherAccountsTokenIsNotFound()
    {
        var (adminClient, adminAccount) = await _factory.SignedInClientAsync("own-tok-rev-admin", Ct, Roles.Admin);
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-rev", Ct);
        var (otherBrowser, other) = await _factory.SignedInClientAsync("own-tok-rev-other", Ct);
        var mine = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        var theirs = await _factory.SeedApiTokenAsync(other.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        // Made by this person for somebody else: not theirs to revoke here (the system admin's list is the place).
        var madeForOther = await _factory.SeedApiTokenAsync(other.Id, [ApiScopes.CasesRead], Ct, account.Id);

        await AccountTests.AssertProblemAsync(await browser.DeleteAsync($"/api/account/api-tokens/{theirs.Id}", Ct), HttpStatusCode.NotFound, "ApiToken.NotFound");
        await AccountTests.AssertProblemAsync(await browser.DeleteAsync($"/api/account/api-tokens/{madeForOther.Id}", Ct), HttpStatusCode.NotFound, "ApiToken.NotFound");
        await AccountTests.AssertProblemAsync(await browser.DeleteAsync($"/api/account/api-tokens/{Guid.NewGuid()}", Ct), HttpStatusCode.NotFound, "ApiToken.NotFound");
        (await _factory.WithDbContextAsync(db => db.ApiTokens.CountAsync(t => (t.Id == theirs.Id || t.Id == madeForOther.Id) && t.RevokedOn != null, Ct))).Should().Be(0);
        (await _factory.ApiTokenAuditAsync(theirs.Id, "Revoked", 1, Ct)).Should().BeEmpty();

        (await mine.Client.GetAsync("/api/cases", Ct)).StatusCode.Should().NotBe(HttpStatusCode.Unauthorized);
        (await browser.DeleteAsync($"/api/account/api-tokens/{mine.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.DeleteAsync($"/api/account/api-tokens/{mine.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "a second revoke changes nothing");

        await AccountTests.AssertProblemAsync(await mine.Client.GetAsync("/api/cases", Ct), HttpStatusCode.Unauthorized, "ApiToken.Refused");
        var stored = await _factory.WithDbContextAsync(db => db.ApiTokens.SingleAsync(t => t.Id == mine.Id, Ct));
        stored.RevokeReason.Should().Be("Owner");
        stored.RevokedBy.Should().Be(account.Id.ToString());
        var audit = await _factory.ApiTokenAuditAsync(mine.Id, "Revoked", 1, Ct);
        audit.Should().ContainSingle().Which.Payload.Should().Contain("Owner").And.NotContain(mine.Secret);
        (await otherBrowser.GetFromJsonAsync<List<OwnApiTokenDto>>("/api/account/api-tokens", Ct))!.Should().HaveCount(2);
        (await browser.GetFromJsonAsync<List<OwnApiTokenDto>>("/api/account/api-tokens", Ct))!.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ATokenAndADevice_CannotListOrRevoke_AnonymousIsRefused_ReadOnlyStillAllowsRevoking()
    {
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-guard", Ct);
        var token = await _factory.SeedApiTokenAsync(account.Id, TestApiTokens.AllScopes, Ct);
        var device = await _factory.PairAsync(browser, "Guard phone", Ct);
        using var anonymous = _factory.CreateClient();

        await AccountTests.AssertProblemAsync(await token.Client.GetAsync("/api/account/api-tokens", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await token.Client.DeleteAsync($"/api/account/api-tokens/{token.Id}", Ct), HttpStatusCode.Forbidden, "ApiToken.NotAllowed");
        await AccountTests.AssertProblemAsync(await device.Client.GetAsync("/api/account/api-tokens", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");
        await AccountTests.AssertProblemAsync(await device.Client.DeleteAsync($"/api/account/api-tokens/{token.Id}", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");
        (await anonymous.GetAsync("/api/account/api-tokens", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.WithDbContextAsync(db => db.ApiTokens.SingleAsync(t => t.Id == token.Id, Ct))).RevokedOn.Should().BeNull();

        await SetReadOnlyAsync(true);
        try
        {
            (await browser.GetAsync("/api/account/api-tokens", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await browser.DeleteAsync($"/api/account/api-tokens/{token.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        finally
        {
            await SetReadOnlyAsync(false);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_ShowsWhoMadeATokenForTheCaller_AndNothingForTheirOwn()
    {
        var (_, adminAccount) = await _factory.SignedInClientAsync("own-tok-by-admin", Ct, Roles.Admin);
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-by", Ct);
        var madeByAdmin = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        var madeByMe = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct);

        var list = (await browser.GetFromJsonAsync<List<OwnApiTokenDto>>("/api/account/api-tokens", Ct))!;

        list.Single(t => t.Id == madeByAdmin.Id).CreatedBy.Should().NotBeNullOrWhiteSpace();
        list.Single(t => t.Id == madeByMe.Id).CreatedBy.Should().BeNull();
    }

    // The token acts as the person, so the person may revoke it; the admin whose script it was is told, with the name, the person and the time, never the token.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Revoke_ByTheSubject_MailsTheAdminWhoMadeIt_AndAFirstPartyTokenSendsNoMail()
    {
        var (_, adminAccount) = await _factory.SignedInClientAsync("own-tok-mail-admin", Ct, Roles.Admin);
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-mail", Ct);
        var made = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct, adminAccount.Id);
        var own = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct);
        var name = (await _factory.WithDbContextAsync(db => db.ApiTokens.SingleAsync(t => t.Id == made.Id, Ct))).Name;

        (await browser.DeleteAsync($"/api/account/api-tokens/{own.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.DeleteAsync($"/api/account/api-tokens/{made.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.DeleteAsync($"/api/account/api-tokens/{made.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "a repeat sends no second mail");

        var mail = await _factory.ReceivedMailAsync(adminAccount.Email, 1, "An API token you made was revoked", Ct);
        (mail.Text + mail.HTML).Should().Contain(name).And.NotContain(made.Secret);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.TemplateName == "ApiTokenRevokedBySubject" && m.Recipient == adminAccount.Email, Ct))).Should().Be(1);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.TemplateName == "ApiTokenRevokedBySubject" && m.Recipient == account.Email, Ct))).Should().Be(0);
        var audit = await _factory.ApiTokenAuditAsync(made.Id, "Revoked", 1, Ct);
        audit.Should().ContainSingle().Which.UserId.Should().Be(account.Id.ToString(), "the person who revoked it is the actor");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CookieWithABearerHeader_IsACookieRequest_CrossOriginAndAnonymousWritesAreRefused()
    {
        var (browser, account) = await _factory.SignedInClientAsync("own-tok-cookie", Ct);
        var (_, other) = await _factory.SignedInClientAsync("own-tok-cookie-other", Ct);
        var mine = await _factory.SeedApiTokenAsync(account.Id, [ApiScopes.CasesRead], Ct);
        var theirs = await _factory.SeedApiTokenAsync(other.Id, [ApiScopes.CasesRead], Ct);
        using var anonymous = _factory.CreateClient();

        using var withHeader = new HttpRequestMessage(HttpMethod.Get, "/api/account/api-tokens");
        withHeader.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", theirs.Secret);
        var listed = (await (await browser.SendAsync(withHeader, Ct)).Content.ReadFromJsonAsync<List<OwnApiTokenDto>>(Ct))!;
        using var foreign = new HttpRequestMessage(HttpMethod.Delete, $"/api/account/api-tokens/{mine.Id}");
        foreign.Headers.Add("Origin", "https://evil.example");

        listed.Should().ContainSingle().Which.Id.Should().Be(mine.Id, "a cookie request is never upgraded or changed by a token header");
        await AccountTests.AssertProblemAsync(await browser.SendAsync(foreign, Ct), HttpStatusCode.Forbidden, "Request.CrossOrigin");
        (await anonymous.DeleteAsync($"/api/account/api-tokens/{mine.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.WithDbContextAsync(db => db.ApiTokens.SingleAsync(t => t.Id == mine.Id, Ct))).RevokedOn.Should().BeNull();
    }

    private Task SetReadOnlyAsync(bool on) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = iPath.Domain.Communities.SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on }, _factory.Time.GetUtcNow());
        },
        Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteOwnApiTokenTests(SqliteApiFactory factory) : OwnApiTokenTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresOwnApiTokenTests(PostgresApiFactory factory) : OwnApiTokenTests(factory), IClassFixture<PostgresApiFactory>;
