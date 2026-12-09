using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Accounts;

// GOOG2: the pending external sign-in as the "Complete your account" page may see it, and sign-up through Google/OIDC following the Open sign-up
// rule of the normal registration (callback and completion; known accounts are not asked). The fake provider stands in for the round trip.
public abstract class ExternalSignUpTests(ApiFactory factory)
{
    private static readonly string[] PendingKeys = ["email", "familyName", "givenName", "providerDisplayName"];

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pending_HolderGetsExactlyFourValuesAndNobodyElseGetsAny()
    {
        await PrepareAsync(openSignUp: true);
        var email = Mailpit.Recipient("pending");
        var person = FakeExternalIdentity.For(email);
        using var holder = _factory.CreateBrowser();
        using var other = _factory.CreateBrowser();
        using var nobody = _factory.CreateBrowser();
        await holder.ExternalSignInAsync(person, Ct);
        await other.ExternalSignInAsync(FakeExternalIdentity.For(Mailpit.Recipient("pending2"), provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc);

        var response = await holder.GetAsync("/api/account/google/pending", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        JsonNode.Parse(body)!.AsObject().Select(p => p.Key).Order().Should().Equal(PendingKeys);
        JsonSerializer.Deserialize<JsonElement>(body).GetProperty("email").GetString().Should().Be(email);
        JsonSerializer.Deserialize<JsonElement>(body).GetProperty("givenName").GetString().Should().Be("Grace");
        body.Should().NotContain(person.Subject, "the provider's subject id never leaves the server");
        (await nobody.GetAsync("/api/account/google/pending", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await other.GetAsync("/api/account/google/pending", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the other browser waits for the other provider");
        (await holder.GetAsync("/api/account/oidc/pending", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pending_UnverifiedAddress_ShowsNothing()
    {
        await PrepareAsync(openSignUp: true);
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(Mailpit.Recipient("unverified"), verified: false), Ct);

        (await browser.GetAsync("/api/account/google/pending", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_AddressFromTheBodyChangesNothing_TheProvidersAddressIsRegistered()
    {
        await PrepareAsync(openSignUp: true);
        var email = Mailpit.Recipient("forged");
        var forged = Mailpit.Recipient("forged2");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("forged"), email = forged, emailConfirmed = true, firstName = "Ada", familyName = "Lovelace" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == forged, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(1);
        (await browser.GetFromJsonAsync<ProfileDto>("/api/account/profile", Ct)).Should().BeEquivalentTo(new { FirstName = "Ada", FamilyName = "Lovelace" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_NameTooLong_IsRefusedLikeNormalRegistrationAndCreatesNothing()
    {
        await PrepareAsync(openSignUp: true);
        var email = Mailpit.Recipient("longname");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("longname"), firstName = new string('x', 101) }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    // A name the person cleared on the page stays cleared: the server does not fill it back in from the provider's claims.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_ClearedName_IsNotFilledBackInFromTheProvider()
    {
        await PrepareAsync(openSignUp: true);
        var email = Mailpit.Recipient("cleared");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("cleared"), familyName = "Hopper" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Profile.NamesRequired");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    // The switch is off but a default community takes registrations: a normal registration is open, so the external one is too, and (GOOG3) it
    // files the application to that community as the normal registration does (the terms and alerts: ExternalSignUpApplicationTests).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SignUp_SwitchOffWithUsableDefaultCommunity_IsOpenAndFilesTheApplication()
    {
        await PrepareAsync(openSignUp: false);
        var community = await _factory.CreateCommunityAsync(Ct, "ExtDefault", acceptsRegistrations: true);
        await _factory.SetDefaultCommunityAsync(community.Id, Ct);
        var email = Mailpit.Recipient("defaultopen");
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);
        var complete = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("defaultopen"), firstName = "Grace", familyName = "Hopper" }, Ct);

        callback.Headers.Location!.OriginalString.Should().StartWith("/account/register/google");
        complete.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == user.Id && a.CommunityId == community.Id, Ct))).Should().Be(1);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(LoginProviders.Google)]
    [InlineData(LoginProviders.Oidc)]
    public async Task Callback_SignUpClosed_NewPersonIsSentBackToSignInWithTheRegistrationClosedCode(string provider)
    {
        await PrepareAsync(openSignUp: false);
        var email = Mailpit.Recipient("closed");
        var segment = provider.ToLowerInvariant();
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(email, provider: provider), Ct, provider: provider);

        callback.Headers.Location!.OriginalString.Should().Be("/login?error=Community.RegistrationClosed");
        (await browser.GetAsync($"/api/account/{segment}/pending", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "no pending ticket was kept");
        var complete = await browser.PostAsJsonAsync($"/api/account/{segment}/complete", new { userName = TestAccounts.NewUserName("closed") }, Ct);
        await AccountTests.AssertProblemAsync(complete, HttpStatusCode.Unauthorized, "Account.ExternalLoginMissing");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_SwitchTurnedOffAfterTheCallback_RefusesWithTheRegistrationClosedCode()
    {
        await PrepareAsync(openSignUp: true);
        var email = Mailpit.Recipient("late");
        using var browser = _factory.CreateBrowser();
        (await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct)).Headers.Location!.OriginalString.Should().StartWith("/account/register/google");
        await PrepareAsync(openSignUp: false);

        var response = await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("late") }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Community.RegistrationClosed");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0);
    }

    // Closed sign-up changes nobody's sign-in: a linked account signs in, and an account with the same verified address is linked as before.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Callback_SignUpClosed_LinkedAndSameAddressAccountsSignInAsBefore()
    {
        await PrepareAsync(openSignUp: true);
        var linked = Mailpit.Recipient("linked");
        var person = FakeExternalIdentity.For(linked);
        using (var browser = _factory.CreateBrowser())
        {
            await browser.ExternalSignInAsync(person, Ct);
            (await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("linked"), firstName = "Grace", familyName = "Hopper" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var sameAddress = await _factory.CreateAccountAsync("sameaddress", Ct);
        await PrepareAsync(openSignUp: false);
        using var again = _factory.CreateBrowser();
        using var byAddress = _factory.CreateBrowser();

        var known = await again.ExternalSignInAsync(person, Ct);
        var viaAddress = await byAddress.ExternalSignInAsync(FakeExternalIdentity.For(sameAddress.Email), Ct);

        known.Headers.Location!.OriginalString.Should().Be("/cases");
        viaAddress.Headers.Location!.OriginalString.Should().Be("/cases");
        (await again.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Callback_SignUpOpen_NewPersonGoesToTheCompletionPage()
    {
        await PrepareAsync(openSignUp: true);
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(Mailpit.Recipient("open")), Ct);

        callback.Headers.Location!.OriginalString.Should().Be("/account/register/google?returnUrl=%2Fcases");
    }

    // The switch through the admin API (the one way it is set) and no default community, so the switch alone decides.
    private async Task PrepareAsync(bool openSignUp)
    {
        var (admin, _) = await _factory.SignedInClientAsync("extadmin", Ct, Roles.Admin);
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["openSignUp"] = openSignUp;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.SetDefaultCommunityAsync(null, Ct);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteExternalSignUpTests(SqliteApiFactory factory) : ExternalSignUpTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresExternalSignUpTests(PostgresApiFactory factory) : ExternalSignUpTests(factory), IClassFixture<PostgresApiFactory>;
