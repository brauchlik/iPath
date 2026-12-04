using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using iPath.Application.Abstractions;
using iPath.Application.Accounts;
using iPath.Application.Authorization;
using iPath.Application.Devices;
using iPath.Application.Files;
using iPath.Application.Groups;
using iPath.Domain.Cases;
using iPath.Domain.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace iPath.Application.Cases;

// The phone's "changes since my position" (MOB3, the MOB3 design note (project archive)). Every case is the full CaseDto of GET /api/cases/{id} with the
// comments the caller sees, so the phone replaces a case as a whole and a re-sent case is harmless. Position and Cursor are opaque.
// Viewed: ids the phone holds only because they were opened; they are refreshed like the scope. Ids: fetch mode, the answers for exactly these ids.
public sealed record SyncCases(
    string? Position,
    string? Cursor,
    int? Limit,
    string? VisibleHash,
    IReadOnlyList<Guid>? Viewed,
    IReadOnlyList<Guid>? Ids) : IQuery<Result<SyncDto, Error>>;

// Position: on the last page only. Visible: the scope the caller may see now (first page of a normal call); Ids is left out when the hash equals the one
// the phone sent. Gone: viewed or requested ids the caller may not see or that do not exist; all of them look the same.
public sealed record SyncDto(
    DateTimeOffset ServerTime,
    string? Position,
    string? Cursor,
    IReadOnlyList<CaseDto> Cases,
    SyncVisibleDto? Visible,
    IReadOnlyList<Guid> Gone);

public sealed record SyncVisibleDto(string Hash, IReadOnlyList<Guid>? Ids);

public static class SyncErrors
{
    public static readonly Error InvalidPosition = Error.Validation("Sync.InvalidPosition", "Position", "The position is not valid.");

    public static readonly Error InvalidCursor = Error.Validation("Sync.InvalidCursor", "Cursor", "The cursor is not valid.");

    public static readonly Error TooManyIds = Error.Validation("Sync.TooManyIds", "Ids", $"At most {SyncCasesHandler.MaxViewed} viewed ids and {SyncCasesHandler.MaxFetch} ids to fetch.");
}

public static class SyncCasesHandler
{
    public const int MaxViewed = 200;
    public const int MaxFetch = 50;
    public const int DefaultLimit = 25;

