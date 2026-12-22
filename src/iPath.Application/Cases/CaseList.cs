using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Groups;
using iPath.Application.Live;
using iPath.Application.ValueSets;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using iPath.Domain.Communities;
using iPath.Domain.Groups;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// CanOpen (R34, D1): false for the caller's own case in "My cases" or the Drafts chip that ContentAccess.ViewableCases does not let it open (today only a draft whose owner left or was banned in the group; a published own case always opens): the row is shown, the client does not link it.
// IsNew: the caller never opened the case (their own cases are never new), and it was entered (imported cases) or published (native ones) within the new window.
// NewComments: the comments of others the caller sees (ContentAccess.VisibleComments, so hidden blind opinions never count)
// that were published (CGRACE1: the end of their grace time, not the time they were saved) after the caller's last visit and within the new window (CaseListSettings).
// AccessionNo, CaseType, BodySiteCode: the content fields the row layout (R47) shows, read from the content json; BodySiteTitle is the
// code's name in the language asked for, from the topography value set of the case's group (null when the server holds none).
// ImageCount: what the case view counts as images (stored images and stored whole-slide images). CommentCount: the comments the caller
// sees (ContentAccess.VisibleComments, so hidden blind opinions never count), removed ones left out. Both are 0 for a row the caller
// cannot open (CanOpen false): the case view would answer 404 there.
public sealed record CaseListItemDto(
    Guid Id,
    string Title,
    string? Subtitle,
    CaseState State,
    DateTimeOffset EnteredOn,
    PersonDto Owner,
    bool IsNew,
    int NewComments,
    Guid GroupId,
    string GroupName,
    bool CanOpen = true,
    string? AccessionNo = null,
    string? CaseType = null,
    string? BodySiteCode = null,
    string? BodySiteTitle = null,
    int ImageCount = 0,
    int CommentCount = 0,
    IReadOnlyList<BodySiteQualifierDto>? BodySiteQualifiers = null);

// HasAccessionNo, HasBodySite, HasCaseType: true when any case of the whole filtered list (every page, inside the caller's access
// filter and the search and chips) has the value, so the row can leave a column out that is empty for the whole list.
// UnreadCount: the group's cases that are new or have new comments for the caller, whatever the filters are; 0 on the list over
// all of the caller's groups (nobody reads it there, and it would scan every group on every page).
// NextCursor: pass it as After for the following items by keyset; null on the last page.
public sealed record CaseListPageDto(
    IReadOnlyList<CaseListItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int UnreadCount,
    string? NextCursor,
    bool HasAccessionNo = false,
    bool HasBodySite = false,
    bool HasCaseType = false);

// "Cases:NewWindowDays": only cases entered or published, and comments posted, within this many days count as new or unread, for everybody.
// A missing or non-positive value is the default.
public sealed record CaseListSettings(int NewWindowDays)
{
    public const string NewWindowDaysKey = "Cases:NewWindowDays";
    public const int DefaultNewWindowDays = 30;
    public const int MaxNewWindowDays = 3650;

    public static CaseListSettings Default { get; } = new(DefaultNewWindowDays);

    public DateTimeOffset Since(DateTimeOffset now) => now.AddDays(-NewWindowDays);
}

// The one definition of "unread", behind the list, its Unread filter, "mark all as read" and the sidebar counts. A date exactly
// at the edge of the window is inside it.
public static class CaseReadState
{
    public static IQueryable<Comment> NewComments(IAppDbContext db, Guid userId, DateTimeOffset now, CaseListSettings settings)
    {
        var since = settings.Since(now);
        return ContentAccess.VisibleComments(db, userId, now)
            .Where(m => m.RemovedOn == null && m.AuthorId != userId && m.EditableUntil >= since
                && !db.CaseVisits.Any(v => v.UserId == userId && v.CaseId == m.CaseId && v.LastVisitedOn >= m.EditableUntil));
    }

    public static Expression<Func<Case, bool>> IsNew(IAppDbContext db, Guid userId, DateTimeOffset now, CaseListSettings settings)
    {
        var since = settings.Since(now);
        return c => c.OwnerId != userId && (c.PublishedOn ?? c.EnteredOn) >= since && !db.CaseVisits.Any(v => v.UserId == userId && v.CaseId == c.Id);
    }

