using iPath.Application.Abstractions;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Mail;
using iPath.Domain.Accounts;
using iPath.Domain.Common;
using iPath.Domain.Groups;
using iPath.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Notifications;

// NOTIF1 rule table: the NOTIF1 report (project archive) (S, F, P, G). Every call here acts on the caller's own settings only; no route names
// another person.
// NOTIF3: NewCaseMail is "an e-mail for every new case of this group", beside the bell row (NewCase); off by default. In an answer it is the value that counts
// (the group's own choice, or the profile default while the group uses it); in a request it is the group's own choice and counts only when the group does not
// use the profile default (SetGroupSubscription.MailUsesProfile).
public sealed record NotificationSourcesDto(bool NewCase, bool CommentOnAnyCase, bool CommentOnMyCase, bool NewCaseMail = false)
{
    // The bell bits; the mail bits are read by the caller (GroupSubscriptions), which knows the profile default.
    public static NotificationSourcesDto Of(NotificationSources sources) => new(
        sources.HasFlag(NotificationSources.NewCase),
        sources.HasFlag(NotificationSources.CommentOnAnyCase),
        sources.HasFlag(NotificationSources.CommentOnMyCase),
        sources.HasFlag(NotificationSources.NewCaseMail));

    // mailUsesProfile: no mail bits are stored, so the profile default decides.
    public NotificationSources ToFlags(bool mailUsesProfile = true) =>
        (NewCase ? NotificationSources.NewCase : 0)
        | (CommentOnAnyCase ? NotificationSources.CommentOnAnyCase : 0)
        | (CommentOnMyCase ? NotificationSources.CommentOnMyCase : 0)
        | (mailUsesProfile ? 0 : NotificationSources.NewCaseMailOwn | (NewCaseMail ? NotificationSources.NewCaseMail : 0));
}

// ProfileVersion: the profile's version token after this call (a save moves it), so the profile form needs no reload.
// EmailTaskAlerts (TASKMAIL1): "Email me about tasks", off by default.
// NOTIF2: CaseTypes is the default case-type filter; MailLanguage the language of the mails that exist in it (null: English).
// NOTIF3: EmailNewCases is "E-mail me about new cases in all my groups" (a group's own choice beats it) and EmailUnreadMessages "E-mail me when I have unread
// messages"; both off by default.
public sealed record NotificationSettingsDto(
    IReadOnlyList<string> BodySiteCodes,
    string ProfileVersion,
    bool EmailTaskAlerts = false,
    IReadOnlyList<string>? CaseTypes = null,
    string? MailLanguage = null,
    bool EmailNewCases = false,
    bool EmailUnreadMessages = false);

public sealed record GetMyNotificationSettings : IQuery<Result<NotificationSettingsDto, Error>>;

public static class GetMyNotificationSettingsHandler
{
    public static async Task<Result<NotificationSettingsDto, Error>> Handle(
        GetMyNotificationSettings query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == actor.Value.UserId, ct);
        return new NotificationSettingsDto(profile?.NotificationBodySites ?? [], profile?.Version ?? "0", profile?.EmailTaskAlerts ?? false, profile?.NotificationCaseTypes ?? [], profile?.MailLanguage, profile?.EmailNewCases ?? false, profile?.EmailUnreadMessages ?? false);
    }
}

// The default body-site filter ("my organs"; an empty list clears it), "Email me about tasks", the default case-type filter (NOTIF2; an empty list clears
// it) and the language of the new-case mail (NOTIF2: en, de or fr; "" back to English). A field left out (null) stays as it is. All are stored in the
// profile's JSON, so the profile's version moves when one changes.
// NOTIF3: EmailNewCases and EmailUnreadMessages are the two opt-in mail switches (the same rule: null leaves them).
public sealed record SetMyNotificationSettings(
    IReadOnlyList<string?>? BodySiteCodes,
    bool? EmailTaskAlerts = null,
    IReadOnlyList<string?>? CaseTypes = null,
    string? MailLanguage = null,
    bool? EmailNewCases = null,
    bool? EmailUnreadMessages = null);

