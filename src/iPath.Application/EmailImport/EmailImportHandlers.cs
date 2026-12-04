using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.EmailImport;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.EmailImport;

// EMAILIN1: Admin > System > Mail import. System admins only (ManageEmailImport). Nothing here returns the password: the DTO has no field for it. Saving and removing a
// mailbox are sensitive functions (the verified session, ADMIN2FA1); reading, "Check mailbox", "Fetch now" and the log are not.
public sealed record MailboxDto(
    string Id,
    string Name,
    string Host,
    int Port,
    MailSecurity Security,
    string UserName,
    bool PasswordSet,
    DateTimeOffset? PasswordSetOn,
    bool PasswordUnreadable,
    string Folder,
    string? QuarantineFolder,
    MailboxAfterImport AfterImport,
    string? ProcessedFolder,
    Guid DefaultGroupId,
    string? DefaultGroupName,
    int LookBackDays,
    bool PublishDirectly,
    bool RequireSenderCheck,
    int MaxAttachmentMb,
    int MaxAttachments,
    bool Enabled,
    MailboxRunStatus? Status);

public sealed record EmailImportGroupChoiceDto(Guid Id, string Name, string Community);

public sealed record EmailImportSettingsDto(IReadOnlyList<MailboxDto> Mailboxes, IReadOnlyList<EmailImportGroupChoiceDto> Groups, bool Running, string Version);

internal static class EmailImportView
{
    public static async Task<EmailImportSettingsDto> BuildAsync(IAppDbContext db, ISecretProtector protector, IEmailImportRunner runner, SystemSettings? row, string version, CancellationToken ct)
    {
        var groups = await db.Groups.AsNoTracking()
            .Join(db.Communities.AsNoTracking(), g => g.CommunityId, c => c.Id, (g, c) => new { g.Id, GroupName = g.Name, Community = c.Name })
            .OrderBy(g => g.Community).ThenBy(g => g.GroupName)
            .ToListAsync(ct);
        var names = groups.ToDictionary(g => g.Id, g => g.GroupName);
        var mailboxes = (row?.GetMailboxes() ?? []).Select(m => new MailboxDto(
            m.Id,
            m.Name,
            m.Host,
            m.Port,
            m.Security,
            m.UserName,
            m.PasswordProtected is not null,
            m.PasswordSetOn,
            m.PasswordProtected is not null && protector.Unprotect(m.PasswordProtected) is null,
            m.Folder,
            m.QuarantineFolder,
            m.AfterImport,
            m.ProcessedFolder,
            m.DefaultGroupId,
            names.GetValueOrDefault(m.DefaultGroupId),
            m.LookBackDays,
            m.PublishDirectly,
            m.RequireSenderCheck,
            m.MaxAttachmentMb,
            m.MaxAttachments,
            m.Enabled,
            runner.StatusOf(m.Id))).ToList();
        return new EmailImportSettingsDto([.. mailboxes], [.. groups.Select(g => new EmailImportGroupChoiceDto(g.Id, g.GroupName, g.Community))], runner.IsRunning, version);
    }
}

public sealed record GetEmailImportSettings : IQuery<Result<EmailImportSettingsDto, Error>>;

public static class GetEmailImportSettingsHandler
{
    public static async Task<Result<EmailImportSettingsDto, Error>> Handle(
        GetEmailImportSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        ISecretProtector protector,
        IEmailImportRunner runner,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return await EmailImportView.BuildAsync(db, protector, runner, row, row?.Version ?? VersionToken.Of(default), ct);
    }
}

// Add or replace one mailbox: every field of the form (a full replacement). Password: null keeps the stored one, a text replaces it; ClearPassword drops it. The
// password is write-only: the print of this record hides it.
public sealed record SaveMailbox(string Id, string? Version, MailboxValues Values, string? Password, bool ClearPassword)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }
}

public static class SaveMailboxHandler
{
    public static async Task<Result<EmailImportSettingsDto, Error>> Handle(
        SaveMailbox command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ISecretProtector protector,
        IEmailImportRunner runner,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // Where the mail is read from and whether a mail becomes a published case decide who can put content in front of a group: a sensitive function.
        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        if (!SystemSettings.IsValidMailboxId(command.Id))
        {
            return MailboxErrors.IdInvalid;
        }

        var stored = row?.GetMailboxes().FirstOrDefault(m => m.Id == command.Id);
        if (stored is null && (row?.GetMailboxes().Count ?? 0) >= SystemSettings.MaxMailboxes)
        {
            return MailboxErrors.TooMany;
        }

        var password = SystemSettings.ValidateMailboxPassword(command.Password, command.ClearPassword);
        if (password.IsFailure)
        {
            return password.Error;
        }

        var protectedPassword = stored?.PasswordProtected;
        var setOn = stored?.PasswordSetOn;
        var passwordChanged = false;
        if (password.Value is { } plain)
        {
            protectedPassword = protector.Protect(plain);
            setOn = clock.UtcNow;
            passwordChanged = true;
        }
        else if (command.ClearPassword)
        {
            protectedPassword = null;
            setOn = null;
            passwordChanged = stored?.PasswordProtected is not null;
        }

        var next = SystemSettings.ValidateMailbox(command.Id, command.Values, protectedPassword, setOn);
        if (next.IsFailure)
        {
            return next.Error;
        }

        if (!await db.Groups.AnyAsync(g => g.Id == next.Value.DefaultGroupId, ct))
        {
            return MailboxErrors.GroupNotFound;
        }

        if (stored is not null && !passwordChanged && SystemSettings.ChangesMailboxRoute(stored, next.Value))
        {
            return MailboxErrors.PasswordRouteChanged;
        }

        if (next.Value.PasswordProtected is null && next.Value.Enabled)
        {
            return MailboxErrors.PasswordRequired;
        }

        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        row.SaveMailbox(next.Value, passwordChanged, clock.UtcNow);
        if (isNew)
        {
            db.SystemSettings.Add(row);
        }

        var changed = isNew || row.DomainEvents.Count > 0;
        return await EmailImportView.BuildAsync(db, protector, runner, row, changed ? VersionToken.Of(clock.UtcNow) : row.Version, ct);
    }
}

