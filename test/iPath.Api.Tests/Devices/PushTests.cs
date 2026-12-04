using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Api.Tests.Accounts;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.Devices;
using iPath.Application.Push;
using iPath.Domain.Communities;
using iPath.Domain.Notifications;
using iPath.Infrastructure.Push;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.Devices;

// PUSH1: optional push with the app closed. Off until an admin switches it on and enters the key; then a bell row that committed becomes one content-free data push per
// active phone of its owner. The sender is a fake in every host (FakePushSender): a real push is never sent from a test, and the real client's handler refuses everything.
// Break checks done by hand: send without looking at the switch (the "off" test turns red); put the title into the message (the payload test turns red); skip the device
// filter (the removed/locked/expired test turns red); let the sender's exception through (the failing-sender test turns red); return the key in a read (the key test turns red).
public abstract class PushTests(ApiFactory factory)
{
    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;
    private const string Project = "ipath-push-test";
    private const string FcmToken = "fcm-token-AAAA1111:BBBB2222_cccc-3333-dddd4444";

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PushDispatcher Dispatcher => _factory.Services.GetRequiredService<PushDispatcher>();

    // A service-account key as Google issues one (made here, never a real key).
    private static readonly string KeyJson = NewKeyJson();

    internal static string NewKeyJson(string email = "push-test@ipath-push-test.iam.gserviceaccount.com")
    {
        using var rsa = RSA.Create(2048);
        return JsonSerializer.Serialize(new
        {
            type = "service_account",
            project_id = Project,
            private_key_id = "0123456789abcdef",
            private_key = rsa.ExportPkcs8PrivateKeyPem(),
            client_email = email,
            token_uri = "https://evil.example.org/token",
        });
    }

    // The part of the key that must never show up anywhere: a stretch of the PEM body.
    private static string KeyMarker => JsonNode.Parse(KeyJson)!["private_key"]!.GetValue<string>().Split('\n')[3];

    private async Task<HttpClient> AdminAsync() => (await _factory.SignedInClientAsync("push-admin", Ct, Roles.Admin)).Client;

    private static async Task<PushSettingsDto> ReadAsync(HttpClient admin) => (await admin.GetFromJsonAsync<PushSettingsDto>("/api/admin/push", JsonOptions, Ct))!;

    private static async Task<HttpResponseMessage> SaveAsync(HttpClient admin, bool enabled, string? projectId, string? key = null, bool clear = false, string? version = null) =>
        await admin.PutAsJsonAsync("/api/admin/push", new { version = version ?? (await ReadAsync(admin)).Version, enabled, projectId, serviceAccountKey = key, clearKey = clear }, Ct);

    // Every test starts with push off, nothing saved, a catalog that has read it and a sender that has sent nothing.
    private async Task ResetAsync()
    {
        await _factory.SaveAsync(db => db.SystemSettings.SingleOrDefault()?.UpdatePush(new PushValues(false, null), null, true, _factory.Time.GetUtcNow()), Ct);
        _factory.Services.GetRequiredService<IPushStatus>().Invalidate();
        _factory.Push.Reset();
    }

    private async Task SwitchOnAsync()
    {
        var admin = await AdminAsync();
        var saved = await SaveAsync(admin, true, Project, KeyJson);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
    }

    private sealed record Phone(TestAccount Account, HttpClient Browser, TestDevice Device);

    private async Task<Phone> PhoneAsync(string prefix)
    {
        var (browser, account) = await _factory.SignedInClientAsync(prefix, Ct);
        return new Phone(account, browser, await _factory.PairAsync(browser, "Phone", Ct));
    }

    private static Task<HttpResponseMessage> PutTokenAsync(HttpClient client, string? token) => client.PutAsJsonAsync("/api/devices/self/push-token", new { token }, Ct);

    private async Task<string?> StoredTokenAsync(Guid deviceId) => (await _factory.FindDeviceAsync(deviceId, Ct)).PushToken;

