using iPath.Domain.Cases;
using iPath.Domain.Common;

namespace iPath.Domain.Notifications;

// NOTIF1: which case events a person wants from one group.
[Flags]
public enum NotificationSources
{
    None = 0,
    NewCase = 1,
    CommentOnAnyCase = 2,
    CommentOnMyCase = 4,

    // NOTIF3: an e-mail (beside the bell row) for a new case of the group. Opt-in: never part of DefaultSources. Meaningful only together with
    // NewCaseMailOwn; without it the person's profile default decides.
    NewCaseMail = 8,

    // NOTIF3: the row carries the person's own mail choice for this group (the NewCaseMail bit), which beats the profile default. Stored in the same
    // integer column, so a row written before NOTIF3 (bits 1 to 4 only) reads as "use the profile default", i.e. no mail unless the profile says so.
    NewCaseMailOwn = 16,

    // NOTIF4: "include the case description in the new-case mail": the row's own choice (NewCaseContent, valid with NewCaseContentOwn) beats the profile default.
    // The same two-bit pattern as the mail bits, so a row written before NOTIF4 has neither and follows the profile default (MailContentDefaults).
    NewCaseContent = 32,

    NewCaseContentOwn = 64,

    // NOTIF5: an e-mail (beside the bell row) for a new comment on any case of the group, and for a new comment on my case. Opt-in, and unlike the new-case mail there is
    // no profile default: the mail goes out only while the row carries both bits of the pair (the choice and its "own" marker), so a row written before NOTIF5 reads as off.
    CommentOnAnyCaseMail = 128,

    CommentOnAnyCaseMailOwn = 256,

    CommentOnMyCaseMail = 512,

    CommentOnMyCaseMailOwn = 1024,
}

public static class NotificationFilterErrors
{
    public static readonly Error FilterInvalid = Error.Validation(
        "Notification.FilterInvalid",
        "bodySiteCodes",
        "A body site must be an ICD-O-3 topography code such as C77 or C77.3.");

    public static readonly Error TooManyCodes = Error.Validation(
        "Notification.TooManyCodes",
        "bodySiteCodes",
        $"A filter holds at most {BodySiteFilter.MaxCodes} body sites.");

    public static readonly Error CaseTypesInvalid = Error.Validation(
        "Notification.CaseTypesInvalid",
        "caseTypes",
        $"A case type is a short text of at most {Case.CaseTypeMaxLength} characters.");

    public static readonly Error MailLanguageInvalid = Error.Validation(
        "Notification.MailLanguageInvalid",
        "mailLanguage",
        "The mail language must be en, de or fr.");

    public static readonly Error TooManyCaseTypes = Error.Validation(
        "Notification.TooManyCaseTypes",
        "caseTypes",
        $"A filter holds at most {CaseTypeFilter.MaxCodes} case types.");
}

// The body-site filter of a person (the profile's default or a group's own list). Codes are cleaned like a case's body site.
public static class BodySiteFilter
{
    public const int MaxCodes = 50;

    // Upper-cased, duplicates and blank entries dropped, in the order given. Null reads as empty.
    public static Result<string[], Error> Clean(IEnumerable<string?>? codes)
    {
        var cleaned = new List<string>();
        foreach (var code in codes ?? [])
        {
            var valid = Case.ValidBodySite(code);
            if (valid.IsFailure)
            {
                return NotificationFilterErrors.FilterInvalid;
            }

            if (valid.Value is { } value && !cleaned.Contains(value))
            {
                cleaned.Add(value);
            }
        }

        return cleaned.Count > MaxCodes ? NotificationFilterErrors.TooManyCodes : cleaned.ToArray();
    }

    // No filter: everything passes. A filter: the case needs a topography code that is one of the codes or lies below one of them.
    public static bool Passes(IReadOnlyCollection<string> filter, string? caseBodySite)
    {
        if (filter.Count == 0)
        {
            return true;
        }

        return Topography.Parse(caseBodySite) is { } code && Topography.Levels(code).Any(filter.Contains);
    }
}

// NOTIF2: the case-type ("method") filter of a person, the same pattern as the body-site filter: a profile default list, a group's own list that replaces
// it, empty means every case type. A case type is the code the case stores (biopsy, cytology, ...), compared without regard to case.
public static class CaseTypeFilter
{
    public const int MaxCodes = 20;

    // Trimmed, duplicates (any case) and blank entries dropped, in the order given. Null reads as empty.
    public static Result<string[], Error> Clean(IEnumerable<string?>? codes)
    {
        var cleaned = new List<string>();
        foreach (var code in codes ?? [])
        {
            var value = Case.CleanCode(code);
            if (value is null)
            {
                continue;
            }

            if (value.Length > Case.CaseTypeMaxLength || value.Any(char.IsControl))
            {
                return NotificationFilterErrors.CaseTypesInvalid;
            }

            if (!cleaned.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                cleaned.Add(value);
            }
        }

        return cleaned.Count > MaxCodes ? NotificationFilterErrors.TooManyCaseTypes : cleaned.ToArray();
    }

    // No filter: everything passes. A filter: the case needs a case type that is one of the entries.
    public static bool Passes(IReadOnlyCollection<string> filter, string? caseType) =>
        filter.Count == 0 || (caseType is not null && filter.Contains(caseType.Trim(), StringComparer.OrdinalIgnoreCase));
}

// One row per (user, group), only after the user changed something; no row means the defaults. Effective membership is derived
// (EffectiveMembers.Pairs), so the settings cannot hang on a membership row. A person who left keeps the row; it is ignored.
public sealed class GroupSubscription : AuditableEntity
{
    private const string CaseTypePrefix = "type:";

