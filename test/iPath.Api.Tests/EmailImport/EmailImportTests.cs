using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using iPath.Api.Tests.Admin;
using iPath.Api.Tests.Infrastructure;
using iPath.Application.Accounts;
using iPath.Application.EmailImport;
using iPath.Application.Mail;
using iPath.Domain.Cases;
using iPath.Domain.Communities;
using iPath.Domain.EmailImport;
using iPath.Domain.Groups;
using iPath.Infrastructure.EmailImport;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace iPath.Api.Tests.EmailImport;

// EMAILIN1. The fake mail server (FakeMailboxSource) stands behind the IMAP interface; the runner is driven by hand (the timer is out of the test host). Everything
// else is the real host: the case rules, the upload path, the mail queue. A real mailbox is not reached by any test.
public abstract class EmailImportTests(EmailImportApiFactory factory)
{
    private const string Password = "Fake-Imap-Secret-5Z7q!";
    private const string Quarantine = "Quarantine";
    private const string Verified = "mx.example.test; spf=pass smtp.mailfrom=example.test; dkim=pass header.d=example.test";

    private static readonly JsonSerializerOptions JsonOptions = AdminUserTests.JsonOptions;
    private readonly EmailImportApiFactory _factory = Initialize(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeMailboxSource Fake => _factory.Mail;

    private sealed record Scene(HttpClient Admin, Group Group, TestAccount Member, string MailboxId, string User);

    private static IReadOnlyList<MessageHeader> Auth(string value = Verified) => [new MessageHeader("Authentication-Results", value)];

    private async Task<HttpResponseMessage> SaveMailboxAsync(HttpClient admin, string id, Guid groupId, string user, bool publish = true, bool check = true, int maxMb = 1, int maxFiles = 5, string afterImport = "Delete", string? password = Password)
    {
        var read = (await admin.GetFromJsonAsync<EmailImportSettingsDto>("/api/admin/email-import", JsonOptions, Ct))!;
        return await admin.PutAsJsonAsync($"/api/admin/email-import/mailboxes/{id}", new
        {
            version = read.Version,
            name = "Test mailbox",
            host = "imap.example.org",
            port = 993,
            security = "Tls",
            userName = user,
            folder = "INBOX",
            quarantineFolder = Quarantine,
            afterImport,
            processedFolder = afterImport == "Move" ? "Done" : (string?)null,
            defaultGroupId = groupId,
            lookBackDays = 10,
            publishDirectly = publish,
            requireSenderCheck = check,
            maxAttachmentMb = maxMb,
            maxAttachments = maxFiles,
            enabled = true,
            password,
        }, Ct);
    }

    private async Task<Scene> SceneAsync(string prefix, bool publish = true, bool check = true, int maxMb = 1, int maxFiles = 5, bool member = true, bool clear = true)
    {
        var admin = (await _factory.SignedInClientAsync("eiadmin", Ct, Roles.Admin)).Client;

        // The host is shared by the tests of the class: each starts with no mailbox but its own (the runner reads every enabled one).
        var existing = (await admin.GetFromJsonAsync<EmailImportSettingsDto>("/api/admin/email-import", JsonOptions, Ct))!;
        foreach (var old in clear ? existing.Mailboxes : [])
        {
            var version = (await admin.GetFromJsonAsync<EmailImportSettingsDto>("/api/admin/email-import", JsonOptions, Ct))!.Version;
            (await admin.DeleteAsync($"/api/admin/email-import/mailboxes/{old.Id}?version={version}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var community = await _factory.CreateCommunityAsync(Ct);
        var group = await _factory.CreateGroupAsync(community.Id, GroupMembershipMode.Own, Ct);
        var account = await _factory.CreateAccountAsync(prefix, Ct);
        if (member)
        {
            await _factory.AddGroupMemberAsync(group.Id, account.Id, Ct);
        }

        var id = $"box-{Guid.NewGuid():N}"[..20];
        var user = $"imap-{Guid.NewGuid():N}";
        var saved = await SaveMailboxAsync(admin, id, group.Id, user, publish, check, maxMb, maxFiles);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        return new Scene(admin, group, account, id, user);
    }

    private Task RunAsync() => _factory.Services.GetRequiredService<EmailImportRunner>().RunOnceAsync(Ct);

    private Task<List<Case>> CasesOfAsync(Guid ownerId) => _factory.WithDbContextAsync(db => db.Cases.AsNoTracking().Where(c => c.OwnerId == ownerId).ToListAsync(Ct));

    private Task<List<EmailImportLog>> LogOfAsync(string mailboxId) =>
        _factory.WithDbContextAsync(db => db.EmailImportLogs.AsNoTracking().Where(l => l.MailboxId == mailboxId).OrderBy(l => l.CreatedOn).ToListAsync(Ct));

    private static IncomingAttachment Png(string name = "scan.png")
    {
        var bytes = TestContent.ImageBytes(ImageMagick.MagickFormat.Png, 16, 16);
        return new IncomingAttachment(name, "image/png", bytes.Length * 4 / 3, _ => Task.FromResult<Stream>(new MemoryStream(bytes)));
    }

    private static IncomingAttachment Big(string name, int bytes) =>
        new(name, "application/octet-stream", bytes * 4 / 3, _ => Task.FromResult<Stream>(new MemoryStream(new byte[bytes])));

    private static IncomingAttachment Broken(string name) =>
        new(name, "image/png", null, _ => throw new IOException("The disk is gone."));

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_KnownVerifiedSender_PublishesCaseWithTextAndAttachment_AndConfirms()
    {
        var scene = await SceneAsync("eipub");
        Fake.Put(scene.User, "INBOX", "<pub-1@example.test>", scene.Member.Email, "Skin biopsy, left arm", "Short text of the case.", Auth(), [Png()]);

        await RunAsync();

        var cases = await CasesOfAsync(scene.Member.Id);
        var made = cases.Should().ContainSingle().Subject;
        made.State.Should().Be(CaseState.Published);
        made.GroupId.Should().Be(scene.Group.Id);
        made.Title.Should().Be("Skin biopsy, left arm");
        made.Description.Should().Be("Short text of the case.");
        (await _factory.WithDbContextAsync(db => db.CaseImages.CountAsync(i => i.CaseId == made.Id, Ct))).Should().Be(1);
        var log = (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Subject;
        log.Should().BeEquivalentTo(new { Status = EmailImportStatus.Published, CaseId = (Guid?)made.Id, Files = 1, FilesSkipped = 0, Attempts = 1, Sender = scene.Member.Email.ToLowerInvariant() });
        Fake.In(scene.User, "INBOX").Should().BeEmpty("the message is deleted after the import");
        var mail = await _factory.ReceivedMailAsync(scene.Member.Email, 1, Ct);
        mail.Subject.Should().Be("Your message became a case in iPath");
        mail.Text.Should().Contain($"cases/{made.Id}").And.NotContain("Short text of the case.", "the mail never carries the case text");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_UnknownSender_IsDroppedAndLoggedOnly_NoCaseNoReply()
    {
        var scene = await SceneAsync("eiunk");
        var stranger = Mailpit.Recipient("stranger");
        Fake.Put(scene.User, "INBOX", "<unk-1@example.test>", stranger, "Hello", "Buy now.", Auth());

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Status.Should().Be(EmailImportStatus.UnknownSender);
        (await _factory.WithDbContextAsync(db => db.Cases.CountAsync(c => c.GroupId == scene.Group.Id, Ct))).Should().Be(0);
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == stranger, Ct))).Should().Be(0, "no reply to an unknown sender");
        Fake.In(scene.User, "INBOX").Should().BeEmpty("dropped");
        Fake.In(scene.User, Quarantine).Should().BeEmpty("not quarantined");
    }

    [Theory(Timeout = TestTimeouts.Flow)]
    [InlineData("mx.example.test; spf=fail smtp.mailfrom=example.test; dkim=none")]
    [InlineData("mx.example.test; spf=pass smtp.mailfrom=other.example.org")]
    public async Task Run_SenderNotVerified_WhenTheHeaderIsThereWithoutAPass_NoCaseNoReply(string results)
    {
        var scene = await SceneAsync("eiforged");
        Fake.Put(scene.User, "INBOX", "<forged-1@example.test>", scene.Member.Email, "Forged", "Text", Auth(results));

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Status.Should().Be(EmailImportStatus.SenderNotVerified);
        (await CasesOfAsync(scene.Member.Id)).Should().BeEmpty();
        (await _factory.WithDbContextAsync(db => db.MailMessages.CountAsync(m => m.Recipient == scene.Member.Email, Ct))).Should().Be(0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_NoAuthenticationResultsHeader_CannotBeChecked_ImportsAndSaysSoInTheLog()
    {
        var scene = await SceneAsync("einohdr");
        Fake.Put(scene.User, "INBOX", "<nohdr-1@example.test>", scene.Member.Email, "No header", "Text");

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = EmailImportStatus.Published, Reason = "NoAuthenticationResults" });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_CheckSwitchedOff_ImportsWithoutTheHeader()
    {
        var scene = await SceneAsync("eicheckoff", check: false);
        Fake.Put(scene.User, "INBOX", "<off-1@example.test>", scene.Member.Email, "Internal", "Text", Auth("mx.example.test; spf=fail"));

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Status.Should().Be(EmailImportStatus.Published);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_DraftOnlyMailbox_MakesADraft_AndAnAttachmentOnlyMailStaysADraftToo()
    {
        var draftOnly = await SceneAsync("eidraft", publish: false);
        Fake.Put(draftOnly.User, "INBOX", "<draft-1@example.test>", draftOnly.Member.Email, "Draft please", "Text", Auth());
        var publishing = await SceneAsync("eiempty", clear: false);
        Fake.Put(publishing.User, "INBOX", "<empty-1@example.test>", publishing.Member.Email, string.Empty, string.Empty, Auth(), [Png()]);

        await RunAsync();

        (await CasesOfAsync(draftOnly.Member.Id)).Should().ContainSingle().Which.State.Should().Be(CaseState.Draft);
        (await LogOfAsync(draftOnly.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = EmailImportStatus.Draft, Reason = "DraftOnly" });
        (await CasesOfAsync(publishing.Member.Id)).Should().ContainSingle().Which.State.Should().Be(CaseState.Draft, "a case needs a title or a text to be published");
        (await LogOfAsync(publishing.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = EmailImportStatus.Draft, Reason = "Case.ContentRequired" });
        var mail = await _factory.ReceivedMailAsync(draftOnly.Member.Email, 1, Ct);
        mail.Subject.Should().Be("Your message became a draft case in iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_GroupTag_PicksAnotherGroupTheSenderMayStartIn_AndIsTakenOutOfTheTitle()
    {
        var scene = await SceneAsync("eitag");
        var other = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct)).Id, GroupMembershipMode.Own, Ct);
        await _factory.AddGroupMemberAsync(other.Id, scene.Member.Id, Ct);
        var foreign = await _factory.CreateGroupAsync((await _factory.CreateCommunityAsync(Ct)).Id, GroupMembershipMode.Own, Ct);
        Fake.Put(scene.User, "INBOX", "<tag-1@example.test>", scene.Member.Email, $"[{other.Name.ToLowerInvariant()}] Liver core", "Text", Auth());
        Fake.Put(scene.User, "INBOX", "<tag-2@example.test>", scene.Member.Email, $"[{foreign.Name}] Kidney core", "Text", Auth());

        await RunAsync();

        var cases = await CasesOfAsync(scene.Member.Id);
        cases.Single(c => c.Title == "Liver core").GroupId.Should().Be(other.Id);
        cases.Single(c => c.Title == "Kidney core").GroupId.Should().Be(scene.Group.Id, "not a group the sender may start in: the mailbox's own group");
        var mails = await _factory.ReceivedMailsAsync(scene.Member.Email, 2, Ct);
        mails.Should().ContainSingle(m => m.Text.Contains("was not found", StringComparison.Ordinal), "the confirmation says which group was used");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SenderNotAllowedInTheGroup_IsRejectedAndToldWhy()
    {
        var scene = await SceneAsync("eiout", member: false);
        Fake.Put(scene.User, "INBOX", "<out-1@example.test>", scene.Member.Email, "Not mine", "Text", Auth());

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = EmailImportStatus.Rejected, Reason = "NotAllowedInGroup" });
        (await CasesOfAsync(scene.Member.Id)).Should().BeEmpty();
        (await _factory.ReceivedMailAsync(scene.Member.Email, 1, Ct)).Subject.Should().Be("Your message was not imported into iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_AttachmentOverTheLimit_IsSkippedAndNamedInTheConfirmation()
    {
        var scene = await SceneAsync("eibig", maxMb: 1);
        Fake.Put(scene.User, "INBOX", "<big-1@example.test>", scene.Member.Email, "With files", "Text", Auth(), [Png("ok.png"), Big("huge.bin", 2 * 1024 * 1024)]);

        await RunAsync();

        var log = (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Subject;
        log.Should().BeEquivalentTo(new { Status = EmailImportStatus.Published, Files = 1, FilesSkipped = 1 });
        (await _factory.ReceivedMailAsync(scene.Member.Email, 1, Ct)).Text.Should().Contain("huge.bin").And.Contain("too large");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_TooManyAttachments_SkipsTheRest()
    {
        var scene = await SceneAsync("eimany", maxFiles: 1);
        Fake.Put(scene.User, "INBOX", "<many-1@example.test>", scene.Member.Email, "Two files", "Text", Auth(), [Png("a.png"), Png("b.png")]);

        await RunAsync();

        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Files = 1, FilesSkipped = 1 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_AutoRepliesAndBounces_AreIgnored_AndABounceOfOurOwnMailSwitchesAlertsOff()
    {
        var scene = await SceneAsync("eiauto");
        var bouncing = await _factory.CreateAccountAsync("eibounce", Ct);
        var never = Mailpit.Recipient("neverwritten");
        await _factory.SaveAsync(db => db.Add(ApiFactory.NewMail(bouncing.Email, _factory.Time.GetUtcNow())), Ct);
        Fake.Put(scene.User, "INBOX", "<auto-1@example.test>", scene.Member.Email, "Out of office", "I am away.", [.. Auth(), new MessageHeader("Auto-Submitted", "auto-replied")]);
        Fake.Put(scene.User, "INBOX", "<auto-2@example.test>", scene.Member.Email, "Re: your alert", "Text", [.. Auth(), new MessageHeader("Return-Path", "<>")]);
        Fake.Put(scene.User, "INBOX", "<auto-3@example.test>", "mailer-daemon@example.test", "Undelivered Mail Returned to Sender", "Failed.", null, null, $"Reporting-MTA: dns; mx.example.test\n\nFinal-Recipient: rfc822; {bouncing.Email}\nAction: failed\nStatus: 5.1.1\n\nFinal-Recipient: rfc822; {never}\nAction: failed\nStatus: 5.1.1\n");

        await RunAsync();

        var log = await LogOfAsync(scene.MailboxId);
        log.Should().HaveCount(3).And.OnlyContain(l => l.Status == EmailImportStatus.Ignored);
        log.Select(l => l.Reason).Should().BeEquivalentTo("AutoSubmitted", "EmptyReturnPath", "Bounce");
        (await CasesOfAsync(scene.Member.Id)).Should().BeEmpty();
        (await _factory.FindUserAsync(bouncing.Id, Ct)).AlertsSuspendedOn.Should().NotBeNull("a permanent no-such-address for an address we mailed");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_BounceForAnAddressWeNeverMailed_IsNotBelieved()
    {
        var scene = await SceneAsync("eifake");
        var victim = await _factory.CreateAccountAsync("eivictim", Ct);
        Fake.Put(scene.User, "INBOX", "<fake-1@example.test>", "mailer-daemon@example.test", "Undelivered", "Failed.", null, null, $"Final-Recipient: rfc822; {victim.Email}\nAction: failed\nStatus: 5.1.1\n");

        await RunAsync();

        (await _factory.FindUserAsync(victim.Id, Ct)).AlertsSuspendedOn.Should().BeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_PoisonMessage_IsRetriedThenFailedAndQuarantined_AndNeverBlocksTheNext()
    {
        var scene = await SceneAsync("eipoison");
        Fake.Put(scene.User, "INBOX", "<poison-1@example.test>", scene.Member.Email, "Poison", "Text", Auth(), [Broken("bad.png")]);
        Fake.Put(scene.User, "INBOX", "<fine-1@example.test>", scene.Member.Email, "Fine", "Text", Auth());

        await RunAsync();

        var first = await LogOfAsync(scene.MailboxId);
        first.Single(l => l.Status == EmailImportStatus.Retrying).Should().BeEquivalentTo(new { Attempts = 1, Reason = nameof(IOException) });
        first.Should().ContainSingle(l => l.Status == EmailImportStatus.Published, "the good message after it went through");
        (await CasesOfAsync(scene.Member.Id)).Should().ContainSingle(c => c.Title == "Fine", "the half-made draft of the poison message was discarded");
        Fake.In(scene.User, "INBOX").Should().ContainSingle("the poison message stays for its retries");

        await RunAsync();
        await RunAsync();

        var last = await LogOfAsync(scene.MailboxId);
        last.Single(l => l.Status == EmailImportStatus.Failed).Attempts.Should().Be(EmailImportLog.MaxAttempts);
        Fake.In(scene.User, "INBOX").Should().BeEmpty();
        Fake.In(scene.User, Quarantine).Should().ContainSingle("a failed message is moved to the quarantine folder, never deleted");
        (await CasesOfAsync(scene.Member.Id)).Should().ContainSingle();
        (await _factory.ReceivedMailsAsync(scene.Member.Email, 2, Ct)).Should().Contain(m => m.Subject == "Your message was not imported into iPath");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_SameMessageIdAgain_IsNotImportedTwice_AndARestartOnlyTidiesTheMailbox()
    {
        var scene = await SceneAsync("eiidem");
        Fake.Put(scene.User, "INBOX", "<idem-1@example.test>", scene.Member.Email, "Once", "Text", Auth());
        await RunAsync();

        // The delete after the import did not happen (a crash), or the same Message-ID arrives again.
        Fake.Put(scene.User, "INBOX", "<idem-1@example.test>", scene.Member.Email, "Once", "Text", Auth());
        await RunAsync();
        await RunAsync();

        (await CasesOfAsync(scene.Member.Id)).Should().ContainSingle();
        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle();
        Fake.In(scene.User, "INBOX").Should().BeEmpty("only the delete was repeated");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Run_AfterACrashWithADraftLeftBehind_DiscardsItAndImportsOnce()
    {
        var scene = await SceneAsync("eicrash");
        var leftover = await _factory.CreateCaseAsync(scene.Group.Id, scene.Member.Id, CaseState.Draft, Ct, title: "Half made");
        var message = Fake.Put(scene.User, "INBOX", "<crash-1@example.test>", scene.Member.Email, "Crash survivor", "Text", Auth());
        await _factory.SaveAsync(db => db.EmailImportLogs.Add(new EmailImportLog
        {
            Id = Guid.CreateVersion7(),
            MailboxId = scene.MailboxId,
            MessageKey = EmailImportRules.MessageKey(scene.MailboxId, message.Ref),
            Status = EmailImportStatus.Retrying,
            Attempts = 1,
            CaseId = leftover.Id,
            CreatedOn = _factory.Time.GetUtcNow(),
        }), Ct);

        await RunAsync();

        var cases = await CasesOfAsync(scene.Member.Id);
        cases.Should().ContainSingle().Which.Title.Should().Be("Crash survivor");
        (await LogOfAsync(scene.MailboxId)).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = EmailImportStatus.Published, Attempts = 2 });
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Log_HasNoTextOfTheMessage_InTheTableOrTheAnswers()
    {
        typeof(EmailImportLog).GetProperties().Where(p => p.PropertyType == typeof(string)).Select(p => p.Name)
            .Should().BeEquivalentTo([nameof(EmailImportLog.MailboxId), nameof(EmailImportLog.MessageKey), nameof(EmailImportLog.Sender), nameof(EmailImportLog.Reason)], "no text column may be added");
        var scene = await SceneAsync("eilog");
        Fake.Put(scene.User, "INBOX", "<log-1@example.test>", scene.Member.Email, "Zq-subject-marker", "Zq-body-marker", Auth(), [Png("zq-file-marker.png")]);
        await RunAsync();

        var rows = await scene.Admin.PostAsJsonAsync("/api/admin/email-import/log/search", new { mailboxId = scene.MailboxId }, Ct);
        var counts = await scene.Admin.PostAsJsonAsync("/api/admin/email-import/log/counts", new { mailboxId = scene.MailboxId }, Ct);

        rows.StatusCode.Should().Be(HttpStatusCode.OK);
        var shown = await rows.Content.ReadAsStringAsync(Ct) + await counts.Content.ReadAsStringAsync(Ct);
        shown.Should().Contain(scene.Member.Email.ToLowerInvariant()).And.Contain("Published");
        shown.Should().NotContain("Zq-");
        var stored = JsonSerializer.Serialize(await LogOfAsync(scene.MailboxId));
        stored.Should().NotContain("Zq-");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Mailbox_PasswordIsWriteOnly_ProtectedAtRest_AndANewServerNeedsItAgain()
    {
        var scene = await SceneAsync("eipw");

        var read = await scene.Admin.GetStringAsync("/api/admin/email-import", Ct);
        var settings = JsonSerializer.Deserialize<EmailImportSettingsDto>(read, JsonOptions)!;
        settings.Mailboxes.Single(m => m.Id == scene.MailboxId).PasswordSet.Should().BeTrue();
        read.Should().NotContain(Password);
        var raw = await _factory.WithDbContextAsync(db => db.SystemSettings.AsNoTracking().Select(s => s.Settings.EmailMailboxesJson).SingleAsync(Ct));
        raw.Should().NotContain(Password).And.Contain("passwordProtected");
        _factory.Services.GetRequiredService<ISecretProtector>().Unprotect(JsonDocument.Parse(raw!).RootElement.EnumerateArray().First(m => m.GetProperty("id").GetString() == scene.MailboxId).GetProperty("passwordProtected").GetString()!).Should().Be(Password);

        var moved = await scene.Admin.PutAsJsonAsync($"/api/admin/email-import/mailboxes/{scene.MailboxId}", new
        {
            version = settings.Version,
            name = "Test mailbox",
            host = "other.example.org",
            port = 993,
            security = "Tls",
            userName = "imap-user",
            afterImport = "Delete",
            defaultGroupId = scene.Group.Id,
            lookBackDays = 10,
            publishDirectly = true,
            requireSenderCheck = true,
            maxAttachmentMb = 1,
            maxAttachments = 5,
            enabled = true,
        }, Ct);

        moved.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await moved.ProblemCodeAsync(Ct)).Should().Be("Mailbox.PasswordRequired");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Check_ConnectsAndCounts_OrNamesWhatWentWrong_AndFetchNowAsksTheHost()
    {
        var scene = await SceneAsync("eichk");
        Fake.Put(scene.User, "INBOX", "<chk-1@example.test>", Mailpit.Recipient("x"), "One", "Text");
        Fake.Put(scene.User, "INBOX", "<chk-2@example.test>", Mailpit.Recipient("y"), "Two", "Text");

        var ok = await scene.Admin.PostAsync($"/api/admin/email-import/mailboxes/{scene.MailboxId}/check", null, Ct);
        (await ok.Content.ReadFromJsonAsync<MailboxCheckDto>(JsonOptions, Ct)).Should().BeEquivalentTo(new MailboxCheckDto(true, "Ok", 2));

        Fake.FailWith = "AuthenticationFailed";
        try
        {
            // The check is rate limited per admin: another admin asks.
            var other = (await _factory.SignedInClientAsync("eiadmin2", Ct, Roles.Admin)).Client;
            var bad = await other.PostAsync($"/api/admin/email-import/mailboxes/{scene.MailboxId}/check", null, Ct);
            (await bad.Content.ReadFromJsonAsync<MailboxCheckDto>(JsonOptions, Ct)).Should().BeEquivalentTo(new MailboxCheckDto(false, "AuthenticationFailed", null));
            await RunAsync();
        }
        finally
        {
            Fake.FailWith = null;
        }

        _factory.Services.GetRequiredService<EmailImportRunner>().StatusOf(scene.MailboxId)!.LastResult.Should().Be("AuthenticationFailed");
        (await scene.Admin.PostAsync("/api/admin/email-import/fetch", null, Ct)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    private static EmailImportApiFactory Initialize(EmailImportApiFactory factory)
    {
        factory.SkipIfUnavailable();
        _ = factory.Services;
        return factory;
    }
}

public abstract class EmailImportApiFactory(TestBackend backend) : ApiFactory(backend, ownsBackend: true)
{
    public FakeMailboxSource Mail { get; } = new();
}

public sealed class SqliteEmailImportApiFactory : EmailImportApiFactory
{
    public SqliteEmailImportApiFactory()
        : base(new TestBackend(new SqliteTestDatabase())) => ExtraServices = services => FakeMailboxSource.Register(services, Mail);
}

public sealed class PostgresEmailImportApiFactory : EmailImportApiFactory
{
    public PostgresEmailImportApiFactory()
        : base(new TestBackend(new PostgresTestDatabase())) => ExtraServices = services => FakeMailboxSource.Register(services, Mail);
}

public sealed class SqliteEmailImportTests(SqliteEmailImportApiFactory factory) : EmailImportTests(factory), IClassFixture<SqliteEmailImportApiFactory>;

public sealed class PostgresEmailImportTests(PostgresEmailImportApiFactory factory) : EmailImportTests(factory), IClassFixture<PostgresEmailImportApiFactory>;