    private async Task<Phone> PhoneWithTokenAsync(string prefix, string token)
    {
        var phone = await PhoneAsync(prefix);
        (await PutTokenAsync(phone.Device.Client, token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return phone;
    }

    private static string NewToken(string prefix) => $"{prefix}-{Guid.NewGuid():N}:{Guid.NewGuid():N}";

    // A bell row written the way the handlers write it; the push work runs apart from the save, so wait for it.
    private async Task<Guid> CaseIdAsync()
    {
        var community = await _factory.CreateCommunityAsync(Ct, "Push case");
        var group = await _factory.CreateGroupAsync(community.Id, iPath.Domain.Groups.GroupMembershipMode.Inherit, Ct);
        var owner = await _factory.CreateAccountAsync("push-case", Ct);
        return (await _factory.CreateCaseAsync(group.Id, owner.Id, iPath.Domain.Cases.CaseState.Published, Ct)).Id;
    }

    private async Task<Notification> BellRowAsync(Guid ownerId, NotificationKind kind = NotificationKind.CaseNew)
    {
        var now = _factory.Time.GetUtcNow();
        var caseId = await CaseIdAsync();
        var row = kind == NotificationKind.CaseNew
            ? Notification.CaseNew(Guid.CreateVersion7(now), ownerId, ownerId, caseId, now)
            : Notification.TaskEvent(Guid.CreateVersion7(now), kind, ownerId, null, caseId, now);
        await _factory.SaveAsync(db => db.Notifications.Add(row), Ct);
        await Dispatcher.IdleAsync();
        return row;
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Off_ByDefault_NoTokenStored_NoSend_NothingBreaks()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        (await ReadAsync(admin)).Should().BeEquivalentTo(new { Enabled = false, KeySet = false, State = "Off" });
        var phone = await PhoneAsync("push-off");

        var refused = await PutTokenAsync(phone.Device.Client, FcmToken);
        await AccountTests.AssertProblemAsync(refused, HttpStatusCode.Conflict, "Push.Off");
        (await StoredTokenAsync(phone.Device.Id)).Should().BeNull("nothing is stored while push is off");
        (await phone.Device.Client.GetFromJsonAsync<DeviceDto>("/api/devices/self", JsonOptions, Ct))!.PushOn.Should().BeFalse();

        // Clearing is always fine, and a bell row is written as before without a single call.
        (await phone.Device.Client.DeleteAsync("/api/devices/self/push-token", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var row = await BellRowAsync(phone.Account.Id);
        _factory.Push.Calls.Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.Id == row.Id, Ct))).Should().Be(1);

        // Switched on without a key: still off ("Key missing" is a switch with nothing behind it), and the save refuses it.
        var incomplete = await SaveAsync(admin, true, Project);
        await AccountTests.AssertProblemAsync(incomplete, HttpStatusCode.BadRequest, "Push.Incomplete");
    }

    // The off test above has no token to send to. Here a token was stored while push was on; switching it off stops every send at once (the stored token is not used).
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Off_AfterBeingOn_TheStoredTokenIsNotUsed_AndSwitchingOnAgainSendsAgain()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var phone = await PhoneWithTokenAsync("push-offagain", NewToken("off"));
        await BellRowAsync(phone.Account.Id);
        _factory.Push.Calls.Should().Be(1);

        var admin = await AdminAsync();
        (await SaveAsync(admin, false, Project)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(PushDispatcher.MinInterval + TimeSpan.FromSeconds(1));
        await BellRowAsync(phone.Account.Id);
        _factory.Push.Calls.Should().Be(1, "switched off: nothing is sent, whatever token is stored");
        (await StoredTokenAsync(phone.Device.Id)).Should().NotBeNull();

        (await SaveAsync(admin, true, Project)).StatusCode.Should().Be(HttpStatusCode.OK);
        _factory.Time.Advance(PushDispatcher.MinInterval + TimeSpan.FromSeconds(1));
        await BellRowAsync(phone.Account.Id);
        _factory.Push.Calls.Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_StoresTheKeyEncrypted_AndNothingReturnsLogsOrAuditsIt()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var logStart = _factory.Logs.Events.Count;

        var saved = await SaveAsync(admin, true, Project, KeyJson);
        var savedText = await saved.Content.ReadAsStringAsync(Ct);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, savedText);
        JsonSerializer.Deserialize<PushSettingsDto>(savedText, JsonOptions)!.Should().BeEquivalentTo(new { Enabled = true, ProjectId = Project, KeySet = true, KeySource = PushValueSource.Settings, State = "On" });

        var readText = await admin.GetStringAsync("/api/admin/push", Ct);
        foreach (var text in new[] { savedText, readText })
        {
            text.Should().NotContain(KeyMarker).And.NotContain("PRIVATE KEY").And.NotContain("private_key").And.NotContain("push-test@");
        }

        // Stored with Data Protection: the column holds neither the PEM nor the JSON; the audit entry names fields and the switch, never a value.
        var stored = (await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).Settings;
        stored.PushKeyProtected.Should().NotBeNullOrEmpty().And.NotContain(KeyMarker).And.NotContain("service_account");
        _factory.Services.GetRequiredService<iPath.Application.Mail.ISecretProtector>().Unprotect(stored.PushKeyProtected!).Should().BeNull("the key has its own Data Protection purpose: the protector of the SMTP password cannot open it");
        _factory.Services.GetRequiredService<IPushKeyProtector>().Unprotect(stored.PushKeyProtected!).Should().Contain("service_account");
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Where(e => e.Action == "PushSettingsChanged").ToListAsync(Ct));
        audit.Should().NotBeEmpty();
        audit.Should().OnlyContain(e => !e.Payload.Contains(KeyMarker) && !e.Payload.Contains(Project) && !e.Payload.Contains("service_account"));
        audit.Last().Payload.Should().Contain("Enabled").And.Contain("ProjectId").And.Contain("Secret");
        _factory.Logs.Events.Skip(logStart).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(KeyMarker, StringComparison.Ordinal) || t.Contains("push-test@", StringComparison.Ordinal));

        // The Server page (developers) and a token read of the device do not carry it either.
        var phone = await PhoneAsync("push-key");
        (await phone.Device.Client.GetStringAsync("/api/devices/self", Ct)).Should().NotContain(KeyMarker);

        // Kept when not sent; a clear drops it and push is off ("Key missing").
        var kept = await SaveAsync(admin, true, Project);
        kept.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadAsync(admin)).KeySet.Should().BeTrue();
        var cleared = await SaveAsync(admin, false, Project, clear: true);
        (await cleared.Content.ReadFromJsonAsync<PushSettingsDto>(JsonOptions, Ct))!.Should().BeEquivalentTo(new { KeySet = false, State = "Off" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Save_RefusesBadValues_AndSavesNothing()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var before = await ReadAsync(admin);
        var certificateOnly = JsonSerializer.Serialize(new { type = "service_account", client_email = "a@b.example", private_key = "-----BEGIN PRIVATE KEY-----\nFAKE\n-----END PRIVATE KEY-----\n" });
        var wrongType = JsonSerializer.Serialize(new { type = "authorized_user", client_email = "a@b.example", private_key = "x" });

        (string? Project, string? Key, bool Clear, string Code)[] cases =
        [
            (Project, "not json", false, "Push.Key"),
            (Project, wrongType, false, "Push.Key"),
            (Project, certificateOnly, false, "Push.Key"),
            (Project, new string('x', 9000), false, "Push.Key"),
            ("Bad_Project!", KeyJson, false, "Push.ProjectId"),
            ("../other", KeyJson, false, "Push.ProjectId"),
            (Project, KeyJson, true, "Push.KeyBoth"),
        ];
        foreach (var (project, key, clear, code) in cases)
        {
            var response = await SaveAsync(admin, true, project, key, clear);
            await AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
            (await response.Content.ReadAsStringAsync(Ct)).Should().NotContain("BEGIN PRIVATE", "an error never repeats a part of the key");
        }

        (await SaveAsync(admin, true, Project, KeyJson, version: "stale")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ReadAsync(admin)).Should().BeEquivalentTo(before);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Token_OwnDeviceOnly_Validated_NeverReturned()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var one = await PhoneAsync("push-one");
        var other = await PhoneAsync("push-other");
        var token = NewToken("one");

        (await PutTokenAsync(one.Device.Client, token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StoredTokenAsync(one.Device.Id)).Should().Be(token);
        (await StoredTokenAsync(other.Device.Id)).Should().BeNull("a device sets its own row only");

        // The row is chosen by the device identity: there is no id in the route, and a signed-in browser or an anonymous caller has no device.
        (await one.Device.Client.PutAsJsonAsync($"/api/devices/{other.Device.Id}/push-token", new { token }, Ct)).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed, HttpStatusCode.Forbidden);
        (await PutTokenAsync(one.Browser, NewToken("browser"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var anonymous = _factory.CreateAppClient();
        (await PutTokenAsync(anonymous, NewToken("anon"))).StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        using var wrong = _factory.CreateAppClient("ipd_" + new string('A', 43));
        (await PutTokenAsync(wrong, NewToken("wrong"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await StoredTokenAsync(other.Device.Id)).Should().BeNull();

        // Validation: length and characters.
        foreach (var bad in new[] { null, "", "short", new string('a', 513), "has space in it 1234567890", "quote\"1234567890123456789", "line\nbreak1234567890123456" })
        {
            await AccountTests.AssertProblemAsync(await PutTokenAsync(one.Device.Client, bad), HttpStatusCode.BadRequest, "Push.TokenInvalid");
        }

        (await StoredTokenAsync(one.Device.Id)).Should().Be(token, "a refused token leaves the stored one");

        // Never returned: not by the device's own read, the web list, the audit log or any log line.
        (await one.Device.Client.GetStringAsync("/api/devices/self", Ct)).Should().NotContain(token);
        (await one.Browser.GetStringAsync("/api/devices", Ct)).Should().NotContain(token);
        (await _factory.WithDbContextAsync(db => db.AuditLog.AsNoTracking().Select(e => e.Payload).ToListAsync(Ct))).Should().NotContain(p => p.Contains(token));
        _factory.Logs.Events.Select(LogCapture.FullText).Should().NotContain(t => t.Contains(token, StringComparison.Ordinal));

        // The same phone paired again keeps its token: the older row gives it up.
        var again = await _factory.PairAsync(one.Browser, "Same phone again", Ct);
        (await PutTokenAsync(again.Client, token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StoredTokenAsync(again.Id)).Should().Be(token);
        (await StoredTokenAsync(one.Device.Id)).Should().BeNull();

        // Clearing.
        (await again.Client.DeleteAsync("/api/devices/self/push-token", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StoredTokenAsync(again.Id)).Should().BeNull();

        // Switching push off stops new tokens at once.
        await SaveAsync(await AdminAsync(), false, Project);
        await AccountTests.AssertProblemAsync(await PutTokenAsync(again.Client, NewToken("late")), HttpStatusCode.Conflict, "Push.Off");
        (await StoredTokenAsync(again.Id)).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_OnePushPerActiveDevice_KindAndIdOnly_NothingForOthers()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var owner = await PhoneWithTokenAsync("push-owner", NewToken("a"));
        var second = await _factory.PairAsync(owner.Browser, "Tablet", Ct);
        var secondToken = NewToken("b");
        (await PutTokenAsync(second.Client, secondToken)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // A removed device (its token goes with it), an expired one (token written straight, it is too old to be used), a device without a token, another person's.
        var removed = await _factory.PairAsync(owner.Browser, "Removed", Ct);
        (await PutTokenAsync(removed.Client, NewToken("c"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await owner.Browser.DeleteAsync($"/api/devices/{removed.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StoredTokenAsync(removed.Id)).Should().BeNull("a removed device loses its token");
        var expired = await _factory.SeedDeviceAsync(owner.Account.Id, "Expired", Ct, pairedOn: _factory.Time.GetUtcNow().AddDays(-400));
        var expiredToken = NewToken("d");
        await _factory.WithDbContextAsync(db => db.Devices.Where(d => d.Id == expired.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.PushToken, expiredToken), Ct));
        await _factory.PairAsync(owner.Browser, "No token", Ct);
        var stranger = await PhoneWithTokenAsync("push-stranger", NewToken("e"));

        var row = await BellRowAsync(owner.Account.Id, NotificationKind.TaskProposed);

        var sent = _factory.Push.Sent;
        sent.Select(s => s.Token).Should().BeEquivalentTo([await StoredTokenAsync(owner.Device.Id), secondToken], "one push for each active device with a token, none for the removed, expired, token-less or another person's");
        foreach (var (_, message) in sent)
        {
            message.Kind.Should().Be(NotificationKind.TaskProposed);
            message.NotificationId.Should().Be(row.Id);
            message.Data.Keys.Should().BeEquivalentTo(["kind", "id"], "the payload is the kind and the id and nothing else");
            message.Data["kind"].Should().Be("TaskProposed");
            message.Data["id"].Should().Be(row.Id.ToString("D"));
            message.CollapseKey.Should().Be("TaskProposed");
        }

        (await StoredTokenAsync(expired.Id)).Should().BeNull("an expired device loses its token when push finds it");
        (await StoredTokenAsync(stranger.Device.Id)).Should().NotBeNull();

        // A person who cannot act gets nothing (a row for a locked account, for instance).
        _factory.Push.Reset();
        await _factory.MakeUnableToActAsync(stranger.Account.Id, UnableToAct.Locked);
        await BellRowAsync(stranger.Account.Id);
        _factory.Push.Calls.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_ARowThatDidNotCommit_SendsNothing()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var phone = await PhoneWithTokenAsync("push-rollback", NewToken("r"));

        await _factory.WithDbContextAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            db.Notifications.Add(Notification.Message(Guid.CreateVersion7(), phone.Account.Id, phone.Account.Id, "Hello", null, _factory.Time.GetUtcNow()));
            await db.SaveChangesAsync(Ct);
            await transaction.RollbackAsync(Ct);
            return 0;
        });
        await Dispatcher.IdleAsync();

        _factory.Push.Calls.Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_AtMostOnePerDevicePerTenSeconds_TheRestAreNotSent()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var phone = await PhoneWithTokenAsync("push-rate", NewToken("rate"));

        await BellRowAsync(phone.Account.Id);
        await BellRowAsync(phone.Account.Id, NotificationKind.TaskAssigned);
        _factory.Push.Calls.Should().Be(1, "the second row inside ten seconds is not pushed (the app shows the bell when it is opened)");

        _factory.Time.Advance(PushDispatcher.MinInterval + TimeSpan.FromSeconds(1));
        await BellRowAsync(phone.Account.Id);
        _factory.Push.Calls.Should().Be(2);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_UnregisteredToken_IsCleared_AFailureKeepsIt_NeitherTouchesTheRow()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var phone = await PhoneWithTokenAsync("push-answers", NewToken("ans"));
        var token = (await StoredTokenAsync(phone.Device.Id))!;
        var logStart = _factory.Logs.Events.Count;

        _factory.Push.Respond = (_, _) => PushSendOutcome.Failed;
        var first = await BellRowAsync(phone.Account.Id);
        (await StoredTokenAsync(phone.Device.Id)).Should().Be(token, "a failed push keeps the token");

        _factory.Time.Advance(PushDispatcher.MinInterval + TimeSpan.FromSeconds(1));
        _factory.Push.Respond = (_, _) => PushSendOutcome.TokenInvalid;
        var second = await BellRowAsync(phone.Account.Id);
        (await StoredTokenAsync(phone.Device.Id)).Should().BeNull("FCM said the token is unregistered");

        // A sender that throws: the bell row is there, the request that made it answered, and the failure is logged by kind only.
        await _factory.WithDbContextAsync(db => db.Devices.Where(d => d.Id == phone.Device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.PushToken, token), Ct));
        _factory.Time.Advance(PushDispatcher.MinInterval + TimeSpan.FromSeconds(1));
        _factory.Push.Respond = (_, _) => throw new InvalidOperationException($"boom {token}");
        var third = await BellRowAsync(phone.Account.Id);

        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.Id == first.Id || n.Id == second.Id || n.Id == third.Id, Ct))).Should().Be(3);
        _factory.Logs.Events.Skip(logStart).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(token, StringComparison.Ordinal), "a failure is logged by kind and status, never the token or the exception's text");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Send_AStalledSender_DoesNotHoldTheRequestOrTheRow()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var community = await _factory.CreateCommunityAsync(Ct, "Push");
        var group = await _factory.CreateGroupAsync(community.Id, iPath.Domain.Groups.GroupMembershipMode.Inherit, Ct);
        var (senderClient, sender) = await _factory.SignedInClientAsync("push-from", Ct);
        var recipient = await PhoneWithTokenAsync("push-to", NewToken("slow"));
        await _factory.AddMembershipAsync(community.Id, sender.Id, CommunityRole.Member, Ct);
        await _factory.AddMembershipAsync(community.Id, recipient.Account.Id, CommunityRole.Member, Ct);
        _factory.Push.Delay = TimeSpan.FromSeconds(3);

        // The real writer: an in-app message. The request answers at once although the push to the phone takes three seconds.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sent = await senderClient.PostAsJsonAsync($"/api/users/{recipient.Account.Id}/messages", new { text = "Hello" }, Ct);
        clock.Stop();
        sent.StatusCode.Should().Be(HttpStatusCode.NoContent);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        (await _factory.WithDbContextAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.OwnerId == recipient.Account.Id && n.Kind == NotificationKind.Message, Ct))).Should().Be(1);

        await Dispatcher.IdleAsync();
        var push = _factory.Push.Sent.Should().ContainSingle().Which;
        push.Message.Kind.Should().Be(NotificationKind.Message);
        push.Message.Data.Values.Should().NotContain(v => v.Contains("Hello"), "the text of a message is never in a push");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task EveryPathThatRemovesADevice_TakesTheTokenWithIt()
    {
        await ResetAsync();
        await SwitchOnAsync();
        var phone = await PhoneWithTokenAsync("push-gone", NewToken("gone"));
        var unpaired = await PhoneWithTokenAsync("push-self", NewToken("self"));

        // The recovery steps (password reset by link, an admin's password, the break-glass reset) remove all of an account's devices.
        await _factory.WithDbContextAsync(async db =>
        {
            await DeviceRemoval.RemoveAllAsync(db, phone.Account.Id, _factory.Time.GetUtcNow(), Ct);
            await db.SaveChangesAsync(Ct);
            return 0;
        });
        (await StoredTokenAsync(phone.Device.Id)).Should().BeNull();

        // The app's own unpair.
        (await unpaired.Device.Client.DeleteAsync("/api/devices/self", Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StoredTokenAsync(unpaired.Device.Id)).Should().BeNull();

        // Erasing the account (rows deleted at the database, as an erasure after the final import does): the device row, and the token with it, is gone.
        var erased = await PhoneWithTokenAsync("push-erased", NewToken("erased"));
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.Id == erased.Account.Id).ExecuteDeleteAsync(Ct));
        (await _factory.WithDbContextAsync(db => db.Devices.AsNoTracking().CountAsync(d => d.Id == erased.Device.Id, Ct))).Should().Be(0);
    }

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqlitePushTests(SqliteApiFactory factory) : PushTests(factory), IClassFixture<SqliteApiFactory>;

public sealed class PostgresPushTests(PostgresApiFactory factory) : PushTests(factory), IClassFixture<PostgresApiFactory>;
