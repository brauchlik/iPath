using System.Text.RegularExpressions;
using iPath.Domain.Common;

namespace iPath.Domain.Communities;

// What the settings page saves in one go (mockup 18). Every field is present: a full replacement, never a silent clear.
public sealed record SystemSettingsValues(
    Guid? DefaultCommunityId,
    string? ContactAddress,
    int? DraftRetentionDays,
    int? EventLogRetentionDays,
    bool? ReadOnly,
    string? ReadOnlyMessage,
    IReadOnlyList<string>? ActiveLanguages,
    bool? AdminSetsImportedPasswords,
    bool? CaseAssistEnabled = null,
    string? CaseAssistModel = null,
    bool? AllowExternalAi = null,
    bool? OpenSignUp = null,
    int? ErrorLogRetentionDays = null,
    bool? RecordSignInAddress = null,
    bool? MailPerNewCase = null,
    string? SummaryTemplate = null,
    string? TitleTemplate = null);

// The system settings: one row with a fixed id, created the first time a setting is saved. DefaultCommunityId (A6) is a column; the
// rest of the settings live in one json column, like the community's and the group's, so a later setting needs no migration.
public sealed partial class SystemSettings : AuditableEntity
{
    public const int DefaultDraftRetentionDays = 30;
    public const int DefaultEventLogRetentionDays = 365;
    public const int MaxRetentionDays = 3650;

    // ERRLOG1: the developer's error log is a diagnostic aid, not a record: a month by default, a week to a year at most.
    public const int DefaultErrorLogRetentionDays = 30;
    public const int MinErrorLogRetentionDays = 7;
    public const int MaxErrorLogRetentionDays = 365;

    // The audit table is the only trail; a day's worth would let the admin erase the record of their own changes the next night.
    public const int MinEventLogRetentionDays = 90;
    public const int ContactAddressMaxLength = 200;
    public const int ReadOnlyMessageMaxLength = 500;
    public const int MaxLanguages = 20;
    public const int CaseAssistModelMaxLength = 50;
    public const string SourceLanguage = "en";
    public const string DefaultReadOnlyMessage = "The site is in read-only mode for maintenance. You can read, but not post or change anything. Please try again later.";

    public static readonly Guid SingletonId = new("0199a9c0-0000-7000-8000-0000000000f1");

    private SystemSettings(Guid id) : base(id)
    {
    }

    public Guid? DefaultCommunityId { get; private set; }

    public SystemSettingsData Settings { get; private set; } = new();

    public string? ContactAddress => Settings.ContactAddress;

    public int DraftRetentionDays => Settings.DraftRetentionDays ?? DefaultDraftRetentionDays;

    public int EventLogRetentionDays => Settings.EventLogRetentionDays ?? DefaultEventLogRetentionDays;

    public int ErrorLogRetentionDays => Settings.ErrorLogRetentionDays ?? DefaultErrorLogRetentionDays;

    public bool ReadOnly => Settings.ReadOnly;

    public string ReadOnlyMessage => Settings.ReadOnlyMessage ?? DefaultReadOnlyMessage;

    // Null: every language the app ships. English is always in.
    public IReadOnlyList<string>? ActiveLanguages => Settings.ActiveLanguages;

    // PWSET1: an administrator may set the password of an imported account its owner has not taken over yet. Off by default.
    public bool AdminSetsImportedPasswords => Settings.AdminSetsImportedPasswords;

    // AI1a: case assist is off until a system admin switches it on; the model is a configured provider's name (null: the configured default).
    public bool CaseAssistEnabled => Settings.CaseAssistEnabled;

    public string? CaseAssistModel => Settings.CaseAssistModel;

    // AI1a: a provider outside the organisation's own network is called only while this is on. Off by default; sensitive (a verified admin session).
    public bool AllowExternalAi => Settings.AllowExternalAi;

    // REG1: with no community link and no usable default community, a sign-up still makes an account (without an application) while this is on.
    // Off by default: then registration needs a community, as before.
    public bool OpenSignUp => Settings.OpenSignUp;

    // SIGNIN1: the sign-in entries of the event log carry the network address while this is on. Off by default; the address is personal data.
    public bool RecordSignInAddress => Settings.RecordSignInAddress;

    // NOTIF2: one mail per new case (the whole feature, for every group). On by default (an absent property reads as on); off: no new-case mail is created, the bell rows stay.
    public bool MailPerNewCase => Settings.MailPerNewCase ?? true;

    // SUMTPL1: the system default templates used when a community has no override (null/blank = built-in default).
    public string? SummaryTemplate => Settings.SummaryTemplate;

    public string? TitleTemplate => Settings.TitleTemplate;

    public string Version => VersionToken.Of(ModifiedOn);

