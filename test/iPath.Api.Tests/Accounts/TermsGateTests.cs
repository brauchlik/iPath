using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Admin;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// Done-when 6: an imported account and a Google-created one that never accepted the general terms may call only /me,
// the current terms, the acceptance, logout and the anonymous endpoints until they accept; then everything works again.
public abstract class TermsGateTests(ApiFactory factory, LegacyMySql legacy)
{
    private readonly ApiFactory _factory = Initialize(factory, legacy);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("imported")]
    [InlineData("google")]
    public async Task Gate_NoGeneralTermsAccepted_403ElsewhereUntilAcceptedThenNormalAccess(string origin)
    {
        var version = await EnsureGeneralTermsAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Gated", acceptsRegistrations: true);
        var (browser, userId) = await SignInWithoutTermsAsync(origin);

        foreach (var (method, url) in GatedCalls(community.Id))
        {
            var refused = await browser.SendJsonAsync(method, url, method == HttpMethod.Get ? null : new { }, Ct);
            await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Forbidden, "Account.TermsRequired");
        }

        var me = await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", AdminUserTests.JsonOptions, Ct);
        me!.Account.TermsRequired.Should().BeTrue();
        var current = await browser.GetFromJsonAsync<CurrentTermsDto>("/api/terms/current", Ct);
        current!.GeneralTerms!.Version.Should().Be(version);
        var now = _factory.Time.GetUtcNow();

        var accepted = await browser.PostAsJsonAsync("/api/account/terms", new { version }, Ct);

        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await browser.GetAsync($"/api/communities/{community.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", AdminUserTests.JsonOptions, Ct))!.Account.TermsRequired.Should().BeFalse();
        (await _factory.WithDbContextAsync(db => db.TermsAcceptances.AsNoTracking().Where(a => a.UserId == userId).ToListAsync(Ct)))
            .Should().ContainSingle().Which.Should().BeEquivalentTo(new { CommunityId = (Guid?)null, Version = version, AcceptedOn = now, CreatedBy = userId.ToString() });
        (await _factory.AuditOfAsync(userId, Ct)).Should().ContainSingle(e => e.Action == "TermsAccepted")
            .Which.Should().BeEquivalentTo(new { UserId = userId.ToString(), OccurredOn = now });
        (await _factory.FindUserAsync(userId, Ct)).MustAcceptTerms.Should().BeFalse();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Gate_Logout_AllowedWhileGated()
    {
        await EnsureGeneralTermsAsync();
        var (browser, _) = await SignInWithoutTermsAsync("google");

        (await browser.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Checked on every request: a session that was signed in before the account had to accept the terms is held at once.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Gate_RunningSession_HeldFromTheNextRequest()
    {
        await EnsureGeneralTermsAsync();
        var (browser, account) = await _factory.SignedInClientAsync("running", Ct);
        (await browser.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await MustAcceptTermsAsync(account.Id);

        await AccountTests.AssertProblemAsync(await browser.GetAsync("/api/account/profile", Ct), HttpStatusCode.Forbidden, "Account.TermsRequired");
    }

    // S1 review: a user held at the gate can still accept the terms while the site is read-only (it only records their own consent), then reads.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task AcceptTerms_WhileTheSiteIsReadOnly_IsAllowedAndLiftsTheGate()
    {
        var version = await EnsureGeneralTermsAsync();
        var (browser, userId) = await SignInWithoutTermsAsync("google");
        await SetReadOnlyAsync(true);

        try
        {
            var response = await browser.PostAsJsonAsync("/api/account/terms", new { version }, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
            (await browser.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(a => a.UserId == userId, Ct))).Should().Be(1);
        }
        finally
        {
            await SetReadOnlyAsync(false);
        }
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

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(null)]
    public async Task AcceptTerms_NotTheCurrentVersion_409OutdatedAndStillGated(int? offset)
    {
        var version = await EnsureGeneralTermsAsync();
        var (browser, userId) = await SignInWithoutTermsAsync("google");

        var response = await browser.PostAsJsonAsync("/api/account/terms", new { version = version + offset }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Terms.Outdated");
        (await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(a => a.UserId == userId, Ct))).Should().Be(0);
        await AccountTests.AssertProblemAsync(await browser.GetAsync("/api/account/profile", Ct), HttpStatusCode.Forbidden, "Account.TermsRequired");
    }

    // Fix 4: the anonymous endpoints stay open to a browser that holds a gated session: signing in as another account,
    // a reset link opened there, and the start of a Google sign-in. Without the cookie they would be reached anyway.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("login as another account")]
    [InlineData("password reset")]
    [InlineData("google start")]
    public async Task Gate_AnonymousEndpoint_AnsweredForAGatedBrowser(string call)
    {
        await EnsureGeneralTermsAsync();
        var other = await _factory.CreateAccountAsync("gateother", Ct);
        var (browser, _) = await SignInWithoutTermsAsync("google");

        switch (call)
        {
            case "login as another account":
                (await browser.LoginAsync(other.Email, other.Password!, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                (await browser.GetFromJsonAsync<MyAccountDto>("/api/account/me", AdminUserTests.JsonOptions, Ct))!.Account.Id.Should().Be(other.Id);
                break;
            case "password reset":
                (await browser.PostAsJsonAsync("/api/account/password/forgot", new { other.Email }, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
                var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(other.Email, 1, TestAccounts.ResetSubject, Ct));
                (await browser.PostAsJsonAsync("/api/account/password/reset", new { link.UserId, link.Token, NewPassword = TestAccounts.OtherPassword }, Ct))
                    .StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            default:
                var start = await browser.GetAsync("/api/account/google?returnUrl=%2F", Ct);
                start.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, await start.Content.ReadAsStringAsync(Ct));
                break;
        }
    }

    private static IEnumerable<(HttpMethod Method, string Url)> GatedCalls(Guid communityId) =>
    [
        (HttpMethod.Get, "/api/account/profile"),
        (HttpMethod.Put, "/api/account/profile"),
        (HttpMethod.Post, "/api/account/password/change"),
        (HttpMethod.Get, $"/api/communities/{communityId}"),
        (HttpMethod.Post, $"/api/communities/{communityId}/applications"),
    ];

    private async Task<(HttpClient Browser, Guid UserId)> SignInWithoutTermsAsync(string origin)
    {
        var browser = _factory.CreateBrowser();
        if (origin == "imported")
        {
            var row = LegacyAccounts.Row("gateimported");
            await _factory.ImportAsync(legacy, Ct, row);
            (await browser.LoginAsync(row.Email, LegacyAccounts.StrongPassword, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var imported = await _factory.FindByLegacyIdAsync(row.Id, Ct);
            imported!.MustAcceptTerms.Should().BeTrue();
            return (browser, imported.Id);
        }

        // GOOG3: with a default community the sign-up files an application with the terms accepted; the gated account is the one made by open sign-up (no community).
        var front = await _factory.OpenFrontPageRegistrationAsync();
        await SetOpenSignUpAsync(true);
        await _factory.SetDefaultCommunityAsync(null, Ct);
        var email = Mailpit.Recipient("gategoogle");
        (await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("gategoogle"), firstName = "Grace", familyName = "Hopper" }, Ct))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        await SetOpenSignUpAsync(false);
        await _factory.SetDefaultCommunityAsync(front.Id, Ct);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        user.MustAcceptTerms.Should().BeTrue();
        return (browser, user.Id);
    }

    private async Task SetOpenSignUpAsync(bool on)
    {
        var (admin, _) = await _factory.SignedInClientAsync("gateadmin", Ct, Roles.Admin);
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["openSignUp"] = on;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<int> EnsureGeneralTermsAsync()
    {
        var latest = await _factory.WithDbContextAsync(db => db.TermsVersions.Where(t => t.ScopeKey == TermsVersion.GeneralScope).MaxAsync(t => (int?)t.Version, Ct));
        if (latest is { } version)
        {
            return version;
        }

        var terms = TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# General terms", _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.TermsVersions.Add(terms), Ct);
        return 1;
    }

    private async Task MustAcceptTermsAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
        db.Entry(user).Property(u => u.MustAcceptTerms).CurrentValue = true;
        await db.SaveChangesAsync(Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory, LegacyMySql legacy)
    {
        factory.SkipIfUnavailable();
        Assert.SkipWhen(legacy.SkipReason is not null, legacy.SkipReason ?? string.Empty);
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteTermsGateTests(SqliteApiFactory factory, LegacyMySql legacy)
    : TermsGateTests(factory, legacy), IClassFixture<SqliteApiFactory>;

public sealed class PostgresTermsGateTests(PostgresApiFactory factory, LegacyMySql legacy)
    : TermsGateTests(factory, legacy), IClassFixture<PostgresApiFactory>;
