using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Push;

// PUSH1. System admins only. Nothing here returns the key or the stored (protected) value: the DTO has no field for it, only "set" and since when.
// State: "Off", "KeyMissing", "KeyUnreadable" or "On" (the admin page's one status line).
public sealed record PushSettingsDto(
    bool Enabled,
    string? ProjectId,
    PushValueSource ProjectIdSource,
    bool KeySet,
    DateTimeOffset? KeySetOn,
    PushValueSource KeySource,
    string State,
    string Version)
{
    public static PushSettingsDto Of(SystemSettings? row, IPushKeyProtector protector, IPushConfiguration configuration)
    {
        var settings = (row ?? SystemSettings.CreateDefaults()).Settings;
        var effective = PushResolver.Resolve(settings, protector, configuration);
        return new PushSettingsDto(
            settings.PushEnabled,
            effective.ProjectId,
            effective.ProjectIdSource,
            settings.PushKeyProtected is not null,
            settings.PushKeySetOn,
            effective.KeySource,
            effective.State.ToString(),
            (row ?? SystemSettings.CreateDefaults()).Version);
    }
}

public sealed record GetPushSettings : IQuery<Result<PushSettingsDto, Error>>;

public static class GetPushSettingsHandler
{
    public static async Task<Result<PushSettingsDto, Error>> Handle(
        GetPushSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        IPushKeyProtector protector,
        IPushConfiguration configuration,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManagePush, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return PushSettingsDto.Of(await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct), protector, configuration);
    }
}

// One request per Save: the switch and the project id (null = empty), the version of the read. ServiceAccountKey: null keeps the stored key, a text (the JSON
// file) replaces it; ClearKey drops it.
public sealed record SavePushSettings(string? Version, PushValues Values, string? ServiceAccountKey, bool ClearKey)
{
    // The generated print of a record would list the key.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version);
        return true;
    }
}

public static class SavePushSettingsHandler
{
    public static async Task<Result<PushSettingsDto, Error>> Handle(
        SavePushSettings command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        IPushKeyProtector protector,
        IPushConfiguration configuration,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManagePush, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        // A sensitive admin function (ADMIN2FA1): the key lets this server send to every paired phone of the Firebase project. Reading stays free.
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

        var values = SystemSettings.ValidatePush(command.Values);
        if (values.IsFailure)
        {
            return values.Error;
        }

        if (command.ClearKey && command.ServiceAccountKey is not null)
        {
            return PushErrors.KeyBoth;
        }

        string? newProtected = null;
        if (command.ServiceAccountKey is not null)
        {
            // Checked as a key before anything is stored; the answer never repeats a part of it.
            var account = PushServiceAccountKey.Parse(command.ServiceAccountKey);
            if (account.IsFailure)
            {
                return account.Error;
            }

            newProtected = protector.Protect(command.ServiceAccountKey);
        }

        var isNew = row is null;
        row ??= SystemSettings.CreateDefaults();
        var stored = row.Settings;
        var hasProject = values.Value.ProjectId is not null || !string.IsNullOrWhiteSpace(configuration.ProjectId);
        var hasKey = newProtected is not null || (stored.PushKeyProtected is not null && !command.ClearKey) || (stored.PushKeyProtected is null && configuration.KeyFileConfigured);
        if (values.Value.Enabled && (!hasProject || !hasKey))
        {
            return PushErrors.Incomplete;
        }

        row.UpdatePush(values.Value, newProtected, command.ClearKey, clock.UtcNow);
        if (isNew && row.DomainEvents.Count > 0)
        {
            db.SystemSettings.Add(row);
        }

        var dto = PushSettingsDto.Of(row, protector, configuration);
        return row.DomainEvents.Count > 0 ? dto with { Version = VersionToken.Of(clock.UtcNow) } : dto with { Version = isNew ? VersionToken.Of(default) : row.Version };
    }
}