    public static SystemSettings CreateDefaults() => new(SingletonId);

    public void SetDefaultCommunity(Guid? communityId, DateTimeOffset now)
    {
        if (communityId == DefaultCommunityId)
        {
            return;
        }

        Raise(new DefaultCommunityChanged(DefaultCommunityId, communityId, now));
        DefaultCommunityId = communityId;
    }

    // The values as they will be stored, or why they cannot be. DefaultCommunityId is the caller's to check (it needs the database).
    public static Result<SystemSettingsData, Error> Validate(SystemSettingsValues values)
    {
        var contact = Clean(values.ContactAddress);
        if (contact is not null && (contact.Length > ContactAddressMaxLength || !EmailAddress.IsValid(contact) || contact.IndexOfAny(['?', '&', '%', '"']) >= 0))
        {
            return SettingsErrors.ContactAddress;
        }

        if (values.DraftRetentionDays is not (>= 1 and <= MaxRetentionDays))
        {
            return SettingsErrors.DraftRetention;
        }

        if (values.EventLogRetentionDays is not (>= MinEventLogRetentionDays and <= MaxRetentionDays))
        {
            return SettingsErrors.EventLogRetention;
        }

        if (values.ErrorLogRetentionDays is not null and not (>= MinErrorLogRetentionDays and <= MaxErrorLogRetentionDays))
        {
            return SettingsErrors.ErrorLogRetention;
        }

        if (values.ReadOnly is null)
        {
            return SettingsErrors.ReadOnlyRequired;
        }

        if (values.AdminSetsImportedPasswords is null)
        {
            return SettingsErrors.AdminSetsImportedPasswordsRequired;
        }

        var model = Clean(values.CaseAssistModel);
        if (model is not null && (model.Length > CaseAssistModelMaxLength || !AssistProviderName().IsMatch(model)))
        {
            return SettingsErrors.CaseAssistModel;
        }

        var message = Clean(values.ReadOnlyMessage);
        if (message?.Length > ReadOnlyMessageMaxLength)
        {
            return SettingsErrors.ReadOnlyMessage;
        }

        IReadOnlyList<string>? languages = null;
        if (values.ActiveLanguages is { } given)
        {
            var codes = given.Select(c => c?.Trim() ?? string.Empty).Append(SourceLanguage).Distinct(StringComparer.Ordinal).ToList();
            if (codes.Count > MaxLanguages || codes.Any(c => !LanguageCode().IsMatch(c)))
            {
                return SettingsErrors.Languages;
            }

            languages = codes.Order(StringComparer.Ordinal).ToList();
        }

        return new SystemSettingsData
        {
            ContactAddress = contact,
            DraftRetentionDays = values.DraftRetentionDays,
            EventLogRetentionDays = values.EventLogRetentionDays,
            ReadOnly = values.ReadOnly.Value,
            ReadOnlyMessage = message,
            ActiveLanguages = languages,
            AdminSetsImportedPasswords = values.AdminSetsImportedPasswords.Value,
            CaseAssistEnabled = values.CaseAssistEnabled ?? false,
            CaseAssistModel = model,
            AllowExternalAi = values.AllowExternalAi ?? false,
            OpenSignUp = values.OpenSignUp ?? false,
            ErrorLogRetentionDays = values.ErrorLogRetentionDays,
            RecordSignInAddress = values.RecordSignInAddress ?? false,
            MailPerNewCase = values.MailPerNewCase ?? true,
            SummaryTemplate = string.IsNullOrWhiteSpace(values.SummaryTemplate) ? null : values.SummaryTemplate!.Trim(),
            TitleTemplate = string.IsNullOrWhiteSpace(values.TitleTemplate) ? null : values.TitleTemplate!.Trim(),
        };
    }

