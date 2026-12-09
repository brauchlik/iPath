using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Accounts;

// GOOG3: a new Google/OIDC person files the application to the default community like the normal registration (terms, application, admin alert);
// with no usable community the account stays without one (GOOG2). The general terms are published once and every test posts the versions the page shows.
public abstract class ExternalSignUpApplicationTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Complete_UsableDefaultCommunity_FilesTheApplicationWithTheTermsAndAlertsTheCommunityAdmins(bool switchOn)
    {
        var (community, admin) = await DefaultCommunityWithAdminAsync($"Ext{switchOn}", switchOn, communityTerms: true);
        // The system-wide "new registration" alert has an hourly cap read from the mail rows: move past any earlier one, so an unchanged count
        // below means the code sent none (a system admin who can act exists: SetSwitchAsync signs one in).
        _factory.Time.Advance(TimeSpan.FromHours(2));
        var systemAdminAlerts = await SystemAlertRowsAsync();
        var email = Mailpit.Recipient("filed");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);
        var (general, own) = await VersionsAsync();

        var withoutTerms = await CompleteAsync(browser, "filed", versions: (null, null));
        var oldTerms = await CompleteAsync(browser, "filed", versions: (general, own - 1));
        await AccountTests.AssertProblemAsync(withoutTerms, HttpStatusCode.Conflict, "Terms.Outdated");
        await AccountTests.AssertProblemAsync(oldTerms, HttpStatusCode.Conflict, "Terms.Outdated");
        (await _factory.WithDbContextAsync(db => db.Users.CountAsync(u => u.Email == email, Ct))).Should().Be(0, "nothing is created without the terms");

        var complete = await CompleteAsync(browser, "filed", versions: (general, own));

        complete.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        user.EmailConfirmed.Should().BeTrue();
        user.MustAcceptTerms.Should().BeFalse("the general terms were accepted on the way in");
        var application = await _factory.WithDbContextAsync(db => db.CommunityApplications.AsNoTracking().SingleAsync(a => a.UserId == user.Id, Ct));
        application.CommunityId.Should().Be(community.Id);
        application.Status.Should().Be(ApplicationStatus.Pending);
        application.GeneralTermsVersion.Should().Be(general);
        application.CommunityTermsVersion.Should().Be(own);
        (await _factory.MembershipAsync(community.Id, user.Id, Ct)).Should().BeNull("an application is no membership");
        (await _factory.WithDbContextAsync(db => db.TermsAcceptances.CountAsync(a => a.UserId == user.Id, Ct))).Should().Be(2);
        (await RowsAsync(admin.Email, NewApplicationAlertMail.TemplateName)).Should().Be(1, "the community's admins are alerted");
        (await RowsAsync(email, ApplicationReceivedMail.TemplateName)).Should().Be(1, "the address is proven, so the application goes on at once");
        (await SystemAlertRowsAsync()).Should().Be(systemAdminAlerts, "it is an application, not a pending registration");
        (await browser.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_SeveralPeopleWithinTheHour_OneAlertPerAdmin()
    {
        var (_, admin) = await DefaultCommunityWithAdminAsync("ExtCap", switchOn: false, communityTerms: false);
        var (general, own) = await VersionsAsync();

        foreach (var prefix in new[] { "capone", "captwo" })
        {
            using var browser = _factory.CreateBrowser();
            await browser.ExternalSignInAsync(FakeExternalIdentity.For(Mailpit.Recipient(prefix)), Ct);
            (await CompleteAsync(browser, prefix, versions: (general, own))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await RowsAsync(admin.Email, NewApplicationAlertMail.TemplateName)).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_CommunityWithAContactAddress_TheContactGetsTheAlertInsteadOfTheAdmins()
    {
        var contact = Mailpit.Recipient("extcontact");
        var (_, admin) = await DefaultCommunityWithAdminAsync("ExtContact", switchOn: false, communityTerms: false, contact);
        var (general, own) = await VersionsAsync();
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(Mailpit.Recipient("contactperson")), Ct);

        (await CompleteAsync(browser, "contactperson", versions: (general, own))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await RowsAsync(contact, NewApplicationAlertMail.TemplateName)).Should().Be(1);
        (await RowsAsync(admin.Email, NewApplicationAlertMail.TemplateName)).Should().Be(0);
    }

    // No usable default community and the switch on: as GOOG2, the account has no application, no terms are asked and the system admins hear of it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_NoUsableCommunitySwitchOn_AccountWithoutApplicationAndTheSystemAdminsAreAlerted()
    {
        await SetSwitchAsync(true);
        await _factory.SetDefaultCommunityAsync(null, Ct);
        await _factory.CreateAccountAsync("extsysadmin", Ct, roles: Roles.Admin);
        _factory.Time.Advance(TimeSpan.FromHours(2));
        var before = await SystemAlertRowsAsync();
        var email = Mailpit.Recipient("nocommunity");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);

        var complete = await CompleteAsync(browser, "nocommunity", versions: (null, null));

        complete.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == user.Id, Ct))).Should().Be(0);
        (await SystemAlertRowsAsync()).Should().BeGreaterThan(before);
    }

    // A pending sign-in from before the default community was removed and the switch off is refused, as in GOOG2.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Complete_NoUsableCommunitySwitchOff_Refused()
    {
        await SetSwitchAsync(true);
        await _factory.SetDefaultCommunityAsync(null, Ct);
        var email = Mailpit.Recipient("closedlate");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);
        await SetSwitchAsync(false);

        var complete = await CompleteAsync(browser, "closedlate", versions: (null, null));

        await AccountTests.AssertProblemAsync(complete, HttpStatusCode.Conflict, "Community.RegistrationClosed");
    }

    // A person known by address is linked and signed in, no application, no terms: the sign-up rule is not asked of known accounts.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Callback_KnownAddress_SignsInWithoutAnApplication()
    {
        await DefaultCommunityWithAdminAsync("ExtKnown", switchOn: false, communityTerms: false);
        var known = await _factory.CreateAccountAsync("extknown", Ct);
        using var browser = _factory.CreateBrowser();

        var callback = await browser.ExternalSignInAsync(FakeExternalIdentity.For(known.Email), Ct);

        callback.Headers.Location!.OriginalString.Should().Be("/cases");
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == known.Id, Ct))).Should().Be(0);
    }

    private async Task<(Community Community, TestAccount Admin)> DefaultCommunityWithAdminAsync(string prefix, bool switchOn, bool communityTerms, string? contact = null)
    {
        await SetSwitchAsync(switchOn);
        var community = Community.Create(
            Guid.CreateVersion7(),
            TestCommunities.Values(TestCommunities.NewName(prefix), acceptsRegistrations: true) with { ApplicationAlertAddress = contact },
            _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.Communities.Add(community), Ct);
        await _factory.SetDefaultCommunityAsync(community.Id, Ct);
        var admin = await _factory.CreateAccountAsync($"{prefix.ToLowerInvariant()}admin", Ct);
        await _factory.AddMembershipAsync(community.Id, admin.Id, CommunityRole.Admin, Ct);
        await PublishTermsAsync(null, "# General");
        if (communityTerms)
        {
            await PublishTermsAsync(community.Id, "# Rules");
        }

        return (community, admin);
    }

    private Task<HttpResponseMessage> CompleteAsync(HttpClient browser, string prefix, (int? General, int? Own) versions) =>
        browser.PostAsJsonAsync(
            "/api/account/google/complete",
            new { userName = TestAccounts.NewUserName(prefix), firstName = "Grace", familyName = "Hopper", generalTermsVersion = versions.General, communityTermsVersion = versions.Own },
            Ct);

    // What the front page registration shows is what the page posts: the current versions of the default community.
    private async Task<(int? General, int? Own)> VersionsAsync()
    {
        using var anonymous = _factory.CreateBrowser();
        var page = JsonNode.Parse(await anonymous.GetStringAsync("/api/registration", Ct))!;
        return (page["generalTerms"]?["version"]?.GetValue<int>(), page["communityTerms"]?["version"]?.GetValue<int>());
    }

    private async Task SetSwitchAsync(bool openSignUp)
    {
        var (admin, _) = await _factory.SignedInClientAsync("extappadmin", Ct, Roles.Admin);
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["openSignUp"] = openSignUp;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task PublishTermsAsync(Guid? communityId, string text)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        if (await _factory.WithDbContextAsync(db => db.TermsVersions.AnyAsync(t => t.ScopeKey == scope, Ct)))
        {
            return;
        }

        var terms = TermsVersion.Create(Guid.CreateVersion7(), communityId, 1, text, _factory.Time.GetUtcNow()).Value;
        await _factory.SaveAsync(db => db.TermsVersions.Add(terms), Ct);
    }

    private Task<int> RowsAsync(string recipient, string template) =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient && m.TemplateName == template, Ct));

    private Task<int> SystemAlertRowsAsync() =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.TemplateName == NewRegistrationAlertMail.TemplateName, Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteExternalSignUpApplicationTests(SqliteApiFactory factory) : ExternalSignUpApplicationTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresExternalSignUpApplicationTests(PostgresApiFactory factory) : ExternalSignUpApplicationTests(factory), IClassFixture<PostgresApiFactory>;
