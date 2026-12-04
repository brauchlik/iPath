using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Mail;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Communities;
using iPath.Application.Mail;
using iPath.Domain.Communities;
using iPath.Domain.Jobs;
using iPath.Infrastructure.Mail;
using Microsoft.AspNetCore.DataProtection;
using NSubstitute;
using Microsoft.EntityFrameworkCore;
using Serilog.Events;

namespace iPath.Api.Tests.Mail;

// E1, rules M, P, L, B and T of the E1 report (project archive). Who may call each endpoint is the matrix rows mail.*. Break checks (E1 report):
// return the password in a read (the secret test turns red); skip the pause in the worker's gate (the pause test turns red); let a
// non-admin restore (the matrix row mail.restore).
public abstract class MailAdminTests(ApiFactory factory)
{
    private const string Secret = "Fake-Smtp-Secret-7Q9x!";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;

    private readonly ApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> AdminAsync(string prefix = "mailadmin") => (await _factory.SignedInClientAsync(prefix, Ct, Roles.Admin)).Client;

    private static async Task<MailSettingsDto> ReadSettingsAsync(HttpClient admin) =>
        (await admin.GetFromJsonAsync<MailSettingsDto>("/api/admin/mail/settings", JsonOptions, Ct))!;

    private Task<HttpResponseMessage> SaveAsync(HttpClient admin, string? version, string? host, string? from, string? password = null, bool clearPassword = false, int? port = null, string? replyTo = null, string? fromName = null, string? userName = null, string security = "None") =>
        admin.PutAsJsonAsync("/api/admin/mail/settings", new
        {
            version,
            host,
            port = host is null ? (int?)null : port ?? _factory.Mailpit.SmtpHostPort,
            security = host is null ? (string?)null : security,
            userName,
            fromAddress = from,
            fromName,
            replyTo,
            password,
            clearPassword,
        }, Ct);