    // UIMOB3: the published cases that have new comments for the caller (the second reason of Unread, alone), one uncorrelated set joined once like Unread.
    public static IQueryable<Case> WithNewComments(IAppDbContext db, IQueryable<Case> cases, Guid userId, DateTimeOffset now, CaseListSettings settings)
    {
        var freshIds = NewComments(db, userId, now, settings).Select(m => m.CaseId);
        return cases.Where(c => freshIds.Contains(c.Id));
    }

    // PERF1: unread = new, or with new comments. The two reasons are united into one set of case ids that is joined to the cases once. The
    // earlier form (new OR EXISTS fresh comment, correlated to each case) sat in the filter of a per-group index scan; once the planner
    // hashed the comment subquery inside that loop it was built again for every group (about 65 ms each on the real import: seconds for a
    // member of 100 groups). As one uncorrelated IN under AND it becomes a semi-join and is evaluated once, whatever the statistics say.
    public static IQueryable<Case> Unread(IAppDbContext db, IQueryable<Case> cases, Guid userId, DateTimeOffset now, CaseListSettings settings)
    {
        var isNew = IsNew(db, userId, now, settings);
        var unreadIds = db.Cases.Where(isNew).Select(c => c.Id)
            .Union(NewComments(db, userId, now, settings).Select(m => m.CaseId));
        return cases.Where(c => unreadIds.Contains(c.Id));
    }
}

// The published cases of one group the caller sees, or with no GroupId of all the caller's own groups (unpublished cases are
// the sender's own, listed by ListMyHiddenCases). Drafts (CL1): the caller's own drafts of the same scope instead of the
// published cases; Mine, Unread, OnlyNew and OnlyCommented are then ignored (a draft is always the caller's own and never
// unread). OnlyNew: cases the caller never opened; OnlyCommented: cases with new comments (Unread is either). Search: a text of
// 2 to 100 characters over title, subtitle and description, case-insensitive. Sort: newest (default), oldest, activity (the last
// visible comment, else the entry), title, or sender, type, accession, bodysite (each also as "-desc"; cases without the value
// come last in both directions). Lang: the language of BodySiteTitle (two letters, default en). Paging: Page by position, or After (a NextCursor) by keyset, which stays stable
// while cases arrive. A group the caller may not see answers 404.
public sealed record ListGroupCases(
    Guid? GroupId,
    string? Search = null,
    bool Mine = false,
    bool Unread = false,
    string? Sort = null,
    int Page = 1,
    int PageSize = 25,
    string? After = null,
    bool Drafts = false,
    bool OnlyNew = false,
    bool OnlyCommented = false,
    string? Lang = null) : IQuery<Result<CaseListPageDto, Error>>
{
    public const int MaxPageSize = 100;
    public const int SearchMinLength = 2;
    public const int SearchMaxLength = 100;
}

public static class ListGroupCasesHandler
{
    public static readonly Error InvalidPage = Error.Validation(
        "Case.InvalidPage",
        "PageSize",
        $"Page must be at least 1 and page size between 1 and {ListGroupCases.MaxPageSize}.");

    public static readonly Error InvalidSearch = Error.Validation(
        "Case.InvalidSearch",
        "Search",
        $"The search text must have {ListGroupCases.SearchMinLength} to {ListGroupCases.SearchMaxLength} characters.");

    public static readonly Error InvalidSort = Error.Validation("Case.InvalidSort", "Sort", "The sort must be newest, oldest, activity, title, sender, type, accession or bodysite (the last four also with -desc).");

    public static readonly Error InvalidCursor = Error.Validation("Case.InvalidCursor", "After", "The cursor is not valid.");

    private static readonly string[] TextSorts = ["sender", "type", "accession", "bodysite"];

    private static string Field(string sort) => sort.EndsWith("-desc", StringComparison.Ordinal) ? sort[..^5] : sort;

    private static bool IsTextSort(string sort) => TextSorts.Contains(Field(sort));

    private sealed class Keyed
    {
        public Case Case { get; init; } = null!;

        public string? Key { get; init; }
    }

    private sealed class Row
    {
        public Guid Id { get; init; }