public static class SetMyNotificationSettingsHandler
{
    public static async Task<Result<NotificationSettingsDto, Error>> Handle(
        SetMyNotificationSettings command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        string[]? codes = null;
        if (command.BodySiteCodes is not null)
        {
            var cleaned = BodySiteFilter.Clean(command.BodySiteCodes);
            if (cleaned.IsFailure)
            {
                return cleaned.Error;
            }

            codes = cleaned.Value;
        }

        string[]? caseTypes = null;
        if (command.CaseTypes is not null)
        {
            var cleaned = CaseTypeFilter.Clean(command.CaseTypes);
            if (cleaned.IsFailure)
            {
                return cleaned.Error;
            }

            caseTypes = cleaned.Value;
        }

        var language = MailLanguageChoice.Check(command.MailLanguage);
        if (language.IsFailure)
        {
            return language.Error;
        }

        var id = actor.Value.UserId;
        var profile = await db.UserProfiles.SingleOrDefaultAsync(p => p.Id == id, ct);
        var isNew = profile is null;
        profile ??= UserProfile.Empty(id);
        var changed = false;
        if (codes is not null && !profile.NotificationBodySites.SequenceEqual(codes))
        {
            profile.SetNotificationBodySites(codes);
            changed = true;
        }

        if (caseTypes is not null && !profile.NotificationCaseTypes.SequenceEqual(caseTypes))
        {
            profile.SetNotificationCaseTypes(caseTypes);
            changed = true;
        }

        if (language.Value is { Touched: true } chosen && profile.MailLanguage != chosen.Language)
        {
            profile.SetMailLanguage(chosen.Language);
            changed = true;
        }

        if (command.EmailTaskAlerts is { } emailTaskAlerts && profile.EmailTaskAlerts != emailTaskAlerts)
        {
            profile.SetEmailTaskAlerts(emailTaskAlerts);
            changed = true;
        }

        if (command.EmailNewCases is { } emailNewCases && profile.EmailNewCases != emailNewCases)
        {
            profile.SetEmailNewCases(emailNewCases);
            changed = true;
        }

        if (command.EmailUnreadMessages is { } emailUnread && profile.EmailUnreadMessages != emailUnread)
        {
            profile.SetEmailUnreadMessages(emailUnread);
            changed = true;
        }

        if (isNew && changed)
        {
            db.UserProfiles.Add(profile);
        }

        return new NotificationSettingsDto(profile.NotificationBodySites, changed ? VersionToken.Of(clock.UtcNow) : profile.Version, profile.EmailTaskAlerts, profile.NotificationCaseTypes, profile.MailLanguage, profile.EmailNewCases, profile.EmailUnreadMessages);
    }
}

// NOTIF2: the language of the new-case mail. null leaves it, "" returns to English (stored as none), en, de or fr is stored.
internal static class MailLanguageChoice
{
    // UIMOB2: the same choice is the account language of the profile (PUT /profile); that route names its own field in the error.
    public static Result<(bool Touched, string? Language), Error> Check(string? requested, Error? invalid = null)
    {
        if (requested is null)
        {
            return (false, null);
        }

        var language = requested.Trim().ToLowerInvariant();
        if (language.Length == 0)
        {
            return (true, null);
        }

        return MailLanguages.Supported.Contains(language) ? (true, language) : invalid ?? NotificationFilterErrors.MailLanguageInvalid;
    }
}

public sealed record GroupSubscriptionDto(
    Guid GroupId,
    string GroupName,
    string CommunityName,
    NotificationSourcesDto Sources,
    bool UseProfileFilter,
    IReadOnlyList<string> FilterCodes,
    IReadOnlyList<string> EffectiveFilterCodes,
    bool DailySummary,
    bool IsDefault,
    IReadOnlyList<string>? CaseTypes = null,
    IReadOnlyList<string>? EffectiveCaseTypes = null,
    IReadOnlyList<string>? GroupCaseTypes = null,
    bool MailUsesProfile = true);

