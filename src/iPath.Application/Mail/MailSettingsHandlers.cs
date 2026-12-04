using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Mail;

// E1 rules M1 to M7 and P1 to P5. Nothing here returns the password or the stored (protected) value: the DTO has no field for it.
public sealed record MailSettingsDto(
    string? Host,
    int? Port,
    MailSecurity? Security,
    string? UserName,
    string? FromAddress,
    string? FromName,
    string? ReplyTo,
    bool PasswordSet,
    DateTimeOffset? PasswordSetOn,
    bool PasswordUnreadable,
    MailSource Source,
    bool SendingPaused,
    DateTimeOffset? SendingPausedOn,
    string? SendingPausedBy,
    string Version)
{
    // What the sender would use for this row: the saved server if its password can be read, else the configuration, else nothing.
    // Worked out from the row itself, so the answer of a save already shows the saved state.
    public static MailSource SourceOf(SystemSettings? row, ISecretProtector protector, IMailConfiguration mail)
    {
        var settings = row?.Settings;
        if (settings?.MailHost is null)
        {
            return mail.ConfigurationIsSet ? MailSource.Configuration : MailSource.None;
        }

        return settings.MailPasswordProtected is { } stored && protector.Unprotect(stored) is null ? MailSource.None : MailSource.Settings;
    }

    public static MailSettingsDto Of(SystemSettings? row, ISecretProtector protector, MailSource source, string? pausedBy)
    {
        var settings = (row ?? SystemSettings.CreateDefaults()).Settings;
        var stored = settings.MailPasswordProtected;
        return new MailSettingsDto(
            settings.MailHost,
            settings.MailPort,
            settings.MailSecurity,
            settings.MailUserName,
            settings.MailFromAddress,
            settings.MailFromName,
            settings.MailReplyTo,
            stored is not null,
            settings.MailPasswordSetOn,
            stored is not null && protector.Unprotect(stored) is null,
            source,
            settings.SendingPausedOn is not null,
            settings.SendingPausedOn,
            pausedBy,
            (row ?? SystemSettings.CreateDefaults()).Version);
    }
}

public sealed record GetMailSettings : IQuery<Result<MailSettingsDto, Error>>;

public static class GetMailSettingsHandler
{
    public static async Task<Result<MailSettingsDto, Error>> Handle(
        GetMailSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        ISecretProtector protector,
        IMailConfiguration mail,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return MailSettingsDto.Of(row, protector, MailSettingsDto.SourceOf(row, protector, mail), await PausedByAsync(db, row, ct));
    }

    internal static async Task<string?> PausedByAsync(IAppDbContext db, SystemSettings? row, CancellationToken ct)
    {
        if (row?.Settings.SendingPausedBy is not { } id)
        {
            return null;
        }

        var name = await db.UserNames.Where(u => u.Id == id).Select(u => u.UserName).SingleOrDefaultAsync(ct);
        return PersonNames.ShownUserName(name);
    }
}

// One request per Save of the Sending settings (M2). Password: null keeps the stored one, a text replaces it; ClearPassword drops it (M3).
public sealed record SaveMailSettings(string? Version, OutgoingMailValues Values, string? Password, bool ClearPassword)
{
    // The generated print of a record would list the password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public static class SaveMailSettingsHandler
{
    public static async Task<Result<MailSettingsDto, Error>> Handle(
        SaveMailSettings command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ISecretProtector protector,
        IMailConfiguration mail,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // ADMIN2FA1: where outgoing mail goes decides who receives the reset links, so saving it (the password and clear-password path with it) is a
        // sensitive function. Reading the settings stays free.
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

        var values = SystemSettings.ValidateOutgoing(command.Values);
        if (values.IsFailure)
        {
            return values.Error;
        }

        var password = SystemSettings.ValidatePassword(command.Password, command.ClearPassword);
        if (password.IsFailure)
        {
            return password.Error;
        }

        if (row is not null && row.ChangesRouteOfStoredPassword(values.Value) && password.Value is null && !command.ClearPassword)
        {
            return MailSettingsErrors.PasswordRequired;
        }

        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        row.UpdateOutgoing(values.Value, password.Value is { } plain ? protector.Protect(plain) : null, command.ClearPassword, clock.UtcNow);
        if (isNew)
        {
            db.SystemSettings.Add(row);
        }

        var changed = isNew || row.DomainEvents.Count > 0;
        var dto = MailSettingsDto.Of(row, protector, MailSettingsDto.SourceOf(row, protector, mail), await GetMailSettingsHandler.PausedByAsync(db, row, ct));
        return dto with { Version = changed ? VersionToken.Of(clock.UtcNow) : row.Version };
    }
}

// P1: idempotent; a change is audited and moves the settings version.
public sealed record PauseMailSending;

public sealed record ResumeMailSending;

public static class PauseMailSendingHandler
{
    public static async Task<Result<Unit, Error>> Handle(PauseMailSending command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var row = await db.SystemSettings.SingleOrDefaultAsync(ct);
        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        if (row.PauseSending(actor.Value.UserId, clock.UtcNow) && isNew)
        {
            db.SystemSettings.Add(row);
        }

        return Unit.Value;
    }
}

public static class ResumeMailSendingHandler
{
    public static async Task<Result<Unit, Error>> Handle(ResumeMailSending command, IAuthorizer authorizer, IAppDbContext db, IOperationClock clock, CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        (await db.SystemSettings.SingleOrDefaultAsync(ct))?.ResumeSending(clock.UtcNow);
        return Unit.Value;
    }
}

public sealed record MailSendNowResult(int Queued);

// P3: does not override the pause.
public sealed record SendMailQueueNow;

public static class SendMailQueueNowHandler
{
    public static async Task<Result<MailSendNowResult, Error>> Handle(
        SendMailQueueNow command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IMailQueueControl control,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageMail, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if ((await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct))?.SendingPaused == true)
        {
            return MailSettingsErrors.Paused;
        }

        return new MailSendNowResult(await control.MakeQueuedMailDueAsync(ct));
    }
}
