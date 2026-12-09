using iPath.Domain.Notifications;
using iPath.Domain.Common;

namespace iPath.Domain.Accounts;

public sealed record ProfileValues(
    string? FirstName,
    string? FamilyName,
    string? Initials,
    string? Specialisation,
    string? Organisation,
    string? Phone,
    string? Street,
    string? PostalCode,
    string? City,
    string? Country,
    string? Title = null,
    bool? IsConsultant = null,
    ProfileExtras? Extras = null,
    bool? InAppMessagesBlocked = null);

// I1: imported from the legacy profile, not shown or editable in the UI yet. Null in ProfileValues means "not part of this
// edit": Update keeps the stored ones, so a profile edit through the API never drops them.
// LegacyRegisteredOn: the legacy registration date (person.entered), UTC; CreatedOn stays the import's.
public sealed record ProfileExtras(string? Subspecialisation, string? Qualification, string? Position, DateTimeOffset? LegacyRegisteredOn = null);

// What a user tells about themselves. Its id is the account's id. User name and email belong to the account and are
// deliberately not copied here, so the two can never drift apart.
public sealed class UserProfile : AuditableEntity
{
    public static readonly IReadOnlyDictionary<ProfileField, int> MaxLengths = new Dictionary<ProfileField, int>
    {
        [ProfileField.FirstName] = 100,
        [ProfileField.FamilyName] = 100,
        [ProfileField.Initials] = 10,
        [ProfileField.Specialisation] = 200,
        [ProfileField.Organisation] = 200,
        [ProfileField.Phone] = 50,
        [ProfileField.Street] = 200,
        [ProfileField.PostalCode] = 20,
        [ProfileField.City] = 100,
        [ProfileField.Country] = 100,
        [ProfileField.Title] = 100,
        [ProfileField.Subspecialisation] = 200,
        [ProfileField.Qualification] = 200,
        [ProfileField.Position] = 200,
    };

    private UserProfile(Guid id) : base(id)
    {
    }

    // Everything below lives in ONE json column (ProfileData); the properties are read-through for code outside queries.
    // A LINQ query reads Data.X.
    public ProfileData Data { get; private set; } = new();

    // The client's version token (X12): rides on ModifiedOn, so the profile needs no column of its own; "0" before the first save.
    public string Version => VersionToken.Of(ModifiedOn);

    public string? FirstName => Data.FirstName;

    public string? FamilyName => Data.FamilyName;

    public string? Initials => Data.Initials;

    public string? Specialisation => Data.Specialisation;

    public string? Organisation => Data.Organisation;

    public string? Phone => Data.Phone;

    public string? Street => Data.Street;

    public string? PostalCode => Data.PostalCode;

    public string? City => Data.City;

    public string? Country => Data.Country;

    // A short free text such as "Pathologist" or "Resident", shown on the person card.
    public string? Title => Data.Title;

    public bool IsConsultant => Data.IsConsultant;

    public bool InAppMessagesBlocked => Data.InAppMessagesBlocked;

    // NOTIF1: the default body-site filter for case notifications ("my organs"); empty means no filter.
    public IReadOnlyList<string> NotificationBodySites => Data.NotificationBodySites ?? [];

    // The codes are already checked (BodySiteFilter.Clean). Nothing else of the profile changes.
    public void SetNotificationBodySites(string[] codes) =>
        Data = Data with { NotificationBodySites = codes.Length == 0 ? null : codes };

    // NOTIF2: the default case-type ("method") filter for case notifications; empty means no filter. The same pattern as the body-site list.
    public IReadOnlyList<string> NotificationCaseTypes => Data.NotificationCaseTypes ?? [];

    // The values are already checked (CaseTypeFilter.Clean).
    public void SetNotificationCaseTypes(string[] values) =>
        Data = Data with { NotificationCaseTypes = values.Length == 0 ? null : values };

    // NOTIF2: the language of the mails that have templates in it (en, de or fr); null: English, as every other mail.
    public string? MailLanguage => Data.MailLanguage;

    public void SetMailLanguage(string? language) => Data = Data with { MailLanguage = language };

    // TASKMAIL1: opt-in mail for every task event that concerns this person; default off.
    public bool EmailTaskAlerts => Data.EmailTaskAlerts;