    // NOTIF3: the two e-mail bits together.
    public const NotificationSources MailSources = NotificationSources.NewCaseMail | NotificationSources.NewCaseMailOwn;

    // NOTIF4: the two description bits together.
    public const NotificationSources ContentSources = NotificationSources.NewCaseContent | NotificationSources.NewCaseContentOwn;

    // NOTIF5: the two bits of each comment e-mail together.
    public const NotificationSources AnyCommentMailSources = NotificationSources.CommentOnAnyCaseMail | NotificationSources.CommentOnAnyCaseMailOwn;

    public const NotificationSources MyCommentMailSources = NotificationSources.CommentOnMyCaseMail | NotificationSources.CommentOnMyCaseMailOwn;

    // The bell defaults. The mail bits are deliberately not here (NOTIF3: e-mail is opt-in).
    public const NotificationSources DefaultSources = NotificationSources.NewCase | NotificationSources.CommentOnMyCase;

    private GroupSubscription()
        : base(Guid.Empty)
    {
    }

    private GroupSubscription(Guid id, Guid userId, Guid groupId)
        : base(id)
    {
        UserId = userId;
        GroupId = groupId;
    }

    public Guid UserId { get; private set; }

    public Guid GroupId { get; private set; }

    public NotificationSources Sources { get; private set; } = DefaultSources;

    public bool UseProfileFilter { get; private set; } = true;

    // The group's own filter; read only while UseProfileFilter is off. Kept when the person goes back to the default, so a toggle loses nothing.
    // NOTIF2: one stored list holds both filters, so the case-type filter needed no new column: body-site codes as they are, case types with the
    // prefix "type:" (an ICD-O code never starts with it). Read them through BodySiteCodes and CaseTypeCodes, write them through Apply.
    public string[] FilterCodes { get; private set; } = [];

    public string[] BodySiteCodes => FilterCodes.Where(c => !IsCaseType(c)).ToArray();

    public string[] CaseTypeCodes => FilterCodes.Where(IsCaseType).Select(c => c[CaseTypePrefix.Length..]).ToArray();

    public bool DailySummary { get; private set; }

    // The daily summary counts the events created after this. Set when the summary is switched on, moved forward by each mail.
    public DateTimeOffset? SummarySince { get; private set; }

    // NOTIF3: the one function that decides the e-mail for new cases of a person in a group: the row's own choice when it carries one (NewCaseMailOwn), else
    // the profile default. The settings answers (list and PUT) and the mailer (RecipientSettings.WantsNewCaseMail) all read it, so what the page shows is what is sent.
    // rowSources: the stored row's sources, null when the person has no row.
    public static (bool On, bool UsesProfile) EffectiveNewCaseMail(NotificationSources? rowSources, bool profileOn) =>
        rowSources is { } sources && sources.HasFlag(NotificationSources.NewCaseMailOwn)
            ? (sources.HasFlag(NotificationSources.NewCaseMail), false)
            : (profileOn, true);

    // NOTIF4: the same for "include the case description": the row's own choice, else the profile default (profileOn: MailContentDefaults.UserIncludesCaseContent while the
    // profile never chose). Whether the community allows content is a separate, stronger rule (the mailer and the settings answer apply it): this is the person's wish only.
    public static (bool On, bool UsesProfile) EffectiveNewCaseContent(NotificationSources? rowSources, bool profileOn) =>
        rowSources is { } sources && sources.HasFlag(NotificationSources.NewCaseContentOwn)
            ? (sources.HasFlag(NotificationSources.NewCaseContent), false)
            : (profileOn, true);

    // NOTIF5: the comment e-mails: on only while the row carries the pair (choice and marker); no row, or a row without the pair, is off (no profile default).
    public static bool CommentMailOn(NotificationSources? rowSources, NotificationSources pair) => rowSources is { } sources && (sources & pair) == pair;

    // NOTIF5: the bits a request stores for one comment e-mail: on is the pair, off is nothing (off and "never chose" read the same, so an off stores no row by itself).
    public static NotificationSources CommentMailBits(bool on, NotificationSources pair) => on ? pair : NotificationSources.None;

    public static GroupSubscription Create(Guid id, Guid userId, Guid groupId) => new(id, userId, groupId);

    private static bool IsCaseType(string stored) => stored.StartsWith(CaseTypePrefix, StringComparison.Ordinal);

    // The two lists as stored in FilterCodes.
    public static string[] Pack(IEnumerable<string> bodySiteCodes, IEnumerable<string> caseTypes) =>
        [.. bodySiteCodes, .. caseTypes.Select(c => CaseTypePrefix + c)];

    // The values are already checked (BodySiteFilter.Clean, CaseTypeFilter.Clean).
    public void Apply(NotificationSources sources, bool useProfileFilter, string[] bodySiteCodes, string[] caseTypes, bool dailySummary, DateTimeOffset now)
    {
        Sources = sources;
        UseProfileFilter = useProfileFilter;
        FilterCodes = Pack(bodySiteCodes, caseTypes);
        if (dailySummary && !DailySummary)
        {
            SummarySince = now;
        }
        else if (!dailySummary)
        {
            SummarySince = null;
        }

        DailySummary = dailySummary;
    }

    public static bool IsDefault(NotificationSources sources, bool useProfileFilter, IReadOnlyCollection<string> bodySiteCodes, IReadOnlyCollection<string> caseTypes, bool dailySummary) =>
        sources == DefaultSources && useProfileFilter && bodySiteCodes.Count == 0 && caseTypes.Count == 0 && !dailySummary;
}
