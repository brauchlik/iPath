using System.Net;
using System.Net.Http.Json;
using System.Text;
using iPath.Api.Tests.Accounts;
using iPath.Application.Accounts;
using iPath.Domain.Accounts;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Admin;

// R32, the rule table in the R32 report (project archive): a system admin sets another account's password from the admin user page.
// Break checks: let a community admin through (the caller theory), skip the admin-target refusal (the admin theory), set the must-change
// flag (the success test), keep the old stamp (the session test), skip the rules (the weak-password theory), echo the password into an
// error or the audit (the no-secret test). A stamp rotation ends the notification and room streams as after a ban: NotificationStreamTests
// (StampRotated rows, S9) pin that side.
public abstract class AdminSetPasswordTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Fake = "Fake-Pw-7Hq!zX";

    public enum Target
    {
        Active, GoogleOnly, LockedByAdmin, Disabled, Unconfirmed, LockedOutByLogins, TermsPending, AlertsSuspended, DeveloperOnly, CommunityAdmin,
        Banned, AwaitsTakeover,
    }

    public static TheoryData<Target, HttpStatusCode, string?, string?> Rules => new()
    {
        { Target.Active, HttpStatusCode.NoContent, null, null },
        { Target.GoogleOnly, HttpStatusCode.NoContent, null, null },
        { Target.LockedByAdmin, HttpStatusCode.NoContent, "Account.InvalidCredentials", null },
        { Target.Disabled, HttpStatusCode.NoContent, "Account.Disabled", null },
        { Target.Unconfirmed, HttpStatusCode.NoContent, "Account.EmailNotConfirmed", null },
        { Target.LockedOutByLogins, HttpStatusCode.NoContent, null, null },
        { Target.TermsPending, HttpStatusCode.NoContent, null, null },
        { Target.AlertsSuspended, HttpStatusCode.NoContent, null, null },
        { Target.DeveloperOnly, HttpStatusCode.NoContent, null, null },
        { Target.CommunityAdmin, HttpStatusCode.NoContent, null, null },
        { Target.Banned, HttpStatusCode.Conflict, null, "Account.PasswordSetBanned" },
        { Target.AwaitsTakeover, HttpStatusCode.Conflict, null, "Account.PasswordSetAwaitsTakeover" },
    };

    // Rows 6, 7 and 10 to 17 of the rule table (an admin-locked account still gets the generic 401 at sign-in, as always). After a 204 the new password is the only one that works (an account that cannot sign in
    // for another reason still cannot: signInCode); after a refusal nothing changed and no audit entry or mail exists.
    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(Rules))]
    public async Task SetPassword_TargetStates_FollowTheRuleTable(Target target, HttpStatusCode expected, string? signInCode, string? refusal)
    {
        var (admin, _) = await AdminAsync();
        var account = await PrepareAsync(target);
        var before = await _factory.FindUserAsync(account.Id, Ct);

        var response = await SetAsync(admin, account.Id, Fake);

        response.StatusCode.Should().Be(expected);
        var after = await _factory.FindUserAsync(account.Id, Ct);
        if (expected != HttpStatusCode.NoContent)
        {
            await AccountTests.AssertProblemAsync(response, expected, refusal!);
            after.PasswordHash.Should().Be(before.PasswordHash);
            after.SecurityStamp.Should().Be(before.SecurityStamp);
            (await _factory.AuditOfAsync(account.Id, Ct)).Should().NotContain(e => e.Action == "PasswordChanged");
            (await MailRowsAsync(account.Email)).Should().BeEmpty();
            return;
        }

        after.PasswordHash.Should().NotBe(before.PasswordHash).And.NotBeNull();
        after.MustChangePassword.Should().BeFalse();
        using var browser = _factory.CreateBrowser();
        var login = await browser.LoginAsync(account.Email, Fake, Ct);
        if (signInCode is null)
        {
            login.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
        else
        {
            await AccountTests.AssertProblemAsync(login, signInCode == "Account.InvalidCredentials" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, signInCode);
        }

        if (target == Target.LockedOutByLogins)
        {
            (after.AccessFailedCount, after.LockoutEnd).Should().Be((0, (DateTimeOffset?)null));
        }

        if (target == Target.LockedByAdmin)
        {
            after.IsLockedByAdmin.Should().BeTrue("an admin's lock stays");
        }

        if (target == Target.Disabled)
        {
            after.Status.Should().Be(AccountStatus.Disabled);
        }

        if (target == Target.Unconfirmed)
        {
            after.EmailConfirmed.Should().BeFalse("the password does not confirm the address");
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_GoogleOnlyAccount_GetsALocalPasswordAndKeepsTheGoogleLink()
    {
        var (admin, _) = await AdminAsync();
        var account = await PrepareAsync(Target.GoogleOnly);
        (await _factory.FindUserAsync(account.Id, Ct)).PasswordHash.Should().BeNull();

        await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

        using var browser = _factory.CreateBrowser();
        (await browser.LoginAsync(account.Email, Fake, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        (await users.GetLoginsAsync((await users.FindByIdAsync(account.Id.ToString()))!)).Should().ContainSingle(l => l.LoginProvider == "Google");
    }

    // Rows 1 and 2 (a moderator is a member of the community who moderates a group).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("anonymous")]
    [InlineData("user")]
    [InlineData("developer")]
    [InlineData("member")]
    [InlineData("moderator")]
    [InlineData("communityadmin")]
    public async Task SetPassword_CallerWithoutTheSystemAdminRole_IsRefusedAndNothingChanges(string caller)
    {
        var victim = await _factory.CreateAccountAsync("victim", Ct);
        var before = await _factory.FindUserAsync(victim.Id, Ct);
        HttpClient client;
        if (caller == "anonymous")
        {
            client = _factory.CreateBrowser();
        }
        else
        {
            var account = await _factory.CreateAccountAsync(caller, Ct, roles: caller == "developer" ? [Roles.Developer] : []);
            if (caller is "member" or "moderator" or "communityadmin")
            {
                var community = await _factory.CreateCommunityAsync(Ct, "Callers");
                await _factory.AddMembershipAsync(community.Id, account.Id, caller == "communityadmin" ? CommunityRole.Admin : CommunityRole.Member, Ct);
                if (caller == "moderator")
                {
                    var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Inherit, Ct);
                    await _factory.AssignModeratorAsync(group.Id, account.Id, Ct);
                }
            }

            client = await _factory.SignInAsync(account, Ct);
        }

        using var _ = client;
        var response = await SetAsync(client, victim.Id, Fake);

        response.StatusCode.Should().Be(caller == "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
        (await _factory.FindUserAsync(victim.Id, Ct)).PasswordHash.Should().Be(before.PasswordHash);
        (await _factory.AuditOfAsync(victim.Id, Ct)).Should().NotContain(e => e.Action == "PasswordChanged");
    }

    // Rows 4 and 5.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("self")]
    [InlineData("admin")]
    [InlineData("developer-admin")]
    public async Task SetPassword_ForASystemAdmin_IsRefusedWhoeverAsks(string target)
    {
        var (admin, adminAccount) = await AdminAsync();
        var other = target == "self"
            ? adminAccount
            : await _factory.CreateAccountAsync("otheradmin", Ct, roles: target == "admin" ? [Roles.Admin] : [Roles.Admin, Roles.Developer]);
        var before = await _factory.FindUserAsync(other.Id, Ct);

        var response = await SetAsync(admin, other.Id, Fake);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Account.AdminPasswordNotHere");
        var after = await _factory.FindUserAsync(other.Id, Ct);
        (after.PasswordHash, after.SecurityStamp).Should().Be((before.PasswordHash, before.SecurityStamp));
        (await _factory.AuditOfAsync(other.Id, Ct)).Should().NotContain(e => e.Action == "PasswordChanged");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_UnknownAccount_404ForAnAdmin()
    {
        var (admin, _) = await AdminAsync();

        await AccountTests.AssertProblemAsync(await SetAsync(admin, Guid.NewGuid(), Fake), HttpStatusCode.NotFound, "Account.NotFound");
    }

    // The owner is not asked to change it, the old one is dead, one audit entry with ids only, one neutral mail.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_Success_OwnerSignsInWithoutAChangePrompt_OldPasswordDead_AuditedAndMailed()
    {
        var (admin, adminAccount) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("owner", Ct);
        await _factory.SaveAsync(db => db.Entry(db.Users.Single(u => u.Id == account.Id)).Property(u => u.MustChangePassword).CurrentValue = true, Ct);
        var now = _factory.Time.GetUtcNow();

        await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

        using var oldTry = _factory.CreateBrowser();
        (await oldTry.LoginAsync(account.Email, account.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var owner = _factory.CreateBrowser();
        (await owner.LoginAsync(account.Email, Fake, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await owner.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _factory.FindUserAsync(account.Id, Ct)).MustChangePassword.Should().BeFalse();
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().ContainSingle(e => e.Action == "PasswordChanged").Which.Should().BeEquivalentTo(new
        {
            UserId = adminAccount.Id.ToString(),
            OccurredOn = now,
            Payload = "{\"Kind\":\"AdminSet\"}",
        });
        var mail = await _factory.ReceivedMailAsync(account.Email, 1, Ct);
        mail.Subject.Should().Be("Your iPath password was changed");
        mail.Text.Should().Contain("The password of your iPath account was changed.").And.NotContain(Fake);
    }

    // The owner's other sessions end at the next revalidation (as after a ban); the admin's own stays.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_OtherSessionsOfTheOwnerEnd_TheAdminsSessionStays()
    {
        var (admin, _) = await AdminAsync();
        var (first, account) = await _factory.SignedInClientAsync("twosessions", Ct);
        using var second = await _factory.SignInAsync(account, Ct);
        var stamp = (await _factory.FindUserAsync(account.Id, Ct)).SecurityStamp;
        (await first.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).SecurityStamp.Should().NotBe(stamp);
        _factory.Time.Advance(AccountTests.AuthenticationIntervalPlus());
        (await first.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await second.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await admin.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // FX1: the stamp counts at once, not at the next cookie revalidation: a call that asks the authorizer refuses the old cookie of the owner
    // (401), while a fresh sign-in, the admin's own session and another account's session are not touched.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_OldCookieOfTheOwner_IsRefusedAtOnce_OthersAndAFreshSignInWork()
    {
        var (admin, _) = await AdminAsync();
        var (owner, account) = await _factory.SignedInClientAsync("stampowner", Ct);
        var (bystander, _) = await _factory.SignedInClientAsync("stampother", Ct);
        (await owner.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

        (await owner.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var fresh = _factory.CreateBrowser();
        (await fresh.LoginAsync(account.Email, Fake, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await fresh.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await bystander.GetAsync("/api/account/profile", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // Rules 8 and 9: the rules' messages, never the value; nothing changes.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("shortA1!")]
    [InlineData("alllowercase-pw-1!")]
    [InlineData("NoDigitsHere-Pw!")]
    public async Task SetPassword_WeakPassword_400WithTheRulesAndNoEcho(string weak)
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("weak", Ct);
        var before = await _factory.FindUserAsync(account.Id, Ct);

        var response = await SetAsync(admin, account.Id, weak);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Account.WeakPassword");
        (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(weak).And.Contain("assword");
        (await _factory.FindUserAsync(account.Id, Ct)).PasswordHash.Should().Be(before.PasswordHash);
        (await _factory.AuditOfAsync(account.Id, Ct)).Should().NotContain(e => e.Action == "PasswordChanged");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(null)]
    [InlineData("")]
    public async Task SetPassword_MissingPassword_400PasswordRequired(string? password)
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("nopw", Ct);

        await AccountTests.AssertProblemAsync(await SetAsync(admin, account.Id, password), HttpStatusCode.BadRequest, "Account.PasswordRequired");
    }

    // The password is in no log line, audit payload, response, mail row or mail, whichever way the request ends (success, weak, banned,
    // admin target, unknown, anonymous, broken JSON, in the query string).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_EveryOutcome_PasswordAppearsInNoLogAuditResponseOrMail()
    {
        var secret = $"Fake-{Guid.NewGuid():N}-Zz9!";
        var logsBefore = _factory.Logs.Events.Count;
        var (admin, _) = await AdminAsync();
        var ok = await _factory.CreateAccountAsync("secretok", Ct);
        var banned = await _factory.CreateAccountAsync("secretbanned", Ct);
        var otherAdmin = await _factory.CreateAccountAsync("secretadmin", Ct, roles: Roles.Admin);
        await _factory.SetStatusAsync(banned.Id, AccountStatus.Banned, Ct);
        using var anonymous = _factory.CreateBrowser();
        var responses = new List<HttpResponseMessage>
        {
            await SetAsync(admin, ok.Id, secret),
            await SetAsync(admin, banned.Id, secret),
            await SetAsync(admin, otherAdmin.Id, secret),
            await SetAsync(admin, Guid.NewGuid(), secret),
            await SetAsync(anonymous, ok.Id, secret),
            await SetAsync(admin, ok.Id, secret[..8]),
            await admin.PutAsync($"/api/admin/users/{ok.Id}/password", new StringContent("{\"password\":\"" + secret, Encoding.UTF8, "application/json"), Ct),
            await admin.PutAsync($"/api/admin/users/{ok.Id}/password?password={secret}", new StringContent("{}", Encoding.UTF8, "application/json"), Ct),
        };
        var mails = await _factory.ReceivedMailsAsync(ok.Email, 1, Ct);

        foreach (var response in responses)
        {
            (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain(secret);
            response.Headers.Concat(response.Content.Headers).SelectMany(h => h.Value).Should().NotContain(v => v.Contains(secret, StringComparison.Ordinal));
        }

        var events = _factory.Logs.Events.Skip(logsBefore).Select(LogCapture.FullText).ToList();
        events.Should().Contain(text => text.Contains("/api/admin/users", StringComparison.Ordinal), "the request logs must be in the window");
        events.Should().NotContain(text => text.Contains(secret, StringComparison.Ordinal));
        (await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct))).Should().NotContain(p => p != null && p.Contains(secret));
        (await MailRowsAsync(ok.Email)).Should().NotBeEmpty().And.NotContain(m => m.Model.Contains(secret));
        mails.Should().NotContain(m => (m.Text + m.HTML + m.Subject).Contains(secret));
    }

    // A system admin is exempt from the read-only gate as before; anyone else is refused before the endpoint runs.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_WhileReadOnly_SystemAdminProceeds_OthersGet503()
    {
        var (admin, _) = await AdminAsync();
        var (user, _) = await _factory.SignedInClientAsync("readonlyuser", Ct);
        var account = await _factory.CreateAccountAsync("readonlytarget", Ct);
        var before = (await _factory.FindUserAsync(account.Id, Ct)).PasswordHash;
        await WithReadOnlyAsync(true);
        try
        {
            await AccountTests.AssertProblemAsync(await SetAsync(user, account.Id, Fake), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await _factory.FindUserAsync(account.Id, Ct)).PasswordHash.Should().Be(before);
            await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);
        }
        finally
        {
            await WithReadOnlyAsync(false);
        }

        using var owner = _factory.CreateBrowser();
        (await owner.LoginAsync(account.Email, Fake, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // The admin page sends no version; admin account commands take turns on the account gate, so two sets both succeed and exactly the
    // later one stands.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_TwoAdminsAtOnce_BothAnswerNoContent_OneLastPasswordStands()
    {
        var (first, _) = await AdminAsync();
        var (second, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("race", Ct);
        const string other = "Fake-Pw-3Kp#wQ";

        var answers = await Task.WhenAll(SetAsync(first, account.Id, Fake), SetAsync(second, account.Id, other));

        answers.Should().OnlyContain(a => a.StatusCode == HttpStatusCode.NoContent);
        var worked = new List<string>();
        foreach (var password in new[] { Fake, other })
        {
            using var browser = _factory.CreateBrowser();
            if ((await browser.LoginAsync(account.Email, password, Ct)).StatusCode == HttpStatusCode.NoContent)
            {
                worked.Add(password);
            }
        }

        worked.Should().HaveCount(1);
        (await _factory.AuditOfAsync(account.Id, Ct)).Count(e => e.Action == "PasswordChanged").Should().Be(2);
    }

    // An imported account that has been taken over is pinned against the re-import like any other admin change (H1 rule K).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_TakenOverImportedAccount_IsKeptOnReimport()
    {
        var (admin, _) = await AdminAsync();
        var account = await _factory.CreateAccountAsync("imported", Ct);
        var now = _factory.Time.GetUtcNow();
        await _factory.SaveAsync(db =>
        {
            var entry = db.Entry(db.Users.Single(u => u.Id == account.Id));
            entry.Property(u => u.ImportedOn).CurrentValue = now;
            entry.Property(u => u.TakenOverOn).CurrentValue = now;
        }, Ct);

        await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).KeepOnReimport.Should().BeTrue();
    }

    private Task<HttpResponseMessage> SetAsync(HttpClient client, Guid id, string? password) =>
        client.PutAsJsonAsync($"/api/admin/users/{id}/password", new { password }, Ct);

    private async Task<TestAccount> PrepareAsync(Target target)
    {
        var account = await _factory.CreateAccountAsync(
            "target",
            Ct,
            confirmed: target != Target.Unconfirmed,
            password: target == Target.GoogleOnly ? null : TestAccounts.Password,
            roles: target == Target.DeveloperOnly ? [Roles.Developer] : []);
        var now = _factory.Time.GetUtcNow();
        if (target == Target.GoogleOnly)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var db = scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
            (await users.AddLoginAsync((await users.FindByIdAsync(account.Id.ToString()))!, new UserLoginInfo("Google", Guid.NewGuid().ToString("N"), "Google")))
                .Succeeded.Should().BeTrue();
            await db.SaveChangesAsync(Ct);
        }

        if (target == Target.CommunityAdmin)
        {
            var community = await _factory.CreateCommunityAsync(Ct, "TargetAdmin");
            await _factory.AddMembershipAsync(community.Id, account.Id, CommunityRole.Admin, Ct);
        }

        await _factory.SaveAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == account.Id);
            switch (target)
            {
                case Target.LockedByAdmin:
                    user.LockByAdmin(now);
                    break;
                case Target.Disabled:
                    db.Entry(user).Property(u => u.Status).CurrentValue = AccountStatus.Disabled;
                    break;
                case Target.Banned:
                    db.Entry(user).Property(u => u.Status).CurrentValue = AccountStatus.Banned;
                    break;
                case Target.LockedOutByLogins:
                    db.Entry(user).Property(u => u.LockoutEnd).CurrentValue = now.AddMinutes(10);
                    db.Entry(user).Property(u => u.AccessFailedCount).CurrentValue = 4;
                    break;
                case Target.TermsPending:
                    db.Entry(user).Property(u => u.MustAcceptTerms).CurrentValue = true;
                    break;
                case Target.AlertsSuspended:
                    user.SuspendAlerts("5.1.1", now);
                    break;
                case Target.AwaitsTakeover:
                    db.Entry(user).Property(u => u.ImportedOn).CurrentValue = now;
                    break;
            }
        }, Ct);
        return account;
    }

    private Task<List<iPath.Domain.Mail.MailMessage>> MailRowsAsync(string recipient) =>
        _factory.WithDbContextAsync(db => db.MailMessages.AsNoTracking().Where(m => m.Recipient == recipient).ToListAsync(Ct));

    // PWSET1: with the system setting on, an imported account that was not taken over can be set; it then counts as taken over. The expired
    // one (disabled by the takeover window) stays disabled: only the reset link, which proves the address, or an admin reactivates.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetPassword_ImportedAwaitingTakeover_SettingOn_TakesTheAccountOver(bool expired)
    {
        var (admin, adminAccount) = await AdminAsync();
        var account = await PrepareAsync(Target.AwaitsTakeover);
        await _factory.SaveAsync(db =>
        {
            var user = db.Users.Single(u => u.Id == account.Id);
            db.Entry(user).Property(u => u.LegacyPasswordHash).CurrentValue = "wrapped-legacy-hash";
            if (expired)
            {
                db.Entry(user).Property(u => u.Status).CurrentValue = AccountStatus.Disabled;
            }
        }, Ct);
        await WithImportedSettingAsync(true);
        try
        {
            var now = _factory.Time.GetUtcNow();

            await SetAsync(admin, account.Id, Fake).ShouldBeAsync(HttpStatusCode.NoContent);

            var after = await _factory.FindUserAsync(account.Id, Ct);
            after.Should().BeEquivalentTo(new { LegacyPasswordHash = (string?)null, TakenOverOn = (DateTimeOffset?)now, MustChangePassword = false, Status = expired ? AccountStatus.Disabled : AccountStatus.Active });
            after.AwaitsTakeover.Should().BeFalse();
            var audit = await _factory.AuditOfAsync(account.Id, Ct);
            audit.Should().ContainSingle(e => e.Action == "TakenOver").Which.Payload.Should().Be("{\"Method\":\"AdminSet\"}");
            audit.Should().ContainSingle(e => e.Action == "PasswordChanged").Which.UserId.Should().Be(adminAccount.Id.ToString());
            using var browser = _factory.CreateBrowser();
            var login = await browser.LoginAsync(account.Email, Fake, Ct);
            if (expired)
            {
                await AccountTests.AssertProblemAsync(login, HttpStatusCode.Forbidden, "Account.Disabled");
            }
            else
            {
                login.StatusCode.Should().Be(HttpStatusCode.NoContent);
            }
        }
        finally
        {
            await WithImportedSettingAsync(false);
        }
    }

    // The setting does not lift the other refusals of R32.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SetPassword_SettingOn_BannedAndSystemAdminStillRefused()
    {
        var (admin, _) = await AdminAsync();
        var banned = await PrepareAsync(Target.Banned);
        var otherAdmin = await _factory.CreateAccountAsync("pwsetotheradmin", Ct, roles: [Roles.Admin]);
        await WithImportedSettingAsync(true);
        try
        {
            await AccountTests.AssertProblemAsync(await SetAsync(admin, banned.Id, Fake), HttpStatusCode.Conflict, "Account.PasswordSetBanned");
            await AccountTests.AssertProblemAsync(await SetAsync(admin, otherAdmin.Id, Fake), HttpStatusCode.Forbidden, "Account.AdminPasswordNotHere");
        }
        finally
        {
            await WithImportedSettingAsync(false);
        }
    }

    private Task WithImportedSettingAsync(bool on) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { AdminSetsImportedPasswords = on }, _factory.Time.GetUtcNow());
        },
        Ct);

    private Task WithReadOnlyAsync(bool on) => _factory.SaveAsync(
        db =>
        {
            var settings = db.SystemSettings.SingleOrDefault();
            if (settings is null)
            {
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on, ReadOnlyMessage = null }, _factory.Time.GetUtcNow());
        },
        Ct);

    private Task<(HttpClient Client, TestAccount Account)> AdminAsync() => _factory.SignedInClientAsync("setpwadmin", Ct, Roles.Admin);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteAdminSetPasswordTests(SqliteApiFactory factory) : AdminSetPasswordTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresAdminSetPasswordTests(PostgresApiFactory factory) : AdminSetPasswordTests(factory), IClassFixture<PostgresApiFactory>;
