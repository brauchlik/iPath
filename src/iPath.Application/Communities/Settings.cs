using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.CaseAssist;
using iPath.Application.Mail;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Communities;

// The whole settings object (mockup 18), with the version token the next save must carry (V3). A missing row reads as the defaults.
// ReadOnlyMessage: as stored (null = the default sentence, which the band then shows).
public sealed record SystemSettingsDto(
    Guid? DefaultCommunityId,
    string? ContactAddress,
    int DraftRetentionDays,
    int EventLogRetentionDays,
    bool ReadOnly,
    string? ReadOnlyMessage,
    IReadOnlyList<string>? ActiveLanguages,
    bool AdminSetsImportedPasswords,
    string Version,
    bool CaseAssistEnabled = false,
    string? CaseAssistModel = null,
    bool AllowExternalAi = false,
    IReadOnlyList<AssistProviderInfo>? CaseAssistModels = null,
    string? CaseAssistDefaultModel = null,
    AssistUsageDto? CaseAssistToday = null,
    IReadOnlyList<AssistProviderStatus>? CaseAssistProviders = null,
    bool OpenSignUp = false,
    int ErrorLogRetentionDays = SystemSettings.DefaultErrorLogRetentionDays,
    bool RecordSignInAddress = false,
    bool MailPerNewCase = true,
    string? SummaryTemplate = null,
    string? TitleTemplate = null)
{
    public static SystemSettingsDto Of(SystemSettings? settings)
    {
        settings ??= SystemSettings.CreateDefaults();
        return new SystemSettingsDto(
            settings.DefaultCommunityId,
            settings.ContactAddress,
            settings.DraftRetentionDays,
            settings.EventLogRetentionDays,
            settings.ReadOnly,
            settings.Settings.ReadOnlyMessage,
            settings.ActiveLanguages,
            settings.AdminSetsImportedPasswords,
            settings.Version,
            settings.CaseAssistEnabled,
            settings.CaseAssistModel,
            settings.AllowExternalAi,
            OpenSignUp: settings.OpenSignUp,
            ErrorLogRetentionDays: settings.ErrorLogRetentionDays,
            RecordSignInAddress: settings.RecordSignInAddress,
            MailPerNewCase: settings.MailPerNewCase,
            SummaryTemplate: settings.SummaryTemplate ?? CaseSummaryTemplates.SummaryDefault,
            TitleTemplate: settings.TitleTemplate ?? CaseSummaryTemplates.TitleDefault);
    }

    // AI1a: what the model drop-down and the "today" line of the settings page need (the usable providers, the cap usage).
    public static async Task<SystemSettingsDto> WithCaseAssistAsync(SystemSettingsDto dto, ICaseAssistModels models, AssistLimits limits, IAppDbContext db, DateTimeOffset now, CancellationToken ct) =>
        dto with { CaseAssistModels = models.Usable, CaseAssistProviders = models.Configured, CaseAssistDefaultModel = models.DefaultProvider, CaseAssistToday = await AssistUsage.TodayAsync(db, limits, now, ct) };
}

public sealed record GetSystemSettings : IQuery<Result<SystemSettingsDto, Error>>;

public static class GetSystemSettingsHandler
{
    public static async Task<Result<SystemSettingsDto, Error>> Handle(
        GetSystemSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        ICaseAssistModels models,
        AssistLimits limits,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSettings, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var dto = SystemSettingsDto.Of(await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct));
        return await SystemSettingsDto.WithCaseAssistAsync(dto, models, limits, db, clock.UtcNow, ct);
    }
}

// What anyone may know before signing in: whether the site is read-only (the band), which languages are offered, and the contact address
// (public by design: Help shows it) (S5). The message is
// as stored (null: the UI shows its own default sentence in the reader's language). UiBuild (UPD1): the id of the UI build the server serves,
// filled in by the endpoint (null: no built UI is served); an open page that was built with another id shows "a new version is available".
// Version, Commit and BuiltOn (VERSION2) are the server's build (BuildInfo), also filled in by the endpoint: the About page and Admin > System show them.
// EnvironmentName (ENV1) is the installation's own label from the configuration (App:EnvironmentName), never from the database; the footer shows it.
// ManualUrl (MANLINK1, MANLINK2) is the address of the user manual from the configuration (App:ManualUrl; the project's manual unless the installation sets another address or "none"), also filled in by the endpoint; null: no link is shown.
// ConverterOpen (SCHEME1): the installation allows the case page's button that opens the Slide Converter by its ipath-wsi:// address (App:ConverterOpen, default on). ConverterUrl (CONVURL1) is the address of the Slide Converter's download page from the configuration (App:ConverterUrl; no default); null: the installation offers no Slide Converter and the pages hide it.
public sealed record SystemStatusDto(bool ReadOnly, string? ReadOnlyMessage, IReadOnlyList<string>? ActiveLanguages, string? ContactAddress, string? UiBuild = null, string? Version = null, string? Commit = null, DateTimeOffset? BuiltOn = null, string? EnvironmentName = null, string? ManualUrl = null, string? ConverterUrl = null, bool ConverterOpen = false);

public sealed record GetSystemStatus : IQuery<Result<SystemStatusDto, Error>>;