internal static class GroupSubscriptions
{
    // Groups where the caller is an effective member, with the caller's row when there is one. Rows of groups the caller left are not
    // read at all (F8: ignored when read).
    public static async Task<List<GroupSubscriptionDto>> ListAsync(IAppDbContext db, Guid userId, Guid? groupId, CancellationToken ct)
    {
        var mine = EffectiveMembers.GroupIdsOf(db, userId);
        var groups = (await db.Groups.AsNoTracking()
            .Where(g => mine.Contains(g.Id) && (groupId == null || g.Id == groupId))
            .Join(db.Communities, g => g.CommunityId, c => c.Id, (g, c) => new { Group = g, CommunityName = c.Name })
            .ToListAsync(ct))
            .Select(g => new { g.Group.Id, g.Group.Name, g.CommunityName, g.Group.CaseTypes })
            .ToList();
        var ids = groups.Select(g => g.Id).ToList();
        var rows = await db.GroupSubscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && ids.Contains(s.GroupId))
            .ToDictionaryAsync(s => s.GroupId, ct);
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == userId, ct);
        var profileFilter = profile?.NotificationBodySites ?? [];
        var profileCaseTypes = profile?.NotificationCaseTypes ?? [];
        var profileMail = profile?.EmailNewCases ?? false;
        return groups
            .OrderBy(g => g.CommunityName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Id)
            .Select(g => Dto(g.Id, g.Name, g.CommunityName, rows.GetValueOrDefault(g.Id), profileFilter, profileCaseTypes, g.CaseTypes, profileMail))
            .ToList();
    }

    private static GroupSubscriptionDto Dto(
        Guid groupId, string groupName, string communityName, GroupSubscription? row, IReadOnlyList<string> profileFilter, IReadOnlyList<string> profileCaseTypes, IReadOnlyList<string> groupCaseTypes, bool profileMail)
    {
        var sources = row?.Sources ?? GroupSubscription.DefaultSources;
        var useProfile = row?.UseProfileFilter ?? true;
        IReadOnlyList<string> own = row?.BodySiteCodes ?? [];
        IReadOnlyList<string> ownTypes = row?.CaseTypeCodes ?? [];
        var mail = GroupSubscription.EffectiveNewCaseMail(row?.Sources, profileMail);
        return new GroupSubscriptionDto(
            groupId, groupName, communityName, NotificationSourcesDto.Of(sources) with { NewCaseMail = mail.On },
            useProfile, own, useProfile ? profileFilter : own, row?.DailySummary ?? false, row is null,
            ownTypes, useProfile ? profileCaseTypes : ownTypes, groupCaseTypes, mail.UsesProfile);
    }
}

public sealed record ListMyGroupSubscriptions : IQuery<Result<IReadOnlyList<GroupSubscriptionDto>, Error>>;

public static class ListMyGroupSubscriptionsHandler
{
    public static async Task<Result<IReadOnlyList<GroupSubscriptionDto>, Error>> Handle(
        ListMyGroupSubscriptions query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        return await GroupSubscriptions.ListAsync(db, actor.Value.UserId, null, ct);
    }
}

// Sources, UseProfileFilter and DailySummary are required by the client; a missing one is the default, so a bare body is a reset.
// 404 Group.NotFound unless the caller is an effective member (the same answer as for an unknown id). Values equal to the defaults store no row.
// NOTIF2: CaseTypes is the group's own case-type filter beside FilterCodes (the body-site list); both are read only while UseProfileFilter is off.
// NOTIF3: MailUsesProfile (default true) says the e-mail for new cases follows the profile default; false makes Sources.NewCaseMail the group's own choice,
// which beats the profile default (on or off). Left out, the stored row's own mail choice stays as it is (an older client's bell-only save keeps it); a body
// without Sources is the reset and follows the profile. A row exists only while something differs from the defaults, so an own mail choice (even "off") keeps one.
public sealed record SetGroupSubscription(
    Guid GroupId,
    NotificationSourcesDto? Sources,
    bool? UseProfileFilter,
    IReadOnlyList<string?>? FilterCodes,
    bool? DailySummary,
    IReadOnlyList<string?>? CaseTypes = null,
    bool? MailUsesProfile = null);