public sealed record RemoveMailbox(string Id, string? Version);

public static class RemoveMailboxHandler
{
    public static async Task<Result<EmailImportSettingsDto, Error>> Handle(
        RemoveMailbox command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ISecretProtector protector,
        IEmailImportRunner runner,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (row?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        if (row is null || !row.RemoveMailbox(command.Id, clock.UtcNow))
        {
            return MailboxErrors.NotFound;
        }

        return await EmailImportView.BuildAsync(db, protector, runner, row, VersionToken.Of(clock.UtcNow), ct);
    }
}

// Connects with the saved values, opens the folder and counts its messages. Reads nothing else and changes nothing.
public sealed record CheckMailbox(string Id);

public static class CheckMailboxHandler
{
    public static async Task<Result<MailboxCheckDto, Error>> Handle(CheckMailbox command, IAuthorizer authorizer, IAppDbContext db, IEmailImportRunner runner, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (row?.GetMailboxes().All(m => m.Id != command.Id) != false)
        {
            return MailboxErrors.NotFound;
        }

        return await runner.CheckAsync(command.Id, ct);
    }
}

public sealed record FetchNowResult(bool Started);

public sealed record FetchMailboxesNow;

public static class FetchMailboxesNowHandler
{
    public static async Task<Result<FetchNowResult, Error>> Handle(FetchMailboxesNow command, IAuthorizer authorizer, IEmailImportRunner runner, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return runner.RequestFetch() ? new FetchNowResult(true) : MailboxErrors.Busy;
    }
}

// The log: a status per message, never a subject, a text or a file name.
public sealed record EmailImportLogRow(
    Guid Id,
    string MailboxId,
    string? Sender,
    EmailImportStatus Status,
    string? Reason,
    Guid? CaseId,
    int Files,
    int FilesSkipped,
    int Attempts,
    DateTimeOffset CreatedOn,
    DateTimeOffset? ProcessedOn);

public sealed record SearchEmailImportLog(string? MailboxId, EmailImportStatus? Status, int Page = 1, int PageSize = 25) : IQuery<Result<PagedResult<EmailImportLogRow>, Error>>;

public sealed record EmailImportLogCounts(int All, IReadOnlyDictionary<string, int> ByStatus);

public sealed record CountEmailImportLog(string? MailboxId) : IQuery<Result<EmailImportLogCounts, Error>>;

public static class SearchEmailImportLogHandler
{
    public static async Task<Result<PagedResult<EmailImportLogRow>, Error>> Handle(SearchEmailImportLog query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListRequest.MaxPageSize)
        {
            return ListErrors.InvalidPage;
        }

        var rows = db.EmailImportLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.MailboxId))
        {
            rows = rows.Where(r => r.MailboxId == query.MailboxId);
        }

        if (query.Status is { } status)
        {
            rows = rows.Where(r => r.Status == status);
        }

        var total = await rows.CountAsync(ct);
        var page = await rows.OrderByDescending(r => r.CreatedOn).ThenByDescending(r => r.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(r => new EmailImportLogRow(r.Id, r.MailboxId, r.Sender, r.Status, r.Reason, r.CaseId, r.Files, r.FilesSkipped, r.Attempts, r.CreatedOn, r.ProcessedOn))
            .ToListAsync(ct);
        return new PagedResult<EmailImportLogRow>(page, query.Page, query.PageSize, total);
    }
}

public static class CountEmailImportLogHandler
{
    public static async Task<Result<EmailImportLogCounts, Error>> Handle(CountEmailImportLog query, IAuthorizer authorizer, IAppDbContext db, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageEmailImport, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var rows = db.EmailImportLogs.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.MailboxId))
        {
            rows = rows.Where(r => r.MailboxId == query.MailboxId);
        }

        var counts = await rows.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var byStatus = Enum.GetValues<EmailImportStatus>().ToDictionary(s => s.ToString(), s => counts.FirstOrDefault(c => c.Key == s)?.Count ?? 0);
        return new EmailImportLogCounts(byStatus.Values.Sum(), byStatus);
    }
}
