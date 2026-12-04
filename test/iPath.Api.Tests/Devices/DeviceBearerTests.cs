using System.Net;
using System.Net.Http.Json;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Devices;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Devices;

// MOB1: the bearer scheme next to the cookie. Every request is judged from the database: the device (not removed, not unused too long) and
// the account (the cookie's own checks). What a device may reach at all is DeviceScopeTests.
public abstract class DeviceBearerTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_PairedDevice_ReadsListsAndCounts_AndKnowsItself()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-read", Ct);
        var device = await _factory.PairAsync(browser, "Reader", Ct);

        foreach (var path in new[] { "/api/groups", "/api/cases/counts", "/api/notifications/unread-count", "/api/cases", "/api/account/me" })
        {
            (await device.Client.GetAsync(path, Ct)).StatusCode.Should().Be(HttpStatusCode.OK, path);
        }

        var self = await device.Client.GetFromJsonAsync<DeviceDto>("/api/devices/self", Ct);
        self.Should().BeEquivalentTo(new { device.Id, Name = "Reader", Expired = false });
        (await browser.GetAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a browser session is no device");
        account.Id.Should().NotBeEmpty();
    }

    // MOB2: the viewer reads a pyramid TIFF slide from the stored file by range, so the endpoint is marked; an unknown file is the ordinary 404, not the guard's 403.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_StoredFile_IsReachable_AnUnknownIdIsNotFoundNotNotAllowed()
    {
        var (browser, _) = await _factory.SignedInClientAsync("bearer-file", Ct);
        var device = await _factory.PairAsync(browser, "Slides", Ct);

        var response = await device.Client.GetAsync($"/api/files/{Guid.NewGuid()}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_PostsACommentAsTheAccount()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Mob1");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var (owner, ownerAccount) = await _factory.SignedInClientAsync("bearer-owner", Ct);
        var (browser, member) = await _factory.SignedInClientAsync("bearer-member", Ct);
        await _factory.AddMembershipAsync(community.Id, ownerAccount.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        var @case = await _factory.CreateCaseAsync(group.Id, ownerAccount.Id, CaseState.Published, Ct);
        var device = await _factory.PairAsync(browser, "Commenter", Ct);

        var response = await device.Client.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "From the phone" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await _factory.WithDbContextAsync(db => db.Comments.AsNoTracking().SingleAsync(c => c.CaseId == @case.Id, Ct))).AuthorId.Should().Be(member.Id);
        (await device.Client.GetAsync($"/api/cases/{@case.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await device.Client.PostAsync($"/api/cases/{@case.Id}/visit", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent, "so the new counts can clear on the phone");
        (await device.Client.PostAsync($"/api/groups/{group.Id}/cases/read", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        owner.Should().NotBeNull();

        // What the device did is audited with its id; what the browser did is not.
        (await browser.PostAsJsonAsync($"/api/cases/{@case.Id}/comments", new { text = "From the browser" }, Ct)).StatusCode.Should().Be(HttpStatusCode.Created);
        var posted = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Case" && e.ObjectId == @case.Id.ToString() && e.Action == "CommentPosted").ToListAsync(Ct));
        posted.Should().HaveCount(2);
        posted.Where(e => e.Payload.Contains(device.Id.ToString())).Should().ContainSingle();
    }

    // The recovery steps throw everyone else out, so the devices go too, and an open device stream ends at once; the own password change keeps them
    // (Bearer_PasswordChanged_TheDeviceKeepsWorking...).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("reset by link")]
    [InlineData("admin sets the password")]
    [InlineData("break-glass reset")]
    public async Task Recovery_PasswordResetByLinkAdminOrBreakGlass_RemovesTheDevicesAndEndsTheirStreams(string flow)
    {
        var (browser, account) = await _factory.SignedInClientAsync("recovery", Ct);
        var (admin, _) = await _factory.SignedInClientAsync("recovery-admin", Ct, Roles.Admin);
        var first = await _factory.PairAsync(browser, "First", Ct);
        var second = await _factory.PairAsync(browser, "Second", Ct);
        using var stream = await first.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/api/notifications/stream"), HttpCompletionOption.ResponseHeadersRead, Ct);
        await using var body = await stream.Content.ReadAsStreamAsync(Ct);

        switch (flow)
        {
            case "reset by link":
                string token;
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
                    token = await users.GeneratePasswordResetTokenAsync(await users.FindByIdAsync(account.Id.ToString()) ?? throw new InvalidOperationException());
                }

                using (var anonymous = _factory.CreateBrowser())
                {
                    (await anonymous.PostAsJsonAsync("/api/account/password/reset", new { userId = account.Id, token, newPassword = TestAccounts.OtherPassword }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                }

                break;
            case "admin sets the password":
                (await admin.PutAsJsonAsync($"/api/admin/users/{account.Id}/password", new { password = TestAccounts.OtherPassword }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
                break;
            default:
                await using (var scope = _factory.Services.CreateAsyncScope())
                {
                    var result = await scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Accounts.BreakGlass>().ResetPasswordAsync(account.Email, TestAccounts.OtherPassword, "ops", Ct);
                    result.Outcome.Should().Be(iPath.Infrastructure.Accounts.BreakGlassOutcome.Done);
                }

                break;
        }

        (await first.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await second.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.FindDeviceAsync(first.Id, Ct)).RemovedOn.Should().Be(_factory.Time.GetUtcNow());
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var buffer = new byte[4096];
        while (await body.ReadAsync(buffer, cts.Token) > 0)
        {
        }

        var removed = await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectType == "Device" && e.Action == "Removed" && e.Payload.Contains(account.Id.ToString()), Ct));
        removed.Should().Be(2);
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("")]
    [InlineData("ipd_0000000000000000000000000000000000000000000")]
    [InlineData("not-a-token")]
    public async Task Bearer_MissingWrongOrMalformedToken_401(string token)
    {
        using var app = _factory.CreateAppClient(token.Length == 0 ? null : token);

        var response = await app.GetAsync("/api/groups", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        if (token.StartsWith("ipd_", StringComparison.Ordinal))
        {
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.Unauthorized, "Device.Refused");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_RemovedDevice_RefusedAtOnce()
    {
        var (browser, _) = await _factory.SignedInClientAsync("bearer-removed", Ct);
        var device = await _factory.PairAsync(browser, "To remove", Ct);
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await browser.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await AccountTests.AssertProblemAsync(await device.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Unauthorized, "Device.Removed");
        (await device.Client.GetAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // The cookie's own account checks, on every request: an account blocked after pairing is refused on the next bearer request.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    [InlineData(UnableToAct.Unconfirmed)]
    [InlineData(UnableToAct.AwaitingTakeover)]
    public async Task Bearer_AccountBlockedAfterPairing_RefusedOnTheNextRequest(UnableToAct state)
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-blocked", Ct);
        var device = await _factory.PairAsync(browser, "Blocked", Ct);
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await _factory.MakeUnableToActAsync(account.Id, state);

        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_AccountDeleted_RefusedAndTheDevicesGoWithIt()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-deleted", Ct);
        var device = await _factory.PairAsync(browser, "Deleted", Ct);

        await _factory.WithDbContextAsync(async db =>
        {
            db.Users.Remove(await db.Users.SingleAsync(u => u.Id == account.Id, Ct));
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.WithDbContextAsync(db => db.Devices.CountAsync(d => d.Id == device.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_TermsNotAccepted_403UntilAccepted()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-terms", Ct);
        var device = await _factory.PairAsync(browser, "Terms", Ct);
        await _factory.SaveAsync(db =>
        {
            if (!db.TermsVersions.Any(t => t.ScopeKey == iPath.Domain.Communities.TermsVersion.GeneralScope))
            {
                db.TermsVersions.Add(iPath.Domain.Communities.TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# General terms", _factory.Time.GetUtcNow()).Value);
            }

            db.Entry(db.Users.Single(u => u.Id == account.Id)).Property(u => u.MustAcceptTerms).CurrentValue = true;
        }, Ct);

        var response = await device.Client.GetAsync("/api/groups", Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Account.TermsRequired");
    }

    private async Task<(HttpClient Browser, TestDevice Device, Guid CaseId, Guid OtherCaseId)> MediaSceneAsync(string name)
    {
        var community = await _factory.CreateCommunityAsync(Ct, "MobMedia");
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
        var other = await _factory.CreateCommunityAsync(Ct, "MobMediaOther");
        var otherGroup = await _factory.CreateGroupAsync(other.Id, GroupMembershipMode.Inherit, Ct);
        var (_, owner) = await _factory.SignedInClientAsync($"{name}-owner", Ct);
        var (browser, member) = await _factory.SignedInClientAsync($"{name}-member", Ct);
        await _factory.AddMembershipAsync(community.Id, owner.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, member.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(other.Id, owner.Id, CommunityRole.Member, Ct);
        var visible = await _factory.CreateCaseAsync(group.Id, owner.Id, CaseState.Published, Ct);
        var hidden = await _factory.CreateCaseAsync(otherGroup.Id, owner.Id, CaseState.Published, Ct);
        return (browser, await _factory.PairAsync(browser, "Media", Ct), visible.Id, hidden.Id);
    }

    // MOB2 review 3: the app's web view keeps no picture, tile or slide file on disk; a cookie request keeps its caching rules.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_MediaEndpoints_AnswerNoStore_CookieRulesUnchanged()
    {
        var (browser, device, caseId, _) = await MediaSceneAsync("bearer-nostore");
        var image = await _factory.AddImageAsync(caseId, 0, "a.png", "image/png", TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16), Ct);
        var slide = await _factory.AddSlideAsync(caseId, WsiContent.DziZip(), Ct);
        var paths = new[] { $"/api/images/{image.Id}", $"/api/images/{image.Id}/thumbnails/small", $"/api/files/{slide.Id}", $"/api/files/{slide.Id}/dzi", $"/api/files/{slide.Id}/dzi_files/10/0_0.jpeg" };

        foreach (var path in paths)
        {
            var viaDevice = await device.Client.GetAsync(path, Ct);
            var viaCookie = await browser.GetAsync(path, Ct);

            viaDevice.StatusCode.Should().Be(HttpStatusCode.OK, path);
            viaDevice.Headers.CacheControl!.NoStore.Should().BeTrue(path);
            viaDevice.Headers.CacheControl!.Private.Should().BeTrue(path);
            viaDevice.Headers.CacheControl!.MaxAge.Should().BeNull(path);
            viaDevice.Headers.ETag.Should().BeNull(path);
            viaCookie.StatusCode.Should().Be(HttpStatusCode.OK, path);
            viaCookie.Headers.CacheControl!.ToString().Should().NotContain("no-store", path);
        }
    }

    // MOB2 review 5: a token reads slides (the viewer's pyramid TIFF by range) and nothing else of the files; a case it cannot see is not found.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_StoredFile_ReadsSlidesByRange_NotOtherAttachments_NotOtherGroups()
    {
        var (browser, device, caseId, otherCaseId) = await MediaSceneAsync("bearer-slides");
        var zip = WsiContent.DziZip();
        var slide = await _factory.AddSlideAsync(caseId, zip, Ct);
        var foreign = await _factory.AddSlideAsync(otherCaseId, zip, Ct);
        var plain = await _factory.AddPlainFileAsync(caseId, new byte[200], Ct);
        using var range = new HttpRequestMessage(HttpMethod.Get, $"/api/files/{slide.Id}");
        range.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(10, 29);

        var ranged = await device.Client.SendAsync(range, Ct);

        ranged.StatusCode.Should().Be(HttpStatusCode.PartialContent);
        ranged.Content.Headers.ContentRange!.ToString().Should().Be($"bytes 10-29/{zip.Length}");
        (await ranged.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(zip.AsSpan(10, 20).ToArray());
        (await device.Client.GetAsync($"/api/files/{plain.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "an attachment is not a slide");
        (await browser.GetAsync($"/api/files/{plain.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK, "the cookie's download is unchanged");
        (await device.Client.GetAsync($"/api/files/{foreign.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a case outside the account's groups");
    }

    // MOB2 review 4: the app can end itself while the account must accept the terms (the gate still refuses everything else).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_TermsNotAccepted_TheDeviceCanStillUnpairItself()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-terms-unpair", Ct);
        var device = await _factory.PairAsync(browser, "Terms unpair", Ct);
        await _factory.SaveAsync(db =>
        {
            if (!db.TermsVersions.Any(t => t.ScopeKey == iPath.Domain.Communities.TermsVersion.GeneralScope))
            {
                db.TermsVersions.Add(iPath.Domain.Communities.TermsVersion.Create(Guid.CreateVersion7(), null, 1, "# General terms", _factory.Time.GetUtcNow()).Value);
            }

            db.Entry(db.Users.Single(u => u.Id == account.Id)).Property(u => u.MustAcceptTerms).CurrentValue = true;
        }, Ct);
        await AccountTests.AssertProblemAsync(await device.Client.GetAsync("/api/groups", Ct), HttpStatusCode.Forbidden, "Account.TermsRequired");

        (await device.Client.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.FindDeviceAsync(device.Id, Ct)).RemovedOn.Should().NotBeNull();
    }

    // A password change ends the other cookie sessions (new security stamp) but not a device.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_PasswordChanged_TheDeviceKeepsWorking_TheOtherBrowserSessionEnds()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-password", Ct);
        var otherBrowser = await _factory.SignInAsync(account, Ct);
        var device = await _factory.PairAsync(browser, "Password", Ct);

        var changed = await browser.PostAsJsonAsync("/api/account/password/change", new { currentPassword = TestAccounts.Password, newPassword = TestAccounts.OtherPassword }, Ct);

        changed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await otherBrowser.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unpair_DeviceRemovesItself_AndOnlyItself()
    {
        var (browser, _) = await _factory.SignedInClientAsync("unpair-self", Ct);
        var phone = await _factory.PairAsync(browser, "Phone", Ct);
        var tablet = await _factory.PairAsync(browser, "Tablet", Ct);

        (await phone.Client.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await phone.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await tablet.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindDeviceAsync(phone.Id, Ct)).RemovedOn.Should().NotBeNull();
        (await _factory.FindDeviceAsync(tablet.Id, Ct)).RemovedOn.Should().BeNull();
        (await phone.Client.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the token is dead");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unpair_DeviceCannotRemoveOrListOtherDevices()
    {
        var (browser, _) = await _factory.SignedInClientAsync("unpair-others", Ct);
        var (otherBrowser, _) = await _factory.SignedInClientAsync("unpair-others-2", Ct);
        var phone = await _factory.PairAsync(browser, "Phone", Ct);
        var tablet = await _factory.PairAsync(browser, "Tablet", Ct);
        var stranger = await _factory.PairAsync(otherBrowser, "Stranger", Ct);

        foreach (var target in new[] { tablet.Id, stranger.Id })
        {
            var response = await phone.Client.DeleteAsync($"/api/devices/{target}", Ct);
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Device.NotAllowed");
        }

        await AccountTests.AssertProblemAsync(await phone.Client.GetAsync("/api/devices", Ct), HttpStatusCode.Forbidden, "Device.NotAllowed");
        (await _factory.FindDeviceAsync(tablet.Id, Ct)).RemovedOn.Should().BeNull();
        (await _factory.FindDeviceAsync(stranger.Id, Ct)).RemovedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unpair_BrowserSessionHasNoDeviceToRemove()
    {
        var (browser, account) = await _factory.SignedInClientAsync("unpair-browser", Ct);
        var phone = await _factory.SeedDeviceAsync(account.Id, "Phone", Ct);

        (await browser.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await _factory.FindDeviceAsync(phone.Id, Ct)).RemovedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Unpair_PreflightFromTheAppOrigin_AllowsDelete()
    {
        using var client = _factory.CreateAppClient();
        client.DefaultRequestHeaders.Remove("Origin");
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/devices/self");
        request.Headers.Add("Origin", TestDevices.AppOrigin);
        request.Headers.Add("Access-Control-Request-Method", "DELETE");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");

        var response = await client.SendAsync(request, Ct);

        response.Headers.GetValues("Access-Control-Allow-Methods").Single().Should().Contain("DELETE");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bearer_BrowserSignOut_DoesNotEndTheDevice()
    {
        var (browser, _) = await _factory.SignedInClientAsync("bearer-signout", Ct);
        var device = await _factory.PairAsync(browser, "Signout", Ct);

        (await browser.PostAsync("/api/account/logout", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // A request with a cookie and a bearer token is a cookie request: the token is not looked at, and the cookie's CSRF rule applies.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task CookieAndBearer_CountsAsACookieRequest()
    {
        var (browserA, a) = await _factory.SignedInClientAsync("both-a", Ct);
        var (browserB, _) = await _factory.SignedInClientAsync("both-b", Ct);
        var deviceB = await _factory.PairAsync(browserB, "B's phone", Ct);

        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/account/me");
        me.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", deviceB.Token);
        var cookieAndBearer = await browserA.SendAsync(me, Ct);
        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/devices/pairing-codes");
        crossOrigin.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", deviceB.Token);
        crossOrigin.Headers.Add("Origin", TestDevices.AppOrigin);
        var crossOriginAnswer = await browserA.SendAsync(crossOrigin, Ct);

        cookieAndBearer.StatusCode.Should().Be(HttpStatusCode.OK);
        (await cookieAndBearer.Content.ReadFromJsonAsync<MyAccountDto>(AdminUserTests.JsonOptions, Ct))!.Account.UserName.Should().Be(a.UserName);
        await AccountTests.AssertProblemAsync(crossOriginAnswer, HttpStatusCode.Forbidden, "Request.CrossOrigin");
        var deviceMe = await deviceB.Client.GetAsync("/api/account/me", Ct);
        deviceMe.StatusCode.Should().Be(HttpStatusCode.OK, "/me is marked for devices");
        (await deviceMe.Content.ReadFromJsonAsync<MyAccountDto>(AdminUserTests.JsonOptions, Ct))!.Account.UserName.Should().NotBe(a.UserName);
        (await deviceB.Client.GetAsync("/api/devices", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "without the cookie the same call is a device call, and the list is not marked");
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDeviceBearerTests(SqliteApiFactory factory) : DeviceBearerTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDeviceBearerTests(PostgresApiFactory factory) : DeviceBearerTests(factory), IClassFixture<PostgresApiFactory>;