    // Takes validated data (Validate). One audit entry names the changed fields; nothing is raised when nothing changed.
    public void Update(SystemSettingsData data, DateTimeOffset now)
    {
        var changed = new List<string>();
        Track(changed, nameof(ContactAddress), Settings.ContactAddress, data.ContactAddress);
        Track(changed, nameof(DraftRetentionDays), DraftRetentionDays, data.DraftRetentionDays);
        Track(changed, nameof(EventLogRetentionDays), EventLogRetentionDays, data.EventLogRetentionDays);
        Track(changed, nameof(ErrorLogRetentionDays), ErrorLogRetentionDays, data.ErrorLogRetentionDays ?? DefaultErrorLogRetentionDays);
        Track(changed, nameof(ReadOnly), Settings.ReadOnly, data.ReadOnly);
        Track(changed, nameof(ReadOnlyMessage), Settings.ReadOnlyMessage, data.ReadOnlyMessage);
        Track(changed, nameof(AdminSetsImportedPasswords), Settings.AdminSetsImportedPasswords, data.AdminSetsImportedPasswords);
        Track(changed, nameof(CaseAssistEnabled), Settings.CaseAssistEnabled, data.CaseAssistEnabled);
        Track(changed, nameof(CaseAssistModel), Settings.CaseAssistModel, data.CaseAssistModel);
        Track(changed, nameof(AllowExternalAi), Settings.AllowExternalAi, data.AllowExternalAi);
        Track(changed, nameof(OpenSignUp), Settings.OpenSignUp, data.OpenSignUp);
        Track(changed, nameof(RecordSignInAddress), Settings.RecordSignInAddress, data.RecordSignInAddress);
        Track(changed, nameof(MailPerNewCase), MailPerNewCase, data.MailPerNewCase ?? true);
        Track(changed, nameof(SummaryTemplate), Settings.SummaryTemplate, data.SummaryTemplate);
        Track(changed, nameof(TitleTemplate), Settings.TitleTemplate, data.TitleTemplate);
        if (!(Settings.ActiveLanguages ?? []).SequenceEqual(data.ActiveLanguages ?? []))
        {
            changed.Add(nameof(ActiveLanguages));
        }

        if (changed.Count == 0)
        {
            return;
        }

        Raise(new SystemSettingsChanged(changed, data.ReadOnly != Settings.ReadOnly ? data.ReadOnly : null, now));

        // The page's fields only: the outgoing mail settings and the sending pause (SystemSettings.Mail.cs) have their own saves.
        Settings = Settings with
        {
            ContactAddress = data.ContactAddress,
            DraftRetentionDays = data.DraftRetentionDays,
            EventLogRetentionDays = data.EventLogRetentionDays,
            ReadOnly = data.ReadOnly,
            ReadOnlyMessage = data.ReadOnlyMessage,
            ActiveLanguages = data.ActiveLanguages,
            AdminSetsImportedPasswords = data.AdminSetsImportedPasswords,
            CaseAssistEnabled = data.CaseAssistEnabled,
            CaseAssistModel = data.CaseAssistModel,
            AllowExternalAi = data.AllowExternalAi,
            OpenSignUp = data.OpenSignUp,
            ErrorLogRetentionDays = data.ErrorLogRetentionDays,
            RecordSignInAddress = data.RecordSignInAddress,
            MailPerNewCase = data.MailPerNewCase,
            SummaryTemplate = data.SummaryTemplate,
            TitleTemplate = data.TitleTemplate,
        };
    }

    private static void Track<T>(List<string> changed, string field, T? old, T? @new)
    {
        if (!EqualityComparer<T>.Default.Equals(old, @new))
        {
            changed.Add(field);
        }
    }

