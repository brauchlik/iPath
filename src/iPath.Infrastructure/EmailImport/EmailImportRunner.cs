using System.Collections.Concurrent;
using System.Threading.Channels;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Cases;
using iPath.Application.EmailImport;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.EmailImport;
using iPath.Domain.Groups;
using iPath.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wolverine;

namespace iPath.Infrastructure.EmailImport;

// EMAILIN1: reads the mailboxes and makes a case of each new message. One instance (a lock), every message in a scope of its own, every failure caught per
// message, so a poison message never blocks the others.
//
// Restart safe and idempotent: the log row (unique on mailbox and Message-ID hash) is written BEFORE the work with the attempt counted, and made final in one
// save together with the confirmation mail. A message with a final row is never imported again (a crash between the import and the delete or move only repeats
// the delete or move). A crash after the case was made but before the row was final leaves a Retrying row with the case id: the next run finds the case, and if
// it is still a draft it is discarded and the message is imported afresh (a published one stands: the row is finished from it).
// The case is made as the sender (ActingAs) through the handlers a request uses: the rules, the audit, the notifications and the upload limits are the normal ones.
public sealed class EmailImportRunner(
    IServiceScopeFactory scopes,
    IMailboxSource source,
    ISecretProtector protector,
    EmailImportSettings settings,
    TimeProvider time,
    ILogger<EmailImportRunner> logger) : IEmailImportRunner
{
    private const int MaxBouncesPerRun = 25;
    private static readonly TimeSpan BounceMemory = TimeSpan.FromDays(14);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly ConcurrentDictionary<string, MailboxRunStatus> _status = new();

    public bool IsRunning => _gate.CurrentCount == 0;

    public MailboxRunStatus? StatusOf(string mailboxId) => _status.GetValueOrDefault(mailboxId);

    public bool RequestFetch() => !IsRunning && _requests.Writer.TryWrite(true);

    public async Task WaitForRequestAsync(CancellationToken ct) => await _requests.Reader.ReadAsync(ct);

    public async Task<MailboxCheckDto> CheckAsync(string mailboxId, CancellationToken ct)
    {
        MailboxData? mailbox;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
            mailbox = row?.GetMailboxes().FirstOrDefault(m => m.Id == mailboxId);
        }

        if (mailbox is null)
        {
            return new MailboxCheckDto(false, "NotFound", null);
        }

        if (mailbox.PasswordProtected is null)
        {
            return new MailboxCheckDto(false, "NoPassword", null);
        }

        var password = protector.Unprotect(mailbox.PasswordProtected);
        if (password is null)
        {
            return new MailboxCheckDto(false, "SecretUnreadable", null);
        }

        try
        {
            await using var session = await source.OpenAsync(Connection(mailbox, password), ct);
            return new MailboxCheckDto(true, "Ok", await session.CountAsync(ct));
        }
        catch (MailboxException ex)
        {
            return new MailboxCheckDto(false, ex.Code, null);
        }
    }

    // One pass over every enabled mailbox. False when a pass is going on already (nothing was done). Also the entry point of the tests.
    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
        {
            return false;
        }

        try
        {
            List<MailboxData> mailboxes;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);

                // A read-only site (maintenance) takes nothing in: the mail stays where it is.
                mailboxes = row is null || row.ReadOnly ? [] : [.. row.GetMailboxes().Where(m => m.Enabled)];
            }

            var bounces = 0;
            foreach (var mailbox in mailboxes)
            {
                try
                {
                    var done = await RunMailboxAsync(mailbox, () => bounces++ < MaxBouncesPerRun, ct);
                    _status[mailbox.Id] = new MailboxRunStatus(Now(), "Ok", done);
                }
                catch (MailboxException ex)
                {
                    _status[mailbox.Id] = new MailboxRunStatus(Now(), ex.Code, 0);
                    logger.LogWarning("Mailbox {MailboxId} could not be read: {Code}", mailbox.Id, ex.Code);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _status[mailbox.Id] = new MailboxRunStatus(Now(), "Failed", 0);
                    logger.LogError("Mailbox {MailboxId} run failed with {ExceptionType}", mailbox.Id, ex.GetType().Name);
                }
            }

            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private DateTimeOffset Now() => OperationClock.TruncateToMicroseconds(time.GetUtcNow());

    private static MailboxConnection Connection(MailboxData mailbox, string password) =>
        new(mailbox.Host, mailbox.Port, mailbox.Security, mailbox.UserName, password, mailbox.Folder);

    private async Task<int> RunMailboxAsync(MailboxData mailbox, Func<bool> bounceAllowed, CancellationToken ct)
    {
        if (mailbox.PasswordProtected is null || protector.Unprotect(mailbox.PasswordProtected) is not { } password)
        {
            throw new MailboxException(mailbox.PasswordProtected is null ? "NoPassword" : "SecretUnreadable");
        }

        await using var session = await source.OpenAsync(Connection(mailbox, password), ct);
        var listed = await session.ListAsync(Now().AddDays(-mailbox.LookBackDays), EmailImportSettings.ListLimit, ct);
        var keys = listed.ToDictionary(m => m, m => EmailImportRules.MessageKey(mailbox.Id, m));
        var known = await KnownAsync(mailbox.Id, keys.Values, ct);

        var done = 0;
        foreach (var message in listed)
        {
            var key = keys[message];
            if (known.TryGetValue(key, out var existing) && existing.IsFinal)
            {
                // Dealt with earlier (a crash before the delete or move, or a copy of the same Message-ID): only the mailbox is tidied.
                await TidyAsync(mailbox, session, message, existing.Status, ct);
                continue;
            }

            if (done >= settings.MaxMessagesPerRun)
            {
                break;
            }

            await ProcessAsync(mailbox, session, message, key, existing, bounceAllowed, ct);
            done++;
        }

        return done;
    }

    private async Task<Dictionary<string, (EmailImportStatus Status, bool IsFinal)>> KnownAsync(string mailboxId, IEnumerable<string> keys, CancellationToken ct)
    {
        var result = new Dictionary<string, (EmailImportStatus, bool)>();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var chunk in keys.Chunk(500))
        {
            var rows = await db.EmailImportLogs.AsNoTracking().Where(l => l.MailboxId == mailboxId && chunk.Contains(l.MessageKey)).Select(l => new { l.MessageKey, l.Status }).ToListAsync(ct);
            foreach (var row in rows)
            {
                result[row.MessageKey] = (row.Status, row.Status != EmailImportStatus.Retrying);
            }
        }

        return result;
    }

    // What the mailbox does with a message once it is dealt with. A failed one is moved to the quarantine folder when there is one, else left alone (never deleted:
    // it may be a message that only needs a repaired setting); a retrying one stays.
    private async Task TidyAsync(MailboxData mailbox, IMailboxSession session, MailboxMessageRef message, EmailImportStatus status, CancellationToken ct)
    {
        try
        {
            if (status == EmailImportStatus.Retrying)
            {
                return;
            }

            if (status == EmailImportStatus.Failed)
            {
                if (mailbox.QuarantineFolder is { } quarantine && !mailbox.QuarantineFolder.Equals(mailbox.Folder, StringComparison.OrdinalIgnoreCase))
                {
                    await session.MoveAsync(message, quarantine, ct);
                }

                return;
            }

            if (mailbox.AfterImport == MailboxAfterImport.Move && mailbox.ProcessedFolder is { } processed)
            {
                await session.MoveAsync(message, processed, ct);
            }
            else
            {
                await session.DeleteAsync(message, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The row is final: the next run tries the delete or move again. The server's text is not logged (it can name the folder or the account).
            logger.LogWarning("A message of mailbox {MailboxId} could not be moved or deleted ({ExceptionType})", mailbox.Id, ex.GetType().Name);
        }
    }

    private sealed class Attempt
    {
        public string? Sender { get; set; }

        public Guid? UserId { get; set; }

        public string? UserName { get; set; }

        public string? UserAddress { get; set; }

        public Guid? CaseId { get; set; }
    }

    private sealed record Outcome(EmailImportStatus Status, string? Reason, Guid? CaseId = null, int Files = 0, int FilesSkipped = 0, EmailImportConfirmationMail? Mail = null);

    private async Task ProcessAsync(MailboxData mailbox, IMailboxSession session, MailboxMessageRef message, string key, (EmailImportStatus Status, bool IsFinal) existing, Func<bool> bounceAllowed, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = Now();
        var log = await db.EmailImportLogs.SingleOrDefaultAsync(l => l.MailboxId == mailbox.Id && l.MessageKey == key, ct);
        if (log is null)
        {
            log = new EmailImportLog { Id = Guid.CreateVersion7(now), MailboxId = mailbox.Id, MessageKey = key, Status = EmailImportStatus.Retrying, CreatedOn = now };
            db.EmailImportLogs.Add(log);
        }

        // A run that was killed mid-message left its attempt counted; after the last attempt there is no other.
        var attempt = new Attempt { CaseId = log.CaseId };
        if (log.Attempts >= EmailImportLog.MaxAttempts)
        {
            await FinishAsync(scope, mailbox, session, message, log, attempt, new Outcome(EmailImportStatus.Failed, log.Reason ?? "Interrupted"), ct);
            return;
        }

        log.Attempts++;
        await db.SaveChangesAsync(ct);
        try
        {
            if (message.Size > MaxMessageBytes)
            {
                await FinishAsync(scope, mailbox, session, message, log, attempt, new Outcome(EmailImportStatus.Failed, "MessageTooLarge"), ct);
                return;
            }

            var outcome = await ImportAsync(scope, mailbox, session, message, log, attempt, bounceAllowed, ct);
            await FinishAsync(scope, mailbox, session, message, log, attempt, outcome, ct);
        }
        catch (OperationCanceledException)
        {
            // Shutting down: an interrupted attempt does not count.
            log.Attempts--;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            // Only the type name is kept: the message of an exception can quote the mail or the server.
            logger.LogWarning("A message of mailbox {MailboxId} failed with {ExceptionType} (attempt {Attempt})", mailbox.Id, ex.GetType().Name, log.Attempts);
            await DiscardPartialAsync(attempt, ct);
            var reason = Cut(ex is MailboxException known ? known.Code : ex.GetType().Name);
            if (log.Attempts >= EmailImportLog.MaxAttempts)
            {
                await FinishAsync(scope, mailbox, session, message, log, attempt, new Outcome(EmailImportStatus.Failed, reason), ct);
            }
            else
            {
                db.ChangeTracker.Clear();
                var again = await db.EmailImportLogs.SingleAsync(l => l.Id == log.Id, ct);
                again.Reason = reason;
                again.CaseId = null;
                again.Sender = attempt.Sender;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    // Larger than every limit allows (the total cap, with the base64 growth and some room): not even downloaded.
    private static readonly long MaxMessageBytes = (long)SystemSettings.MailboxTotalMb * 1024 * 1024 * 3 / 2;

    private static string Cut(string reason) => EmailImportRules.Cut(reason, EmailImportLog.ReasonMaxLength);

    private async Task FinishAsync(IServiceScope scope, MailboxData mailbox, IMailboxSession session, MailboxMessageRef message, EmailImportLog log, Attempt attempt, Outcome outcome, CancellationToken ct)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        log.Status = outcome.Status;
        log.Reason = outcome.Reason is null ? null : Cut(outcome.Reason);
        log.CaseId = outcome.CaseId;
        log.Files = outcome.Files;
        log.FilesSkipped = outcome.FilesSkipped;
        log.Sender = attempt.Sender;
        log.ProcessedOn = Now();

        // The confirmation goes with the final row in one save: the row and the mail stand or fall together.
        var mail = outcome.Mail ?? DefaultMail(outcome, attempt, scope);
        if (mail is not null && attempt.UserAddress is { } address)
        {
            _ = scope.ServiceProvider.GetRequiredService<IMailQueue>().Enqueue(address, mail);
        }

        await db.SaveChangesAsync(ct);
        await TidyAsync(mailbox, session, message, outcome.Status, ct);
    }

    // Rejected and Failed tell the sender (a known account) that nothing was imported and why; Published and Draft come with their own mail.
    private static EmailImportConfirmationMail? DefaultMail(Outcome outcome, Attempt attempt, IServiceScope scope) =>
        outcome.Status is EmailImportStatus.Rejected or EmailImportStatus.Failed && attempt.UserName is not null
            ? new EmailImportConfirmationMail(attempt.UserName, "NotImported", null, null, outcome.Reason, false, false, [])
            : null;

    private async Task<Outcome> ImportAsync(IServiceScope scope, MailboxData mailbox, IMailboxSession session, MailboxMessageRef message, EmailImportLog log, Attempt attempt, Func<bool> bounceAllowed, CancellationToken ct)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var incoming = await session.ReadAsync(message, ct);
        if (incoming is null)
        {
            return new Outcome(EmailImportStatus.Ignored, "Gone");
        }

        attempt.Sender = incoming.FromAddress is { } from ? EmailImportRules.Cut(from, EmailAddress.MaxLength) : null;
        var kind = EmailImportRules.Classify(incoming, out var kindReason);
        if (kind == IncomingKind.Bounce)
        {
            await NoteBounceAsync(scope, incoming, bounceAllowed, ct);
            return new Outcome(EmailImportStatus.Ignored, kindReason);
        }

        if (kind == IncomingKind.AutoReply)
        {
            return new Outcome(EmailImportStatus.Ignored, kindReason);
        }

        var user = await FindSenderAsync(scope, incoming.FromAddress, ct);
        if (user is null)
        {
            return new Outcome(EmailImportStatus.UnknownSender, null);
        }

        attempt.UserId = user.Id;
        attempt.UserName = PersonNames.ShownUserName(user.UserName) ?? "there";
        attempt.UserAddress = user.Email;
        var authentication = mailbox.RequireSenderCheck ? EmailImportRules.Authenticate(incoming.Headers, incoming.FromAddress) : SenderAuthentication.Passed;
        if (authentication == SenderAuthentication.Failed)
        {
            return new Outcome(EmailImportStatus.SenderNotVerified, null);
        }

        // The provider added no header: the check could not be made. The row says so, so the admin sees that the setting does nothing for this mailbox.
        var note = authentication == SenderAuthentication.Absent ? "NoAuthenticationResults" : null;

        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roles = await users.GetRolesAsync(user);
        var actor = new Actor(user.Id, roles.Contains(Roles.Admin), roles.Contains(Roles.Developer), null);

        var (title, tag) = EmailImportRules.SplitSubject(incoming.Subject);
        var group = await ChooseGroupAsync(db, actor, mailbox, tag, ct);
        if (group.Chosen is null)
        {
            return new Outcome(EmailImportStatus.Rejected, group.Reason);
        }

        var text = incoming.Text;
        var shortened = text.Length > Case.DescriptionMaxLength;
        if (shortened)
        {
            text = text[..Case.DescriptionMaxLength];
        }

        if (title.Length == 0 && text.Length == 0 && incoming.Attachments.Count == 0)
        {
            return new Outcome(EmailImportStatus.Rejected, "Empty");
        }

        using var acting = ActingAs.Begin(user.Id);

        // A retry finds what an interrupted attempt left: a published case stands, a draft is discarded and the message imported afresh.
        if (attempt.CaseId is { } earlier)
        {
            var state = await db.Cases.AsNoTracking().Where(c => c.Id == earlier).Select(c => (CaseState?)c.State).SingleOrDefaultAsync(ct);
            if (state == CaseState.Published)
            {
                var files = await db.CaseImages.CountAsync(i => i.CaseId == earlier, ct);
                return Done(scope, attempt, group.Chosen, earlier, EmailImportStatus.Published, note, files, 0, shortened, group.TagNotFound, []);
            }

            await DiscardPartialAsync(attempt, ct);
            attempt.CaseId = null;
        }

        var started = await InvokeAsync<Result<CaseVersionDto, Error>>(new StartCase(group.Chosen.Id, EmailImportRules.Cut(title, Case.TitleMaxLength), null, null, text.Length == 0 ? null : text), ct);
        if (started.IsFailure)
        {
            return started.Error.Type == ErrorType.Unavailable
                ? throw new InvalidOperationException(started.Error.Code)
                : new Outcome(EmailImportStatus.Rejected, started.Error.Code);
        }

        var caseId = started.Value.Id;
        attempt.CaseId = caseId;
        log.CaseId = caseId;
        await db.SaveChangesAsync(ct);

        var skipped = new List<EmailImportSkippedFile>();
        var stored = await StoreAttachmentsAsync(mailbox, incoming, caseId, skipped, ct);

        var version = await db.Cases.AsNoTracking().Where(c => c.Id == caseId).Select(c => c.Version).SingleAsync(ct);
        var status = EmailImportStatus.Draft;
        var reason = mailbox.PublishDirectly ? note : "DraftOnly";
        if (mailbox.PublishDirectly)
        {
            var published = await InvokeAsync<Result<CaseVersionDto, Error>>(new PublishCase(caseId, version), ct);
            if (published.IsSuccess)
            {
                status = EmailImportStatus.Published;
            }
            else
            {
                reason = published.Error.Code;
            }
        }

        return Done(scope, attempt, group.Chosen, caseId, status, reason, stored, skipped.Count, shortened, group.TagNotFound, skipped);
    }

    private static Outcome Done(IServiceScope scope, Attempt attempt, Group group, Guid caseId, EmailImportStatus status, string? reason, int files, int skippedCount, bool shortened, bool tagNotFound, IReadOnlyList<EmailImportSkippedFile> skipped)
    {
        var account = scope.ServiceProvider.GetRequiredService<AccountSettings>();
        var mail = new EmailImportConfirmationMail(
            attempt.UserName ?? "there",
            status.ToString(),
            account.CaseLink(caseId),
            group.Name,
            status == EmailImportStatus.Draft ? reason : null,
            tagNotFound,
            shortened,
            [.. skipped.Take(EmailImportRules.TotalSkippedNamed)]);
        return new Outcome(status, reason, caseId, files, skippedCount, mail);
    }

    // The attachments become case files through the upload handler: its size cap, type check, hash, quotas and the community's storage profile (with the
    // spool of STORE4) apply. A file it refuses is left out and named in the confirmation; a store that is down is not a refusal of the file: it fails the message.
    private async Task<int> StoreAttachmentsAsync(MailboxData mailbox, IncomingMessage incoming, Guid caseId, List<EmailImportSkippedFile> skipped, CancellationToken ct)
    {
        var maxBytes = (long)mailbox.MaxAttachmentMb * 1024 * 1024;
        var totalCap = (long)SystemSettings.MailboxTotalMb * 1024 * 1024;
        long total = 0;
        var stored = 0;
        var number = 0;
        foreach (var attachment in incoming.Attachments)
        {
            number++;
            var name = AttachmentName(attachment.FileName, number);
            if (stored + skipped.Count >= mailbox.MaxAttachments)
            {
                skipped.Add(new EmailImportSkippedFile(name, "TooManyAttachments"));
                continue;
            }

            // The size in the mail is base64 text: the file is about three quarters of it.
            if (attachment.SizeHint is { } hint && hint / 4 * 3 > maxBytes)
            {
                skipped.Add(new EmailImportSkippedFile(name, "TooLarge"));
                continue;
            }

            await using var stream = await attachment.OpenAsync(ct);
            if (stream.Length > maxBytes)
            {
                skipped.Add(new EmailImportSkippedFile(name, "TooLarge"));
                continue;
            }

            if (total + stream.Length > totalCap)
            {
                skipped.Add(new EmailImportSkippedFile(name, "TotalTooLarge"));
                continue;
            }

            var result = await InvokeAsync<Result<CaseImageDto, Error>>(new UploadCaseImage(caseId, _ => Task.FromResult(new UploadedFile(name, stream, null))), ct);
            if (result.IsSuccess)
            {
                stored++;
                total += stream.Length;
            }
            else if (result.Error.Type == ErrorType.Unavailable)
            {
                throw new InvalidOperationException(result.Error.Code);
            }
            else
            {
                skipped.Add(new EmailImportSkippedFile(name, result.Error.Code));
            }
        }

        return stored;
    }

    private static string AttachmentName(string? name, int number)
    {
        var plain = string.IsNullOrWhiteSpace(name) ? null : Path.GetFileName(name.Replace('\\', '/').Trim());
        return string.IsNullOrWhiteSpace(plain) ? $"attachment-{number}" : EmailImportRules.Cut(plain, CaseImage.OriginalFileNameMaxLength);
    }

    // A fresh scope per call: the handler's own unit of work, never the one of the log row.
    private async Task<T> InvokeAsync<T>(object message, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<T>(message, ct);
    }

    private async Task DiscardPartialAsync(Attempt attempt, CancellationToken ct)
    {
        if (attempt.CaseId is not { } caseId || attempt.UserId is not { } userId)
        {
            return;
        }

        try
        {
            using var acting = ActingAs.Begin(userId);
            await InvokeAsync<Result<Unit, Error>>(new DiscardCase(caseId), ct);
            attempt.CaseId = null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The draft stays in the sender's own drafts (the daily cleanup of old drafts takes it); the retry makes a new one.
            logger.LogWarning("A partial case of the mail import could not be discarded ({ExceptionType})", ex.GetType().Name);
        }
    }

    private sealed record GroupChoice(Group? Chosen, bool TagNotFound, string? Reason);

    // The tag names a group (by its name); it counts when the sender may start cases there. Otherwise the mailbox's default group. Two groups of the same name:
    // the one in the default group's community, else the default group.
    private static async Task<GroupChoice> ChooseGroupAsync(AppDbContext db, Actor actor, MailboxData mailbox, string? tag, CancellationToken ct)
    {
        var fallback = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Id == mailbox.DefaultGroupId, ct);
        if (tag is not null)
        {
            var key = EmailImportRules.GroupKey(tag);
            var named = await db.Groups.AsNoTracking().Where(g => g.NormalizedName == key).ToListAsync(ct);
            var allowed = new List<Group>();
            foreach (var candidate in named)
            {
                if (await ContentAccess.MayStartCaseAsync(db, actor, candidate, ct))
                {
                    allowed.Add(candidate);
                }
            }

            var pick = allowed.Count == 1 ? allowed[0] : allowed.FirstOrDefault(g => g.CommunityId == fallback?.CommunityId);
            if (pick is not null)
            {
                return new GroupChoice(pick, false, null);
            }
        }

        if (fallback is null)
        {
            return new GroupChoice(null, false, "GroupMissing");
        }

        return await ContentAccess.MayStartCaseAsync(db, actor, fallback, ct)
            ? new GroupChoice(fallback, tag is not null, null)
            : new GroupChoice(null, false, "NotAllowedInGroup");
    }

    // The From address matched to an active, confirmed account that can act. Two accounts with the same address are not told apart: unknown.
    private static async Task<User?> FindSenderAsync(IServiceScope scope, string? address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var normalized = address.Trim().ToUpperInvariant();
        var ids = await db.Users.AsNoTracking().Where(User.CanActWhere).Where(u => u.NormalizedEmail == normalized).Select(u => u.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? await scope.ServiceProvider.GetRequiredService<UserManager<User>>().FindByIdAsync(ids[0].ToString()) is { } found && found.CanAct ? found : null : null;
    }

    // A permanent "no such address" for an address that we mailed lately: the alerts of that account are switched off, as the sender's own refusal does (the same
    // port). A notice for an address we never mailed is not believed: anyone can write one.
    private async Task NoteBounceAsync(IServiceScope scope, IncomingMessage incoming, Func<bool> allowed, CancellationToken ct)
    {
        if (incoming.DeliveryReport is null)
        {
            return;
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var since = Now() - BounceMemory;
        foreach (var notice in EmailImportRules.Bounces(incoming.DeliveryReport).Where(n => EmailImportRules.AddressDoesNotExist(n.Status)))
        {
            var recipient = notice.Recipient.ToLowerInvariant();
            if (!allowed() || !await db.MailMessages.AnyAsync(m => m.Recipient.ToLower() == recipient && m.CreatedOn >= since, ct))
            {
                continue;
            }

            await scope.ServiceProvider.GetRequiredService<IBounceSuspension>().SuspendAsync(notice.Recipient, notice.Status, ct);
        }
    }
}