public static class GetSystemStatusHandler
{
    public static async Task<Result<SystemStatusDto, Error>> Handle(GetSystemStatus query, IAppDbContext db, CancellationToken ct)
    {
        var settings = await db.SystemSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return settings is null
            ? new SystemStatusDto(false, null, null, null)
            : new SystemStatusDto(settings.ReadOnly, settings.ReadOnly ? settings.Settings.ReadOnlyMessage : null, settings.ActiveLanguages, settings.ContactAddress);
    }
}

// One request per Save of the settings page: every field present, the version token of the read (V3, V5). Nothing is saved when a
// field is refused.
public sealed record SaveSystemSettings(string? Version, SystemSettingsValues Values);

public static class SaveSystemSettingsHandler
{
    public static async Task<Result<SystemSettingsDto, Error>> Handle(
        SaveSystemSettings command,
        IAuthorizer authorizer,
        IAdminStepUp stepUp,
        IAppDbContext db,
        ICaseAssistModels models,
        AssistLimits limits,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.ManageSettings, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (string.IsNullOrWhiteSpace(command.Version))
        {
            return ConcurrencyErrors.VersionRequired;
        }

        var settings = await db.SystemSettings.SingleOrDefaultAsync(ct);
        if (command.Version != (settings?.Version ?? VersionToken.Of(default)))
        {
            return ConcurrencyErrors.Stale;
        }

        // AI1a: a case assist field (and, REG1, the open sign-up switch) that is left out keeps its stored value (the full replacement is for the older fields).
        var values = command.Values with
        {
            CaseAssistEnabled = command.Values.CaseAssistEnabled ?? settings?.CaseAssistEnabled ?? false,
            CaseAssistModel = command.Values.CaseAssistModel ?? settings?.CaseAssistModel,
            AllowExternalAi = command.Values.AllowExternalAi ?? settings?.AllowExternalAi ?? false,
            OpenSignUp = command.Values.OpenSignUp ?? settings?.OpenSignUp ?? false,
            ErrorLogRetentionDays = command.Values.ErrorLogRetentionDays ?? settings?.Settings.ErrorLogRetentionDays,
            RecordSignInAddress = command.Values.RecordSignInAddress ?? settings?.RecordSignInAddress ?? false,
            MailPerNewCase = command.Values.MailPerNewCase ?? settings?.MailPerNewCase ?? true,
            SummaryTemplate = command.Values.SummaryTemplate ?? settings?.SummaryTemplate ?? CaseSummaryTemplates.SummaryDefault,
            TitleTemplate = command.Values.TitleTemplate ?? settings?.TitleTemplate ?? CaseSummaryTemplates.TitleDefault,
        };
        var summary = CaseSummaryTemplates.Validate(values.SummaryTemplate, false, "Settings.CaseTemplateInvalid", "summaryTemplate");
        if (summary.IsFailure) return summary.Error;
        var title = CaseSummaryTemplates.Validate(values.TitleTemplate, true, "Settings.CaseTemplateInvalid", "titleTemplate");
        if (title.IsFailure) return title.Error;
        values = values with { SummaryTemplate = summary.Value, TitleTemplate = title.Value };
        var data = SystemSettings.Validate(values);
        if (data.IsFailure)
        {
            return data.Error;
        }

        // Only a change of the model is checked, so a provider that was removed from the configuration never locks the other settings.
        if (data.Value.CaseAssistModel is { } model && model != settings?.CaseAssistModel && models.Usable.All(p => p.Name != model))
        {
            return SettingsErrors.CaseAssistModelUnknown;
        }

        // ADMIN2FA1: only the changes that weaken a guard need a verified session: letting administrators set the password of imported accounts, a
        // shorter event log (the only trail of an admin's own changes), (AI1a) letting case text go to a provider outside the organisation, and (SIGNIN1)
        // starting to record the network address of every sign-in (personal data). Switching those off needs nothing.
        var weakens = (data.Value.AdminSetsImportedPasswords && settings?.AdminSetsImportedPasswords != true)
            || (data.Value.AllowExternalAi && settings?.AllowExternalAi != true)
            || (data.Value.RecordSignInAddress && settings?.RecordSignInAddress != true)
            || (data.Value.EventLogRetentionDays ?? SystemSettings.DefaultEventLogRetentionDays) < (settings?.EventLogRetentionDays ?? SystemSettings.DefaultEventLogRetentionDays);
        if (weakens && await stepUp.RequireAsync(actor.Value, ct) is { IsFailure: true } refused)
        {
            return refused.Error;
        }

        if (command.Values.DefaultCommunityId is { } id && !await db.Communities.AnyAsync(c => c.Id == id, ct))
        {
            return CommunityErrors.NotFound(id);
        }

        var isNew = settings is null;
        settings ??= SystemSettings.CreateDefaults();
        settings.SetDefaultCommunity(command.Values.DefaultCommunityId, clock.UtcNow);
        settings.Update(data.Value, clock.UtcNow);
        if (isNew)
        {
            db.SystemSettings.Add(settings);
        }

        // The token of what will be saved: the audit stamp it gets on save (the same operation clock), or the old one when nothing changed.
        var changed = isNew || settings.DomainEvents.Count > 0;
        var saved = SystemSettingsDto.Of(settings) with { Version = changed ? VersionToken.Of(clock.UtcNow) : settings.Version };
        return await SystemSettingsDto.WithCaseAssistAsync(saved, models, limits, db, clock.UtcNow, ct);
    }
}