        public string Title { get; init; } = "";

        public string? Key { get; init; }

        public string? Subtitle { get; init; }

        public string? AccessionNo { get; init; }

        public string? CaseType { get; init; }

        public string? BodySiteCode { get; init; }

        public CaseState State { get; init; }

        public DateTimeOffset Entered { get; init; }

        public DateTimeOffset Activity { get; init; }

        public Guid OwnerId { get; init; }

        public Guid GroupId { get; init; }
    }

    public static async Task<Result<CaseListPageDto, Error>> Handle(
        ListGroupCases query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        IOperationClock clock,
        CaseListSettings settings,
        IValueSetCatalog catalog,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (query.Page < 1 || query.PageSize is < 1 or > ListGroupCases.MaxPageSize)
        {
            return InvalidPage;
        }

        var sort = (query.Sort ?? "newest").ToLowerInvariant();
        if (sort is not ("newest" or "oldest" or "activity" or "title") && !IsTextSort(sort))
        {
            return InvalidSort;
        }

        var language = ValueSetQueryChecks.Language(query.Lang);
        if (language is null)
        {
            return ValueSetErrors.BadLanguage;
        }

        var search = query.Search?.Trim();
        if (search is not null && (search.Length < ListGroupCases.SearchMinLength || search.Length > ListGroupCases.SearchMaxLength))
        {
            return InvalidSearch;
        }

        var cursor = ParseCursor(query.After, sort);
        if (cursor is null && query.After is not null)
        {
            return InvalidCursor;
        }

        var userId = actor.Value.UserId;
        var visible = ContentAccess.VisibleCases(db, actor.Value);
        var viewable = ContentAccess.ViewableCases(db, actor.Value);
        IQueryable<Case> scope;
        if (query.GroupId is { } groupId)
        {
            if (!await ContentAccess.VisibleGroups(db, actor.Value).AnyAsync(g => g.Id == groupId, ct))
            {
                return GroupErrors.NotFound;
            }

            scope = visible.Where(c => c.GroupId == groupId);
        }
        else
        {
            scope = (query.Mine || query.Drafts) ? OwnCases(db, userId, query.Drafts) : ContentAccess.AcrossGroups(db, actor.Value);
        }

        var now = clock.UtcNow;
        var isNew = CaseReadState.IsNew(db, userId, now, settings);
        var published = scope.Where(c => c.State == CaseState.Published);
        var unreadCount = query.GroupId is null ? 0 : await CaseReadState.Unread(db, published, userId, now, settings).CountAsync(ct);

        var cases = published;
        if (query.Drafts)
        {
            cases = scope.Where(c => c.State == CaseState.Draft && c.OwnerId == userId && c.TrashedOn == null);
        }
        else
        {
            if (query.Mine)
            {
                cases = cases.Where(c => c.OwnerId == userId);
            }

            if (query.Unread)
            {
                cases = CaseReadState.Unread(db, cases, userId, now, settings);
            }

            if (query.OnlyNew)
            {
                cases = cases.Where(isNew);
            }

            if (query.OnlyCommented)
            {
                var commented = CaseReadState.NewComments(db, userId, now, settings);
                cases = cases.Where(c => commented.Any(m => m.CaseId == c.Id));
            }
        }

        if (search is not null)
        {
            var term = search.ToLowerInvariant();
            cases = cases.Where(c => c.Title.ToLower().Contains(term)
                || (c.Content.Subtitle != null && c.Content.Subtitle.ToLower().Contains(term))
                || (c.Content.Description != null && c.Content.Description.ToLower().Contains(term)));
        }

        var totals = (await cases.GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Accession = g.Count(c => c.Content.AccessionNo != null),
            Site = g.Count(c => c.Content.BodySiteCode != null),
            Type = g.Count(c => c.Content.CaseType != null),
        }).ToListAsync(ct)).SingleOrDefault();
        var comments = ContentAccess.VisibleComments(db, userId, now).Where(m => m.RemovedOn == null);
        var fresh = CaseReadState.NewComments(db, userId, now, settings);
        // PERF1: the projection carries only what orders and pages the rows. The activity of a case (its last visible comment) is a per-case
        // subquery, so it is computed in the one query only when the sort is by activity; what the page shows beside the title (may the caller
        // open it, is it new, how many new comments) is read for the 25 cases of the page in the queries below, not as a subquery per row.
        var keyed = KeyedBy(db, cases, sort);
        var rows = sort == "activity"
            ? keyed.Select(k => new Row
            {
                Id = k.Case.Id,
                Title = k.Case.Title,
                Key = k.Key,
                Subtitle = k.Case.Content.Subtitle,
                AccessionNo = k.Case.Content.AccessionNo,
                CaseType = k.Case.Content.CaseType,
                BodySiteCode = k.Case.Content.BodySiteCode,
                State = k.Case.State,
                Entered = k.Case.EnteredOn,
                Activity = comments.Where(m => m.CaseId == k.Case.Id).Max(m => (DateTimeOffset?)(m.EditableUntil <= now ? m.EditableUntil : m.PostedOn)) ?? k.Case.EnteredOn,
                OwnerId = k.Case.OwnerId,
                GroupId = k.Case.GroupId,
            })
            : keyed.Select(k => new Row
            {
                Id = k.Case.Id,
                Title = k.Case.Title,
                Key = k.Key,
                Subtitle = k.Case.Content.Subtitle,
                AccessionNo = k.Case.Content.AccessionNo,
                CaseType = k.Case.Content.CaseType,
                BodySiteCode = k.Case.Content.BodySiteCode,
                State = k.Case.State,
                Entered = k.Case.EnteredOn,
                Activity = k.Case.EnteredOn,
                OwnerId = k.Case.OwnerId,
                GroupId = k.Case.GroupId,
            });
        var ordered = Order(Keyset(rows, sort, cursor), sort);
        var skip = cursor is null ? (query.Page - 1) * query.PageSize : 0;
        var window = await ordered.Skip(skip).Take(query.PageSize + 1).AsNoTracking().ToListAsync(ct);
        var page = window.Take(query.PageSize).ToList();
        var people = await People.LoadAsync(users, db, page.Select(r => r.OwnerId).Distinct().ToList(), ct);
        var groupIds = page.Select(r => r.GroupId).Distinct().ToList();
        var groups = await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).ToListAsync(ct);
        var communityIds = groups.Select(g => g.CommunityId).Distinct().ToList();
        var communities = await db.Communities.AsNoTracking().Where(m => communityIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var caseIds = page.Select(r => r.Id).ToList();
        var images = await ImageCountsAsync(db, caseIds, ct);
        var canOpen = (await viewable.Where(v => caseIds.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct)).ToHashSet();
        var newOnPage = (await db.Cases.Where(isNew).Where(c => caseIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var newCommentCounts = await fresh.Where(m => caseIds.Contains(m.CaseId)).GroupBy(m => m.CaseId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        var commentCounts = await comments.Where(m => caseIds.Contains(m.CaseId)).GroupBy(m => m.CaseId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        var groupNames = groups.ToDictionary(g => g.Id, g => g.Name);
        var siteTitles = groups.ToDictionary(g => g.Id, g => BodySiteTitles(catalog, g, communities.GetValueOrDefault(g.CommunityId), page.Where(r => r.GroupId == g.Id), language));
        var qualifiersByCase = (await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Content.BodySiteQualifierAxes, c.Content.BodySiteQualifierCodes, c.Content.BodySiteQualifierSystems }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => new CaseContent { BodySiteQualifierAxes = x.BodySiteQualifierAxes, BodySiteQualifierCodes = x.BodySiteQualifierCodes, BodySiteQualifierSystems = x.BodySiteQualifierSystems }.Qualifiers());
        var items = page
            .Select(r => new CaseListItemDto(
                r.Id,
                r.Title,
                r.Subtitle,
                r.State,
                r.Entered,
                People.Of(people, r.OwnerId),
                newOnPage.Contains(r.Id),
                newCommentCounts.GetValueOrDefault(r.Id),
                r.GroupId,
                groupNames.GetValueOrDefault(r.GroupId, ""),
                canOpen.Contains(r.Id),
                r.AccessionNo,
                r.CaseType,
                r.BodySiteCode,
                r.BodySiteCode is { } code ? siteTitles.GetValueOrDefault(r.GroupId)?.GetValueOrDefault(code) : null,
                canOpen.Contains(r.Id) ? images.GetValueOrDefault(r.Id) : 0,
                canOpen.Contains(r.Id) ? commentCounts.GetValueOrDefault(r.Id) : 0,
                (qualifiersByCase.GetValueOrDefault(r.Id) ?? []).Select(q => new BodySiteQualifierDto(q.Axis, q.Code, q.System, catalog.QualifierTitle(language, q.Axis, q.Code, q.System))).ToList()))
            .ToList();
        var next = window.Count > page.Count ? CursorOf(page[^1], sort) : null;
        return new CaseListPageDto(
            items,
            query.Page,
            query.PageSize,
            totals?.Total ?? 0,
            unreadCount,
            next,
            totals?.Accession > 0,
            totals?.Site > 0,
            totals?.Type > 0);
    }

    // The images the case view counts: stored images and whole-slide images stored here (the case view lists a Wsi among its files and
    // shows an external slide as a link, not an image). A node whose file row is missing is not counted there either.
    private static async Task<Dictionary<Guid, int>> ImageCountsAsync(IAppDbContext db, List<Guid> caseIds, CancellationToken ct) =>
        await db.CaseDocuments
            .Where(d => caseIds.Contains(d.CaseId) && (d.Kind == CaseDocumentKind.Image || d.Kind == CaseDocumentKind.Wsi) && db.CaseImages.Any(i => i.Id == d.Id && i.CaseId == d.CaseId))
            .GroupBy(d => d.CaseId)
            .Select(g => new { g.Key, N = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.N, ct);

    private static Dictionary<string, string> BodySiteTitles(IValueSetCatalog catalog, Group group, Community? community, IEnumerable<Row> rows, string language)
    {
        var codes = rows.Select(r => r.BodySiteCode).OfType<string>().Distinct().ToList();
        if (codes.Count == 0 || community is null)
        {
            return [];
        }

        var set = ValueSetChoiceDto.Effective(ValueSetKind.Topography, group, community);
        return catalog.Titles(set, codes, language)?.ToDictionary(t => t.Key, t => t.Value) ?? [];
    }

    // The sort key goes into the one projection: the upper-cased text of the column the sort is on, null for a case without it (those come
    // last in both directions). Only the sender sort reaches the account name, as the list shows it (user name, or first and family name
    // when the user name is an address): a left join the other sorts do not pay for.
    private static IQueryable<Keyed> KeyedBy(IAppDbContext db, IQueryable<Case> cases, string sort)
    {
        switch (Field(sort))
        {
            case "title":
                return cases.Select(c => new Keyed { Case = c, Key = c.Title.ToUpper() });
            case "type":
                return cases.Select(c => new Keyed { Case = c, Key = c.Content.CaseType == null ? null : c.Content.CaseType.ToUpper() });
            case "accession":
                return cases.Select(c => new Keyed { Case = c, Key = c.Content.AccessionNo == null ? null : c.Content.AccessionNo.ToUpper() });
            case "bodysite":
                return cases.Select(c => new Keyed { Case = c, Key = c.Content.BodySiteCode == null ? null : c.Content.BodySiteCode.ToUpper() });
            case "sender":
                var named = cases
                    .GroupJoin(db.UserNames, c => c.OwnerId, u => u.Id, (c, us) => new { c, us })
                    .SelectMany(x => x.us.DefaultIfEmpty(), (x, u) => new { x.c, u })
                    .GroupJoin(db.UserProfiles, x => x.c.OwnerId, p => p.Id, (x, ps) => new { x.c, x.u, ps })
                    .SelectMany(x => x.ps.DefaultIfEmpty(), (x, p) => new
                    {
                        x.c,
                        Name = x.u!.UserName != null && x.u.UserName.Contains("@")
                            ? ((p!.Data.FirstName ?? "") + " " + (p.Data.FamilyName ?? "")).Trim()
                            : x.u.UserName ?? "",
                    });
                return named.Select(x => new Keyed { Case = x.c, Key = x.Name == "" ? null : x.Name.ToUpper() });
            default:
                return cases.Select(c => new Keyed { Case = c, Key = null });
        }
    }

    // R34 (the maintainer, 13 Nov): "My cases" lists every case the user created, with no group scope; opening one is still ContentAccess's call (CanOpen).
    private static IQueryable<Case> OwnCases(IAppDbContext db, Guid userId, bool drafts) =>
        db.Cases.Where(c => c.OwnerId == userId && (drafts ? c.State == CaseState.Draft && c.TrashedOn == null : c.State == CaseState.Published));

    // Every order ends with the Id, so equal dates and titles keep a fixed place. The text sorts put the cases without the value last,
    // whichever the direction.
    private static IQueryable<Row> Order(IQueryable<Row> rows, string sort) => sort switch
    {
        "oldest" => rows.OrderBy(r => r.Entered).ThenBy(r => r.Id),
        "activity" => rows.OrderByDescending(r => r.Activity).ThenByDescending(r => r.Id),
        "title" => rows.OrderBy(r => r.Key).ThenBy(r => r.Id),
        _ when IsTextSort(sort) && sort.EndsWith("-desc", StringComparison.Ordinal) => rows.OrderBy(r => r.Key == null).ThenByDescending(r => r.Key).ThenByDescending(r => r.Id),
        _ when IsTextSort(sort) => rows.OrderBy(r => r.Key == null).ThenBy(r => r.Key).ThenBy(r => r.Id),
        _ => rows.OrderByDescending(r => r.Entered).ThenByDescending(r => r.Id),
    };

    private static IQueryable<Row> Keyset(IQueryable<Row> rows, string sort, (string Key, Guid Id)? cursor)
    {
        if (cursor is not var (key, id))
        {
            return rows;
        }

        if (IsTextSort(sort))
        {
            return TextKeyset(rows, sort.EndsWith("-desc", StringComparison.Ordinal), key, id);
        }

        switch (sort)
        {
            case "title":
                return rows.Where(r => r.Key!.CompareTo(key) > 0 || (r.Key == key && r.Id.CompareTo(id) > 0));
            case "oldest":
                var after = Instant(key);
                return rows.Where(r => r.Entered > after || (r.Entered == after && r.Id.CompareTo(id) > 0));
            case "activity":
                var before = Instant(key);
                return rows.Where(r => r.Activity < before || (r.Activity == before && r.Id.CompareTo(id) < 0));
            default:
                var older = Instant(key);
                return rows.Where(r => r.Entered < older || (r.Entered == older && r.Id.CompareTo(id) < 0));
        }
    }

    // The cursor of a text sort is "v" + the key, or "n" for a case without the value. Values order before nulls, nulls by Id.
    private static IQueryable<Row> TextKeyset(IQueryable<Row> rows, bool descending, string key, Guid id)
    {
        if (key[0] == 'n')
        {
            return descending
                ? rows.Where(r => r.Key == null && r.Id.CompareTo(id) < 0)
                : rows.Where(r => r.Key == null && r.Id.CompareTo(id) > 0);
        }

        var value = key[1..];
        return descending
            ? rows.Where(r => r.Key == null || r.Key.CompareTo(value) < 0 || (r.Key == value && r.Id.CompareTo(id) < 0))
            : rows.Where(r => r.Key == null || r.Key.CompareTo(value) > 0 || (r.Key == value && r.Id.CompareTo(id) > 0));
    }

    private static DateTimeOffset Instant(string ticks) => new(long.Parse(ticks, CultureInfo.InvariantCulture), TimeSpan.Zero);

    private static string CursorOf(Row row, string sort)
    {
        var key = sort switch
        {
            "title" => row.Key!,
            "activity" => row.Activity.UtcTicks.ToString(CultureInfo.InvariantCulture),
            _ when IsTextSort(sort) => row.Key is null ? "n" : "v" + row.Key,
            _ => row.Entered.UtcTicks.ToString(CultureInfo.InvariantCulture),
        };
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{row.Id:N}{key}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static (string Key, Guid Id)? ParseCursor(string? cursor, string sort)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return null;
        }

        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            if (text.Length < 32 || !Guid.TryParseExact(text[..32], "N", out var id))
            {
                return null;
            }

            var key = text[32..];
            if (key.Any(char.IsControl))
            {
                return null;
            }

            var valid = sort == "title"
                || (IsTextSort(sort) ? key is "n" || (key.Length >= 1 && key[0] == 'v')
                    : long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.UtcTicks);
            return valid ? (key, id) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

// Opening a case page records the visit (the model of the "new" markers). Only moves forward. A case the caller does not
// see, and a draft (it opens in the wizard), answer 404.
public sealed record RecordCaseVisit(Guid CaseId);

public static class RecordCaseVisitHandler
{
    public static async Task<Result<Unit, Error>> Handle(
        RecordCaseVisit command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        if (!await ContentAccess.ViewableCases(db, actor.Value).AnyAsync(c => c.Id == command.CaseId && c.State != CaseState.Draft, ct))
        {
            return CaseErrors.NotFound;
        }

        var now = clock.UtcNow;
        var visit = await db.CaseVisits.SingleOrDefaultAsync(v => v.UserId == userId && v.CaseId == command.CaseId, ct);
        if (visit is null)
        {
            db.CaseVisits.Add(CaseVisit.Record(Guid.CreateVersion7(now), userId, command.CaseId, now));
        }
        else
        {
            visit.Visit(now);
        }

        db.RaiseLive(LiveEvent.CaseVisited(userId, command.CaseId, now));
        return Unit.Value;
    }
}

// Marks every unread published case of the group the caller sees as visited now; the answer is how many were unread.
public sealed record MarkGroupRead(Guid GroupId);

public sealed record MarkedReadDto(int Count);

public static class MarkGroupReadHandler
{
    public static async Task<Result<MarkedReadDto, Error>> Handle(
        MarkGroupRead command,
        IAuthorizer authorizer,
        IAppDbContext db,
        IOperationClock clock,
        CaseListSettings settings,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        if (!await ContentAccess.VisibleGroups(db, actor.Value).AnyAsync(g => g.Id == command.GroupId, ct))
        {
            return GroupErrors.NotFound;
        }

        var userId = actor.Value.UserId;
        var now = clock.UtcNow;
        var published = ContentAccess.VisibleCases(db, actor.Value).Where(c => c.GroupId == command.GroupId && c.State == CaseState.Published);
        var unread = await CaseReadState.Unread(db, published, userId, now, settings).Select(c => c.Id).ToListAsync(ct);
        var visits = await db.CaseVisits.Where(v => v.UserId == userId && unread.Contains(v.CaseId)).ToDictionaryAsync(v => v.CaseId, ct);
        foreach (var id in unread)
        {
            if (visits.TryGetValue(id, out var visit))
            {
                visit.Visit(now);
            }
            else
            {
                db.CaseVisits.Add(CaseVisit.Record(Guid.CreateVersion7(now), userId, id, now));
            }
        }

        if (unread.Count > 0)
        {
            db.RaiseLive(LiveEvent.CountsReset(userId, now));
        }

        return new MarkedReadDto(unread.Count);
    }
}

public sealed record HiddenCaseDto(Guid Id, string Title, CaseState State, DateTimeOffset EnteredOn, Guid GroupId, string GroupName);

// The caller's own drafts and unpublished cases in all groups, newest first. Only the caller's own: never another
// person's, not even for a moderator or admin.
public sealed record ListMyHiddenCases : IQuery<Result<IReadOnlyList<HiddenCaseDto>, Error>>;

public static class ListMyHiddenCasesHandler
{
    public static async Task<Result<IReadOnlyList<HiddenCaseDto>, Error>> Handle(
        ListMyHiddenCases query,
        IAuthorizer authorizer,
        IAppDbContext db,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var userId = actor.Value.UserId;
        return await ContentAccess.VisibleCases(db, actor.Value)
            .Where(c => c.OwnerId == userId && (c.State == CaseState.Draft || c.State == CaseState.Unpublished))
            .OrderByDescending(c => c.EnteredOn)
            .ThenByDescending(c => c.Id)
            .Join(db.Groups, c => c.GroupId, g => g.Id, (c, g) => new HiddenCaseDto(c.Id, c.Title, c.State, c.EnteredOn, g.Id, g.Name))
            .AsNoTracking()
            .ToListAsync(ct);
    }
}
