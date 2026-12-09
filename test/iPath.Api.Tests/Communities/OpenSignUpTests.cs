using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Admin;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Communities;

// REG1: the system switch "Open sign-up", sign-ups without a community, the derived "pending registration" and the alert to the system admins.
// Each test brings its own accounts; the shared state (the default community, the switch, the hourly cap of the alert) is set at the start of the
// test that depends on it.
public abstract class OpenSignUpTests(ApiFactory factory)
{
    private const string AlertSubject = "iPath: a new registration to review";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_SwitchOff_WithoutUsableDefaultCommunity_StaysClosed()
    {
        await PrepareAsync(openSignUp: false, defaultCommunity: null);

        var page = await _factory.CreateBrowser().GetFromJsonAsync<RegistrationPageDto>("/api/registration", AdminUserTests.JsonOptions, Ct);
        var response = await RegisterAsync("closed", community: null);

        page!.Open.Should().BeFalse();
        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Community.RegistrationClosed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_SwitchOn_WithoutCommunity_MakesTheAccountWithoutAnApplication()
    {
        await PrepareAsync(openSignUp: true, defaultCommunity: null);

        var page = await _factory.CreateBrowser().GetFromJsonAsync<RegistrationPageDto>("/api/registration", AdminUserTests.JsonOptions, Ct);
        var (response, email) = await RegisterWithEmailAsync("open", community: null);

        page.Should().BeEquivalentTo(new { Open = true, Id = (Guid?)null, Slug = (string?)null });
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email, Ct));
        (await _factory.WithDbContextAsync(db => db.CommunityApplications.CountAsync(a => a.UserId == user.Id, Ct))).Should().Be(0);
        (await _factory.ReceivedMailAsync(email, 1, Ct)).Subject.Should().Be(TestAccounts.ConfirmSubject);
    }

    // The community link still decides: a usable one files an application as before, a closed one stays refused, the switch changes neither.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Register_SwitchOn_CommunityLinkOrUsableDefaultStillWin()
    {
        var open = await _factory.CreateCommunityAsync(Ct, "Linked", acceptsRegistrations: true);
        var closed = await _factory.CreateCommunityAsync(Ct, "ClosedLink", acceptsRegistrations: false);
        await PrepareAsync(openSignUp: true, defaultCommunity: null);

        var (linked, linkedEmail) = await RegisterWithEmailAsync("linked", open.Slug, await VersionsAsync(open.Id));
        var refused = await RegisterAsync("refused", closed.Slug, await VersionsAsync(closed.Id));
        var unknown = await RegisterAsync("unknown", "no-such-community");
        await _factory.SetDefaultCommunityAsync(open.Id, Ct);
        var (viaDefault, defaultEmail) = await RegisterWithEmailAsync("viadefault", community: null, await VersionsAsync(open.Id));
        await _factory.SetDefaultCommunityAsync(closed.Id, Ct);
        var (closedDefault, closedDefaultEmail) = await RegisterWithEmailAsync("closeddefault", community: null);

        linked.StatusCode.Should().Be(HttpStatusCode.Accepted);
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Conflict, "Community.RegistrationClosed");
        await AccountTests.AssertProblemAsync(unknown, HttpStatusCode.NotFound, "Community.NotFound");
        viaDefault.StatusCode.Should().Be(HttpStatusCode.Accepted);
        closedDefault.StatusCode.Should().Be(HttpStatusCode.Accepted, "a default community that takes no registrations counts as none");
        (await ApplicationsOfAsync(linkedEmail)).Should().ContainSingle().Which.CommunityId.Should().Be(open.Id);
        (await ApplicationsOfAsync(defaultEmail)).Should().ContainSingle().Which.CommunityId.Should().Be(open.Id);
        (await ApplicationsOfAsync(closedDefaultEmail)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SystemSettings_OpenSignUp_SavesAndRoundTrips()
    {
        var (admin, _) = await AdminAsync();

        await SetOpenSignUpAsync(admin, true);
        var on = await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", AdminUserTests.JsonOptions, Ct);
        await SetOpenSignUpAsync(admin, false);
        var off = await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", AdminUserTests.JsonOptions, Ct);

        on!.OpenSignUp.Should().BeTrue();
        off!.OpenSignUp.Should().BeFalse();
    }

    // Confirmed, nobody's member (a ban is a membership), no pending application, active, not locked, not imported, not a system admin.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PendingRegistration_OnlyConfirmedUnplacedActiveSignUps()
    {
        var (admin, _) = await AdminAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Placed", acceptsRegistrations: true);
        var marker = $"pr{Guid.NewGuid():N}"[..12];
        var pending = await _factory.CreateAccountAsync($"{marker}pending", Ct);
        var unconfirmed = await _factory.CreateAccountAsync($"{marker}unconf", Ct, confirmed: false);
        var member = await _factory.CreateAccountAsync($"{marker}member", Ct);
        var bannedMember = await _factory.CreateAccountAsync($"{marker}bannedm", Ct);
        var applicant = await _factory.CreateAccountAsync($"{marker}applic", Ct);
        var imported = await _factory.CreateAccountAsync($"{marker}import", Ct);
        var disabled = await _factory.CreateAccountAsync($"{marker}disabl", Ct);
        var banned = await _factory.CreateAccountAsync($"{marker}banned", Ct);
        var locked = await _factory.CreateAccountAsync($"{marker}locked", Ct);
        var systemAdmin = await _factory.CreateAccountAsync($"{marker}sysadm", Ct, roles: Roles.Admin);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, bannedMember.Id, CommunityRole.Banned, Ct);
        await _factory.SaveAsync(db => db.CommunityApplications.Add(CommunityApplication.Submit(Guid.CreateVersion7(), community.Id, applicant.Id, null, null, null, _factory.Time.GetUtcNow())), Ct);
        await _factory.MakeUnableToActAsync(imported.Id, UnableToAct.AwaitingTakeover);
        await _factory.SetStatusAsync(disabled.Id, AccountStatus.Disabled, Ct);
        await _factory.SetStatusAsync(banned.Id, AccountStatus.Banned, Ct);
        await _factory.MakeUnableToActAsync(locked.Id, UnableToAct.Locked);

        var found = await SearchAsync(admin, marker, "pending");
        var all = await SearchAsync(admin, marker, null);

        found.Items.Select(u => u.Id).Should().BeEquivalentTo([pending.Id]);
        found.Items.Single().PendingRegistration.Should().BeTrue();
        all.Items.Where(u => u.PendingRegistration).Select(u => u.Id).Should().BeEquivalentTo([pending.Id]);
        all.Items.Should().HaveCount(10, "a locked sign-up and a system admin are listed but never pending");

        // Placed by an admin with the ordinary membership tools: no longer pending.
        await _factory.AddMembershipAsync(community.Id, pending.Id, CommunityRole.Member, Ct);
        (await SearchAsync(admin, marker, "pending")).Items.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PendingRegistration_SortsNewestFirst()
    {
        var (admin, _) = await AdminAsync();
        var marker = $"pn{Guid.NewGuid():N}"[..12];
        var first = await _factory.CreateAccountAsync($"{marker}a", Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(5));
        var second = await _factory.CreateAccountAsync($"{marker}b", Ct);

        var newestFirst = await admin.PostAsJsonAsync("/api/admin/users/search", new { text = marker, filter = "pending", sort = "created", desc = true }, Ct);
        var oldestFirst = await admin.PostAsJsonAsync("/api/admin/users/search", new { text = marker, filter = "pending", sort = "created", desc = false }, Ct);

        (await newestFirst.Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AdminUserTests.JsonOptions, Ct))!.Items.Select(u => u.Id).Should().Equal(second.Id, first.Id);
        (await oldestFirst.Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AdminUserTests.JsonOptions, Ct))!.Items.Select(u => u.Id).Should().Equal(first.Id, second.Id);
    }

    // The alert: system admins only, no personal data, at most one an hour; a community admin and an application-bound sign-up do not raise it.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Alert_ConfirmedRegistrationWithoutCommunity_SystemAdminsOnlyOncePerHourWithoutPersonalData()
    {
        await PrepareAsync(openSignUp: true, defaultCommunity: null);
        var (_, systemAdmin) = await AdminAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "AlertScope", acceptsRegistrations: true);
        var (_, communityAdmin) = await _factory.SignedInClientAsync("alertcadmin", Ct);
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        _factory.Time.Advance(TimeSpan.FromHours(2));

        var first = await RegisterConfirmedAsync("alertone", community: null);
        var mail = await _factory.ReceivedMailAsync(systemAdmin.Email, 1, Ct);
        var second = await RegisterConfirmedAsync("alerttwo", community: null);
        var bound = await RegisterConfirmedAsync("alertbound", community.Slug, await VersionsAsync(community.Id));
        _factory.Time.Advance(TimeSpan.FromMinutes(61));
        var third = await RegisterConfirmedAsync("alertthree", community: null);
        await _factory.ReceivedMailAsync(systemAdmin.Email, 2, Ct);

        mail.Subject.Should().Be(AlertSubject);
        mail.Text.Should().Contain("admin/users?f=pending");
        foreach (var person in new[] { first, second, bound, third })
        {
            mail.Text.Should().NotContain(person.UserName).And.NotContain(person.Email);
            mail.HTML.Should().NotContain(person.UserName).And.NotContain(person.Email);
        }

        (await AlertRowsAsync(systemAdmin.Email)).Should().Be(2, "one for the first sign-up and one after the hour; nothing for the second, none for the one that filed an application");
        (await AlertRowsAsync(communityAdmin.Email)).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Alert_GoogleSignUp_AlertsSystemAdmins()
    {
        await PrepareAsync(openSignUp: true, defaultCommunity: null);
        var (_, systemAdmin) = await AdminAsync();
        _factory.Time.Advance(TimeSpan.FromHours(2));
        var before = await AlertRowsAsync(systemAdmin.Email);
        var email = Mailpit.Recipient("googlereg");
        using var browser = _factory.CreateBrowser();
        await browser.ExternalSignInAsync(FakeExternalIdentity.For(email), Ct);

        (await browser.PostAsJsonAsync("/api/account/google/complete", new { userName = TestAccounts.NewUserName("googlereg"), firstName = "Grace", familyName = "Hopper" }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await _factory.ReceivedMailAsync(systemAdmin.Email, before + 1, Ct);
        (await AlertRowsAsync(systemAdmin.Email)).Should().Be(before + 1);
    }

    private async Task<TestAccount> RegisterConfirmedAsync(string prefix, string? community, (int? General, int? Own)? versions = null)
    {
        var (response, email) = await RegisterWithEmailAsync(prefix, community, versions);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        (await _factory.CreateBrowser().PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var user = await _factory.WithDbContextAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == link.UserId, Ct));
        return new TestAccount(user.Id, email, user.UserName!, TestAccounts.Password);
    }

    private async Task<HttpResponseMessage> RegisterAsync(string prefix, string? community, (int? General, int? Own)? versions = null) =>
        (await RegisterWithEmailAsync(prefix, community, versions)).Response;

    private async Task<(HttpResponseMessage Response, string Email)> RegisterWithEmailAsync(string prefix, string? community, (int? General, int? Own)? versions = null)
    {
        var email = Mailpit.Recipient(prefix);
        var (general, own) = versions ?? (await VersionsAsync(null));
        var response = await _factory.CreateBrowser().PostAsJsonAsync(
            "/api/account/register",
            new
            {
                email,
                password = TestAccounts.Password,
                userName = TestAccounts.NewUserName(prefix),
                firstName = "Reg",
                familyName = "Istrant",
                community,
                generalTermsVersion = general,
                communityTermsVersion = own,
            },
            Ct);
        return (response, email);
    }

    // The current general terms (null: none), and the community's own.
    private async Task<(int? General, int? Own)> VersionsAsync(Guid? communityId)
    {
        var scope = TermsVersion.ScopeKeyOf(communityId);
        return await _factory.WithDbContextAsync(async db => (
            await db.TermsVersions.Where(t => t.ScopeKey == TermsVersion.GeneralScope).MaxAsync(t => (int?)t.Version, Ct),
            communityId is null ? null : await db.TermsVersions.Where(t => t.ScopeKey == scope).MaxAsync(t => (int?)t.Version, Ct)));
    }

    private Task<List<CommunityApplication>> ApplicationsOfAsync(string email) =>
        _factory.WithDbContextAsync(async db =>
        {
            var id = await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
            return await db.CommunityApplications.AsNoTracking().Where(a => a.UserId == id).ToListAsync(Ct);
        });

    private Task<int> AlertRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient && m.TemplateName == NewRegistrationAlertMail.TemplateName, Ct));

    private async Task<PagedResult<UserListItem>> SearchAsync(HttpClient admin, string text, string? filter) =>
        (await (await admin.PostAsJsonAsync("/api/admin/users/search", new { text, filter }, Ct)).Content.ReadFromJsonAsync<PagedResult<UserListItem>>(AdminUserTests.JsonOptions, Ct))!;

    // The switch and the default community as the test needs them (through the admin API: the one way the switch is set).
    private async Task PrepareAsync(bool openSignUp, Guid? defaultCommunity)
    {
        var (admin, _) = await AdminAsync();
        await SetOpenSignUpAsync(admin, openSignUp);
        await _factory.SetDefaultCommunityAsync(defaultCommunity, Ct);
    }

    private async Task SetOpenSignUpAsync(HttpClient admin, bool value)
    {
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["openSignUp"] = value;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private Task<(HttpClient Client, TestAccount Account)> AdminAsync() => _factory.SignedInClientAsync("regadmin", Ct, Roles.Admin);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteOpenSignUpTests(SqliteApiFactory factory) : OpenSignUpTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresOpenSignUpTests(PostgresApiFactory factory) : OpenSignUpTests(factory), IClassFixture<PostgresApiFactory>;