    private static string? Clean(string? text)
    {
        var kept = new string((text ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return kept.Length == 0 ? null : kept;
    }

    [GeneratedRegex("^[a-z]{2,3}(-[A-Za-z]{2,4})?$")]
    private static partial Regex LanguageCode();

    // The name of a configured provider (Ai:Providers:<name>): letters, digits, dash and underscore.
    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex AssistProviderName();
}

// One json column; absent values mean the default (SystemSettings), so a row stored before a setting existed reads as the default.
public sealed record SystemSettingsData
{
    public string? ContactAddress { get; init; }

    public int? DraftRetentionDays { get; init; }

    public int? EventLogRetentionDays { get; init; }

    public bool ReadOnly { get; init; }

    public string? ReadOnlyMessage { get; init; }

    public IReadOnlyList<string>? ActiveLanguages { get; init; }

    // PWSET1. Absent (a row stored before) = off.
    public bool AdminSetsImportedPasswords { get; init; }

    // AI1a. Absent (a row stored before) = off, no model chosen, external providers not allowed.
    public bool CaseAssistEnabled { get; init; }

    public string? CaseAssistModel { get; init; }

    public bool AllowExternalAi { get; init; }

    // REG1. Absent (a row stored before) = off.
    public bool OpenSignUp { get; init; }

    // ERRLOG1. Absent (a row stored before) = the default.
    public int? ErrorLogRetentionDays { get; init; }

    // SIGNIN1. Absent (a row stored before) = off.
    public bool RecordSignInAddress { get; init; }

    // NOTIF2. Absent (a row stored before) and true = on; false = no mail per new case.
    public bool? MailPerNewCase { get; init; }

    // SUMTPL1: null/blank = the built-in default summary/title template.
    public string? SummaryTemplate { get; init; }

    public string? TitleTemplate { get; init; }

    // E1 outgoing mail (SystemSettings.Mail.cs). Flat, like the rest. All null: use the Mail:* configuration.
    public string? MailHost { get; init; }

    public int? MailPort { get; init; }

    public MailSecurity? MailSecurity { get; init; }

    public string? MailUserName { get; init; }

    public string? MailFromAddress { get; init; }

    public string? MailFromName { get; init; }

    public string? MailReplyTo { get; init; }

    // Data Protection output, never the password. Null: not set.
    public string? MailPasswordProtected { get; init; }

    public DateTimeOffset? MailPasswordSetOn { get; init; }

    // GOOGLE1 sign-in providers (SystemSettings.SignIn.cs). Flat, like the rest. Secrets are Data Protection output, never the secret. Nothing set (and
    // not enabled): the Authentication:* configuration is used. Absent (a row stored before) = off.
    public bool GoogleEnabled { get; init; }

    public string? GoogleClientId { get; init; }

    public string? GoogleClientSecretProtected { get; init; }

    public DateTimeOffset? GoogleSecretSetOn { get; init; }

    public bool OidcEnabled { get; init; }

    public string? OidcAuthority { get; init; }

    public string? OidcClientId { get; init; }

    public string? OidcDisplayName { get; init; }

    public string? OidcClientSecretProtected { get; init; }

    public DateTimeOffset? OidcSecretSetOn { get; init; }

    // PUSH1 push notifications (SystemSettings.Push.cs). Flat, like the rest. The key is Data Protection output, never the key. Absent (a row stored before) = off.
    public bool PushEnabled { get; init; }

    public string? PushProjectId { get; init; }

    public string? PushKeyProtected { get; init; }

    public DateTimeOffset? PushKeySetOn { get; init; }

    public DateTimeOffset? SendingPausedOn { get; init; }

    public Guid? SendingPausedBy { get; init; }

    // STORE1 (SystemSettings.Storage.cs): the storage profiles made in the admin area as one json text (a list of StorageProfileData), and the
    // default profile they chose. Absent: only the profiles of the environment, and its default.
    public string? StorageProfilesJson { get; init; }

    public string? DefaultStorageProfile { get; init; }

    // EMAILIN1 (SystemSettings.EmailImport.cs): the mailboxes cases are made from, as one json text (a list of MailboxData). Absent: none.
    public string? EmailMailboxesJson { get; init; }

    // The generated print of a record would list the protected password.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("ReadOnly = ").Append(ReadOnly);
        return true;
    }
}

public static class SettingsErrors
{
    public static readonly Error ContactAddress = Error.Validation("Settings.ContactAddress", "contactAddress", $"The contact address must be one plain e-mail address of at most {SystemSettings.ContactAddressMaxLength} characters (no quotes, ?, & or %).");

    public static readonly Error DraftRetention = Error.Validation("Settings.DraftRetention", "draftRetentionDays", $"Keep deleted drafts for 1 to {SystemSettings.MaxRetentionDays} days.");

    public static readonly Error EventLogRetention = Error.Validation("Settings.EventLogRetention", "eventLogRetentionDays", $"Keep the event log for {SystemSettings.MinEventLogRetentionDays} to {SystemSettings.MaxRetentionDays} days.");

    public static readonly Error ErrorLogRetention = Error.Validation("Settings.ErrorLogRetention", "errorLogRetentionDays", $"Keep the error log for {SystemSettings.MinErrorLogRetentionDays} to {SystemSettings.MaxErrorLogRetentionDays} days.");

    public static readonly Error ReadOnlyRequired = Error.Validation("Settings.ReadOnlyRequired", "readOnly", "Read-only mode must be on or off.");

    public static readonly Error ReadOnlyMessage = Error.Validation("Settings.ReadOnlyMessage", "readOnlyMessage", $"The message must not be longer than {SystemSettings.ReadOnlyMessageMaxLength} characters.");

    public static readonly Error AdminSetsImportedPasswordsRequired = Error.Validation("Settings.AdminSetsImportedPasswordsRequired", "adminSetsImportedPasswords", "The setting for administrators setting the password of imported accounts must be on or off.");

    public static readonly Error CaseAssistModel = Error.Validation("Settings.CaseAssistModel", "caseAssistModel", "The case assist model is the name of a configured provider.");

    public static readonly Error CaseAssistModelUnknown = Error.Validation("Settings.CaseAssistModelUnknown", "caseAssistModel", "That model is not available on this server.");

    public static readonly Error SlideScanInvalid = Error.Validation("Settings.SlideScanInvalid", "slideScan", "Slide Scan upload is inherit, on or off.");

    public static readonly Error CaseFieldInvalid = Error.Validation("Settings.CaseFieldInvalid", "caseFields", "Show case type and show subtitle are inherit, on or off.");

    public static readonly Error Languages = Error.Validation("Settings.Languages", "activeLanguages", "Active languages are language codes such as de or fr (at most 20).");
}
