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

// One row per (user, group), only after the user changed something; no row means the defaults. Effective membership is derived
// (EffectiveMembers.Pairs), so the settings cannot hang on a membership row. A person who left keeps the row; it is ignored.
public sealed class GroupSubscription : AuditableEntity
{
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
    public string[] FilterCodes { get; private set; } = [];

    public bool DailySummary { get; private set; }

    // The daily summary counts the events created after this. Set when the summary is switched on, moved forward by each mail.
    public DateTimeOffset? SummarySince { get; private set; }

    public static GroupSubscription Create(Guid id, Guid userId, Guid groupId) => new(id, userId, groupId);

    // The values are already checked (BodySiteFilter.Clean).
    public void Apply(NotificationSources sources, bool useProfileFilter, string[] filterCodes, bool dailySummary, DateTimeOffset now)
    {
        Sources = sources;
        UseProfileFilter = useProfileFilter;
        FilterCodes = filterCodes;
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

    public static bool IsDefault(NotificationSources sources, bool useProfileFilter, IReadOnlyCollection<string> filterCodes, bool dailySummary) =>
        sources == DefaultSources && useProfileFilter && filterCodes.Count == 0 && !dailySummary;
}