    public void SetEmailTaskAlerts(bool on) => Data = Data with { EmailTaskAlerts = on };

    // NOTIF3: opt-in mail for every new case of all my groups (a group's own choice beats it); default off.
    public bool EmailNewCases => Data.EmailNewCases;

    public void SetEmailNewCases(bool on) => Data = Data with { EmailNewCases = on };

    // NOTIF3: opt-in mail "you have n unread messages" (the daily digest of unread in-app messages); default off.
    public bool EmailUnreadMessages => Data.EmailUnreadMessages;

    public void SetEmailUnreadMessages(bool on) => Data = Data with { EmailUnreadMessages = on };

    // NOTIF4: the profile default of "include the case description in the mail" (a group's own choice beats it); absent reads as MailContentDefaults.UserIncludesCaseContent.
    public bool EmailIncludesCaseContent => Data.EmailIncludesCaseContent ?? MailContentDefaults.UserIncludesCaseContent;

    public void SetEmailIncludesCaseContent(bool on) => Data = Data with { EmailIncludesCaseContent = on };

    // A new account starts with its names; everything else is filled in later.
    public static Result<UserProfile, Error> Create(Guid userId, string? firstName, string? familyName)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(firstName))
        {
            errors[nameof(FirstName)] = ["First name is required."];
        }

        if (string.IsNullOrWhiteSpace(familyName))
        {
            errors[nameof(FamilyName)] = ["Family name is required."];
        }

        if (errors.Count > 0)
        {
            return new Error(ErrorType.Validation, "Profile.NamesRequired", "First and family name are required.", errors);
        }

        var profile = new UserProfile(userId);
        return profile.Update(new ProfileValues(firstName, familyName, null, null, null, null, null, null, null, null));
    }

    // For an account that has none yet (an import, or a profile lost some other way): every field is missing.
    public static UserProfile Empty(Guid userId) => new(userId);

    // The iPath-owned fields (ProfileData) are null when not part of this edit (the legacy refresh, a profile edit without the
    // switch): the stored value is kept.
    public Result<UserProfile, Error> Update(ProfileValues values)
    {
        var normalized = Normalize(values with { Extras = values.Extras ?? Extras() });
        var errors = Values(normalized)
            .Where(v => v.Value?.Length > MaxLengths[v.Field])
            .ToDictionary(v => v.Field.ToString(), v => new[] { $"{v.Field} must not be longer than {MaxLengths[v.Field]} characters." });
        if (errors.Count > 0)
        {
            return new Error(ErrorType.Validation, "Profile.TooLong", "Some profile fields are too long.", errors);
        }

        Data = new ProfileData
        {
            FirstName = normalized.FirstName,
            FamilyName = normalized.FamilyName,
            Initials = normalized.Initials,
            Specialisation = normalized.Specialisation,
            Organisation = normalized.Organisation,
            Phone = normalized.Phone,
            Street = normalized.Street,
            PostalCode = normalized.PostalCode,
            City = normalized.City,
            Country = normalized.Country,
            Title = normalized.Title,
            IsConsultant = values.IsConsultant ?? Data.IsConsultant,
            Subspecialisation = normalized.Extras!.Subspecialisation,
            Qualification = normalized.Extras.Qualification,
            Position = normalized.Extras.Position,
            LegacyRegisteredOn = normalized.Extras.LegacyRegisteredOn,
            InAppMessagesBlocked = values.InAppMessagesBlocked ?? Data.InAppMessagesBlocked,
            NotificationBodySites = Data.NotificationBodySites,
            EmailTaskAlerts = Data.EmailTaskAlerts,
            EmailNewCases = Data.EmailNewCases,
            EmailUnreadMessages = Data.EmailUnreadMessages,
            EmailIncludesCaseContent = Data.EmailIncludesCaseContent,
            NotificationCaseTypes = Data.NotificationCaseTypes,
            MailLanguage = Data.MailLanguage,
        };
        return this;
    }

    // A nag only: an incomplete profile never blocks anything.
    public IReadOnlyList<ProfileField> MissingFields(IEnumerable<ProfileField> required)
    {
        var current = Values(ToValues()).ToDictionary(v => v.Field, v => v.Value);
        return required.Distinct().Where(f => current[f] is null).ToList();
    }

    public ProfileValues ToValues() =>
        new(FirstName, FamilyName, Initials, Specialisation, Organisation, Phone, Street, PostalCode, City, Country, Title, IsConsultant, Extras());

    private ProfileExtras Extras() => new(Data.Subspecialisation, Data.Qualification, Data.Position, Data.LegacyRegisteredOn);

    private static ProfileValues Normalize(ProfileValues v) => new(
        Clean(v.FirstName),
        Clean(v.FamilyName),
        Clean(v.Initials),
        Clean(v.Specialisation),
        Clean(v.Organisation),
        Clean(v.Phone),
        Clean(v.Street),
        Clean(v.PostalCode),
        Clean(v.City),
        Clean(v.Country),
        Clean(v.Title),
        v.IsConsultant,
        v.Extras is { } e ? new ProfileExtras(Clean(e.Subspecialisation), Clean(e.Qualification), Clean(e.Position), e.LegacyRegisteredOn) : null);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IEnumerable<(ProfileField Field, string? Value)> Values(ProfileValues v) =>
    [
        (ProfileField.FirstName, v.FirstName),
        (ProfileField.FamilyName, v.FamilyName),
        (ProfileField.Initials, v.Initials),
        (ProfileField.Specialisation, v.Specialisation),
        (ProfileField.Organisation, v.Organisation),
        (ProfileField.Phone, v.Phone),
        (ProfileField.Street, v.Street),
        (ProfileField.PostalCode, v.PostalCode),
        (ProfileField.City, v.City),
        (ProfileField.Country, v.Country),
        (ProfileField.Title, v.Title),
        (ProfileField.Subspecialisation, v.Extras?.Subspecialisation),
        (ProfileField.Qualification, v.Extras?.Qualification),
        (ProfileField.Position, v.Extras?.Position),
    ];
}