    private async Task<MailSettingsDto> UseMailpitAsync(HttpClient admin, string from, string? password = null, string? replyTo = null, string? fromName = null)
    {
        var response = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, from, password, replyTo: replyTo, fromName: fromName);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<MailSettingsDto>(JsonOptions, Ct))!;
    }

    // The host is shared by the tests of a class: every test leaves the sender as it found it.
    private async Task ResetAsync(HttpClient admin)
    {
        (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var response = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, null, null, clearPassword: true);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        await _factory.Mailpit.SetRecipientChaosAsync(451, 0, Ct);
    }

    private async Task<MailMessageState> WaitUntilAsync(Guid id, Func<MailMessageState, bool> condition)
    {
        var mail = await _factory.WaitForMailAsync(id, m => condition(new MailMessageState(m.Status, m.Attempts, m.LastError)), Timeout, Ct);
        return new MailMessageState(mail!.Status, mail.Attempts, mail.LastError);
    }

    private sealed record MailMessageState(JobStatus Status, int Attempts, string? LastError);

    private Task<string> RawSettingsJsonAsync() => _factory.WithDbContextAsync(async db => db.Database.IsNpgsql()
        ? await db.Database.SqlQueryRaw<string>("SELECT settings::text AS \"Value\" FROM system_settings").SingleAsync(Ct)
        : await db.Database.SqlQueryRaw<string>("SELECT Settings AS Value FROM SystemSettings").SingleAsync(Ct));

    // ---- M: outgoing settings and the secret ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_NothingSaved_ReadsAsEmptyAndTheSenderIsTheConfiguration()
    {
        var admin = await AdminAsync();
        await ResetAsync(admin);

        var settings = await ReadSettingsAsync(admin);

        settings.Should().BeEquivalentTo(new { Host = (string?)null, PasswordSet = false, PasswordUnreadable = false, Source = MailSource.Configuration, SendingPaused = false });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Secret_SavedReplacedAndFailedSaves_NeverInAResponseAuditEntryLogLineOrColumn_StoredEncrypted()
    {
        var admin = await AdminAsync();
        var logStart = _factory.Logs.Events.Count;
        var bodies = new List<string>();
        try
        {
            var saved = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "secret-from@example.test", Secret);
            bodies.Add(await saved.Content.ReadAsStringAsync(Ct));
            saved.StatusCode.Should().Be(HttpStatusCode.OK, bodies[^1]);

            bodies.Add(await (await SaveAsync(admin, "0", _factory.Mailpit.Host, "secret-from@example.test", Secret)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await (await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "secret-from@example.test", Secret, port: 0)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await (await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "not an address", Secret)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await (await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "secret-from@example.test", Secret, clearPassword: true)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await admin.GetStringAsync("/api/admin/mail/settings", Ct));
            bodies.Add(await admin.GetStringAsync("/api/admin/mail/status", Ct));
            bodies.Add(await (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { }, Ct)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await (await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct)).Content.ReadAsStringAsync(Ct));
            bodies.Add(await admin.GetStringAsync("/api/admin/settings", Ct));

            var read = await ReadSettingsAsync(admin);
            read.Should().BeEquivalentTo(new { PasswordSet = true, PasswordUnreadable = false, Host = _factory.Mailpit.Host });
            bodies.Should().NotContain(b => b.Contains(Secret, StringComparison.Ordinal), "no response carries the password");
            bodies.Should().NotContain(b => b.Contains("Protected", StringComparison.OrdinalIgnoreCase), "nor the stored value");

            var json = await RawSettingsJsonAsync();
            json.Should().NotContain(Secret).And.Contain("MailPasswordProtected");
            var stored = (await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().SingleAsync(Ct))).Settings.MailPasswordProtected;
            stored.Should().NotBeNullOrEmpty().And.NotBe(Secret).And.NotContain(Secret);
            bodies.Should().NotContain(b => b.Contains(stored!, StringComparison.Ordinal), "nor the encrypted value");

            var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "MailSettingsChanged").Select(e => e.Payload).ToListAsync(Ct));
            audit.Should().NotBeEmpty().And.OnlyContain(p => !p.Contains(Secret, StringComparison.Ordinal));
            audit.Should().Contain(p => p.Contains("\"Password\"", StringComparison.Ordinal), "the field is named, never its value");
            var everyAudit = await _factory.WithDbContextAsync(db => db.AuditLog.Select(e => e.Payload).ToListAsync(Ct));
            everyAudit.Should().NotContain(p => p.Contains(Secret, StringComparison.Ordinal));
            everyAudit.Should().NotContain(p => p.Contains(stored!, StringComparison.Ordinal), "the ciphertext is in no audit payload either");
            everyAudit.Should().NotContain(p => p.Contains("Protected", StringComparison.OrdinalIgnoreCase));

            _factory.Logs.Events.Skip(logStart).Select(LogCapture.FullText).Should().NotContain(t => t.Contains(Secret, StringComparison.Ordinal) || t.Contains(stored!, StringComparison.Ordinal), "no log line, at any level, carries the password or its ciphertext");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Secret_InTheCommandsAndTheRequest_IsNotPrintedByToString()
    {
        var values = new OutgoingMailValues("h", 25, MailSecurity.None, null, "a@example.test", null, null);

        new SaveMailSettings("v", values, Secret, false).ToString().Should().NotContain(Secret);
        new MailSettingsRequest { Version = "v", Host = "h", Port = 25, Security = MailSecurity.None, UserName = null, FromAddress = "a@example.test", FromName = null, ReplyTo = null, Password = Secret }
            .ToString().Should().NotContain(Secret);
        SystemSettings.CreateDefaults().Settings.Should().NotBeNull();
        (SystemSettings.CreateDefaults().Settings with { MailPasswordProtected = Secret }).ToString().Should().NotContain(Secret);
        new OutgoingTransport("h", 25, MailKit.Security.SecureSocketOptions.None, "u", Secret, "a@example.test", null, null, TimeSpan.FromSeconds(1)).ToString().Should().NotContain(Secret);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void SecretProtector_RoundTripsAndReadsNullWhenTheKeyRingIsNotTheSame()
    {
        var mine = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
        var other = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());

        var stored = mine.Protect(Secret);

        stored.Should().NotContain(Secret);
        mine.Unprotect(stored).Should().Be(Secret);
        other.Unprotect(stored).Should().BeNull("another key ring cannot read it");
        mine.Unprotect("not a protected value").Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_PasswordKeptReplacedAndCleared_AndBothAtOnceIsRefused()
    {
        var admin = await AdminAsync();
        try
        {
            var first = await UseMailpitAsync(admin, "pw@example.test", Secret);
            first.PasswordSet.Should().BeTrue();
            first.Source.Should().Be(MailSource.Settings, "the answer of a save already shows the saved state");
            first.PasswordSetOn.Should().NotBeNull();

            _factory.Time.Advance(TimeSpan.FromMinutes(5));
            var kept = await SaveAsync(admin, first.Version, _factory.Mailpit.Host, "pw2@example.test");
            var afterKeep = (await kept.Content.ReadFromJsonAsync<MailSettingsDto>(JsonOptions, Ct))!;
            afterKeep.Should().BeEquivalentTo(new { PasswordSet = true, PasswordSetOn = first.PasswordSetOn, FromAddress = "pw2@example.test" }, "no password in the request keeps the stored one");

            _factory.Time.Advance(TimeSpan.FromMinutes(5));
            var replaced = (await (await SaveAsync(admin, afterKeep.Version, _factory.Mailpit.Host, "pw2@example.test", "Another-Fake-Secret-1!")).Content.ReadFromJsonAsync<MailSettingsDto>(JsonOptions, Ct))!;
            replaced.PasswordSetOn.Should().BeAfter(first.PasswordSetOn!.Value);

            var both = await SaveAsync(admin, replaced.Version, _factory.Mailpit.Host, "pw2@example.test", Secret, clearPassword: true);
            both.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await ReadSettingsAsync(admin)).PasswordSet.Should().BeTrue("a refused save changes nothing");

            var cleared = (await (await SaveAsync(admin, replaced.Version, _factory.Mailpit.Host, "pw2@example.test", clearPassword: true)).Content.ReadFromJsonAsync<MailSettingsDto>(JsonOptions, Ct))!;
            cleared.Should().BeEquivalentTo(new { PasswordSet = false, PasswordSetOn = (DateTimeOffset?)null });
            var emptied = (await (await SaveAsync(admin, cleared.Version, null, null)).Content.ReadFromJsonAsync<MailSettingsDto>(JsonOptions, Ct))!;
            emptied.Source.Should().Be(MailSource.Configuration, "all fields empty: the server's own configuration again");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("host with blank", 25, "a@example.test", "host")]
    [InlineData("smtp.example.test", 0, "a@example.test", "port")]
    [InlineData("smtp.example.test", 70000, "a@example.test", "port")]
    [InlineData("smtp.example.test", 25, "no address", "fromAddress")]
    [InlineData("smtp.example.test", 25, null, "fromAddress")]
    public async Task Settings_InvalidField_400AndNothingSaved(string host, int port, string? from, string field)
    {
        var admin = await AdminAsync();
        var before = await ReadSettingsAsync(admin);

        var response = await SaveAsync(admin, before.Version, host, from, port: port);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain(field);
        (await ReadSettingsAsync(admin)).Should().BeEquivalentTo(before);
    }

    // M1 (review): the stored password is never paired with a server the admin chose later.
    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("host")]
    [InlineData("port")]
    [InlineData("security")]
    [InlineData("userName")]
    public async Task Settings_RouteChangedWithoutAPassword_400AndNothingIsSaved(string changed)
    {
        var admin = await AdminAsync();
        try
        {
            var saved = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "route@example.test", Secret, userName: "mailer", security: "StartTls");
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
            var before = await ReadSettingsAsync(admin);
            var port = _factory.Mailpit.SmtpHostPort;

            var response = changed switch
            {
                "host" => await SaveAsync(admin, before.Version, "smtp.attacker.example", "route@example.test", userName: "mailer", security: "StartTls", port: port),
                "port" => await SaveAsync(admin, before.Version, _factory.Mailpit.Host, "route@example.test", userName: "mailer", security: "StartTls", port: port + 1),
                "security" => await SaveAsync(admin, before.Version, _factory.Mailpit.Host, "route@example.test", userName: "mailer", security: "Tls", port: port),
                _ => await SaveAsync(admin, before.Version, _factory.Mailpit.Host, "route@example.test", userName: "other", security: "StartTls", port: port),
            };

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Mail.PasswordRequired");
            (await ReadSettingsAsync(admin)).Should().BeEquivalentTo(before, "a refused save changes nothing");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_RouteChangedWithANewPasswordOrAClear_IsSaved_AndTheAuditNamesTheOldAndNewHost()
    {
        var admin = await AdminAsync();
        try
        {
            var first = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "route2@example.test", Secret, userName: "mailer", security: "StartTls");
            first.StatusCode.Should().Be(HttpStatusCode.OK);
            _factory.Time.Advance(TimeSpan.FromMinutes(1));

            var moved = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, "smtp.second.example", "route2@example.test", "Second-Fake-Secret-2!", userName: "mailer", security: "StartTls");
            moved.StatusCode.Should().Be(HttpStatusCode.OK, await moved.Content.ReadAsStringAsync(Ct));
            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            var cleared = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, "smtp.third.example", "route2@example.test", clearPassword: true, userName: "mailer", security: "StartTls");

            cleared.StatusCode.Should().Be(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Ct));
            var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "MailSettingsChanged").Select(e => e.Payload).ToListAsync(Ct));
            audit.Should().Contain(p => p.Contains("smtp.second.example", StringComparison.Ordinal) && p.Contains(_factory.Mailpit.Host, StringComparison.Ordinal));
            audit.Should().Contain(p => p.Contains("smtp.third.example", StringComparison.Ordinal) && p.Contains("smtp.second.example", StringComparison.Ordinal));
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_SignInWithoutAnyConnectionSecurity_400()
    {
        var admin = await AdminAsync();

        var response = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "tls@example.test", userName: "mailer", security: "None");

        await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.BadRequest, "Mail.SecurityNone");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TestMailAndSendNow_AreLimitedPerAdmin()
    {
        var admin = await AdminAsync("limited");
        var other = await AdminAsync("otheradmin");

        var firstTest = await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct);
        var secondTest = await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct);
        var firstNow = await admin.PostAsync("/api/admin/mail/send-now", null, Ct);
        var secondNow = await admin.PostAsync("/api/admin/mail/send-now", null, Ct);
        var otherTest = await other.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct);

        firstTest.StatusCode.Should().Be(HttpStatusCode.OK);
        secondTest.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        firstNow.StatusCode.Should().Be(HttpStatusCode.OK);
        secondNow.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        otherTest.StatusCode.Should().Be(HttpStatusCode.OK, "another admin has a budget of their own");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_StaleVersionOrMissing_409And400()
    {
        var admin = await AdminAsync();
        var before = await ReadSettingsAsync(admin);
        try
        {
            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            await UseMailpitAsync(admin, "stale@example.test");

            var stale = await SaveAsync(admin, before.Version, _factory.Mailpit.Host, "stale2@example.test");
            var missing = await SaveAsync(admin, null, _factory.Mailpit.Host, "stale2@example.test");

            await Accounts.AccountTests.AssertProblemAsync(stale, HttpStatusCode.Conflict, "Conflict.Concurrency");
            await Accounts.AccountTests.AssertProblemAsync(missing, HttpStatusCode.BadRequest, "Settings.VersionRequired");
            (await ReadSettingsAsync(admin)).FromAddress.Should().Be("stale@example.test");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Settings_GeneralSaveKeepsTheMailFieldsAndThePause_AndAMailSaveKeepsTheGeneralOnes()
    {
        var admin = await AdminAsync();
        try
        {
            var mail = await UseMailpitAsync(admin, "keep@example.test", Secret, fromName: "Keeper");
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var general = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;

            var saved = await admin.PutAsJsonAsync("/api/admin/settings", new
            {
                version = general.Version,
                defaultCommunityId = general.DefaultCommunityId,
                contactAddress = "contact@example.test",
                draftRetentionDays = general.DraftRetentionDays,
                eventLogRetentionDays = general.EventLogRetentionDays,
                readOnly = false,
                readOnlyMessage = (string?)null,
                activeLanguages = (string[]?)null,
                adminSetsImportedPasswords = false,
            }, Ct);

            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
            var afterGeneral = await ReadSettingsAsync(admin);
            afterGeneral.Should().BeEquivalentTo(new { Host = _factory.Mailpit.Host, FromAddress = "keep@example.test", FromName = "Keeper", PasswordSet = true, SendingPaused = true });

            (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var again = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, _factory.Mailpit.Host, "keep2@example.test");
            again.StatusCode.Should().Be(HttpStatusCode.OK);
            (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!.ContactAddress.Should().Be("contact@example.test");
            _ = mail;
        }
        finally
        {
            await ResetAsync(admin);
            var general = (await admin.GetFromJsonAsync<SystemSettingsDto>("/api/admin/settings", JsonOptions, Ct))!;
            await admin.PutAsJsonAsync("/api/admin/settings", new
            {
                version = general.Version,
                defaultCommunityId = general.DefaultCommunityId,
                contactAddress = (string?)null,
                draftRetentionDays = general.DraftRetentionDays,
                eventLogRetentionDays = general.EventLogRetentionDays,
                readOnly = false,
                readOnlyMessage = (string?)null,
                activeLanguages = (string[]?)null,
                adminSetsImportedPasswords = false,
            }, Ct);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sender_UsesTheSavedSettingsFromTheNextMail_AndTheConfigurationAgainWhenCleared()
    {
        var admin = await AdminAsync();
        try
        {
            await UseMailpitAsync(admin, "db-sender@example.test", replyTo: "replies@example.test", fromName: "DB Sender");
            var first = Mailpit.Recipient("dbsend");
            var firstId = await _factory.SendTestMailAsync(first, "via settings", Ct);
            (await WaitUntilAsync(firstId, m => m.Status == JobStatus.Succeeded)).Status.Should().Be(JobStatus.Succeeded);
            var message = await _factory.Mailpit.MessageAsync((await _factory.Mailpit.MessagesToAsync(first, Ct)).Single().ID, Ct);
            message.From.Address.Should().Be("db-sender@example.test");
            message.From.Name.Should().Be("DB Sender");
            message.ReplyTo.Should().ContainSingle().Which.Address.Should().Be("replies@example.test");

            await ResetAsync(admin);
            var second = Mailpit.Recipient("cfgsend");
            var secondId = await _factory.SendTestMailAsync(second, "via configuration", Ct);
            (await WaitUntilAsync(secondId, m => m.Status == JobStatus.Succeeded)).Status.Should().Be(JobStatus.Succeeded);
            (await _factory.Mailpit.MessageAsync((await _factory.Mailpit.MessagesToAsync(second, Ct)).Single().ID, Ct)).From.Address.Should().Be(ApiFactory.SenderAddress);
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Sender_StoredPasswordCannotBeRead_NothingIsSentUntilItIsEnteredAgain()
    {
        var admin = await AdminAsync();
        try
        {
            await UseMailpitAsync(admin, "lost@example.test", Secret);
            await _factory.WithDbContextAsync(db => db.Database.IsNpgsql()
                ? db.Database.ExecuteSqlRawAsync("UPDATE system_settings SET settings = jsonb_set(settings::jsonb, '{{MailPasswordProtected}}', '\"damaged\"')", Ct)
                : db.Database.ExecuteSqlRawAsync("UPDATE SystemSettings SET Settings = json_set(Settings, '$.MailPasswordProtected', 'damaged')", Ct));

            var lost = await ReadSettingsAsync(admin);
            lost.Should().BeEquivalentTo(new { PasswordSet = true, PasswordUnreadable = true, Source = MailSource.None });
            var recipient = Mailpit.Recipient("keyring");
            var id = await _factory.SendTestMailAsync(recipient, "waits", Ct);
            _factory.Time.Advance(ApiFactory.PollInterval * 2);
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            (await _factory.FindMailAsync(id, Ct))!.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0 });
            (await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct)).StatusCode.Should().Be(HttpStatusCode.Conflict, "no usable sender: Mail.NotConfigured");

            var repaired = await SaveAsync(admin, lost.Version, _factory.Mailpit.Host, "lost@example.test", "Entered-Again-9!");

            repaired.StatusCode.Should().Be(HttpStatusCode.OK);
            (await ReadSettingsAsync(admin)).Should().BeEquivalentTo(new { PasswordSet = true, PasswordUnreadable = false, Source = MailSource.Settings });
            (await WaitUntilAsync(id, m => m.Status == JobStatus.Succeeded)).Status.Should().Be(JobStatus.Succeeded, "what waited goes out once the settings are usable");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    // ---- P: pause, resume, send now ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Pause_QueuedMailWaits_AndResumeSendsIt()
    {
        var admin = await AdminAsync();
        try
        {
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var recipient = Mailpit.Recipient("paused");
            var id = await _factory.SendTestMailAsync(recipient, "waits for the resume", Ct);

            _factory.Time.Advance(ApiFactory.PollInterval * 3);
            await Task.Delay(TimeSpan.FromSeconds(3), Ct);

            (await _factory.FindMailAsync(id, Ct))!.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0 }, "a paused sender takes no mail");
            (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().BeEmpty();

            (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

            (await WaitUntilAsync(id, m => m.Status == JobStatus.Succeeded)).Status.Should().Be(JobStatus.Succeeded, "the positive control: the worker does run once resumed");
            (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task PauseAndResume_Idempotent_AuditedOnceEach_AndShownInTheStatus()
    {
        var admin = await AdminAsync();
        var (_, other) = await _factory.SignedInClientAsync("pauser", Ct, Roles.Admin);
        try
        {
            await ResetAsync(admin);
            var audits = await CountAuditsAsync("MailSendingPaused", "MailSendingResumed");
            var version = (await ReadSettingsAsync(admin)).Version;

            _factory.Time.Advance(TimeSpan.FromMinutes(1));
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var pausedVersion = (await ReadSettingsAsync(admin)).Version;
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

            (await ReadSettingsAsync(admin)).Version.Should().Be(pausedVersion, "pausing a paused queue changes nothing");
            pausedVersion.Should().NotBe(version);
            var status = (await admin.GetFromJsonAsync<MailSendingStatus>("/api/admin/mail/status", JsonOptions, Ct))!;
            status.Should().BeEquivalentTo(new { Paused = true });
            status.PausedOn.Should().NotBeNull();
            status.PausedBy.Should().NotBeNull();
            (await CountAuditsAsync("MailSendingPaused", "MailSendingResumed")).Should().Be(audits + 1);

            (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await admin.PostAsync("/api/admin/mail/resume", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

            (await CountAuditsAsync("MailSendingPaused", "MailSendingResumed")).Should().Be(audits + 2);
            (await admin.GetFromJsonAsync<MailSendingStatus>("/api/admin/mail/status", JsonOptions, Ct))!.Paused.Should().BeFalse();
        }
        finally
        {
            await ResetAsync(admin);
        }

        _ = other;
    }

    private Task<int> CountAuditsAsync(params string[] actions) => _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => actions.Contains(e.Action), Ct));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendNow_DropsTheRetryWait_AndSendsWithoutAdvancingTheClock()
    {
        var admin = await AdminAsync();
        var recipient = Mailpit.Recipient("sendnow");
        await _factory.Mailpit.SetRecipientChaosAsync(451, 100, Ct);
        Guid id;
        try
        {
            id = await _factory.SendTestMailAsync(recipient, "retried now", Ct);
            (await WaitUntilAsync(id, m => m.Attempts >= 1 && m.Status == JobStatus.Queued)).Attempts.Should().Be(1);
        }
        finally
        {
            await _factory.Mailpit.SetRecipientChaosAsync(451, 0, Ct);
        }

        try
        {
            var response = await admin.PostAsync("/api/admin/mail/send-now", null, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadFromJsonAsync<MailSendNowResult>(JsonOptions, Ct))!.Queued.Should().BeGreaterThanOrEqualTo(1);
            (await WaitUntilAsync(id, m => m.Status == JobStatus.Succeeded)).Should().BeEquivalentTo(new { Status = JobStatus.Succeeded, Attempts = 2 });
            (await _factory.Mailpit.MessagesToAsync(recipient, Ct)).Should().ContainSingle();
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task SendNow_WhilePaused_409AndNothingChanges()
    {
        var admin = await AdminAsync();
        try
        {
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var id = await _factory.SendTestMailAsync(Mailpit.Recipient("nownot"), "stays", Ct);

            var response = await admin.PostAsync("/api/admin/mail/send-now", null, Ct);

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.Conflict, "Mail.Paused");
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
            (await _factory.FindMailAsync(id, Ct))!.Should().BeEquivalentTo(new { Status = JobStatus.Queued, Attempts = 0 });
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task ReadOnlyMode_DoesNotPauseTheSender()
    {
        var admin = await AdminAsync();
        await SetReadOnlyAsync(true);
        try
        {
            var recipient = Mailpit.Recipient("readonly");
            var id = await _factory.SendTestMailAsync(recipient, "background work", Ct);

            (await WaitUntilAsync(id, m => m.Status == JobStatus.Succeeded)).Status.Should().Be(JobStatus.Succeeded);
            (await admin.GetAsync("/api/admin/mail/status", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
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
                settings = SystemSettings.CreateDefaults();
                db.SystemSettings.Add(settings);
            }

            settings.Update(settings.Settings with { ReadOnly = on }, _factory.Time.GetUtcNow());
        },
        Ct);

    // ---- L: status and log ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Log_ListsTheQueueRowsWithStateTypeAndUser_NeverABodyOrInputs_AndCountsPerState()
    {
        var admin = await AdminAsync();
        var account = await _factory.CreateAccountAsync("logrecipient", Ct);
        var marker = $"BODY-MARKER-{Guid.NewGuid():N}";
        var sentId = await _factory.SendTestMailAsync(account.Email, marker, Ct);
        await WaitUntilAsync(sentId, m => m.Status == JobStatus.Succeeded);
        var failedRecipient = Mailpit.RejectedRecipient("logfailed");
        var failedId = await _factory.SendTestMailAsync(failedRecipient, marker, Ct);
        await WaitUntilAsync(failedId, m => m.Status == JobStatus.Failed);
        var unknown = $"nobody-{Guid.NewGuid():N}@example.test";

        var all = await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { search = "log" }, Ct);
        var json = await all.Content.ReadAsStringAsync(Ct);

        all.StatusCode.Should().Be(HttpStatusCode.OK, json);
        json.Should().NotContain(marker, "the log shows what happened to a mail, not what it said");
        var page = JsonSerializer.Deserialize<PagedResult<MailLogRow>>(json, JsonOptions)!;
        page.Items.Should().Contain(r => r.Id == sentId && r.State == MailLogState.Sent && r.UserId == account.Id && r.Type == "Account" && r.Details == "iPath test mail");
        page.Items.Should().Contain(r => r.Id == failedId && r.State == MailLogState.Failed && r.UserId == null && r.Details != null);
        page.Items.Should().BeInDescendingOrder(r => r.CreatedOn);

        var failedOnly = (await (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { search = failedRecipient, state = "Failed" }, Ct)).Content.ReadFromJsonAsync<PagedResult<MailLogRow>>(JsonOptions, Ct))!;
        failedOnly.Items.Should().ContainSingle().Which.Id.Should().Be(failedId);
        var none = (await (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { search = unknown }, Ct)).Content.ReadFromJsonAsync<PagedResult<MailLogRow>>(JsonOptions, Ct))!;
        none.TotalCount.Should().Be(0);

        var counts = (await (await admin.PostAsJsonAsync("/api/admin/mail/log/counts", new { search = "log" }, Ct)).Content.ReadFromJsonAsync<MailLogCounts>(JsonOptions, Ct))!;
        counts.Should().BeEquivalentTo(new { All = 2, Sent = 1, Failed = 1, Queued = 0 });
        (await admin.PostAsJsonAsync("/api/admin/mail/log/search", new { pageSize = 500 }, Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Status_ShowsQueuedLastSentAndFailedToday()
    {
        var admin = await AdminAsync();
        await ResetAsync(admin);
        var before = (await admin.GetFromJsonAsync<MailSendingStatus>("/api/admin/mail/status", JsonOptions, Ct))!;
        var sent = await _factory.SendTestMailAsync(Mailpit.Recipient("statussent"), "x", Ct);
        await WaitUntilAsync(sent, m => m.Status == JobStatus.Succeeded);
        var failed = await _factory.SendTestMailAsync(Mailpit.RejectedRecipient("statusfail"), "x", Ct);
        await WaitUntilAsync(failed, m => m.Status == JobStatus.Failed);

        var after = (await admin.GetFromJsonAsync<MailSendingStatus>("/api/admin/mail/status", JsonOptions, Ct))!;

        after.Source.Should().Be(MailSource.Configuration);
        after.LastSentOn.Should().Be(_factory.Time.GetUtcNow());
        after.FailedToday.Should().Be(before.FailedToday + 1);
    }

    // ---- T: test mail ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TestMail_GoesToTheCallersOwnAddressOnly_DirectlyAndWhilePaused()
    {
        var (admin, account) = await _factory.SignedInClientAsync("testmailer", Ct, Roles.Admin);
        var stranger = Mailpit.Recipient("stranger");
        try
        {
            (await admin.PostAsync("/api/admin/mail/pause", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var rowsBefore = await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct));

            var response = await admin.PostAsJsonAsync("/api/admin/mail/test", new { message = "Hello from the test", recipient = stranger, to = stranger }, Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
            (await response.Content.ReadFromJsonAsync<AdminTestMailResult>(JsonOptions, Ct))!.SentTo.Should().Be(account.Email);
            var arrived = await _factory.Mailpit.MessagesToAsync(account.Email, Ct);
            arrived.Should().ContainSingle();
            (await _factory.Mailpit.MessageAsync(arrived[0].ID, Ct)).Text.Should().Contain("Hello from the test");
            (await _factory.Mailpit.MessagesToAsync(stranger, Ct)).Should().BeEmpty("the request names no recipient");
            (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(Ct))).Should().Be(rowsBefore, "sent directly, not through the queue");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TestMail_AddressNotConfirmed_409AndNothingSent()
    {
        var account = await _factory.CreateAccountAsync("unconfirmedadmin", Ct, confirmed: true, roles: Roles.Admin);
        var admin = await _factory.SignInAsync(account, Ct);
        await _factory.MakeUnableToActAsync(account.Id, UnableToAct.Unconfirmed);

        var response = await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct);

        response.StatusCode.Should().NotBe(HttpStatusCode.OK, "an account whose address is not confirmed cannot act, let alone mail itself");
        (await _factory.Mailpit.MessagesToAsync(account.Email, Ct)).Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task TestMail_ServerUnreachable_503WithTheStatusOnly_NoPasswordNoHost()
    {
        var admin = await AdminAsync();
        try
        {
            var saved = await SaveAsync(admin, (await ReadSettingsAsync(admin)).Version, "mail.unreachable.invalid", "unreach@example.test", Secret, port: 1);
            saved.StatusCode.Should().Be(HttpStatusCode.OK);

            var response = await admin.PostAsJsonAsync("/api/admin/mail/test", new { }, Ct);

            await Accounts.AccountTests.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "Mail.TestFailed");
            var body = await response.Content.ReadAsStringAsync(Ct);
            body.Should().NotContain(Secret).And.NotContain("unreachable");
        }
        finally
        {
            await ResetAsync(admin);
        }
    }

    // ---- B: bounce suspension ----

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bounce_PermanentRefusalWith51x_SuspendsTheAccountsAlerts_OnceAndAudited()
    {
        var account = await _factory.CreateAccountAsync("bounced", Ct);
        _factory.Sends.Arm(account.Email, _ => throw new MailRejectedException(550, "RecipientNotAccepted", "5.1.1"));

        var id = await _factory.SendTestMailAsync(account.Email, "bounces", Ct);

        (await WaitUntilAsync(id, m => m.Status == JobStatus.Failed)).Status.Should().Be(JobStatus.Failed);
        var user = await _factory.FindUserAsync(account.Id, Ct);
        user.AlertsSuspendedOn.Should().Be(_factory.Time.GetUtcNow());
        var audit = await _factory.WithDbContextAsync(db => db.AuditLog.Where(e => e.Action == "AlertsSuspended" && e.ObjectId == account.Id.ToString()).Select(e => e.Payload).ToListAsync(Ct));
        audit.Should().ContainSingle().Which.Should().Contain("5.1.1").And.NotContain(account.Email);
    }

    // The real path: Mailpit refuses a recipient of its rejected domain with a permanent 550 and 5.1.0, which is not one of the sure codes.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bounce_RealSmtpRefusalWith510_ChangesNothing()
    {
        var account = await _factory.CreateAccountAsync("realbounce", Ct);
        var rejected = Mailpit.RejectedRecipient("realbounce");
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.Id == account.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.Email, rejected).SetProperty(u => u.NormalizedEmail, rejected.ToUpperInvariant()), Ct));

        var id = await _factory.SendTestMailAsync(rejected, "real refusal", Ct);

        var failed = await WaitUntilAsync(id, m => m.Status == JobStatus.Failed);
        failed.LastError.Should().Contain("550");
        var suspended = (await _factory.FindUserAsync(account.Id, Ct)).AlertsSuspendedOn is not null;
        suspended.Should().BeFalse("Mailpit says 5.1.0 (other address status), which is not a sure \"no such mailbox\"");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("RecipientNotAccepted", "5.7.1")]
    [InlineData("RecipientNotAccepted", "4.2.2")]
    [InlineData("RecipientNotAccepted", null)]
    [InlineData("RecipientNotAccepted", "5.1.7")]
    [InlineData("RecipientNotAccepted", "5.1.8")]
    [InlineData("RecipientNotAccepted", "5.1.0")]
    [InlineData("SenderNotAccepted", "5.1.8")]
    [InlineData("SenderNotAccepted", "5.1.7")]
    [InlineData("SenderNotAccepted", "5.1.1")]
    public async Task Bounce_AnyOtherRefusal_ChangesNothingOnTheUser(string errorCode, string? enhanced)
    {
        var account = await _factory.CreateAccountAsync("notbounced", Ct);
        _factory.Sends.Arm(account.Email, _ => throw new MailRejectedException(550, errorCode, enhanced));

        var id = await _factory.SendTestMailAsync(account.Email, "refused", Ct);

        (await WaitUntilAsync(id, m => m.Status == JobStatus.Failed)).Status.Should().Be(JobStatus.Failed);
        (await _factory.FindUserAsync(account.Id, Ct)).AlertsSuspendedOn.Should().BeNull();
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("5.1.2")]
    [InlineData("5.1.3")]
    [InlineData("5.1.6")]
    [InlineData("5.1.10")]
    public async Task Bounce_TheOtherRecipientCodes_Suspend(string enhanced)
    {
        var account = await _factory.CreateAccountAsync("bouncecodes", Ct);
        _factory.Sends.Arm(account.Email, _ => throw new MailRejectedException(550, "RecipientNotAccepted", enhanced));

        var id = await _factory.SendTestMailAsync(account.Email, "bounces", Ct);

        (await WaitUntilAsync(id, m => m.Status == JobStatus.Failed)).Status.Should().Be(JobStatus.Failed);
        (await _factory.FindUserAsync(account.Id, Ct)).AlertsSuspendedOn.Should().NotBeNull();
    }

    // m4: a suspension that cannot be saved never turns the permanent refusal into a retry: the original exception always goes on.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Bounce_SuspensionFails_TheOriginalRefusalIsStillThrown()
    {
        var original = new MailRejectedException(550, "RecipientNotAccepted", "5.1.1");
        var renderer = Substitute.For<IMailRenderer>();
        renderer.RenderAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new RenderedMail("s", "<p/>", "t"));
        var outbound = Substitute.For<IOutboundMail>();
        outbound.SendAsync(Arg.Any<OutgoingMail>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw original);
        var bounces = Substitute.For<IBounceSuspension>();
        bounces.SuspendAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<Task>(_ => throw new InvalidOperationException("database busy"));
        var handler = new SendMailJobHandler(renderer, outbound, bounces, Microsoft.Extensions.Logging.Abstractions.NullLogger<SendMailJobHandler>.Instance);
        var mail = ApiFactory.NewMail("someone@example.test", _factory.Time.GetUtcNow());

        var thrown = await Assert.ThrowsAsync<MailRejectedException>(() => handler.ExecuteAsync(mail, Ct));

        thrown.Should().BeSameAs(original);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void EnhancedStatus_OnlyTheCodeOfTheServersText_NotACodeInsideAnAddress()
    {
        SmtpOutboundMail.EnhancedStatus("5.1.1 <someone@example.test>: Recipient address rejected").Should().Be("5.1.1");
        SmtpOutboundMail.EnhancedStatus("550 5.1.10 No such user").Should().Be("5.1.10");
        SmtpOutboundMail.EnhancedStatus("user5.1.1@example.test is unknown").Should().BeNull();
        SmtpOutboundMail.EnhancedStatus("4.2.2 mailbox full").Should().BeNull("only permanent codes count");
        SmtpOutboundMail.EnhancedStatus(null).Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suspended_ListIsPaged_WithTheTrueTotal()
    {
        var admin = await AdminAsync();
        for (var i = 0; i < 3; i++)
        {
            var account = await _factory.CreateAccountAsync("pagedsus", Ct);
            await SuspendAsync(account.Id);
        }

        var first = (await admin.GetFromJsonAsync<PagedResult<SuspendedAlertUser>>("/api/admin/mail/suspended?page=1&pageSize=2", JsonOptions, Ct))!;
        var second = (await admin.GetFromJsonAsync<PagedResult<SuspendedAlertUser>>("/api/admin/mail/suspended?page=2&pageSize=2", JsonOptions, Ct))!;

        first.Items.Should().HaveCount(2);
        first.TotalCount.Should().BeGreaterThanOrEqualTo(3);
        second.Items.Should().NotBeEmpty();
        second.Items.Select(u => u.UserId).Should().NotIntersectWith(first.Items.Select(u => u.UserId));
        (await admin.GetAsync("/api/admin/mail/suspended?pageSize=500", Ct)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Reactivate_WithACorrectedAddress_RestoresAlerts()
    {
        var admin = await AdminAsync();
        var account = await _factory.CreateAccountAsync("reactsus", Ct);
        await SuspendAsync(account.Id);
        await _factory.SetStatusAsync(account.Id, iPath.Domain.Accounts.AccountStatus.Disabled, Ct);

        var response = await admin.PostAsJsonAsync($"/api/admin/users/{account.Id}/reactivate", new { email = Mailpit.Recipient("corrected") }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await _factory.FindUserAsync(account.Id, Ct)).AlertsSuspendedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Restore_ClearsTheFlag_AuditedOnce_AndANewAddressRestoresByItself()
    {
        var admin = await AdminAsync();
        var one = await _factory.CreateAccountAsync("restoreone", Ct);
        var two = await _factory.CreateAccountAsync("restoretwo", Ct);
        await SuspendAsync(one.Id);
        await SuspendAsync(two.Id);
        var list = (await admin.GetFromJsonAsync<PagedResult<SuspendedAlertUser>>("/api/admin/mail/suspended?pageSize=100", JsonOptions, Ct))!.Items;
        list.Select(u => u.UserId).Should().Contain([one.Id, two.Id]);
        list.Single(u => u.UserId == one.Id).Address.Should().Be(one.Email);

        (await admin.PostAsync($"/api/admin/mail/suspended/{one.Id}/restore", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.PostAsync($"/api/admin/mail/suspended/{one.Id}/restore", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(one.Id, Ct)).AlertsSuspendedOn.Should().BeNull();
        (await _factory.WithDbContextAsync(db => db.AuditLog.CountAsync(e => e.Action == "AlertsRestored" && e.ObjectId == one.Id.ToString(), Ct))).Should().Be(1, "the second restore changed nothing");
        (await admin.PostAsync($"/api/admin/mail/suspended/{Guid.CreateVersion7()}/restore", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var newAddress = Mailpit.Recipient("restoredaddr");
        (await admin.PutAsJsonAsync($"/api/admin/users/{two.Id}/email", new { email = newAddress }, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _factory.FindUserAsync(two.Id, Ct)).AlertsSuspendedOn.Should().BeNull("saving a new address restores by itself");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Restore_ByAnImportedAccountsAdminChange_IsKeptOnReimport()
    {
        var admin = await AdminAsync();
        var account = await _factory.CreateAccountAsync("restorekeep", Ct);
        await _factory.WithDbContextAsync(db => db.Users.Where(u => u.Id == account.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ImportedOn, _factory.Time.GetUtcNow()).SetProperty(u => u.TakenOverOn, _factory.Time.GetUtcNow()), Ct));
        await SuspendAsync(account.Id);

        (await admin.PostAsync($"/api/admin/mail/suspended/{account.Id}/restore", null, Ct)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await _factory.FindUserAsync(account.Id, Ct)).KeepOnReimport.Should().BeTrue("an admin write on an imported account is never undone by a re-run (A4 fix 6)");
    }

    private async Task SuspendAsync(Guid userId) =>
        await _factory.SaveAsync(db => db.Users.Single(u => u.Id == userId).SuspendAlerts("5.1.1", _factory.Time.GetUtcNow()), Ct);

    private static ApiFactory Initialize(ApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public sealed class SqliteMailAdminTests(SqliteChaosMailApiFactory factory) : MailAdminTests(factory), IClassFixture<SqliteChaosMailApiFactory>;

public sealed class PostgresMailAdminTests(PostgresChaosMailApiFactory factory) : MailAdminTests(factory), IClassFixture<PostgresChaosMailApiFactory>;