    public static async Task<Result<SyncDto, Error>> Handle(
        SyncCases query,
        IAuthorizer authorizer,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        ILegacyHtmlSanitizer sanitizer,
        IOperationClock clock,
        CaseListSettings newWindow,
        MobileSettings mobile,
        CancellationToken ct)
    {
        var actor = await authorizer.AuthorizeAsync(Permission.UseContent, null, ct);
        if (actor.IsFailure)
        {
            return actor.Error;
        }

        var viewed = query.Viewed?.Distinct().ToList() ?? [];
        var fetch = query.Ids?.Distinct().ToList();
        if (viewed.Count > MaxViewed || fetch?.Count > MaxFetch)
        {
            return SyncErrors.TooManyIds;
        }

        var now = clock.UtcNow;
        var viewable = ContentAccess.ViewableCases(db, actor.Value).Where(c => c.State == CaseState.Published);

        if (fetch is not null)
        {
            var found = await viewable.Where(c => fetch.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
            var fetched = await ReadAsync(actor.Value, found.Order(), users, db, settings, sanitizer, clock, ct);
            return new SyncDto(now, null, null, fetched, null, fetch.Except(fetched.Select(c => c.Id)).ToList());
        }

        var limit = Math.Clamp(query.Limit ?? DefaultLimit, 1, MaxFetch);
        var bind = SyncCursor.Bind(query.Position, viewed, limit);
        var cursor = SyncCursor.Parse(query.Cursor, now, bind);
        if (query.Cursor is not null && cursor is null)
        {
            return SyncErrors.InvalidCursor;
        }

        var position = SyncPosition.Parse(query.Position, now);
        if (query.Position is not null && position is null)
        {
            return SyncErrors.InvalidPosition;
        }

        var start = cursor?.Start ?? now;
        var scope = Scope(db, actor.Value, viewable, now, now.AddDays(-mobile.SyncActivityDays), newWindow.Since(now), viewed);
        var changed = position is { } since ? scope.Where(Changed(db, since, now)) : scope;
        if (cursor is { } resume)
        {
            var last = resume.LastId;
            changed = changed.Where(c => c.Id.CompareTo(last) > 0);
        }

        var page = await changed
            .OrderBy(c => c.Id)
            .Select(c => c.Id)
            .Take(limit + 1)
            .ToListAsync(ct);
        var more = page.Count > limit;
        var ids = page.Take(limit).ToList();
        var cases = await ReadAsync(actor.Value, ids, users, db, settings, sanitizer, clock, ct);

        SyncVisibleDto? visible = null;
        var gone = new List<Guid>();
        if (cursor is null)
        {
            visible = await VisibleAsync(db, actor.Value, viewable, now, mobile, newWindow, query.VisibleHash, ct);
            if (viewed.Count > 0)
            {
                var stillThere = await viewable.Where(c => viewed.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
                gone.AddRange(viewed.Except(stillThere));
            }
        }

        return new SyncDto(
            now,
            more ? null : SyncPosition.Format(start - mobile.SyncOverlap),
            more ? SyncCursor.Format(start, ids[^1], bind) : null,
            cases,
            visible,
            gone);
    }

    private static async Task<SyncVisibleDto> VisibleAsync(
        IAppDbContext db,
        Actor actor,
        IQueryable<Case> viewable,
        DateTimeOffset now,
        MobileSettings mobile,
        CaseListSettings newWindow,
        string? knownHash,
        CancellationToken ct)
    {
        var ids = await Scope(db, actor, viewable, now, now.AddDays(-mobile.SyncActivityDays), newWindow.Since(now), []).Select(c => c.Id).ToListAsync(ct);
        ids.Sort();
        var buffer = new byte[ids.Count * 16];
        for (var i = 0; i < ids.Count; i++)
        {
            ids[i].TryWriteBytes(buffer.AsSpan(i * 16, 16));
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(buffer))[..32];
        return new SyncVisibleDto(hash, string.Equals(hash, knownHash, StringComparison.Ordinal) ? null : ids);
    }

    private static async Task<List<CaseDto>> ReadAsync(
        Actor actor,
        IEnumerable<Guid> ids,
        UserManager<User> users,
        IAppDbContext db,
        AccountSettings settings,
        ILegacyHtmlSanitizer sanitizer,
        IOperationClock clock,
        CancellationToken ct)
    {
        var cases = new List<CaseDto>();
        foreach (var id in ids)
        {
            var read = await CaseReader.ReadAsync(actor, id, true, users, db, settings, sanitizer, clock, ct);
            if (read.IsSuccess && read.Value.State == CaseState.Published)
            {
                cases.Add(read.Value);
            }
        }

        return cases;
    }

    // The cached scope (plan section 6): the caller's own cases and the ones it commented on with activity inside the window, the new cases of its own
    // groups inside the new window, and the cases the phone holds because they were opened. Always inside the case page's access filter.
    private static IQueryable<Case> Scope(
        IAppDbContext db,
        Actor actor,
        IQueryable<Case> viewable,
        DateTimeOffset now,
        DateTimeOffset activitySince,
        DateTimeOffset newSince,
        IReadOnlyCollection<Guid> viewed)
    {
        var userId = actor.UserId;
        var comments = ContentAccess.VisibleComments(db, userId, now);
        var ownGroups = ContentAccess.GroupsOf(db, userId).Select(g => g.Id);
        return viewable.Where(c =>
            ((c.OwnerId == userId || db.Comments.Any(m => m.CaseId == c.Id && m.AuthorId == userId && m.RemovedOn == null))
                && ((c.PublishedOn ?? c.EnteredOn) >= activitySince || comments.Any(m => m.CaseId == c.Id && m.EditableUntil >= activitySince)))
            || ((c.PublishedOn ?? c.EnteredOn) >= newSince && ownGroups.Contains(c.GroupId))
            || viewed.Contains(c.Id));
    }

    // What makes a case of the scope worth sending again: its own row, a comment row (new, edited, locked, removed), a grace time that ended (CGRACE1: the
    // comment is published, the visible comments grew with no row written until the job marks it), documents and files of the case (the import writes them without touching the case), and the names shown in the answer.
    private static System.Linq.Expressions.Expression<Func<Case, bool>> Changed(IAppDbContext db, DateTimeOffset since, DateTimeOffset now) =>
        c => c.ModifiedOn >= since
            || db.Comments.Any(m => m.CaseId == c.Id
                && (m.ModifiedOn >= since || (m.EditableUntil >= since && m.EditableUntil <= now)))
            || db.Groups.Any(g => g.Id == c.GroupId
                && (g.ModifiedOn >= since || db.Communities.Any(k => k.Id == g.CommunityId && k.ModifiedOn >= since)))
            || db.CaseDocuments.Any(d => d.CaseId == c.Id && d.ModifiedOn >= since)
            || db.CaseImages.Any(i => i.CaseId == c.Id && i.ModifiedOn >= since)
            || db.UserProfiles.Any(p => p.Id == c.OwnerId && p.ModifiedOn >= since)
            || db.Comments.Any(m => m.CaseId == c.Id && db.UserProfiles.Any(p => p.Id == m.AuthorId && p.ModifiedOn >= since));
}

internal static class SyncPosition
{
    public static string Format(DateTimeOffset position) => "p" + position.UtcTicks.ToString(CultureInfo.InvariantCulture);

    public static DateTimeOffset? Parse(string? value, DateTimeOffset now)
    {
        if (value is not { Length: > 1 } || value[0] != 'p'
            || !long.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > now.UtcTicks)
        {
            return null;
        }

        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }
}

// Bind: a hash of position, viewed and limit; every page of one sync must send the same values, so a page that leaves out `viewed` or changes `position` is refused instead of silently skipping cases.
internal sealed record SyncCursor(DateTimeOffset Start, Guid LastId)
{
    public static string Bind(string? position, IEnumerable<Guid> viewed, int limit)
    {
        var text = $"{position}|{limit}|{string.Join(',', viewed.Order().Select(g => g.ToString("N")))}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    public static string Format(DateTimeOffset start, Guid lastId, string bind) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{start.UtcTicks}.{lastId:N}.{bind}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static SyncCursor? Parse(string? value, DateTimeOffset now, string bind)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + ((4 - padded.Length % 4) % 4), '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('.');
            if (parts.Length != 3
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > now.UtcTicks
                || !Guid.TryParseExact(parts[1], "N", out var id)
                || !string.Equals(parts[2], bind, StringComparison.Ordinal))
            {
                return null;
            }

            return new SyncCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