// The profile as stored: one json object, so a new field never needs a column.
// iPath-owned fields (IsConsultant, InAppMessagesBlocked, NotificationBodySites, EmailTaskAlerts, any later preference) are null in ProfileValues for the import, kept by
// Update, ignored in RefreshProfile's comparison (the import owner, 7 and 8 Nov).
public sealed record ProfileData
{
    public string? FirstName { get; init; }

    public string? FamilyName { get; init; }

    public string? Initials { get; init; }

    public string? Specialisation { get; init; }

    public bool IsConsultant { get; init; }

    public string? Organisation { get; init; }

    public string? Street { get; init; }

    public string? PostalCode { get; init; }

    public string? City { get; init; }

    public string? Country { get; init; }

    public string? Phone { get; init; }

    public string? Title { get; init; }

    // I1: imported from the legacy profile, not shown or editable in the UI yet.
    public string? Subspecialisation { get; init; }

    public string? Qualification { get; init; }

    public string? Position { get; init; }

    public DateTimeOffset? LegacyRegisteredOn { get; init; }

    // N1a: off by default; a row stored before this field existed reads as false (allowed).
    public bool InAppMessagesBlocked { get; init; }

    // NOTIF1: the default notification filter; null (or a row stored before) reads as empty. iPath-owned, kept by Update.
    public string[]? NotificationBodySites { get; init; }

    // TASKMAIL1: "Email me about tasks"; off by default, an absent property reads as false. iPath-owned, kept by Update; the import never writes it.
    public bool EmailTaskAlerts { get; init; }

    // NOTIF2: the default case-type filter (null or absent reads as empty) and the language of the mails that exist in more than English (null or absent: English).
    // iPath-owned, kept by Update; the import never writes them.
    public string[]? NotificationCaseTypes { get; init; }

    public string? MailLanguage { get; init; }

    // NOTIF3: the profile default of "e-mail me about every new case" and "e-mail me about unread messages"; both off by default, an absent property reads
    // as false (so nobody who did not switch it on gets these mails). iPath-owned, kept by Update; the import never writes them.
    public bool EmailNewCases { get; init; }

    public bool EmailUnreadMessages { get; init; }

    // NOTIF4: the profile default of "include the case description in the mail"; null (absent, every profile stored before) reads as MailContentDefaults.UserIncludesCaseContent.
    // iPath-owned, kept by Update; the import never writes it.
    public bool? EmailIncludesCaseContent { get; init; }
}
