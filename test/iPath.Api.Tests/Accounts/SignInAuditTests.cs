using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using iPath.Application.Accounts;
using iPath.Application.Audit;
using iPath.Domain.Accounts;
using iPath.Domain.Audit;
using iPath.Infrastructure.Accounts;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Accounts;

// SIGNIN1: sign-ins in the event log. Each completed sign-in writes exactly one "SignedIn" entry (the object type "SignIn", the account as user and
// object), a failed one for an account that exists writes "SignInFailed" with a reason code; the entry holds codes only, never what was typed, and
// the network address only while the system setting is on. Sign-ins are made from addresses of their own (X-Test-Peer), behind a trusted proxy
// where a test needs one.
public abstract class SignInAuditTests(ApiFactory factory)
{
    private const string Proxy = "10.250.0.1";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The entry holds exactly the fields the audit documents: with the setting off, no address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_Password_OneSignedInEntry_NoAddressWhileTheSettingIsOff()
    {
        await SetRecordAddressAsync(false);
        var account = await _factory.CreateAccountAsync("sipw", Ct);

        (await LoginAsync(Peer(), account.Email, account.Password)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var entry = (await EntriesAsync(account.Id)).Should().ContainSingle().Subject;
        (entry.Action, entry.ObjectType, entry.UserId).Should().Be((DomainEventMappings.SignedInAction, DomainEventMappings.SignInObjectType, account.Id.ToString()));
        PayloadOf(entry).ToJsonString().Should().Be("""{"Method":"Password"}""");
    }

    // A failed password of a known account: a reason code, no free text, whatever was typed stays out. An unknown identifier writes nothing at all.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_Failures_KnownAccountGetsAReasonCode_UnknownIdentifierWritesNothing()
    {
        await SetRecordAddressAsync(false);
        var account = await _factory.CreateAccountAsync("sifail", Ct);
        var banned = await _factory.CreateAccountAsync("sibanned", Ct);
        await _factory.MakeUnableToActAsync(banned.Id, UnableToAct.Banned);
        var adminLocked = await _factory.CreateAccountAsync("silocked", Ct);
        await _factory.MakeUnableToActAsync(adminLocked.Id, UnableToAct.Locked);
        const string typedPassword = "Typed-wrong-7Zq";
        var unknown = $"nobody-{Guid.NewGuid():N}@example.test";
        var before = await CountAsync();

        await LoginAsync(Peer(), account.Email, typedPassword);
        await LoginAsync(Peer(), banned.Email, banned.Password);
        await LoginAsync(Peer(), adminLocked.Email, adminLocked.Password);
        await LoginAsync(Peer(), unknown, typedPassword);
        await LoginAsync(Peer(), unknown.ToUpperInvariant(), null);

        (await EntriesAsync(account.Id)).Select(e => (e.Action, PayloadOf(e).ToJsonString())).Should().Equal((DomainEventMappings.SignInFailedAction, """{"Reason":"WrongPassword"}"""));
        (await EntriesAsync(banned.Id)).Select(e => PayloadOf(e).ToJsonString()).Should().Equal("""{"Reason":"Banned"}""");
        (await EntriesAsync(adminLocked.Id)).Select(e => PayloadOf(e).ToJsonString()).Should().Equal("""{"Reason":"LockedByAdmin"}""");
        (await CountAsync()).Should().Be(before + 3, "the unknown identifier wrote nothing");
        var leaks = await _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.Payload.Contains(typedPassword) || e.Payload.Contains("nobody-") || e.ObjectId.Contains("nobody-") || e.Action.Contains("nobody-"))
            .CountAsync(Ct));
        leaks.Should().Be(0, "what was typed is in no audit row");
    }

    // Google, OpenID Connect, the step with the proof after a required password change, an imported account's old password and pairing a device: each is one entry
    // with its own method.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task OtherPaths_EachWritesExactlyOneSignedInWithItsMethod()
    {
        await SetRecordAddressAsync(false);
        var google = await _factory.CreateAccountAsync("sig", Ct);
        var oidc = await _factory.CreateAccountAsync("sio", Ct);
        var reset = await _factory.CreateAccountAsync("sireset", Ct);
        var paired = await _factory.CreateAccountAsync("sipair", Ct);
        var legacyEmail = Mailpit.Recipient("silegacy");
        var legacyId = await CreateImportedAccountAsync(legacyEmail, TestAccounts.Password);

        using (var browser = _factory.CreateBrowser())
        {
            (await browser.ExternalSignInAsync(FakeExternalIdentity.For(google.Email), Ct)).StatusCode.Should().Be(HttpStatusCode.Redirect);
        }

        using (var browser = _factory.CreateBrowser())
        {
            await browser.ExternalSignInAsync(FakeExternalIdentity.For(oidc.Email, provider: LoginProviders.Oidc), Ct, provider: LoginProviders.Oidc);
        }

        using (var browser = _factory.CreateBrowser())
        {
            // The password the operator set: the login names the proof, the proof and a new password sign in.
            await using (var scope = _factory.Services.CreateAsyncScope())
            {
                var result = await scope.ServiceProvider.GetRequiredService<BreakGlass>().ResetPasswordAsync(reset.Email, "Operator-pass-1x", "ops", Ct);
                result.Outcome.Should().Be(BreakGlassOutcome.Done);
            }

            var refused = await browser.LoginAsync(reset.Email, "Operator-pass-1x", Ct);
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var proof = JsonNode.Parse(await refused.Content.ReadAsStringAsync(Ct))!["proof"]!.GetValue<string>();
            (await EntriesAsync(reset.Id)).Should().BeEmpty("a password change is still required: nothing completed");
            (await browser.PostAsJsonAsync("/api/account/password/legacy", new { userId = reset.Id, proof, newPassword = TestAccounts.OtherPassword }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        using (var browser = _factory.CreateBrowser())
        {
            (await browser.LoginAsync(legacyEmail, TestAccounts.Password, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        var (owner, _) = (await _factory.SignInAsync(paired, Ct), paired);
        var code = await owner.CreatePairingCodeAsync(Ct);
        using (var app = _factory.CreateAppClient())
        {
            (await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code, deviceName = "Test phone" }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await MethodsAsync(google.Id)).Should().Equal("Google");
        (await MethodsAsync(oidc.Id)).Should().Equal("Oidc");
        (await MethodsAsync(reset.Id)).Should().Equal("PasswordChangeProof");
        (await MethodsAsync(legacyId)).Should().Equal("LegacyPassword");
        (await MethodsAsync(paired.Id)).Should().BeEquivalentTo(["Password", "DevicePairing"]);
    }

    // Requests with a device token or an API token are no sign-ins, nor are the requests of a session that is already open.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TokenAndSessionRequests_WriteNothing()
    {
        var account = await _factory.CreateAccountAsync("sitoken", Ct);
        var token = await _factory.SeedApiTokenAsync(account.Id, TestApiTokens.AllScopes, Ct);
        var session = await _factory.SignInAsync(account, Ct);
        var device = await _factory.PairAsync(session, "Test phone", Ct);
        var before = await CountAsync();

        (await device.Client.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await token.Client.GetAsync("/api/account/me", Ct)).StatusCode.Should().NotBe(HttpStatusCode.InternalServerError);
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(TimeSpan.FromMinutes(3));
        (await session.GetAsync("/api/account/me", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await CountAsync()).Should().Be(before);
    }

    // The cap: five rows in a minute for one account, the fifth marked; the failures after it are not listed. A minute later it lists again.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_BurstOfFailures_CappedAtFiveRowsPerAccountPerMinute()
    {
        var account = await _factory.CreateAccountAsync("sicap", Ct);

        for (var i = 0; i < 9; i++)
        {
            await LoginAsync(Peer(), account.Email, "Wrong-password-9");
        }

        var rows = await EntriesAsync(account.Id);
        rows.Should().HaveCount(SignInAudit.FailureRowsPerMinute);
        rows.Count(e => PayloadOf(e)["Capped"] is not null).Should().Be(1, "only the last row of the cap carries the mark");

        _factory.Time.Advance(SignInAudit.CapWindow + TimeSpan.FromSeconds(1));
        await LoginAsync(Peer(), account.Email, "Wrong-password-9");

        (await EntriesAsync(account.Id)).Should().HaveCount(SignInAudit.FailureRowsPerMinute + 1);
    }

    // On: the address ASP.NET sees. Behind the trusted proxy that is the forwarded client; from anyone else a forged forwarded header counts for nothing.
    // Off again: nothing new is recorded, and what was written keeps its address.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_AddressSettingOn_RecordsTheAddressAsSeen_NotAForgedHeader_AndOffStopsIt()
    {
        var account = await _factory.CreateAccountAsync("siaddr", Ct);
        var behindProxy = $"198.51.100.{Interlocked.Increment(ref _peers) % 200 + 1}";
        var forger = $"203.0.113.{Interlocked.Increment(ref _peers) % 200 + 1}";

        await SetRecordAddressAsync(true);
        await LoginAsync(Proxy, account.Email, account.Password, forwardedFor: behindProxy);
        await LoginAsync(forger, account.Email, account.Password, forwardedFor: "192.0.2.99");
        await LoginAsync(forger, account.Email, "Wrong-password-9", forwardedFor: "192.0.2.99");
        await SetRecordAddressAsync(false);
        await LoginAsync(Proxy, account.Email, account.Password, forwardedFor: "198.51.100.250");

        var addresses = (await EntriesAsync(account.Id)).Select(e => (string?)PayloadOf(e)["Address"]).ToList();
        addresses.Should().BeEquivalentTo([behindProxy, forger, forger, null]);
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Payload.Contains("192.0.2.99") || e.Payload.Contains("198.51.100.250"), Ct))).Should().Be(0);
    }

    // The event log: the chip "Sign-ins" is the object type SignIn, its rows carry the codes (and the address only when it was recorded); the counts name the chip.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EventLog_SignInChip_ListsOnlySignInRows_WithTheirCodes()
    {
        var (admin, _) = await _factory.SignedInClientAsync("sielog", Ct, Roles.Admin);
        var account = await _factory.CreateAccountAsync("sielogacct", Ct);
        await SetRecordAddressAsync(true, admin);
        var peer = Peer();
        await LoginAsync(peer, account.Email, "Wrong-password-9");
        await LoginAsync(peer, account.Email, account.Password);

        var search = await admin.PostAsJsonAsync("/api/admin/events/search", new { objectType = DomainEventMappings.SignInObjectType, search = account.Id.ToString(), page = 1, pageSize = 25 }, Ct);
        var counts = await admin.PostAsJsonAsync("/api/admin/events/counts", new { search = account.Id.ToString() }, Ct);

        search.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = JsonNode.Parse(await search.Content.ReadAsStringAsync(Ct))!["items"]!.AsArray();
        items.Should().HaveCount(2);
        items.Select(i => i!["objectType"]!.GetValue<string>()).Should().AllBe(DomainEventMappings.SignInObjectType);
        var failed = items.Single(i => i!["action"]!.GetValue<string>() == DomainEventMappings.SignInFailedAction)!["signIn"]!;
        (failed["reason"]!.GetValue<string>(), failed["address"]!.GetValue<string>()).Should().Be(("WrongPassword", peer));
        var ok = items.Single(i => i!["action"]!.GetValue<string>() == DomainEventMappings.SignedInAction)!["signIn"]!;
        ok["method"]!.GetValue<string>().Should().Be("Password");
        ok.AsObject().ContainsKey("twoFactor").Should().BeFalse("there is no second-factor flag any more");
        JsonNode.Parse(await counts.Content.ReadAsStringAsync(Ct))!["byObjectType"]![DomainEventMappings.SignInObjectType]!.GetValue<int>().Should().Be(2);
        await SetRecordAddressAsync(false, admin);
    }

    // A wrong code at the second step of an admin's session is a failed sign-in for that account (reason TwoFactor); a code that works writes nothing.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TwoFactorVerify_WrongCode_SignInFailedWithReasonTwoFactor_RightCodeWritesNothing()
    {
        var (first, account) = await _factory.SignedInClientAsync("sitfa", Ct, Roles.Admin);
        var setup = (await (await first.PostAsJsonAsync("/api/account/two-factor/setup", new { password = TestAccounts.Password }, Ct)).Content.ReadFromJsonAsync<TwoFactorSetupDto>(Ct))!;
        var step = Totp.StepOf(_factory.Time.GetUtcNow());
        (await first.PostAsJsonAsync("/api/account/two-factor/confirm", new { code = Totp.CodeOf(setup.Secret, step) }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await _factory.SignInAsync(account, Ct);
        var signedIn = (await EntriesAsync(account.Id)).Count;

        var wrong = await second.PostAsJsonAsync("/api/account/two-factor/verify", new { code = Totp.CodeOf(setup.Secret, step + 10) }, Ct);
        _factory.Time.Advance(TimeSpan.FromSeconds(61));
        var right = await second.PostAsJsonAsync("/api/account/two-factor/verify", new { code = Totp.CodeOf(setup.Secret, Totp.StepOf(_factory.Time.GetUtcNow())) }, Ct);

        wrong.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        right.StatusCode.Should().Be(HttpStatusCode.OK);
        var rows = await EntriesAsync(account.Id);
        rows.Should().HaveCount(signedIn + 1);
        PayloadOf(rows.Single(e => e.Action == DomainEventMappings.SignInFailedAction)).ToJsonString().Should().Be("""{"Reason":"TwoFactor"}""");
    }

    // The automatic lockout after repeated wrong passwords is its own reason, not the administrator's lock.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Login_AfterTheLockout_ReasonIsLockedOut()
    {
        var account = await _factory.CreateAccountAsync("silockout", Ct);
        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(Peer(), account.Email, "Wrong-password-9");
        }

        _factory.Time.Advance(SignInAudit.CapWindow + TimeSpan.FromSeconds(1));
        await LoginAsync(Peer(), account.Email, account.Password);

        var reasons = (await EntriesAsync(account.Id)).Select(e => (string?)PayloadOf(e)["Reason"]).ToList();
        reasons.Should().Contain("LockedOut").And.NotContain("LockedByAdmin");
    }

    // The cap's count must be able to use the audit table's index (ObjectType, ObjectId): without the object type it scans the whole table, and only for accounts that exist.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FailureCount_Query_FiltersOnTheObjectTypeOfTheIndex()
    {
        var sql = await _factory.WithDbContextAsync(db =>
            Task.FromResult(SignInAudit.FailuresSince(db.AuditLog, Guid.NewGuid().ToString(), DateTimeOffset.UnixEpoch).ToQueryString()));

        sql.Should().MatchRegex("(?i)object_?type").And.MatchRegex("(?i)object_?id");
    }

    // A failed write of a failure entry never changes the answer: the second-step refusal and the redirect of a refused external sign-in are the ones they are
    // without the entry, nothing is written, and the log line names the account only. (The password login writes its entry in the transaction of the failed count.)
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task FailureEntryWriteFails_AnswerUnchanged_OnlyTheAccountIdIsLogged()
    {
        var failer = ((Factory)_factory).Failer;
        var (first, admin) = await _factory.SignedInClientAsync("sifailtfa", Ct, Roles.Admin);
        var setup = (await (await first.PostAsJsonAsync("/api/account/two-factor/setup", new { password = TestAccounts.Password }, Ct)).Content.ReadFromJsonAsync<TwoFactorSetupDto>(Ct))!;
        var step = Totp.StepOf(_factory.Time.GetUtcNow());
        (await first.PostAsJsonAsync("/api/account/two-factor/confirm", new { code = Totp.CodeOf(setup.Secret, step) }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await _factory.SignInAsync(admin, Ct);
        var banned = await _factory.CreateAccountAsync("sifailbanned", Ct);
        await _factory.MakeUnableToActAsync(banned.Id, UnableToAct.Banned);
        var before = await CountAsync();
        var logsBefore = _factory.Logs.Events.Count;

        failer.On = true;
        HttpResponseMessage wrong, external;
        try
        {
            wrong = await second.PostAsJsonAsync("/api/account/two-factor/verify", new { code = Totp.CodeOf(setup.Secret, step + 10) }, Ct);
            using var browser = _factory.CreateBrowser();
            external = await browser.ExternalSignInAsync(FakeExternalIdentity.For(banned.Email), Ct);
        }
        finally
        {
            failer.On = false;
        }

        await AccountTests.AssertProblemAsync(wrong, HttpStatusCode.Forbidden, "Admin.TwoFactorCodeInvalid");
        external.StatusCode.Should().Be(HttpStatusCode.Redirect);
        external.Headers.Location!.ToString().Should().Be($"/login?error={Uri.EscapeDataString(AccountErrors.Banned.Code)}");
        (await CountAsync()).Should().Be(before, "the entries could not be written");
        var warnings = _factory.Logs.Events.Skip(logsBefore).Select(Infrastructure.LogCapture.FullText).Where(t => t.Contains("failure entry", StringComparison.Ordinal)).ToList();
        warnings.Should().HaveCount(2).And.OnlyContain(t => t.Contains("InvalidOperationException") && !t.Contains("Simulated") && !t.Contains(banned.Email));
        warnings.Should().Contain(t => t.Contains(banned.Id.ToString()));
    }

    private static int _peers;

    private static string Peer()
    {
        var n = Interlocked.Increment(ref _peers);
        return $"10.{(n >> 16) & 255 | 128}.{(n >> 8) & 255}.{n & 255}";
    }

    private async Task<HttpResponseMessage> LoginAsync(string peer, string identifier, string? password, string? forwardedFor = null)
    {
        using var browser = _factory.CreateBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/account/login") { Content = JsonContent.Create(new { identifier, password }) };
        request.Headers.Add(TestPeerStartupFilter.Header, peer);
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }

        return await browser.SendAsync(request, Ct);
    }

    private async Task SetRecordAddressAsync(bool value, HttpClient? admin = null)
    {
        admin ??= (await _factory.SignedInClientAsync("sisetting", Ct, Roles.Admin)).Client;
        var current = JsonNode.Parse(await admin.GetStringAsync("/api/admin/settings", Ct))!.AsObject();
        current["recordSignInAddress"] = value;
        (await admin.PutAsJsonAsync("/api/admin/settings", current, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // The admin and the test-made accounts' own sign-ins are in the table too, so a test reads the entries of the account it made.
    private Task<List<AuditLogEntry>> EntriesAsync(Guid accountId) =>
        _factory.WithDbContextAsync(db => db.AuditLog
            .Where(e => e.ObjectType == DomainEventMappings.SignInObjectType && e.ObjectId == accountId.ToString())
            .OrderBy(e => e.OccurredOn).ThenBy(e => e.Id)
            .ToListAsync(Ct));

    private async Task<List<string>> MethodsAsync(Guid accountId) =>
        (await EntriesAsync(accountId)).Where(e => e.Action == DomainEventMappings.SignedInAction).Select(e => PayloadOf(e)["Method"]!.GetValue<string>()).ToList();

    private Task<int> CountAsync() =>
        _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.ObjectType == DomainEventMappings.SignInObjectType, Ct));

    private static JsonObject PayloadOf(AuditLogEntry entry) => JsonNode.Parse(entry.Payload)!.AsObject();

    // An account of the legacy import, as the import leaves it: the old password wrapped, nothing taken over yet.
    private async Task<Guid> CreateImportedAccountAsync(string email, string password)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<iPath.Infrastructure.Persistence.AppDbContext>();
        var id = Guid.CreateVersion7();
        var user = User.Import(id, TestAccounts.NewUserName("silegacy"), email, true, AccountStatus.Active, null, LegacyPassword.Wrap(users.PasswordHasher, LegacyPassword.Md5Hex(password)), _factory.Time.GetUtcNow());
        (await users.CreateAsync(user)).Succeeded.Should().BeTrue();
        (await users.AddToRoleAsync(user, Roles.User)).Succeeded.Should().BeTrue();
        db.UserProfiles.Add(UserProfile.Create(id, "Old", "Person").Value);
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }

    // A test switches it on to make the write of a "SignInFailed" entry fail, as a locked database would.
    public sealed class SignInEntryFailer : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public volatile bool On;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (On && eventData.Context!.ChangeTracker.Entries<AuditLogEntry>().Any(e => e.State == EntityState.Added && e.Entity.Action == DomainEventMappings.SignInFailedAction))
            {
                throw new InvalidOperationException("Simulated failure of the entry write");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    public abstract class Factory : ApiFactory
    {
        public SignInEntryFailer Failer { get; } = new();

        protected Factory(TestBackend backend)
            : base(backend, ownsBackend: true)
        {
            TrustedProxy = Proxy;
            ExtraServices = services => services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>(Failer);
        }
    }
}

public sealed class SqliteSignInAuditTests(SqliteSignInAuditTests.SqliteFactory factory) : SignInAuditTests(factory), IClassFixture<SqliteSignInAuditTests.SqliteFactory>
{
    public sealed class SqliteFactory() : Factory(new TestBackend(new SqliteTestDatabase()));
}

public sealed class PostgresSignInAuditTests(PostgresSignInAuditTests.PostgresFactory factory) : SignInAuditTests(factory), IClassFixture<PostgresSignInAuditTests.PostgresFactory>
{
    public sealed class PostgresFactory() : Factory(new TestBackend(new PostgresTestDatabase()));
}