public static class SetGroupSubscriptionHandler
{
    public static async Task<Result<GroupSubscriptionDto, Error>> Handle(
        SetGroupSubscription command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        if (!await EffectiveMembers.Pairs(db).AnyAsync(p => p.GroupId == command.GroupId && p.UserId == userId, ct))
        {
            return GroupErrors.NotFound;
        }

        var codes = BodySiteFilter.Clean(command.FilterCodes);
        if (codes.IsFailure)
        {
            return codes.Error;
        }

        var caseTypes = CaseTypeFilter.Clean(command.CaseTypes);
        if (caseTypes.IsFailure)
        {
            return caseTypes.Error;
        }

        var row = await db.GroupSubscriptions.SingleOrDefaultAsync(s => s.UserId == userId && s.GroupId == command.GroupId, ct);
        // NOTIF3 (review S1): a body without mailUsesProfile must not drop the person's own mail choice (an old client's bell-only save): the stored row's mail bits
        // stay. Only a bare body (no sources, the documented reset) or a person without a row follows the profile default.
        NotificationSources sources;
        if (command.Sources is null)
        {
            sources = GroupSubscription.DefaultSources;
        }
        else if (command.MailUsesProfile is { } usesProfile)
        {
            sources = command.Sources.ToFlags(usesProfile);
        }
        else
        {
            sources = command.Sources.ToFlags(true) | ((row?.Sources ?? NotificationSources.None) & GroupSubscription.MailSources);
        }

        var useProfile = command.UseProfileFilter ?? true;
        var summary = command.DailySummary ?? false;
        var isDefault = GroupSubscription.IsDefault(sources, useProfile, codes.Value, caseTypes.Value, summary);
        if (isDefault)
        {
            if (row is not null)
            {
                db.GroupSubscriptions.Remove(row);
            }
        }
        else
        {
            if (row is null)
            {
                row = GroupSubscription.Create(Guid.CreateVersion7(clock.UtcNow), userId, command.GroupId);
                db.GroupSubscriptions.Add(row);
            }

            row.Apply(sources, useProfile, codes.Value, caseTypes.Value, summary, clock.UtcNow);
        }

        // The answer is built from what is being saved, so it reads right before the commit.
        var profile = await db.UserProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == userId, ct);
        var current = (await GroupSubscriptions.ListAsync(db, userId, command.GroupId, ct)).Single();
        var mail = GroupSubscription.EffectiveNewCaseMail(sources, profile?.EmailNewCases ?? false);
        return current with
        {
            Sources = NotificationSourcesDto.Of(sources) with { NewCaseMail = mail.On },
            MailUsesProfile = mail.UsesProfile,
            UseProfileFilter = useProfile,
            FilterCodes = codes.Value,
            EffectiveFilterCodes = useProfile ? profile?.NotificationBodySites ?? [] : codes.Value,
            DailySummary = summary,
            IsDefault = isDefault,
            CaseTypes = caseTypes.Value,
            EffectiveCaseTypes = useProfile ? profile?.NotificationCaseTypes ?? [] : caseTypes.Value,
        };
    }
}

public sealed record ResetGroupSubscription(Guid GroupId);

public static class ResetGroupSubscriptionHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        ResetGroupSubscription command,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.OwnAccount, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        if (!await EffectiveMembers.Pairs(db).AnyAsync(p => p.GroupId == command.GroupId && p.UserId == userId, ct))
        {
            return GroupErrors.NotFound;
        }

        var row = await db.GroupSubscriptions.SingleOrDefaultAsync(s => s.UserId == userId && s.GroupId == command.GroupId, ct);
        if (row is not null)
        {
            db.GroupSubscriptions.Remove(row);
        }

        return Unit.Value;
    }
}

