using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Devices;
using Microsoft.EntityFrameworkCore;

namespace iPath.Api.Tests.Devices;

// MOB1: pairing a device (code create and redeem), the list and the removal, the limit, the mail. The bearer scheme itself is in DeviceBearerTests.
public abstract class DeviceTests(ApiFactory factory)
{
    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pairing_CreateThenRedeem_ReturnsTheTokenOnceAndStoresOnlyItsHash()
    {
        var (browser, account) = await _factory.SignedInClientAsync("pair-ok", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        using var app = _factory.CreateAppClient();

        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code, deviceName = "Dr. Meier's phone" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var paired = (await response.Content.ReadFromJsonAsync<PairedDeviceDto>(Ct))!;
        paired.Token.Should().StartWith("ipd_").And.HaveLength(47);
        paired.DisplayName.Should().Be("Test Person");
        var stored = await _factory.FindDeviceAsync(paired.DeviceId, Ct);
        stored.AccountId.Should().Be(account.Id);
        stored.Name.Should().Be("Dr. Meier's phone");
        stored.PairedOn.Should().Be(_factory.Time.GetUtcNow());
        stored.LastUsedOn.Should().BeNull();
        stored.TokenHash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(paired.Token))));
        stored.TokenHash.Should().NotContain(paired.Token);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Code_Created_HasTheAgreedShapeAndIsNeverCached()
    {
        var (browser, _) = await _factory.SignedInClientAsync("code-shape", Ct);

        var response = await browser.PostAsync("/api/devices/pairing-codes", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var code = (await response.Content.ReadFromJsonAsync<PairingCodeDto>(Ct))!;
        code.Code.Should().MatchRegex("^[A-HJ-NP-Z2-9]{8}$");
        code.ExpiresOn.Should().Be(_factory.Time.GetUtcNow() + TimeSpan.FromMinutes(5));
        code.ExpiresInSeconds.Should().Be(300);
        code.Server.Should().Be("https://ipath.example.test");
        code.PairingUri.Should().Be($"ipath://pair?server={Uri.EscapeDataString("https://ipath.example.test")}&code={code.Code}");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Code_NewOneForTheSameAccount_ReplacesTheOldOne()
    {
        var (browser, _) = await _factory.SignedInClientAsync("code-replace", Ct);
        var first = await browser.CreatePairingCodeAsync(Ct);
        var second = await browser.CreatePairingCodeAsync(Ct);
        using var app = _factory.CreateAppClient();

        (await app.PostAsJsonAsync("/api/devices/pair", new { code = first.Code }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await app.PostAsJsonAsync("/api/devices/pair", new { code = second.Code }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Code_CreatedAnonymously_401AndNoDevice()
    {
        using var anonymous = _factory.CreateBrowser();

        var response = await anonymous.PostAsync("/api/devices/pairing-codes", null, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Wrong, used and expired codes give one answer, so the answer tells nothing about which of the three it was.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_WrongUsedAndExpiredCode_SameAnswer()
    {
        var (browser, account) = await _factory.SignedInClientAsync("redeem-uniform", Ct);
        using var app = _factory.CreateAppClient();
        var used = await browser.CreatePairingCodeAsync(Ct);
        (await app.PostAsJsonAsync("/api/devices/pair", new { code = used.Code }, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var expired = await browser.CreatePairingCodeAsync(Ct);
        _factory.Time.Advance(TimeSpan.FromMinutes(5));

        var wrong = await app.PostAsJsonAsync("/api/devices/pair", new { code = "ZZZZZZZZ" }, Ct);
        var again = await app.PostAsJsonAsync("/api/devices/pair", new { code = used.Code }, Ct);
        var late = await app.PostAsJsonAsync("/api/devices/pair", new { code = expired.Code }, Ct);
        var malformed = await app.PostAsJsonAsync("/api/devices/pair", new { code = "short" }, Ct);

        await AccountTests.AssertProblemAsync(wrong, HttpStatusCode.BadRequest, "Pairing.CodeInvalid");
        await AccountTests.AssertSameAnswerAsync(again, wrong);
        await AccountTests.AssertSameAnswerAsync(late, wrong);
        await AccountTests.AssertSameAnswerAsync(malformed, wrong);
        (await _factory.WithDbContextAsync(db => db.Devices.CountAsync(d => d.AccountId == account.Id, Ct))).Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_JustBeforeExpiry_StillWorks_SpacesAndCaseDoNotMatter()
    {
        var (browser, _) = await _factory.SignedInClientAsync("redeem-edge", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        using var app = _factory.CreateAppClient();
        _factory.Time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        var typed = $"{code.Code[..4].ToLowerInvariant()} - {code.Code[4..]}";

        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = typed }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_TheSameCodeAtOnce_OneDeviceIsPaired()
    {
        var (browser, account) = await _factory.SignedInClientAsync("redeem-race", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var app = _factory.CreateAppClient();
            return (await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code }, Ct)).StatusCode;
        }));

        answers.Count(s => s == HttpStatusCode.OK).Should().Be(1);
        answers.Count(s => s == HttpStatusCode.BadRequest).Should().Be(7);
        (await _factory.WithDbContextAsync(db => db.Devices.CountAsync(d => d.AccountId == account.Id, Ct))).Should().Be(1);
    }

    // The code was made by someone who can act; it is no proof for an account that cannot (a ban after the code was shown).
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData(UnableToAct.Banned)]
    [InlineData(UnableToAct.Locked)]
    [InlineData(UnableToAct.Disabled)]
    public async Task Redeem_CreatorCannotActAnymore_SameAnswerAsAWrongCode(UnableToAct state)
    {
        var (browser, account) = await _factory.SignedInClientAsync("redeem-blocked", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        await _factory.MakeUnableToActAsync(account.Id, state);
        using var app = _factory.CreateAppClient();

        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code }, Ct);

        await AccountTests.AssertSameAnswerAsync(response, await app.PostAsJsonAsync("/api/devices/pair", new { code = "ZZZZZZZZ" }, Ct));
        (await _factory.WithDbContextAsync(db => db.Devices.CountAsync(d => d.AccountId == account.Id, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_DeviceName_IsCleanedAndCapped()
    {
        var (browser, _) = await _factory.SignedInClientAsync("redeem-name", Ct);
        var long80 = new string('x', 80);
        var cases = new[] { ("  Pixel‮ 8\n ", "Pixel 8"), (long80, new string('x', 60)), ("   ", "Mobile device"), (new string('x', 59) + "\U0001F600tail", new string('x', 59)) };

        foreach (var (given, expected) in cases)
        {
            var device = await RedeemAsync(await browser.CreatePairingCodeAsync(Ct), given);

            (await _factory.FindDeviceAsync(device.DeviceId, Ct)).Name.Should().Be(expected);
        }
    }

    // The app's origin (a web view) may call the pairing endpoint without a cookie; no other origin, and never with a cookie.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_Origin_OnlyTheAppsOriginAndOnlyWithoutACookie()
    {
        var (browser, _) = await _factory.SignedInClientAsync("redeem-origin", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        using var foreign = _factory.CreateAppClient();
        foreign.DefaultRequestHeaders.Remove("Origin");
        foreign.DefaultRequestHeaders.Add("Origin", "https://evil.example");

        var fromForeign = await foreign.PostAsJsonAsync("/api/devices/pair", new { code = code.Code }, Ct);
        var withCookie = await SendFromBrowserWithOriginAsync(browser, code.Code);

        await AccountTests.AssertProblemAsync(fromForeign, HttpStatusCode.Forbidden, "Request.CrossOrigin");
        await AccountTests.AssertProblemAsync(withCookie, HttpStatusCode.Forbidden, "Request.CrossOrigin");
        (await RedeemAsync(code, "Phone")).Token.Should().NotBeEmpty("the code was not used up by the refused calls");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Redeem_OtherSitesOriginWithABearerToken_StillRefused()
    {
        var (browser, account) = await _factory.SignedInClientAsync("bearer-origin", Ct);
        var device = await _factory.PairAsync(browser, "Phone", Ct);
        using var foreign = _factory.CreateAppClient(device.Token);
        foreign.DefaultRequestHeaders.Remove("Origin");
        foreign.DefaultRequestHeaders.Add("Origin", "https://evil.example");

        var response = await foreign.PostAsJsonAsync($"/api/cases/{Guid.NewGuid()}/comments", new { text = "x" }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Forbidden, "Request.CrossOrigin");
        account.Id.Should().NotBeEmpty();
    }

    // The limit counts active devices: a removed one and one unused for too long do not count. Refused at create and again at redeem.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limit_FiveActiveDevices_RefusesANewCode_RemovedAndExpiredOnesDoNotCount()
    {
        var (browser, account) = await _factory.SignedInClientAsync("limit-create", Ct);
        for (var i = 0; i < 3; i++)
        {
            await _factory.SeedDeviceAsync(account.Id, $"Phone {i}", Ct);
        }

        await _factory.SeedDeviceAsync(account.Id, "Removed", Ct, removed: true);
        await _factory.SeedDeviceAsync(account.Id, "Old", Ct, pairedOn: _factory.Time.GetUtcNow() - TimeSpan.FromDays(91));
        var fourth = await _factory.SeedDeviceAsync(account.Id, "Phone 3", Ct);
        await browser.CreatePairingCodeAsync(Ct);
        await _factory.SeedDeviceAsync(account.Id, "Phone 4", Ct);

        var refused = await browser.PostAsync("/api/devices/pairing-codes", null, Ct);

        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Conflict, "Device.LimitReached");
        (await refused.Content.ReadAsStringAsync(Ct)).Should().Contain("limit of 5").And.Contain("Remove a device");
        (await browser.DeleteAsync($"/api/devices/{fourth.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.PostAsync("/api/devices/pairing-codes", null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Limit_ReachedAfterTheCodeWasMade_RefusedAtRedeemAndNothingStored()
    {
        var (browser, account) = await _factory.SignedInClientAsync("limit-redeem", Ct);
        for (var i = 0; i < 4; i++)
        {
            await _factory.SeedDeviceAsync(account.Id, $"Phone {i}", Ct);
        }

        var code = await browser.CreatePairingCodeAsync(Ct);
        await _factory.SeedDeviceAsync(account.Id, "Phone 4", Ct);
        using var app = _factory.CreateAppClient();

        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code }, Ct);

        await AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Device.LimitReached");
        (await _factory.WithDbContextAsync(db => db.Devices.CountAsync(d => d.AccountId == account.Id, Ct))).Should().Be(5);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task List_ShowsOnlyTheCallersOwnDevices_AndRemoveOnlyTheirOwn()
    {
        var (browser, account) = await _factory.SignedInClientAsync("list-own", Ct);
        var (otherBrowser, other) = await _factory.SignedInClientAsync("list-other", Ct);
        var mine = await _factory.SeedDeviceAsync(account.Id, "Mine", Ct);
        var removed = await _factory.SeedDeviceAsync(account.Id, "Gone", Ct, removed: true);
        var theirs = await _factory.SeedDeviceAsync(other.Id, "Theirs", Ct);

        var list = await browser.GetFromJsonAsync<List<DeviceDto>>("/api/devices", Ct);

        list.Should().ContainSingle().Which.Should().BeEquivalentTo(new { mine.Id, Name = "Mine", Expired = false });
        (await browser.DeleteAsync($"/api/devices/{theirs.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await browser.DeleteAsync($"/api/devices/{removed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _factory.FindDeviceAsync(theirs.Id, Ct)).RemovedOn.Should().BeNull();
        (await otherBrowser.GetFromJsonAsync<List<DeviceDto>>("/api/devices", Ct))!.Single().Id.Should().Be(theirs.Id);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PairingAndRemoval_AreAudited_WithoutAnyToken()
    {
        var (browser, account) = await _factory.SignedInClientAsync("audit", Ct);
        var device = await _factory.PairAsync(browser, "Audited phone", Ct);
        (await browser.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var entries = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.ObjectType == "Device" && e.ObjectId == device.Id.ToString()).OrderBy(e => e.Id).ToListAsync(Ct));

        entries.Select(e => e.Action).Should().BeEquivalentTo("Paired", "Removed");
        entries.Should().OnlyContain(e => e.Payload.Contains(account.Id.ToString()) && e.Payload.Contains("Audited phone") && !e.Payload.Contains(device.Token));
        (await _factory.FindDeviceAsync(device.Id, Ct)).RemovedOn.Should().Be(_factory.Time.GetUtcNow());
    }

    // The mail says what was paired, when, and where to remove it; it holds neither the token nor the code.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pairing_MailsTheAccount_WithoutTokenOrCode()
    {
        var (browser, account) = await _factory.SignedInClientAsync("pair-mail", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        var pairedAt = _factory.Time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC";
        var paired = await RedeemAsync(code, "Mail test phone");

        var mail = await _factory.ReceivedMailAsync(account.Email, 1, "A device was paired with your iPath account", Ct);

        mail.Text.Should().Contain("Mail test phone").And.Contain("https://ipath.example.test/account/devices").And.Contain(pairedAt);
        (mail.Text + mail.HTML + mail.Subject).Should().NotContain(paired.Token).And.NotContain(code.Code);
    }

    // Verbose logging of everything (the test host), through pairing, use, refusals and removal: neither the code nor a token (right or wrong) is in any log.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Logs_PairingUseRefusalAndRemoval_NeverHoldACodeOrAToken()
    {
        const string WrongToken = "ipd_wrong-token-for-the-log-test";
        var before = _factory.Logs.Events.Count;
        var (browser, _) = await _factory.SignedInClientAsync("logs", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        using var app = _factory.CreateAppClient();
        (await app.PostAsJsonAsync("/api/devices/pair", new { code = "ZZZZZZZZ" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var paired = await RedeemAsync(code, "Logged phone");
        using var device = _factory.CreateAppClient(paired.Token);
        using var wrong = _factory.CreateAppClient(WrongToken);
        await device.GetAsync("/api/groups", Ct);
        await device.GetAsync("/api/admin/settings", Ct);
        await device.PostAsJsonAsync("/api/account/logout", new { }, Ct);
        await wrong.GetAsync("/api/groups", Ct);
        await wrong.GetAsync("/api/admin/settings", Ct);
        await browser.DeleteAsync($"/api/devices/{paired.DeviceId}", Ct);
        await device.GetAsync("/api/groups", Ct);

        var text = string.Join('\n', _factory.Logs.Events.Skip(before).Select(LogCapture.FullText));

        text.Should().NotBeEmpty();
        text.Should().NotContain(paired.Token).And.NotContain(code.Code).And.NotContain(WrongToken);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pairing_ARefusedRedeem_SendsNoMail()
    {
        var (browser, account) = await _factory.SignedInClientAsync("pair-nomail", Ct);
        for (var i = 0; i < 5; i++)
        {
            await _factory.SeedDeviceAsync(account.Id, $"Phone {i}", Ct);
        }

        using var app = _factory.CreateAppClient();
        (await app.PostAsJsonAsync("/api/devices/pair", new { code = "ZZZZZZZZ" }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == account.Email && m.TemplateName == "DevicePaired", Ct))).Should().Be(0);
    }

    // Read-only mode (S1): creating a code and pairing are writes and stay blocked; removing a device is a security action that ends access, so it stays allowed.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadOnly_CreateAndRedeemAreBlocked_RemovingADeviceStaysAllowed()
    {
        var (browser, account) = await _factory.SignedInClientAsync("readonly", Ct);
        var code = await browser.CreatePairingCodeAsync(Ct);
        var device = await _factory.SeedDeviceAsync(account.Id, "To remove", Ct);
        using var app = _factory.CreateAppClient();
        await SetReadOnlyAsync(true);
        try
        {
            await AccountTests.AssertProblemAsync(await browser.PostAsync("/api/devices/pairing-codes", null, Ct), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            await AccountTests.AssertProblemAsync(await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code }, Ct), HttpStatusCode.ServiceUnavailable, "System.ReadOnly");
            (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

            (await browser.DeleteAsync($"/api/devices/{device.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

            (await device.Client.GetAsync("/api/groups", Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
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

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Version_Anonymous_AnswersTheTwoOlderFieldsAndTheBuild()
    {
        using var app = _factory.CreateAppClient();

        var response = await app.GetAsync("/api/version", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<Dictionary<string, string?>>(Ct);
        json!.Keys.Should().BeEquivalentTo("apiVersion", "minimumAppVersion", "commit", "builtOn");
        json["minimumAppVersion"].Should().Be("0");
        json["apiVersion"].Should().NotContain("+");
    }

    // The preflight of the app's web view: its origin, the two headers, no credentials; another origin gets no CORS headers at all.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cors_Preflight_AppOriginOnly_NoCredentialsAndOnlyTheNeededHeaders()
    {
        using var client = _factory.CreateAppClient();
        client.DefaultRequestHeaders.Remove("Origin");

        var allowed = await PreflightAsync(client, TestDevices.AppOrigin, "authorization,content-type,range");
        var foreign = await PreflightAsync(client, "https://evil.example", "authorization");
        var extraHeader = await PreflightAsync(client, TestDevices.AppOrigin, "x-custom");

        allowed.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(TestDevices.AppOrigin);
        allowed.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
        allowed.Headers.GetValues("Access-Control-Allow-Headers").Single().ToLowerInvariant().Should().Contain("authorization").And.Contain("content-type").And.Contain("range").And.NotContain("*");
        foreign.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        extraHeader.Headers.GetValues("Access-Control-Allow-Headers").Single().ToLowerInvariant().Should().NotContain("x-custom", "a header the app does not need is not allowed");
    }

    // MOB2: the page may read what the viewer and the stream's back-off need (a pyramid TIFF is read by range; a cross-origin page sees no other response header).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Cors_ActualRequestFromTheAppOrigin_ExposesTheRangeAndRetryHeaders()
    {
        using var client = _factory.CreateAppClient();

        var response = await client.GetAsync("/api/version", Ct);

        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(TestDevices.AppOrigin);
        response.Headers.GetValues("Access-Control-Expose-Headers").Single().ToLowerInvariant().Should().Contain("content-range").And.Contain("accept-ranges").And.Contain("retry-after");
    }

    private static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string origin, string headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/groups");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> SendFromBrowserWithOriginAsync(HttpClient browser, string code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/devices/pair") { Content = JsonContent.Create(new { code }) };
        request.Headers.Add("Origin", TestDevices.AppOrigin);
        return await browser.SendAsync(request, Ct);
    }

    private async Task<PairedDeviceDto> RedeemAsync(PairingCodeDto code, string name)
    {
        using var app = _factory.CreateAppClient();
        var response = await app.PostAsJsonAsync("/api/devices/pair", new { code = code.Code, deviceName = name }, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PairedDeviceDto>(Ct))!;
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteDeviceTests(SqliteApiFactory factory) : DeviceTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresDeviceTests(PostgresApiFactory factory) : DeviceTests(factory), IClassFixture<PostgresApiFactory>;
