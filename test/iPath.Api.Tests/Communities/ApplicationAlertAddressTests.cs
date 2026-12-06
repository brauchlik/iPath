using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Communities;

// REG1 (amendments 2 and 3): a community's optional contact address that gets the "new application" notice instead of the community admins, under
// the same hourly cap.
public abstract class ApplicationAlertAddressTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Setting_RoundTripsKeepsWhenLeftOutClearsWhenEmptyAndRefusesBadFormat()
    {
        var (admin, community) = await CommunityAdminAsync("roundtrip");
        var address = Mailpit.Recipient("notice");

        var saved = await EditAsync(admin, community.Id, address);
        var kept = await EditAsync(admin, community.Id, null);
        var refused = await EditAsync(admin, community.Id, "not an address");
        var cleared = await EditAsync(admin, community.Id, "");

        (await saved.Content.ReadFromJsonAsync<CommunityDto>(AdminUserTests.JsonOptions, Ct))!.ApplicationAlertAddress.Should().Be(address);
        (await kept.Content.ReadFromJsonAsync<CommunityDto>(AdminUserTests.JsonOptions, Ct))!.ApplicationAlertAddress.Should().Be(address);
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.BadRequest, "Community.ApplicationAlertAddress");
        (await cleared.Content.ReadFromJsonAsync<CommunityDto>(AdminUserTests.JsonOptions, Ct))!.ApplicationAlertAddress.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Setting_NeverInTheAuditTrailOrForPeopleWhoCannotEdit()
    {
        var (admin, community) = await CommunityAdminAsync("audit");
        var address = Mailpit.Recipient("secretnotice");
        var logsBefore = _factory.Logs.Events.Count;

        (await EditAsync(admin, community.Id, address)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (member, _) = await _factory.SignedInClientAsync("auditmember", Ct);
        var seen = await member.GetFromJsonAsync<CommunityDto>($"/api/communities/{community.Id}", AdminUserTests.JsonOptions, Ct);

        var audit = await _factory.CommunityAuditAsync(community.Id, Ct);
        audit.Should().Contain(e => e.Action == "Edited" && e.Payload.Contains("ApplicationAlertAddress"));
        audit.Should().NotContain(e => e.Payload.Contains(address, StringComparison.OrdinalIgnoreCase));
        _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).Should().NotContain(text => text.Contains(address, StringComparison.OrdinalIgnoreCase));
        seen!.ApplicationAlertAddress.Should().BeNull("only those who may edit the community see the address");
    }

    // Contact set: only that address gets the mail (no community admin does), once per hour; empty: the admins as before, and the system
    // admins when the community has none.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Notice_ContactReplacesTheAdminsAndEmptyChangesNothing()
    {
        var (admin, community) = await CommunityAdminAsync("notice");
        var communityAdmin = await _factory.CreateAccountAsync("noticeadmin", Ct);
        await _factory.AddMembershipAsync(community.Id, communityAdmin.Id, CommunityRole.Admin, Ct);
        var address = Mailpit.Recipient("noticebox");
        (await EditAsync(admin, community.Id, address)).StatusCode.Should().Be(HttpStatusCode.OK);

        await ApplyConfirmedAsync("noticea", community);
        var mail = await _factory.ReceivedMailAsync(address, 1, Ct);
        await ApplyConfirmedAsync("noticeb", community);
        _factory.Time.Advance(TimeSpan.FromMinutes(61));
        (await AlertRowsAsync(communityAdmin.Email)).Should().Be(0, "the contact takes the notice instead of the admins");
        (await AlertRowsAsync(address)).Should().Be(1, "once for the first application, none under the cap");
        await EditAsync(admin, community.Id, "");
        await ApplyConfirmedAsync("noticec", community);
        await _factory.ReceivedMailAsync(communityAdmin.Email, 1, Ct);

        mail.Subject.Should().Be("iPath: a new application to approve");
        mail.Text.Should().Contain($"c/{community.Slug}/applications");
        (await AlertRowsAsync(address)).Should().Be(1, "none after the contact was emptied");
        (await AlertRowsAsync(communityAdmin.Email)).Should().Be(1, "empty: the community admins as before");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Notice_NoContactAndNoCommunityAdmin_SystemAdminsGetItAsBefore()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Fallback", acceptsRegistrations: true);
        var systemAdmin = await _factory.CreateAccountAsync("fallbackadmin", Ct, roles: Roles.Admin);

        await ApplyConfirmedAsync("fallbacka", community);

        await _factory.ReceivedMailAsync(systemAdmin.Email, 1, Ct);
    }

    private async Task ApplyConfirmedAsync(string prefix, Community community)
    {
        var email = Mailpit.Recipient(prefix);
        var (general, own) = await _factory.WithDbContextAsync(async db => (
            await db.TermsVersions.Where(t => t.ScopeKey == TermsVersion.GeneralScope).MaxAsync(t => (int?)t.Version, Ct),
            await db.TermsVersions.Where(t => t.ScopeKey == TermsVersion.ScopeKeyOf(community.Id)).MaxAsync(t => (int?)t.Version, Ct)));
        var registered = await _factory.CreateBrowser().PostAsJsonAsync(
            "/api/account/register",
            new { email, password = TestAccounts.Password, userName = TestAccounts.NewUserName(prefix), firstName = "Ap", familyName = "Plicant", community = community.Slug, generalTermsVersion = general, communityTermsVersion = own },
            Ct);
        registered.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var link = TestAccounts.LinkIn(await _factory.ReceivedMailAsync(email, 1, Ct));
        (await _factory.CreateBrowser().PostAsJsonAsync("/api/account/confirm-email", new { link.UserId, link.Token }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<HttpResponseMessage> EditAsync(HttpClient admin, Guid id, string? address)
    {
        var current = await admin.GetFromJsonAsync<CommunityDto>($"/api/communities/{id}", AdminUserTests.JsonOptions, Ct);
        return await admin.PutAsJsonAsync(
            $"/api/communities/{id}",
            new
            {
                version = current!.Version,
                name = current.Name,
                description = current.Description,
                slug = current.Slug,
                portalText = current.PortalText,
                acceptsRegistrations = current.AcceptsRegistrations,
                commentGraceMinutes = current.CommentGraceMinutes,
                storageProfile = current.StorageProfile,
                applicationAlertAddress = address,
            },
            Ct);
    }

    private async Task<(HttpClient Admin, Community Community)> CommunityAdminAsync(string prefix)
    {
        var community = await _factory.CreateCommunityAsync(Ct, prefix, acceptsRegistrations: true);
        var (client, account) = await _factory.SignedInClientAsync($"{prefix}editor", Ct);
        await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);
        return (client, community);
    }

    private Task<int> AlertRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == recipient && m.TemplateName == NewApplicationAlertMail.TemplateName, Ct));

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteApplicationAlertAddressTests(SqliteApiFactory factory) : ApplicationAlertAddressTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresApplicationAlertAddressTests(PostgresApiFactory factory) : ApplicationAlertAddressTests(factory), IClassFixture<PostgresApiFactory>;