// The one function that decides "does this person get this event" (S1 to S3, F1 to F3). The case events of N1a decide first who may be told at
// all (acts, sees the case, not banned, not the actor); this decides among them. Two reads per event, whatever the number of
// recipients: the group's subscription rows and the default filters of the candidates.
// NOTIF2: the profile's JSON also gives the default case-type filter and the mail language.
internal sealed class RecipientSettings(
    IReadOnlyDictionary<Guid, GroupSubscription> rows,
    IReadOnlyDictionary<Guid, string[]> profileFilters,
    IReadOnlyDictionary<Guid, string[]> profileCaseTypes,
    IReadOnlyDictionary<Guid, string> mailLanguages,
    IReadOnlySet<Guid> profileNewCaseMail)
{
    // others: the people the caller already has in mind (the owner, the members); the people with a row of the group are added.
    public static async Task<RecipientSettings> LoadAsync(IAppDbContext db, Guid groupId, IEnumerable<Guid> others, CancellationToken ct)
    {
        var rows = await db.GroupSubscriptions.AsNoTracking().Where(s => s.GroupId == groupId).ToDictionaryAsync(s => s.UserId, ct);
        var candidates = rows.Keys.Concat(others).Distinct().ToList();
        // The whole JSON object is read and the list taken from it: a list projected out of a profile that stores an explicit null does not read.
        var profiles = await db.UserProfiles.AsNoTracking()
            .Where(p => candidates.Contains(p.Id))
            .Select(p => new { p.Id, p.Data })
            .ToListAsync(ct);
        return new RecipientSettings(
            rows,
            profiles.Where(p => p.Data.NotificationBodySites is { Length: > 0 }).ToDictionary(p => p.Id, p => p.Data.NotificationBodySites!),
            profiles.Where(p => p.Data.NotificationCaseTypes is { Length: > 0 }).ToDictionary(p => p.Id, p => p.Data.NotificationCaseTypes!),
            profiles.Where(p => p.Data.MailLanguage is not null && MailLanguages.Supported.Contains(p.Data.MailLanguage)).ToDictionary(p => p.Id, p => p.Data.MailLanguage!),
            profiles.Where(p => p.Data.EmailNewCases).Select(p => p.Id).ToHashSet());
    }

    // Rows of the group whose person asked for comments on any case: candidates beside the owner.
    public IEnumerable<Guid> WantingAnyComment() => rows.Values.Where(s => s.Sources.HasFlag(NotificationSources.CommentOnAnyCase)).Select(s => s.UserId);

    public NotificationSources SourcesOf(Guid userId) => rows.TryGetValue(userId, out var row) ? row.Sources : GroupSubscription.DefaultSources;

    private string[] FilterOf(Guid userId) =>
        rows.TryGetValue(userId, out var row) && !row.UseProfileFilter ? row.BodySiteCodes : profileFilters.GetValueOrDefault(userId) ?? [];

    private string[] CaseTypesOf(Guid userId) =>
        rows.TryGetValue(userId, out var row) && !row.UseProfileFilter ? row.CaseTypeCodes : profileCaseTypes.GetValueOrDefault(userId) ?? [];

    // The daily summary replaces the per-case mail of this group (NOTIF2); the bell rows it counts are still written.
    public bool WantsDailySummary(Guid userId) => rows.TryGetValue(userId, out var row) && row.DailySummary;

    // NOTIF3: every channel has its own sources. The e-mail channel is opt-in, per person and group: the group row decides when it carries an own mail choice
    // (NewCaseMailOwn); otherwise the profile default ("E-mail me about new cases in all my groups", off unless switched on). The inheritance is per channel:
    // a row that only changed the bell (or the filters, or the summary) carries no own mail choice, so it neither turns the mail off nor on and the profile
    // default still counts. A row from before NOTIF3 has none either: no mail unless the profile default is on.
    public bool WantsNewCaseMail(Guid userId) =>
        GroupSubscription.EffectiveNewCaseMail(rows.TryGetValue(userId, out var row) ? row.Sources : null, profileNewCaseMail.Contains(userId)).On;

    // The e-mail channel of the same event: its own source, the same two filters as the bell (one filter per person and group, shared by both channels).
    public bool GetsNewCaseMail(Guid userId, string? caseBodySite, string? caseType) =>
        WantsNewCaseMail(userId)
        && BodySiteFilter.Passes(FilterOf(userId), caseBodySite)
        && CaseTypeFilter.Passes(CaseTypesOf(userId), caseType);

    public string MailLanguageOf(Guid userId) => mailLanguages.GetValueOrDefault(userId) ?? MailLanguages.English;

    // F1. NOTIF2: the case-type filter narrows the same event, with the body-site filter.
    public bool GetsNewCase(Guid userId, string? caseBodySite, string? caseType) =>
        SourcesOf(userId).HasFlag(NotificationSources.NewCase)
        && BodySiteFilter.Passes(FilterOf(userId), caseBodySite)
        && CaseTypeFilter.Passes(CaseTypesOf(userId), caseType);

    // F2, F3. The owner's own source is not filtered (deviation 1 of the report): the filter narrows what a person is told about other
    // people's cases, not about their own. The case-type filter does not apply to comments (NOTIF2: comment events stay as they were).
    public bool GetsComment(Guid userId, bool isOwner, string? caseBodySite)
    {
        var sources = SourcesOf(userId);
        return (isOwner && sources.HasFlag(NotificationSources.CommentOnMyCase))
            || (sources.HasFlag(NotificationSources.CommentOnAnyCase) && BodySiteFilter.Passes(FilterOf(userId), caseBodySite));
    }
}
